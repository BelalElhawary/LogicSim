namespace LogicSim;

/// <summary>Text of many lines with a caret, a selection and a way back. Lines end in \n and count from 0.</summary>
internal sealed class CodeText
{
    public const int TabWidth = 8;
    private const int HistoryLimit = 1000;

    private sealed record State(string Text, int Caret, int Anchor);

    private readonly List<State> _undo = [];
    private readonly List<State> _redo = [];
    private List<int> _starts = [0];
    private (char Kind, int Caret) _last; // what was done last, so that a word typed is one step back

    /// <summary>What a comment starts with.</summary>
    public string Comment { get; set; } = ";";

    public string Text { get; private set; } = "";
    public int Caret { get; private set; }
    public int Anchor { get; private set; } // the other end of the selection
    public int Revision { get; private set; }

    public int Start => Math.Min(Caret, Anchor);
    public int End => Math.Max(Caret, Anchor);
    public bool HasSelection => Caret != Anchor;
    public string Selected => Text[Start..End];
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public int LineCount => _starts.Count;
    public int CaretLine => LineOf(Caret);

    public int StartOf(int line) => _starts[line];
    public int EndOf(int line) => line + 1 < _starts.Count ? _starts[line + 1] - 1 : Text.Length;
    public string Line(int line) => Text[StartOf(line)..EndOf(line)];

    public int LineOf(int position)
    {
        var found = _starts.BinarySearch(position);
        return found >= 0 ? found : ~found - 1;
    }

    /// <summary>Another text altogether, with nothing to undo.</summary>
    public void Load(string text)
    {
        _undo.Clear();
        _redo.Clear();
        _last = default;
        Set(text.ReplaceLineEndings("\n"), 0, 0);
    }

    private void Set(string text, int caret, int anchor)
    {
        if (text != Text)
        {
            Text = text;
            Revision++;
            _starts = [0];
            for (var at = text.IndexOf('\n'); at >= 0; at = text.IndexOf('\n', at + 1)) _starts.Add(at + 1);
        }
        Caret = Math.Clamp(caret, 0, text.Length);
        Anchor = Math.Clamp(anchor, 0, text.Length);
    }

    // ---- moving ---------------------------------------------------------------------------

    public void MoveTo(int position, bool selecting)
    {
        Caret = Math.Clamp(position, 0, Text.Length);
        if (!selecting) Anchor = Caret;
        _last = default;
    }

    public void Select(int from, int to)
    {
        MoveTo(from, false);
        MoveTo(to, true);
    }

    public int NextWord(int at, bool forwards)
    {
        var step = forwards ? 1 : -1;
        bool More() => forwards ? at < Text.Length : at > 0;
        bool InWord() => IsWord(Text[forwards ? at : at - 1]);
        while (More() && !InWord()) at += step;
        while (More() && InWord()) at += step;
        return at;
    }

    public (int From, int To) WordAt(int at)
    {
        var (from, to) = (at, at);
        while (from > 0 && IsWord(Text[from - 1])) from--;
        while (to < Text.Length && IsWord(Text[to])) to++;
        return (from, to);
    }

    public static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Where on the screen a place in a line is, counted in characters: a tab goes to the next stop.</summary>
    public int ColumnOf(int position)
    {
        var column = 0;
        for (var i = StartOf(LineOf(position)); i < position; i++) column = After(column, Text[i]);
        return column;
    }

    /// <summary>The place in a line nearest to a column.</summary>
    public int PositionAt(int line, float column)
    {
        var (at, passed) = (StartOf(line), 0);
        for (var end = EndOf(line); at < end; at++)
        {
            var next = After(passed, Text[at]);
            if (column < (passed + next) / 2f) break;
            passed = next;
        }
        return at;
    }

    public static int After(int column, char c) => c == '\t' ? (column / TabWidth + 1) * TabWidth : column + 1;

    // ---- changing -------------------------------------------------------------------------

    /// <summary>Puts text in place of a stretch. Changes of one kind that follow on each other are undone together.</summary>
    private void Replace(int from, int to, string text, char kind = '\0')
    {
        if (from == to && text.Length == 0) return;
        if (kind == '\0' || _last != (kind, Caret) || HasSelection)
        {
            _undo.Add(new State(Text, Caret, Anchor));
            if (_undo.Count > HistoryLimit) _undo.RemoveAt(0);
        }
        _redo.Clear();
        Set(string.Concat(Text.AsSpan(0, from), text, Text.AsSpan(to)), from + text.Length, from + text.Length);
        _last = (kind, Caret);
    }

