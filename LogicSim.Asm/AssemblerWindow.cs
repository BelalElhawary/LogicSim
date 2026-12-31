using System.Diagnostics;
using System.Numerics;
using System.Runtime.ExceptionServices;
using Silk.NET.Core;
using Silk.NET.GLFW;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using SkiaSharp;
using MouseButton = Silk.NET.Input.MouseButton;

namespace LogicSim.Asm;

/// <summary>A Silk.NET window with an OpenGL context that Skia draws the assembler into.</summary>
internal sealed class AssemblerWindow(AssemblerView view, SystemQuestions questions, string? screenshot, float? chosenScale)
{
    private const uint Rgba8 = 0x8058;
    private static readonly Vector2D<int> SmallestSize = new(900, 520); // below this the toolbar does not fit

    private IWindow _window = null!;
    private IInputContext _input = null!;
    private GRGlInterface _gl = null!;
    private GRContext _context = null!;
    private GRBackendRenderTarget? _target;
    private SKSurface? _surface;
    private string _title = "";
    private float _scale = 1;
    private int _frames;
    private Key? _held; // a key that repeats while it is down
    private long _repeatAt;
    private ExceptionDispatchInfo? _failure;
    private StandardCursor _pointer = StandardCursor.Default;

    public void Run()
    {
        var options = WindowOptions.Default;
        options.Title = _title = view.Title;
        options.Size = new Vector2D<int>(1100, 700);
        options.PreferredStencilBufferBits = 8;
        options.VSync = true;

        _window = Silk.NET.Windowing.Window.Create(options);
        _window.Load += OnLoad;
        _window.Render += OnRender;
        _window.FramebufferResize += _ => DisposeSurface();
        _window.FileDrop += files => Guard(() => { if (files.Length > 0) view.DropFile(files[0]); });
        _window.Closing += OnClosing;
        _window.Run();
        _window.Dispose();
    }

