using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

/// <summary>The buttons of the game pad, in the order of its pins.</summary>
[Flags]
public enum PadButtons { None = 0, Up = 1, Down = 2, Left = 4, Right = 8, A = 16, B = 32 }

// The parts a person works a circuit with. The pads listen all the time, since their keys do nothing
// else; the keyboard only while it is selected, so that the letters stay shortcuts the rest of the time.
public sealed partial class Editor
{
    /// <summary>
    /// The code of the last key struck and whether one is still held. "down" rises only after the code
    /// is in place, so that a circuit can take the code on that edge.
    /// </summary>
    private sealed class Keys
    {
        private readonly HashSet<int> _held = [];
        private bool _restrike; // "down" was dropped for a new key, and rises again at the next frame

        public byte Code { get; private set; }
        public bool Down { get; private set; }

        public void Press(int key, byte code, Action publish)
        {
            _held.Add(key);
            // With another key still held "down" has to fall first, or there would be no edge.
            _restrike |= Down;
            Down = false;
            publish();
            Code = code;
            publish();
            if (_restrike) return;
            Down = true;
            publish();
        }

        /// <summary>False if that key was not held.</summary>
        public bool Release(int key)
        {
            if (!_held.Remove(key)) return false;
            if (_held.Count == 0) Down = _restrike = false;
            return true;
        }

        public bool Rise()
        {
            if (!_restrike) return false;
            (_restrike, Down) = (false, true);
            return true;
        }

        public void Clear()
        {
            _held.Clear();
            Down = _restrike = false;
        }
    }

    private const int PointerKey = -1; // stands for the number pad button held with the pointer

    private PadButtons _keyPad;    // held on the computer keyboard
    private PadButtons _mousePad;  // held with the pointer
    private PadButtons _gamepad;   // held on a real controller
    private int _pushed;           // the push button held with the pointer, by id
    private readonly Keys _typed = new();
    private readonly Keys _digits = new();
    private int? _awaited;   // a key that is down, whose character has not arrived yet

    public PadButtons Pad => _keyPad | _mousePad | _gamepad;

    /// <summary>Whether typing goes to the circuit rather than being shortcuts.</summary>
    public bool IsTyping =>
        _dialog is null && _view is null && !ShowingProjects && _selected.Count == 1 &&
        Canvas.Find(_selected.First()) is { Kind: NodeKind.Keyboard };

    public void PressPad(PadButtons button)
    {
        if (_dialog is not null || ShowingProjects) return;
        _keyPad |= button;
        SyncInputs();
    }

    public void ReleasePad(PadButtons button)
    {
        _keyPad &= ~button;
        SyncInputs();
    }

    public void SetGamepad(PadButtons held)
    {
        if (held == _gamepad) return;
        _gamepad = held;
        SyncInputs();
    }

    /// <summary>A digit key of the computer keyboard, for the number pads.</summary>
    public void PressDigit(int key, int digit)
    {
        if (_dialog is null) _digits.Press(key, (byte)digit, SyncInputs);
    }

    public void ReleaseDigit(int key)
    {
        if (_digits.Release(key)) SyncInputs();
    }

    /// <summary>
    /// A key went down while typing. Pass the code of a key that types no character, such as Enter;
    /// for the others pass null, and the character follows through <see cref="TextInput"/>.
    /// </summary>
    public void TypingKeyDown(int key, char? code = null)
    {
        if (!IsTyping) return;
        _awaited = key;
        if (code is { } known) Type(known);
    }

    public void TypingKeyUp(int key)
    {
        if (_awaited == key) _awaited = null;
        if (_typed.Release(key)) SyncInputs();
    }

    private void Type(char character)
    {
        if (_awaited is not { } key || character > 127) return;
        _awaited = null;
        _typed.Press(key, (byte)character, SyncInputs);
    }

    /// <summary>To be called once a frame.</summary>
    public void Update()
    {
        if (_typed.Rise() | _digits.Rise()) SyncInputs();
    }