    public void Insert(string text)
    {
        var clean = string.Concat(text.ReplaceLineEndings("\n").Where(c => c is '\n' or '\t' || !char.IsControl(c)));
        Replace(Start, End, clean);
    }

    /// <summary>A key that types something. A space starts a new step to undo.</summary>
    public void Type(char c)
    {
        if (char.IsControl(c) || char.IsSurrogate(c)) return;
        Replace(Start, End, c.ToString(), c == ' ' ? '\0' : 't');
        if (c == ' ') _last = ('t', Caret);
    }

    /// <summary>A new line that starts as far in as this one.</summary>
    public void Break()
    {
        var line = LineOf(Start);
        var before = Text[StartOf(line)..Start];
        Replace(Start, End, "\n" + before[..(before.Length - before.TrimStart().Length)]);
    }

    public void Erase(bool forwards, bool word)
    {
        if (HasSelection) Replace(Start, End, "");
        else
        {
            var to = word ? NextWord(Caret, forwards) : Math.Clamp(Caret + (forwards ? 1 : -1), 0, Text.Length);
            // The spaces that Tab put in go together.
            if (!word && !forwards && ColumnOf(Caret) is > 0 and var column && Text[StartOf(CaretLine)..Caret].All(c => c == ' '))
                to = Caret - ((column - 1) % TabWidth + 1);
            Replace(Math.Min(Caret, to), Math.Max(Caret, to), "", forwards ? 'd' : 'b');
        }
    }

    /// <summary>Moves on to the next stop, or the selected lines in or out by one.</summary>
    public void Tab(bool back)
    {
        if (!back && LineOf(Start) == LineOf(End))
        {
            Replace(Start, End, new string(' ', TabWidth - ColumnOf(Start) % TabWidth));
            return;
        }
        ChangeLines(line => !back ? line.Length == 0 ? line : new string(' ', TabWidth) + line
            : line.StartsWith('\t') ? line[1..]
            : line[Math.Min(TabWidth, line.Length - line.TrimStart(' ').Length)..]);
    }

    /// <summary>Makes the selected lines comments, or no longer comments if all of them are.</summary>
    public void ToggleComment()
    {
        var all = true;
        for (var line = LineOf(Start); line <= LastSelectedLine; line++)
            all &= Line(line).TrimStart() is not { Length: > 0 } text || text.StartsWith(Comment, StringComparison.OrdinalIgnoreCase);
        ChangeLines(line =>
        {
            if (line.Trim().Length == 0) return line;
            if (!all) return Comment + " " + line;
            var at = line.IndexOf(Comment, StringComparison.OrdinalIgnoreCase);
            var from = at + Comment.Length;
            return line[..at] + line[(from < line.Length && line[from] == ' ' ? from + 1 : from)..];
        });
    }

    // A selection that ends at the start of a line does not take in that line.
    private int LastSelectedLine =>
        LineOf(End) is var last && last > LineOf(Start) && End == StartOf(last) ? last - 1 : last;

    private void ChangeLines(Func<string, string> change)
    {
        var (first, last) = (LineOf(Start), LastSelectedLine);
        var (from, to) = (StartOf(first), EndOf(last));
        var lines = string.Join('\n', Enumerable.Range(first, last - first + 1).Select(i => change(Line(i))));
        if (lines == Text[from..to]) return;
        var (selected, fromEnd) = (HasSelection, EndOf(LineOf(Caret)) - Caret);
        Replace(from, to, lines);
        if (selected) Select(from, from + lines.Length);
        else MoveTo(Math.Max(from, EndOf(first) - fromEnd), false);
    }

    public void Undo() => Step(_undo, _redo);
    public void Redo() => Step(_redo, _undo);

    private void Step(List<State> from, List<State> to)
    {
        if (from.Count == 0) return;
        to.Add(new State(Text, Caret, Anchor));
        var state = from[^1];
        from.RemoveAt(from.Count - 1);
        Set(state.Text, state.Caret, state.Anchor);
        _last = default;
    }
}