    // These are called from native code, which an exception cannot pass through; the next frame throws it.
    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { _failure ??= ExceptionDispatchInfo.Capture(e); }
    }

    private void OnLoad()
    {
        SetIcon();
        SetSize();
        questions.Owner = _window.Native?.Win32?.Hwnd ?? 0;
        _gl = GRGlInterface.Create(name => _window.GLContext!.TryGetProcAddress(name, out var address) ? address : 0)
              ?? throw new InvalidOperationException("Could not load OpenGL.");
        _context = GRContext.CreateGl(_gl) ?? throw new InvalidOperationException("Could not start Skia on OpenGL.");

        _input = _window.CreateInput();
        foreach (var mouse in _input.Mice)
        {
            mouse.MouseDown += (m, button) => Guard(() => { if (button == MouseButton.Left) view.MouseDown(Position(m.Position), ShiftHeld); });
            mouse.MouseUp += (_, button) => Guard(() => { if (button == MouseButton.Left) view.MouseUp(); });
            mouse.MouseMove += (_, position) => Guard(() => view.MouseMove(Position(position)));
            mouse.Scroll += (_, wheel) => Guard(() => view.Scroll(wheel.Y, ControlHeld));
        }
        foreach (var keyboard in _input.Keyboards)
        {
            keyboard.KeyDown += (_, key, _) => Guard(() =>
            {
                (_held, _repeatAt) = (Repeats(key) ? key : null, Environment.TickCount64 + 400);
                view.KeyDown(key, ControlHeld, ShiftHeld);
            });
            keyboard.KeyChar += (_, character) => Guard(() => view.TextInput(character));
        }
        if (_input.Keyboards.Count == 0) return;
        var first = _input.Keyboards[0];
        view.ReadClipboard = () =>
        {
            // GLFW throws when the clipboard holds something that is not text, or nothing.
            try { return first.ClipboardText; }
            catch (GlfwException) { return null; }
        };
        view.WriteClipboard = text => first.ClipboardText = text;
        view.OpenElsewhere = path =>
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { Process.Start("notepad.exe", [path]); } // nothing is set up for such files
        };
    }

    private bool Held(params ReadOnlySpan<Key> keys)
    {
        foreach (var keyboard in _input.Keyboards)
            foreach (var key in keys)
                if (keyboard.IsKeyPressed(key)) return true;
        return false;
    }

    private bool ShiftHeld => Held(Key.ShiftLeft, Key.ShiftRight);

    // The key that types the third sign on a key, AltGr, is told as Control and Alt together.
    private bool ControlHeld => Held(Key.ControlLeft, Key.ControlRight) && !Held(Key.AltRight);

    // Keys that type something repeat by themselves.
    private static bool Repeats(Key key) => key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown
        or Key.Backspace or Key.Delete or Key.Enter or Key.KeypadEnter or Key.Tab or Key.Z or Key.Y;

    private void RepeatHeldKey()
    {
        if (_held is not { } key) return;
        if (!Held(key)) _held = null;
        else if (Environment.TickCount64 >= _repeatAt)
        {
            _repeatAt = Environment.TickCount64 + 35;
            view.KeyDown(key, ControlHeld, ShiftHeld);
        }
    }

    private void SetIcon()
    {
        using var stream = typeof(AssemblerWindow).Assembly.GetManifestResourceStream("app.ico")!;
        using var source = SKBitmap.Decode(stream);
        var images = new[] { 16, 32, 48 }.Select(size =>
        {
            using var scaled = source.Resize(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
            return new RawImage(size, size, scaled.Bytes);
        }).ToArray();
        _window.SetWindowIcon(images);
    }

    // Windows measures the pointer in pixels, a Mac in points; the view in neither once a scale is set.
    private Vector2 Position(Vector2 position) =>
        _window.Size.X <= 0 ? position : position * _window.FramebufferSize.X / _window.Size.X / _scale;

    // As large on a dense display as on an ordinary one, and never too small for the toolbar.
    private unsafe void SetSize()
    {
        var glfw = GlfwProvider.GLFW.Value;
        var display = 1f;
        if (glfw.GetPrimaryMonitor() is var monitor && monitor is not null) glfw.GetMonitorContentScale(monitor, out display, out _);
        _scale = Math.Clamp(chosenScale ?? display, 0.5f, 4);

        var points = _window.Size.X <= 0 ? 1 : _scale * _window.Size.X / _window.FramebufferSize.X;
        var room = _window.Monitor?.Bounds.Size ?? new Vector2D<int>(int.MaxValue, int.MaxValue);
        Vector2D<int> Fitting(Vector2D<int> size) => new(
            Math.Min((int)(size.X * points), room.X), Math.Min((int)(size.Y * points), room.Y));
        var least = Fitting(SmallestSize);
        glfw.SetWindowSizeLimits((WindowHandle*)_window.Handle, least.X, least.Y, Glfw.DontCare, Glfw.DontCare);
        if (points != 1) _window.Size = Fitting(_window.Size);
    }

    private void SetPointer()
    {
        if (_input.Mice.Count == 0) return;
        var wanted = view.OverText ? StandardCursor.IBeam : view.OverButton ? StandardCursor.Hand : StandardCursor.Default;
        if (wanted == _pointer) return;
        _pointer = wanted;
        var cursor = _input.Mice[0].Cursor;
        if (cursor.IsSupported(wanted)) cursor.StandardCursor = wanted;
    }

    private void OnRender(double _)
    {
        _failure?.Throw();
        RepeatHeldKey();
        view.Update();
        if (view.Title != _title) _window.Title = _title = view.Title;

        var size = _window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0 || _window.Size.X <= 0) // minimized
        {
            Thread.Sleep(15);
            return;
        }
        if (_surface is null)
        {
            _target = new GRBackendRenderTarget(size.X, size.Y, 0, 8, new GRGlFramebufferInfo(0, Rgba8));
            _surface = SKSurface.Create(_context, _target, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888)
                       ?? throw new InvalidOperationException("Could not create the drawing surface.");
        }
        var canvas = _surface.Canvas;
        canvas.Save();
        canvas.Scale(_scale);
        view.Draw(canvas, size.X / _scale, size.Y / _scale);
        canvas.Restore();
        _context.Flush();
        SetPointer();

        if (screenshot is null || ++_frames != 10) return;
        using var image = _surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(screenshot);
        data.SaveTo(file);
        _window.Close();
    }

    private void DisposeSurface()
    {
        _surface?.Dispose();
        _target?.Dispose();
        _surface = null;
        _target = null;
    }

    private void OnClosing()
    {
        if (questions.Asking) // the question comes first
        {
            _window.IsClosing = false;
            return;
        }
        var leave = true;
        Guard(() => leave = screenshot is not null || view.MayClose());
        if (!leave || _failure is not null) // a failure is left to the next frame, so that it is told and the text rescued
        {
            _window.IsClosing = false;
            return;
        }
        DisposeSurface();
        _input.Dispose();
        _context.Dispose();
        _gl.Dispose();
        view.Dispose();
    }
}