    /// <summary>Lets go of everything, for when the window will not hear the keys come up.</summary>
    public void ReleaseControls()
    {
        _keyPad = _mousePad = _gamepad = PadButtons.None;
        _pushed = 0;
        _typed.Clear();
        _digits.Clear();
        _awaited = null;
        SyncInputs();
    }

    // What the person is doing to a part, bit by bit in the order of its output pins.
    private ulong HeldOn(Node node) => node.Kind switch
    {
        NodeKind.Pad => (ulong)Pad,
        NodeKind.Keyboard => _typed.Code | (_typed.Down ? 1UL << 8 : 0),
        NodeKind.NumberPad => _digits.Code | (_digits.Down ? 1UL << 4 : 0),
        NodeKind.Button => node.Id == _pushed ? 1UL : 0,
        _ => node.Value, // inputs and switches stay as they were left
    };

    // ---- with the pointer -----------------------------------------------------------------

    // The places on a part that can be pressed, each with a number telling them apart.
    private static IEnumerable<(int Face, SKRect Rect)> Faces(Node node)
    {
        SKRect Square(float left, float top, float size) => SKRect.Create(node.X + left, node.Y + top, size, size);
        switch (node.Kind)
        {
            case NodeKind.Pad:
                yield return ((int)PadButtons.Up, Square(31, 37, 18));
                yield return ((int)PadButtons.Down, Square(31, 73, 18));
                yield return ((int)PadButtons.Left, Square(13, 55, 18));
                yield return ((int)PadButtons.Right, Square(49, 55, 18));
                yield return ((int)PadButtons.A, Square(80, 65, 22));
                yield return ((int)PadButtons.B, Square(100, 41, 22));
                break;
            case NodeKind.NumberPad: // 1 to 9 as on a telephone, with 0 underneath
                for (var digit = 1; digit <= 9; digit++)
                    yield return (digit, Square(10 + (digit - 1) % 3 * 26, 12 + (digit - 1) / 3 * 27, 22));
                yield return (0, Square(36, 93, 22));
                break;
            case NodeKind.Switch:
                yield return (0, SKRect.Create(node.X + 12, node.Y + 12, 48, 24));
                break;
            case NodeKind.Button:
                yield return (0, Square(14, 8, 32));
                break;
        }
    }

    /// <summary>Middle of one button of a control; used to drive the UI in tests.</summary>
    public Vector2 FacePosition(Node node, int face = 0)
    {
        var rect = Faces(node).First(f => f.Face == face).Rect;
        return new Vector2(rect.MidX, rect.MidY);
    }

    private static int? FaceAt(Node node, Vector2 world)
    {
        foreach (var (face, rect) in Faces(node))
            if (rect.Contains(world.X, world.Y)) return face;
        return null;
    }

    private void PushFace(Node node, int face)
    {
        switch (node.Kind)
        {
            case NodeKind.Pad: _mousePad = (PadButtons)face; break;
            case NodeKind.NumberPad: _digits.Press(PointerKey, (byte)face, SyncInputs); break;
            case NodeKind.Button: _pushed = node.Id; break;
            case NodeKind.Switch:
                node.Value ^= 1;
                Dirty = true;
                break;
        }
        SyncInputs();
    }

    private void LetGo()
    {
        _mousePad = PadButtons.None;
        _pushed = 0;
        _digits.Release(PointerKey);
        SyncInputs();
    }

    // ---- drawing --------------------------------------------------------------------------

    private void DrawPad(SKCanvas canvas, Node node, SKRect rect)
    {
        _fill.Color = Body;
        canvas.DrawRect(node.X + 31, node.Y + 55, 18, 18, _fill); // the middle of the cross

        foreach (var (number, face) in Faces(node))
        {
            var button = (PadButtons)number;
            var held = (Pad & button) != 0;
            var round = button is PadButtons.A or PadButtons.B;
            var corner = round ? face.Width / 2 : 3;
            _fill.Color = held ? Accent : Body;
            canvas.DrawRoundRect(face, corner, corner, _fill);
            _stroke.Color = Rim;
            _stroke.StrokeWidth = 1;
            canvas.DrawRoundRect(face, corner, corner, _stroke);
            if (round)
                DrawText(canvas, button.ToString(), new Vector2(face.MidX, face.MidY + 4), held ? SKColors.White : Text,
                    SKTextAlign.Center, _bold);
        }
        DrawOutputNames(canvas, node);
    }

