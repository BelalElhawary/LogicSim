using System.Numerics;
using SkiaSharp;

namespace LogicSim;

// The one-line text box of the dialogs and the search: a caret, a selection, the clipboard and the mouse.
public sealed partial class Editor
{
    private const int TextLimit = 24;
    private const float TextPad = 10;
    private const long DoubleClickTime = 400;

    private sealed class TextField
    {
        private string _text = "";

        public int Limit { get; set; } = TextLimit;
        public int Caret { get; private set; }
        public int Anchor { get; private set; } // the other end of the selection
        public long Touched { get; private set; } // the caret stays solid for a moment after each change

        public string Text
        {
            get => _text;
            set
            {
                _text = value;
                SelectAll(); // so that typing replaces what was there
            }
        }

        public int Start => Math.Min(Caret, Anchor);
        public int End => Math.Max(Caret, Anchor);
        public bool HasSelection => Caret != Anchor;
        public string Selected => _text[Start..End];

        public void MoveTo(int position, bool selecting)
        {
            Caret = Math.Clamp(position, 0, _text.Length);
            if (!selecting) Anchor = Caret;
            Touched = Environment.TickCount64;
        }

        public void SelectAll()
        {
            MoveTo(0, false);
            MoveTo(_text.Length, true);
        }

        /// <summary>Puts text where the selection is, as much of it as there is room for.</summary>
        public void Insert(string text)
        {
            var clean = string.Concat(text.Where(c => !char.IsControl(c) && !char.IsSurrogate(c)));
            var room = Limit - (_text.Length - (End - Start));
            if (clean.Length > room) clean = clean[..Math.Max(0, room)];
            var at = Start;
            _text = _text[..at] + clean + _text[End..];
            MoveTo(at + clean.Length, false);
        }

        public void Erase(bool forwards, bool word)
        {
            if (!HasSelection)
                MoveTo(word ? NextWord(forwards) : Caret + (forwards ? 1 : -1), true);
            if (HasSelection) Insert("");
        }

        public int NextWord(bool forwards)
        {
            var step = forwards ? 1 : -1;
            var at = Caret;
            bool More() => forwards ? at < _text.Length : at > 0;
            char Ahead() => _text[forwards ? at : at - 1];
            while (More() && !char.IsLetterOrDigit(Ahead())) at += step;
            while (More() && char.IsLetterOrDigit(Ahead())) at += step;
            return at;
        }
    }

    private string _copiedText = ""; // used when there is no system clipboard to reach
    private long _clickedAt;

    /// <summary>The system clipboard, if whoever owns the editor has one.</summary>
    public Func<string?>? ReadClipboard { get; set; }
    public Action<string>? WriteClipboard { get; set; }

    /// <summary>What is in the text box of the open dialog.</summary>
    public string? PromptText => _dialog is { HasText: true } dialog ? dialog.Field.Text : null;

    private void CopyText(TextField field)
    {
        if (!field.HasSelection) return;
        _copiedText = field.Selected;
        WriteClipboard?.Invoke(_copiedText);
    }

    private void EditText(TextField field, EditorKey key)
    {
        switch (key)
        {
            case EditorKey.Left: field.MoveTo(field.HasSelection ? field.Start : field.Caret - 1, false); break;
            case EditorKey.Right: field.MoveTo(field.HasSelection ? field.End : field.Caret + 1, false); break;
            case EditorKey.SelectLeft: field.MoveTo(field.Caret - 1, true); break;
            case EditorKey.SelectRight: field.MoveTo(field.Caret + 1, true); break;
            case EditorKey.WordLeft: field.MoveTo(field.NextWord(false), false); break;
            case EditorKey.WordRight: field.MoveTo(field.NextWord(true), false); break;
            case EditorKey.SelectWordLeft: field.MoveTo(field.NextWord(false), true); break;
            case EditorKey.SelectWordRight: field.MoveTo(field.NextWord(true), true); break;
            case EditorKey.Home: field.MoveTo(0, false); break;
            case EditorKey.End: field.MoveTo(field.Limit, false); break;
            case EditorKey.SelectHome: field.MoveTo(0, true); break;
            case EditorKey.SelectEnd: field.MoveTo(field.Limit, true); break;
            case EditorKey.SelectAll: field.SelectAll(); break;
            case EditorKey.Backspace: field.Erase(false, false); break;
            case EditorKey.Delete: field.Erase(true, false); break;
            case EditorKey.EraseWord: field.Erase(false, true); break;
            case EditorKey.Copy: CopyText(field); break;
            case EditorKey.Cut:
                CopyText(field);
                if (field.HasSelection) field.Insert("");
                break;
            case EditorKey.Paste:
                if ((ReadClipboard?.Invoke() ?? _copiedText) is { Length: > 0 } pasted) field.Insert(pasted);
                break;
        }
    }

    /// <summary>The gap between characters that is nearest to a point on the screen.</summary>
    private int CharacterAt(TextField field, SKRect rect, float x)
    {
        var text = field.Text;
        var offset = x - (rect.Left + TextPad - Scrolled(field, rect));
        var best = 0;
        for (var i = 1; i <= text.Length; i++)
            if (Math.Abs(_font.MeasureText(text[..i]) - offset) < Math.Abs(_font.MeasureText(text[..best]) - offset))
                best = i;
        return best;
    }

    // How far a text too long for its box is moved to the left, so that the caret is in view.
    private float Scrolled(TextField field, SKRect rect) =>
        Math.Max(0, _font.MeasureText(field.Text[..field.Caret]) - (rect.Width - 2 * TextPad - 24));

    private void PressField(TextField field, SKRect rect, float x)
    {
        var now = Environment.TickCount64;
        if (now - _clickedAt < DoubleClickTime) field.SelectAll();
        else
        {
            field.MoveTo(CharacterAt(field, rect, x), false);
            _drag = Drag.Text;
        }
        _clickedAt = now;
    }

    private void DrawField(SKCanvas canvas, TextField field, SKRect rect, string placeholder, SKColor edge, bool focused)
    {
        var inset = rect.Height > 30 ? 7 : 4;
        _fill.Color = Background;
        canvas.DrawRoundRect(rect, 3, 3, _fill);
        _stroke.Color = edge;
        _stroke.StrokeWidth = 1.5f;
        canvas.DrawRoundRect(rect, 3, 3, _stroke);

        canvas.Save();
        canvas.ClipRect(new SKRect(rect.Left + 2, rect.Top, rect.Right - 2, rect.Bottom));
        var left = rect.Left + TextPad - Scrolled(field, rect);
        float X(int position) => left + _font.MeasureText(field.Text[..position]);
        var baseline = rect.MidY + 5;

        if (focused && field.HasSelection)
        {
            _fill.Color = Accent.WithAlpha(100);
            canvas.DrawRect(new SKRect(X(field.Start), rect.Top + inset, X(field.End), rect.Bottom - inset), _fill);
        }
        if (field.Text.Length == 0) DrawText(canvas, placeholder, new Vector2(left + (focused ? 3 : 16), baseline), focused ? Low : Muted);
        else DrawText(canvas, field.Text, new Vector2(left, baseline), Text);

        if (focused && (Environment.TickCount64 - field.Touched) / 530 % 2 == 0)
        {
            _fill.Color = Text;
            canvas.DrawRect(X(field.Caret), rect.Top + inset + 1, 1.5f, rect.Height - 2 * inset - 2, _fill);
        }
        canvas.Restore();
    }
}
