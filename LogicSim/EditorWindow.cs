using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using LogicSim.Core;
using Silk.NET.Core;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using SkiaSharp;

namespace LogicSim;

/// <summary>Silk.NET window with an OpenGL context that Skia draws into.</summary>
internal sealed class EditorWindow(ProjectShelf? shelf, string? file, string? screenshot, bool browse, float? chosenScale,
    string data, bool startInAssembler, string? program)
{
    private const uint Rgba8 = 0x8058;
    private const int SaveEvery = 30_000; // milliseconds, while there is something to save
    private static readonly Vector2D<int> SmallestSize = new(1150, 560); // below this the toolbar does not fit

    private IWindow _window = null!;
    private IInputContext _input = null!;
    private Speaker? _speaker;
    private Editor _editor = null!;
    private GRGlInterface _gl = null!;
    private GRContext _context = null!;
    private GRBackendRenderTarget? _target;
    private SKSurface? _surface;
    private int _frames;
    private Key? _held;       // a key that repeats while it is down, as in any text box
    private long _repeatAt;
    private (Project Project, string Name)? _next; // picked on the projects screen
    private string _title = "LogicSim";
    private long _saveAt = Environment.TickCount64 + SaveEvery;
    private bool _fit = true;       // the circuit is to be brought into view
    private float _scale = 1;       // how much larger than one pixel everything is drawn, as set for the display
    private ExceptionDispatchInfo? _failure;
    private PointerShape _pointer;
    private readonly SystemQuestions _questions = new();
    private AssemblerView? _assembler; // made when first asked for, and kept, with the program in it
    private bool _assembling;          // it covers the window
    private bool _pressedInEditor;     // so that is where the button is released

    /// <summary>Where the open project is kept; null if none is open.</summary>
    private string? SavePath => shelf is null ? file : shelf.Current is { } name ? shelf.PathOf(name) : null;

    public void Run()
    {
        _editor = Start();

        var options = WindowOptions.Default;
        options.Title = _title;
        options.Size = new Vector2D<int>(1280, 800);
        options.PreferredStencilBufferBits = 8;
        options.VSync = true;

        _window = Window.Create(options);
        _window.Load += OnLoad;
        _window.Render += OnRender;
        _window.FramebufferResize += _ => DisposeSurface();
        _window.FocusChanged += focused =>
        {
            if (focused) return;
            Guard(() =>
            {
                _editor.ReleaseControls();
                Save();
            });
        };
        _window.FileDrop += files => Guard(() =>
        {
            if (files.Length == 0) return;
            if (!_assembling && !_editor.ShowingProjects && IsProgram(files[0])) ShowAssembler();
            if (_assembling) _assembler!.DropFile(files[0]);
            else _editor.DropFile(files[0]);
        });
        _window.Closing += OnClosing;
        _window.Run();
        _window.Dispose();
    }

    public static bool IsProgram(string path) => Path.GetExtension(path).Equals(".asm", StringComparison.OrdinalIgnoreCase);

    private void ShowAssembler(string? path = null)
    {
        _assembler ??= new AssemblerView(_questions, data, path)
        {
            Leave = () => (_assembling, _held) = (false, null),
            OpenElsewhere = OpenElsewhere,
        };
        ConnectClipboard();
        var editor = _editor;
        _assembler.FillRom = editor.RomToFill is { } rom ? bytes => editor.LoadRom(rom, bytes) : null;
        (_assembling, _held) = (true, null);
    }

    private static void OpenElsewhere(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { System.Diagnostics.Process.Start("notepad.exe", [path]); } // nothing is set up for such files
    }

    // These are called from native code, which an exception cannot pass through; the next frame throws it.
    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { _failure ??= ExceptionDispatchInfo.Capture(e); }
    }

    /// <summary>After a crash: puts what was not saved yet beside the project. Returns where, or null.</summary>
    public string? Rescue()
    {
        if (_editor is not { Dirty: true } || screenshot is not null || SavePath is not { } path) return null;
        // Never over the project itself: what is in memory may be what went wrong.
        var name = shelf?.Current is { } open ? shelf.FreeName($"{open} rescued") : Path.GetFileNameWithoutExtension(path) + " rescued";
        _editor.Project.Save(shelf?.PathOf(name) ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, name + ".json"));
        return name;
    }

    /// <summary>The same for the program in the assembler. Returns the file, or null.</summary>
    public string? RescueProgram() => screenshot is null ? _assembler?.Rescue() : null;

    private Editor Start()
    {
        if (shelf is null) return Attach(new Editor(Project.Load(file!)));

        var name = shelf.StartingName();
        Editor editor;
        try
        {
            shelf.Open(name);
            editor = Attach(new Editor(shelf.Load(name)));
        }
        catch (Exception e) // a damaged project must not keep the others out of reach
        {
            shelf.Close();
            editor = Attach(new Editor(new Project()));
            editor.ShowProjects();
            editor.Notify($"{name} cannot be opened: {e.Message}");
            return editor;
        }
        if (browse) editor.ShowProjects();
        return editor;
    }

    private Editor Attach(Editor editor)
    {
        editor.Shelf = shelf;
        editor.SaveRequested += Save;
        editor.AssemblerRequested += () => ShowAssembler();
        editor.ShowFilesRequested += folder => System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        editor.OpenRequested += (project, name) => _next = (project, name);
        return editor;
    }

    // Done between frames, not while the old editor is still handling the click.
    private void SwitchProject()
    {
        if (_next is not var (project, name)) return;
        _next = null;
        Editor next;
        try
        {
            next = Attach(new Editor(project));
            shelf!.Open(name);
        }
        catch (Exception e) // stay with the one that is open
        {
            _editor.Notify($"{name} cannot be opened: {e.Message}");
            return;
        }
        _editor.Dispose();
        _editor = next;
        _fit = true;
        ConnectClipboard();
        _held = null;
    }

    private void ConnectClipboard()
    {
        if (_input.Keyboards.Count == 0) return;
        var keyboard = _input.Keyboards[0];
        _editor.ReadClipboard = () =>
        {
            // GLFW throws when the clipboard holds something that is not text, or nothing.
            try { return keyboard.ClipboardText; }
            catch (Silk.NET.GLFW.GlfwException) { return ""; }
        };
        _editor.WriteClipboard = text => keyboard.ClipboardText = text;
        if (_assembler is null) return;
        _assembler.ReadClipboard = _editor.ReadClipboard;
        _assembler.WriteClipboard = _editor.WriteClipboard;
    }

    private void SetIcon()
    {
        using var stream = typeof(EditorWindow).Assembly.GetManifestResourceStream("app.ico")!;
        using var source = SKBitmap.Decode(stream);
        var images = new[] { 16, 32, 48 }.Select(size =>
        {
            using var scaled = source.Resize(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
            return new RawImage(size, size, scaled.Bytes);
        }).ToArray();
        _window.SetWindowIcon(images);
    }

    private void OnLoad()
    {
        SetIcon();
        SetSize();
        _questions.Owner = _window.Native?.Win32?.Hwnd ?? 0;
        _gl = GRGlInterface.Create(name => _window.GLContext!.TryGetProcAddress(name, out var address) ? address : 0)
              ?? throw new InvalidOperationException("Could not load OpenGL.");
        _context = GRContext.CreateGl(_gl) ?? throw new InvalidOperationException("Could not start Skia on OpenGL.");

        _input = _window.CreateInput();
        foreach (var mouse in _input.Mice)
        {
            mouse.MouseDown += (m, button) => Guard(() =>
            {
                if (Map(button) is not { } b) return;
                _pressedInEditor = !_assembling;
                if (!_assembling) _editor.MouseDown(Position(m.Position), b, ShiftHeld);
                else if (b == PointerButton.Left) _assembler!.MouseDown(Position(m.Position), ShiftHeld);
            });
            mouse.MouseUp += (m, button) => Guard(() =>
            {
                if (Map(button) is not { } b) return;
                if (_pressedInEditor) _editor.MouseUp(Position(m.Position), b); // even if the press opened the assembler
                else if (b == PointerButton.Left) _assembler?.MouseUp();
            });
            mouse.MouseMove += (_, position) => Guard(() =>
            {
                if (_assembling) _assembler!.MouseMove(Position(position));
                else _editor.MouseMove(Position(position));
            });
            mouse.Scroll += (_, wheel) => Guard(() =>
            {
                if (_assembling) _assembler!.Scroll(wheel.Y, ControlHeld);
                else _editor.Scroll(wheel.Y);
            });
        }
        foreach (var keyboard in _input.Keyboards)
        {
            keyboard.KeyDown += (k, key, _) => Guard(() => OnKey(k, key));
            keyboard.KeyUp += (_, key, _) => Guard(() => OnKeyUp(key));
            keyboard.KeyChar += (_, character) => Guard(() =>
            {
                if (_assembling) _assembler!.TextInput(character);
                else _editor.TextInput(character);
            });
        }
        ConnectClipboard();
        if (startInAssembler) ShowAssembler(program);

        // A screenshot run plays silently: it still exercises the audio code.
        _speaker = Speaker.TryOpen(volume: screenshot is null ? 0.08f : 0);
    }

    private bool ShiftHeld => _input.Keyboards.Any(k => k.IsKeyPressed(Key.ShiftLeft) || k.IsKeyPressed(Key.ShiftRight));

    // AltGr, for the third sign on a key, is told as Control and Alt together.
    private bool ControlHeld => _input.Keyboards.Any(k =>
        (k.IsKeyPressed(Key.ControlLeft) || k.IsKeyPressed(Key.ControlRight)) && !k.IsKeyPressed(Key.AltRight));

    // Windows measures the pointer in pixels, a Mac in points; the editor in neither once a scale is set.
    private Vector2 Position(Vector2 position) =>
        _window.Size.X <= 0 ? position : position * _window.FramebufferSize.X / _window.Size.X / _scale;

    // As large on a dense display as on an ordinary one, and never too small for the toolbar.
    private unsafe void SetSize()
    {
        var glfw = Silk.NET.GLFW.GlfwProvider.GLFW.Value;
        var handle = (Silk.NET.GLFW.WindowHandle*)_window.Handle;
        var display = 1f;
        if (glfw.GetPrimaryMonitor() is var monitor && monitor is not null) glfw.GetMonitorContentScale(monitor, out display, out _);
        _scale = Math.Clamp(chosenScale ?? display, 0.5f, 4);

        var points = _window.Size.X <= 0 ? 1 : _scale * _window.Size.X / _window.FramebufferSize.X;
        var room = _window.Monitor?.Bounds.Size ?? new Vector2D<int>(int.MaxValue, int.MaxValue);
        Vector2D<int> Fitting(Vector2D<int> size) => new(
            Math.Min((int)(size.X * points), room.X), Math.Min((int)(size.Y * points), room.Y));
        var least = Fitting(SmallestSize);
        glfw.SetWindowSizeLimits(handle, least.X, least.Y, Silk.NET.GLFW.Glfw.DontCare, Silk.NET.GLFW.Glfw.DontCare);
        if (points != 1) _window.Size = Fitting(_window.Size);
    }

    private void SetPointer()
    {
        var wanted = !_assembling ? _editor.Pointer
            : _assembler!.OverText ? PointerShape.Text : _assembler.OverButton ? PointerShape.Hand : default;
        if (wanted == _pointer || _input.Mice.Count == 0) return;
        _pointer = wanted;
        var cursor = _input.Mice[0].Cursor;
        var shape = _pointer switch
        {
            PointerShape.Hand => StandardCursor.Hand,
            PointerShape.Cross => StandardCursor.Crosshair,
            PointerShape.LeftRight => StandardCursor.HResize,
            PointerShape.UpDown => StandardCursor.VResize,
            PointerShape.Text => StandardCursor.IBeam,
            _ => StandardCursor.Default,
        };
        if (cursor.IsSupported(shape)) cursor.StandardCursor = shape;
    }

    private void OnKey(IKeyboard keyboard, Key key)
    {
        if (_assembling)
        {
            if (_held != key) (_held, _repeatAt) = (RepeatsInText(key) ? key : null, Environment.TickCount64 + 400);
            _assembler!.KeyDown(key, ControlHeld, ShiftHeld);
            return;
        }
        var control = keyboard.IsKeyPressed(Key.ControlLeft) || keyboard.IsKeyPressed(Key.ControlRight);
        if (_editor.IsPrompting)
        {
            if (key is Key.Backspace or Key.Delete or Key.Left or Key.Right && _held != key)
                (_held, _repeatAt) = (key, Environment.TickCount64 + 400);
            var selecting = keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight);
            EditorKey? editing = key switch
            {
                Key.Left => control ? selecting ? EditorKey.SelectWordLeft : EditorKey.WordLeft
                    : selecting ? EditorKey.SelectLeft : EditorKey.Left,
                Key.Right => control ? selecting ? EditorKey.SelectWordRight : EditorKey.WordRight
                    : selecting ? EditorKey.SelectRight : EditorKey.Right,
                Key.Home => selecting ? EditorKey.SelectHome : EditorKey.Home,
                Key.End => selecting ? EditorKey.SelectEnd : EditorKey.End,
                Key.Backspace => control ? EditorKey.EraseWord : EditorKey.Backspace,
                Key.Delete => EditorKey.Delete,
                Key.A when control => EditorKey.SelectAll,
                Key.C when control => EditorKey.Copy,
                Key.X when control => EditorKey.Cut,
                Key.V when control => EditorKey.Paste,
                Key.Escape => EditorKey.Escape,
                Key.Enter or Key.KeypadEnter => EditorKey.Enter,
                _ => null,
            };
            if (editing is { } typed) _editor.KeyDown(typed);
            return;
        }

        if (!control)
        {
            if (PadFor(key) is { } button) _editor.PressPad(button);
            if (DigitFor(key) is { } digit && !_editor.IsTyping) _editor.PressDigit((int)key, digit);

            // Escape, Delete and the keys that type nothing keep their meaning.
            if (_editor.IsTyping && key is not (Key.Escape or Key.Delete or Key.Home or >= Key.F1 and <= Key.F25))
            {
                _editor.TypingKeyDown((int)key, key switch
                {
                    Key.Enter or Key.KeypadEnter => '\r',
                    Key.Backspace => '\b',
                    Key.Tab => '\t',
                    _ => null,
                });
                return;
            }
        }

        if (control)
        {
            var shift = keyboard.IsKeyPressed(Key.ShiftLeft) || keyboard.IsKeyPressed(Key.ShiftRight);
            EditorKey? shortcut = key switch
            {
                Key.Z => shift ? EditorKey.Redo : EditorKey.Undo,
                Key.Y => EditorKey.Redo,
                Key.C => EditorKey.Copy,
                Key.X => EditorKey.Cut,
                Key.V => EditorKey.Paste,
                Key.D => EditorKey.Duplicate,
                Key.A => EditorKey.SelectAll,
                Key.O => EditorKey.Projects,
                Key.F => EditorKey.Find,
                Key.Equal or Key.KeypadAdd => EditorKey.ZoomIn,
                Key.Minus or Key.KeypadSubtract => EditorKey.ZoomOut,
                _ => null,
            };
            if (shortcut is { } pressed) _editor.KeyDown(pressed);
            else if (key == Key.S) Save();
            return;
        }

        // While a name is being typed the letter keys belong to the text.
        EditorKey? command = key switch
        {
            Key.Escape => EditorKey.Escape,
            Key.Enter or Key.KeypadEnter => EditorKey.Enter,
            Key.Backspace => EditorKey.Backspace,
            Key.Delete => EditorKey.Delete,
            _ when _editor.IsPrompting => null,
            Key.Space => EditorKey.Space,
            Key.S => EditorKey.Step,
            Key.C => EditorKey.Clock,
            Key.E => EditorKey.EditChip,
            Key.W => EditorKey.Width,
            Key.F => EditorKey.Focus,
            Key.F1 => EditorKey.Help,
            Key.F2 => EditorKey.Rename,
            Key.F4 => EditorKey.Assembler,
            Key.F7 => EditorKey.ToggleGrid,
            Key.F8 => EditorKey.ToggleOrtho,
            Key.F9 => EditorKey.ToggleSnap,
            Key.Equal or Key.KeypadAdd => EditorKey.Faster,
            Key.Minus or Key.KeypadSubtract => EditorKey.Slower,
            Key.Home => EditorKey.Home,
            Key.V => EditorKey.View,
            Key.Left => EditorKey.Left,
            Key.Right => EditorKey.Right,
            Key.Up => EditorKey.Up,
            Key.Down => EditorKey.Down,
            _ => null,
        };
        if (command is not { } value) return;

        // Enter saves as a chip; inside a dialog it confirms.
        _editor.KeyDown(value == EditorKey.Enter && !_editor.IsPrompting ? EditorKey.SaveChip : value);
    }

    private void OnKeyUp(Key key)
    {
        if (PadFor(key) is { } button) _editor.ReleasePad(button);
        _editor.ReleaseDigit((int)key);
        _editor.TypingKeyUp((int)key);
    }

    private static int? DigitFor(Key key) => key switch
    {
        >= Key.Number0 and <= Key.Number9 => key - Key.Number0,
        >= Key.Keypad0 and <= Key.Keypad9 => key - Key.Keypad0,
        _ => null,
    };

    private static PadButtons? PadFor(Key key) => key switch
    {
        Key.Up => PadButtons.Up,
        Key.Down => PadButtons.Down,
        Key.Left => PadButtons.Left,
        Key.Right => PadButtons.Right,
        Key.Z => PadButtons.A,
        Key.X => PadButtons.B,
        _ => null,
    };

    /// <summary>What is held on any controller: its direction pad or left stick, A and B.</summary>
    private PadButtons ReadGamepads()
    {
        var held = PadButtons.None;
        foreach (var gamepad in _input.Gamepads.Where(g => g.IsConnected))
        {
            foreach (var button in gamepad.Buttons.Where(b => b.Pressed))
                held |= button.Name switch
                {
                    ButtonName.DPadUp => PadButtons.Up,
                    ButtonName.DPadDown => PadButtons.Down,
                    ButtonName.DPadLeft => PadButtons.Left,
                    ButtonName.DPadRight => PadButtons.Right,
                    ButtonName.A => PadButtons.A,
                    ButtonName.B => PadButtons.B,
                    _ => PadButtons.None,
                };
            if (gamepad.Thumbsticks.Count == 0) continue;
            var stick = gamepad.Thumbsticks[0];
            if (stick.X < -0.5f) held |= PadButtons.Left;
            if (stick.X > 0.5f) held |= PadButtons.Right;
            if (stick.Y < -0.5f) held |= PadButtons.Up;
            if (stick.Y > 0.5f) held |= PadButtons.Down;
        }
        return held;
    }

    // Keys that type something repeat by themselves.
    private static bool RepeatsInText(Key key) => key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown
        or Key.Backspace or Key.Delete or Key.Enter or Key.KeypadEnter or Key.Tab or Key.Z or Key.Y;

    private void RepeatHeldKey()
    {
        if (_held is not { } key) return;
        var keyboard = _input.Keyboards.FirstOrDefault(k => k.IsKeyPressed(key));
        if (keyboard is null || !_editor.IsPrompting && !_assembling) _held = null;
        else if (Environment.TickCount64 >= _repeatAt)
        {
            _repeatAt = Environment.TickCount64 + 40;
            OnKey(keyboard, key);
        }
    }

    private static PointerButton? Map(MouseButton button) => button switch
    {
        MouseButton.Left => PointerButton.Left,
        MouseButton.Right => PointerButton.Right,
        MouseButton.Middle => PointerButton.Middle,
        _ => null,
    };

    private void OnRender(double _)
    {
        _failure?.Throw();
        SwitchProject();
        if (Environment.TickCount64 >= _saveAt) Save();
        var title = shelf?.Current is { } open ? $"{open} — LogicSim" : "LogicSim";
        if (title != _title) _window.Title = _title = title;
        _speaker?.Play(_editor.SoundingNotes()); // before the check below: a minimized window still beeps
        RepeatHeldKey();
        _editor.SetGamepad(ReadGamepads());
        _editor.Update();
        if (_assembling) _assembler!.Update();

        var size = _window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0 || _window.Size.X <= 0) // minimized
        {
            Thread.Sleep(15); // there is no display to wait for, and nothing to hurry for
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
        if (_assembling) _assembler!.Draw(canvas, size.X / _scale, size.Y / _scale);
        else
        {
            if (_fit) _editor.ShowAll(size.X / _scale, size.Y / _scale);
            _fit = false;
            _editor.Draw(canvas, size.X / _scale, size.Y / _scale);
        }
        canvas.Restore();
        _context.Flush();
        SetPointer();

        if (screenshot is not null && ++_frames == 10)
        {
            using var image = _surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(screenshot);
            data.SaveTo(file);
            _window.Close();
        }
    }

    private void Save()
    {
        _saveAt = Environment.TickCount64 + SaveEvery;
        if (!_editor.Dirty || screenshot is not null || SavePath is not { } path) return;
        try
        {
            _editor.Project.Save(path);
            _editor.Dirty = false;
            _editor.SaveProblem = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _editor.SaveProblem = $"Not saved: {e.Message}";
        }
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
        if (_questions.Asking) // Windows still delivers messages while a question is open, but it comes first
        {
            _window.IsClosing = false;
            return;
        }
        Guard(Save);
        var leave = true;
        Guard(() => leave = screenshot is not null || _assembler?.MayClose() != false);
        if (_failure is not null) // left to the next frame, so that it is told and the work rescued
        {
            _window.IsClosing = false;
            return;
        }
        if (_editor.SaveProblem is { } problem && !MessageBox.Ask($"{problem}\n\nClose anyway and lose the latest changes?"))
        {
            _window.IsClosing = false;
            return;
        }
        if (!leave)
        {
            _window.IsClosing = false;
            return;
        }
        shelf?.Close();
        _editor.Dispose();
        _assembler?.Dispose();
        _speaker?.Dispose();
        DisposeSurface();
        _input.Dispose();
        _context.Dispose();
        _gl.Dispose();
    }
}

/// <summary>For when there is no window of our own to say something in.</summary>
internal static partial class MessageBox
{
    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int Show(nint owner, string text, string caption, uint type);

    public static void Tell(string text)
    {
        if (OperatingSystem.IsWindows()) Show(0, text, "LogicSim", 0x10); // an error, with OK
        else Console.Error.WriteLine(text);
    }

    /// <summary>True if the answer was yes, or if there is no way to ask.</summary>
    public static bool Ask(string text)
    {
        if (OperatingSystem.IsWindows()) return Show(0, text, "LogicSim", 0x4 | 0x30 | 0x100) == 6; // yes or no, and no by default
        Console.Error.WriteLine(text);
        return true;
    }
}