    private void DrawKeyboard(SKCanvas canvas, Node node, SKRect rect)
    {
        var cap = SKRect.Create(rect.Left + 12, rect.MidY - 17, 40, 34);
        _fill.Color = _typed.Down ? AccentSoft : Body;
        canvas.DrawRoundRect(cap, 4, 4, _fill);
        _stroke.Color = IsTyping && _selected.Contains(node.Id) ? Accent : Rim;
        _stroke.StrokeWidth = 1;
        canvas.DrawRoundRect(cap, 4, 4, _stroke);

        var shown = _typed.Code switch
        {
            0 => "", 8 => "bksp", 9 => "tab", 13 => "enter", 32 => "space", var code => ((char)code).ToString(),
        };
        DrawText(canvas, shown, new Vector2(cap.MidX, cap.MidY + 4), Text, SKTextAlign.Center, _mono);
        DrawText(canvas, IsTyping && _selected.Contains(node.Id) ? "typing" : "select", new Vector2(cap.Right + 10, rect.MidY + 4),
            Muted, SKTextAlign.Left, _small);
        DrawOutputNames(canvas, node);
    }

    private void DrawNumberPad(SKCanvas canvas, Node node)
    {
        foreach (var (digit, face) in Faces(node))
        {
            var held = _digits.Down && _digits.Code == digit;
            _fill.Color = held ? Accent : Body;
            canvas.DrawRoundRect(face, 3, 3, _fill);
            _stroke.Color = Rim;
            _stroke.StrokeWidth = 1;
            canvas.DrawRoundRect(face, 3, 3, _stroke);
            DrawText(canvas, digit.ToString(), new Vector2(face.MidX, face.MidY + 4), held ? SKColors.White : Text,
                SKTextAlign.Center, _mono);
        }
        DrawOutputNames(canvas, node);
    }

    private void DrawSwitch(SKCanvas canvas, Node node)
    {
        var on = node.Value != 0;
        var track = Faces(node).First().Rect;
        _fill.Color = on ? Accent : Body;
        canvas.DrawRoundRect(track, 12, 12, _fill);
        _stroke.Color = Rim;
        _stroke.StrokeWidth = 1;
        canvas.DrawRoundRect(track, 12, 12, _stroke);

        var knob = on ? track.Right - 12 : track.Left + 12;
        _fill.Color = Card;
        canvas.DrawCircle(knob, track.MidY, 10, _fill);
        canvas.DrawCircle(knob, track.MidY, 10, _stroke);
    }

    private void DrawPushButton(SKCanvas canvas, Node node)
    {
        var face = Faces(node).First().Rect;
        var held = node.Id == _pushed;
        _fill.Color = Body;
        canvas.DrawCircle(face.MidX, face.MidY, 16, _fill);
        _fill.Color = held ? Mix(Danger, SKColors.Black, 0.25f) : Danger;
        canvas.DrawCircle(face.MidX, face.MidY, held ? 10 : 12, _fill);
        _stroke.Color = Rim;
        _stroke.StrokeWidth = 1;
        canvas.DrawCircle(face.MidX, face.MidY, 16, _stroke);
    }

    private void DrawOutputNames(SKCanvas canvas, Node node)
    {
        var pins = PinsOf(node).Outputs;
        for (var i = 0; i < pins.Count; i++)
            DrawText(canvas, pins[i].Name, PinPosition(node, i, true) + new Vector2(-9, 4), Muted, SKTextAlign.Right, _small);
    }
}
