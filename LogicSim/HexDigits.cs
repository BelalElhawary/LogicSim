using System.Globalization;
using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

// Inputs and outputs that show a number in hex: click a digit and type.
public sealed partial class Editor
{
    private const float HexCell = 11;
    private const float HexGap = 7; // between groups of four digits

    private readonly SKFont _hex = new(Mono, 15);
    private int? _digit; // being typed over in the selected input; the lowest is 0

    /// <summary>The input whose digits the keyboard goes to.</summary>
    private Node? DigitNode =>
        _digit is { } digit && _dialog is null && !_searching && !ShowingProjects && _selected.Count == 1 &&
        Canvas.Find(_selected.First()) is { Kind: NodeKind.Input, ShowsHex: true } node && digit < node.Width / 4 ? node : null;

    private static float DigitsWidth(Node node) => node.Width / 4 * HexCell + (node.Width / 4 - 1) / 4 * HexGap;

    /// <summary>Middle of a digit of an input or output in hex.</summary>
    public Vector2 DigitPosition(Node node, int digit)
    {
        var size = SizeOf(node);
        var body = node.Kind == NodeKind.Output ? node.X + PointLength : node.X;
        var right = body + (size.X - PointLength + DigitsWidth(node)) / 2;
        return new Vector2(right - (digit + 0.5f) * HexCell - digit / 4 * HexGap, node.Y + size.Y / 2);
    }

    private int DigitAt(Node node, Vector2 world) =>
        Enumerable.Range(0, node.Width / 4).MinBy(i => Math.Abs(DigitPosition(node, i).X - world.X));

    private void PickDigit(Node input, Vector2 world) => _digit = DigitAt(input, world);

    private void SetInputValue(Node input, ulong value)
    {
        input.Value = value & Node.Highest(input.Width);
        Dirty = true;
        SyncInputs();
    }

    private void SetDigit(Node input, int digit, int value) =>
        SetInputValue(input, input.Value & ~(15UL << digit * 4) | (ulong)value << digit * 4);

    private void TypeDigit(Node input, char character)
    {
        if (!char.IsAsciiHexDigit(character)) return;
        var digit = _digit!.Value;
        SetDigit(input, digit, Convert.ToInt32(character.ToString(), 16));
        _digit = Math.Max(0, digit - 1);
    }

    private void DigitKey(Node input, EditorKey key)
    {
        _message = "";
        var digit = _digit!.Value;
        var highest = input.Width / 4 - 1;
        switch (key)
        {
            case EditorKey.Left: _digit = Math.Min(highest, digit + 1); break;
            case EditorKey.Right: _digit = Math.Max(0, digit - 1); break;
            case EditorKey.Home: _digit = highest; break;
            case EditorKey.End: _digit = 0; break;
            case EditorKey.Up: SetInputValue(input, unchecked(input.Value + (1UL << digit * 4))); break;
            case EditorKey.Down: SetInputValue(input, unchecked(input.Value - (1UL << digit * 4))); break;
            case EditorKey.Delete: SetDigit(input, digit, 0); break;
            case EditorKey.Backspace: // clears where it is, and then the ones before
                if ((input.Value >> digit * 4 & 15) == 0) _digit = digit = Math.Min(highest, digit + 1);
                SetDigit(input, digit, 0);
                break;
            case EditorKey.Copy:
                _copiedText = InHex(input.Value, input.Width);
                WriteClipboard?.Invoke(_copiedText);
                break;
            case EditorKey.Paste:
                PasteDigits(input, ReadClipboard?.Invoke() ?? _copiedText);
                break;
            case EditorKey.Escape or EditorKey.Enter:
                _digit = null;
                break;
        }
    }

    // The digits are hex, and so is what is pasted over them.
    private void PasteDigits(Node input, string text)
    {
        if (!TryHex(text, out var value)) _message = "That is not a number in hex.";
        else if (value > Node.Highest(input.Width)) _message = $"That number does not fit in {input.Width} bits.";
        else
        {
            SetInputValue(input, value);
            _digit = 0;
        }
    }

    private static bool TryHex(string text, out ulong value)
    {
        text = string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c != '_'));
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        return ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }

    private static string InHex(ulong value, int width) => value.ToString($"X{Math.Max(1, width / 4)}");

    private void SetHex(Node node, bool hex)
    {
        _digit = null;
        InPlace(node, () => node.Hex = hex == node.Width > 16 ? null : hex); // null for what is usual
        Dirty = true;
        _chipChanged = true;
    }

    private void AskValue(Node node) => _dialog = new Dialog
    {
        Title = $"Which value should {node.Label} have?", ConfirmText = "Set", HasText = true,
        Text = node.ShowsHex ? $"0x{InHex(node.Value, node.Width)}" : $"{node.Value}",
        Placeholder = "200, 0xC8 or 0b11001000", Limit = NumberLimit,
        Submit = text =>
        {
            if (Canvas.Find(node.Id) is not { } input) return null;
            if (!TryNumber(text, out var value)) return "Type a number such as 200, 0xC8 or 0b11001000.";
            if (value > Node.Highest(input.Width)) return $"With {input.Width} bits it can be 0 to {Node.Highest(input.Width)}.";
            SetInputValue(input, value);
            return null;
        },
    };

    /// <summary>Changes the shape of an input or output so that its pin, and the wire on it, stay where they are.</summary>
    private void InPlace(Node node, Action change)
    {
        var isOutput = node.Kind == NodeKind.Input;
        var before = PinPosition(node, 0, isOutput);
        change();
        var moved = before - PinPosition(node, 0, isOutput);
        node.X += moved.X;
        node.Y += moved.Y;
    }

    private void DrawDigits(SKCanvas canvas, Node node, ulong value, SKColor kind)
    {
        var count = node.Width / 4;
        for (var from = 0; from < count; from += 4)
        {
            var (right, left) = (DigitPosition(node, from), DigitPosition(node, Math.Min(from + 3, count - 1)));
            _fill.Color = Body;
            canvas.DrawRoundRect(new SKRect(left.X - HexCell / 2 - 2, left.Y - 11, right.X + HexCell / 2 + 2, left.Y + 11), 3, 3, _fill);
        }

        var typing = DigitNode == node ? _digit : null;
        var world = ToWorld(_mouse);
        var pointed = node.Kind == NodeKind.Input && typing is null && _drag == Drag.None && _placing is null && IsOnCanvas(_mouse) &&
                      NodeAt(world) == node && PinAt(world) is null ? DigitAt(node, world) : -1;
        for (var digit = 0; digit < count; digit++)
        {
            var at = DigitPosition(node, digit);
            var box = SKRect.Create(at.X - HexCell / 2, at.Y - 10, HexCell, 20);
            if (digit == typing)
            {
                _fill.Color = kind;
                canvas.DrawRoundRect(box, 2, 2, _fill);
            }
            else if (digit == pointed)
            {
                _fill.Color = Mix(kind, Card, 0.7f);
                canvas.DrawRoundRect(box, 2, 2, _fill);
            }
            var leading = value >> digit * 4 == 0 && digit > 0; // zeros before the number begins
            DrawText(canvas, (value >> digit * 4 & 15).ToString("X"), at + new Vector2(0, 5),
                digit == typing ? SKColors.White : leading ? Low : Text, SKTextAlign.Center, _hex);
        }
    }
}
