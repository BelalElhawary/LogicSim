using System.Numerics;
using LogicSim.Asm;
using Silk.NET.Input;
using SkiaSharp;
using static LogicSim.Editor;

namespace LogicSim;

/// <summary>
/// The language builder: all there is in the language at the left, what is chosen of it in the middle, and at the
/// right what it does to a few lines and which codes are taken. This part keeps the state and takes the keys and the
/// mouse. Each frame puts down everything anew, and leaves behind what can be pressed.
/// </summary>
internal sealed partial class LanguageView : Sheet
{
    private const long DoubleClickTime = 400;
    private const int HistoryLimit = 300;

    internal enum Section { Settings, Commands, Statements, Math, Names, Routines, MoreStatements, MoreMath, Examples }

    private enum Ink { Plain, Pattern, Template, Program }

    /// <summary>Something that can be pressed. Dragged is called with where the mouse goes until it is let go.</summary>
    private sealed record Spot(string Id, SKRect Rect, Action<Vector2, bool> Down, string Tip = "", bool Enabled = true)
    {
        public Action<Vector2>? Dragged { get; init; }
        public Field? Field { get; init; }
    }

    private sealed record Field(string Id, SKRect Rect, Func<string> Get, Action<string> Set, Ink Ink, bool Lines, SKFont Font, float LineHeight, List<string>? Holes);

    private sealed record State(string Json, Section Section, int Index);

    private readonly List<State> _undo = [];
    private readonly List<State> _redo = [];
    private string _lastChange = ""; // so that a word typed is one step back

    private Language _language;
    private Dialect _dialect;
    private Section _section;
    private int _index;

    private readonly List<Spot> _spots = [];
    private Vector2 _size = new(1280, 800);
    private Vector2 _mouse = new(-1);
    private Spot? _held;
    private long _restedSince = long.MaxValue;
    private (long At, Vector2 Where) _clicked;

    private Field? _focus;
    private readonly CodeText _text = new(); // what is in the field with the caret
    private long _touched;
    private string? _wanted;                 // a field to put the caret in once it is there
    private readonly Dictionary<string, (int Start, int End)> _carets = []; // where the caret was, for what is put in by a button

    private readonly CodeText _try = new();
    private bool _tried;                     // the user wrote something to try, so it stays
    private Checked _result = new([], []);
    private int _triedRevision = -1;

    private readonly SKFont _large = new(Mono, 17);
    private readonly SKFont _heading = new(SansBold, 15);

    public Func<string?> ReadClipboard { get; set; } = () => null;
    public Action<string> WriteClipboard { get; set; } = _ => { };
    public Action<Language> Changed { get; set; } = _ => { };
    public Action Leave { get; set; } = () => { };
    public Action<string> Start { get; set; } = _ => { };
    public Action Open { get; set; } = () => { };
    public Action<bool> Save { get; set; } = _ => { };

    /// <summary>The name of the file, whether there are changes, whether it can be saved, and something to tell.</summary>
    public Func<(string File, bool Changed, bool CanSave, string Message)> FileState { get; set; } = () => ("", false, true, "");

    public Language Language => _language;
    internal (Section Section, int Index) Chosen => (_section, _index);

    public LanguageView(Language language)
    {
        _language = language;
        _dialect = new Dialect(language);
        Choose(language.Commands.Count > 0 ? Section.Commands : Section.Settings, 0);
    }

    /// <summary>Another language altogether, with nothing to undo.</summary>
    public void Show(Language language)
    {
        _undo.Clear();
        _redo.Clear();
        _language = language;
        _dialect = new Dialect(language);
        _scrollLeft = 0;
        Choose(language.Commands.Count > 0 ? Section.Commands : Section.Settings, 0);
    }

    public void Update()
    {
        if (_triedRevision == _try.Revision) return;
        _triedRevision = _try.Revision;
        _result = Assembler.Check(_try.Text, _dialect);
    }

    // ---- what is there --------------------------------------------------------------------

    private object? ItemAt(Section section, int index) => section switch
    {
        Section.Commands => _language.Commands.ElementAtOrDefault(index),
        Section.Statements => _language.Statements.ElementAtOrDefault(index),
        Section.Math => _language.Math.ElementAtOrDefault(index),
        Section.Names => _language.Sets.ElementAtOrDefault(index),
        Section.Routines => _language.Routines.ElementAtOrDefault(index),
        _ => null,
    };

    private object? Item => ItemAt(_section, _index);

    private int CountOf(Section section) => section switch
    {
        Section.Commands => _language.Commands.Count,
        Section.Statements => _language.Statements.Count,
        Section.Math => _language.Math.Count,
        Section.Names => _language.Sets.Count,
        Section.Routines => _language.Routines.Count,
        _ => 0,
    };

    internal void Choose(Section section, int index)
    {
        if (section is >= Section.Commands and <= Section.Routines)
        {
            index = Math.Clamp(index, 0, Math.Max(0, CountOf(section) - 1));
            if (CountOf(section) == 0) section = section switch { Section.Statements => Section.MoreStatements, Section.Math => Section.MoreMath, _ => Section.Settings };
        }
        else index = 0;
        if ((section, index) != (_section, _index)) (_scrollPage, _brush) = (0, 0);
        (_section, _index) = (section, index);
        Blur();
        _lastChange = "";
        _tried = false;
        _reveal = true;
        MakeExample();
    }

    private string? ProblemOf(object? item) => item is null ? null : _dialect.Problems.Find(p => ReferenceEquals(p.Item, item))?.Text;

    // ---- changing -------------------------------------------------------------------------

    /// <summary>Changes the language. Changes with the same name that follow on each other are undone together.</summary>
    private void Change(string name, Action change)
    {
        var before = _language.ToJson();
        var state = new State(before, _section, _index);
        change();
        if (_language.ToJson() == before) return;
        if (name.Length == 0 || name != _lastChange)
        {
            _undo.Add(state);
            if (_undo.Count > HistoryLimit) _undo.RemoveAt(0);
        }
        _redo.Clear();
        _lastChange = name;
        Renew();
    }

    private void Renew()
    {
        _dialect = new Dialect(_language);
        _triedRevision = -1;
        if (!_tried) MakeExample();
        Changed(_language);
    }

    private void Step(List<State> from, List<State> to)
    {
        if (from.Count == 0) return;
        to.Add(new State(_language.ToJson(), _section, _index));
        var state = from[^1];
        from.RemoveAt(from.Count - 1);
        _language = Language.Read(state.Json);
        _dialect = new Dialect(_language);
        Choose(state.Section, state.Index);
        Renew();
    }

    private void Undo() => Step(_undo, _redo);
    private void Redo() => Step(_redo, _undo);

    /// <summary>Puts something new behind what is chosen, and chooses it.</summary>
    private void Add<T>(Section section, List<T> list, T item, string? field = null)
    {
        var at = _section == section ? Math.Min(_index + 1, list.Count) : list.Count;
        Change("", () => list.Insert(at, item));
        Choose(section, at);
        MakeExample();
        _wanted = field;
    }

    private void Remove()
    {
        var (section, index) = (_section, _index);
        Change("", () =>
        {
            switch (section)
            {
                case Section.Commands: _language.Commands.RemoveAt(index); break;
                case Section.Statements: _language.Statements.RemoveAt(index); break;
                case Section.Math: _language.Math.RemoveAt(index); break;
                case Section.Names: _language.Sets.RemoveAt(index); break;
                case Section.Routines: _language.Routines.RemoveAt(index); break;
            }
        });
        Choose(section, index);
    }

    private void Move(int by)
    {
        if (_index + by < 0 || _index + by >= CountOf(_section)) return;
        static void Swap<T>(List<T> list, int a, int b) => (list[a], list[b]) = (list[b], list[a]);
        var (a, b) = (_index, _index + by);
        Change("move", () =>
        {
            switch (_section)
            {
                case Section.Commands: Swap(_language.Commands, a, b); break;
                case Section.Statements: Swap(_language.Statements, a, b); break;
                case Section.Math: Swap(_language.Math, a, b); break;
                case Section.Names: Swap(_language.Sets, a, b); break;
                case Section.Routines: Swap(_language.Routines, a, b); break;
            }
        });
        (_index, _reveal) = (b, true);
    }

    private void Duplicate()
    {
        switch (Item)
        {
            case CommandRule c: Add(Section.Commands, _language.Commands, new CommandRule { Write = c.Write + "2", Bits = FreeCode(c.Bits), About = c.About }, "write"); break;
            case Asm.Rule r when _section == Section.Statements: Add(_section, _language.Statements, Copy(r), "write"); break;
            case Asm.Rule r: Add(_section, _language.Math, Copy(r), "write"); break;
            case NameSet s: Add(_section, _language.Sets, new NameSet { Name = s.Name + "2", Names = [.. s.Names] }, "name"); break;
            case Routine r: Add(_section, _language.Routines, new Routine { Name = r.Name + "2", Code = r.Code, About = r.About }, "name"); break;
        }
        static Asm.Rule Copy(Asm.Rule r) => new() { Write = r.Write, Becomes = r.Becomes, About = r.About, Own = r.Own, Rank = r.Rank };
    }

    /// <summary>The bits of a command, with the fixed ones changed so that no other command has them. As they were if all are taken.</summary>
    private string FreeCode(string like)
    {
        var places = Enumerable.Range(0, like.Length).Where(i => like[i] is '0' or '1').Take(8).Reverse().ToArray();
        for (var code = 0; code < 1 << places.Length; code++)
        {
            var bits = like.ToCharArray();
            for (var i = 0; i < places.Length; i++) bits[places[i]] = (code >> i & 1) != 0 ? '1' : '0';
            var made = new string(bits);
            if (!_language.Commands.Exists(c => Dialect.Overlap(c.Bits, made))) return made;
        }
        return like;
    }

    private void AddCommand(string? bits = null)
    {
        var name = Enumerable.Range(1, 999).Select(i => $"NEW{i}").First(n => !_language.Commands.Exists(c => c.Write.Split(' ')[0] == n));
        Add(Section.Commands, _language.Commands, new CommandRule { Write = name, Bits = bits ?? FreeCode("00000000") }, "write");
    }

    // ---- fields ---------------------------------------------------------------------------

    private void Focus(Field field)
    {
        if (_focus?.Id == field.Id) return;
        Blur();
        _focus = field;
        _text.Comment = ";";
        _text.Load(field.Get());
        _text.MoveTo(_text.Text.Length, false);
        _touched = Environment.TickCount64;
    }

    private void Blur()
    {
        if (_focus is null) return;
        _carets[_focus.Id] = (_text.Start, _text.End);
        _focus = null;
        _lastChange = "";
    }

    /// <summary>Takes over what is in the field with the caret. What a line cannot hold is left out.</summary>
    private void Typed()
    {
        _touched = Environment.TickCount64;
        if (_focus is not { } field) return;
        if (!field.Lines && _text.Text.Contains('\n'))
        {
            var caret = _text.Caret;
            _text.Load(_text.Text.Replace('\n', ' '));
            _text.MoveTo(caret, false);
        }
        if (_text.Text == field.Get()) return;
        if (field.Id == "try") field.Set(_text.Text);
        else Change($"type {field.Id} {_section} {_index}", () => field.Set(_text.Text));
    }

    /// <summary>Puts text into a field where its caret is, or was.</summary>
    private void Put(string id, string text, bool ownLine = false)
    {
        if (_spots.Find(s => s.Field?.Id == id)?.Field is not { } field) return;
        if (_focus?.Id != id)
        {
            var known = _carets.TryGetValue(id, out var caret);
            Focus(field);
            if (known) _text.Select(caret.Start, caret.End);
        }
        if (ownLine)
        {
            var line = _text.CaretLine;
            if (_text.Line(line).Trim().Length == 0) _text.Select(_text.StartOf(line), _text.EndOf(line));
            else
            {
                _text.MoveTo(_text.EndOf(line), false);
                text = "\n" + text;
            }
        }
        else if (!field.Lines && _text.Start > 0 && Lexer.IsNamePart(_text.Text[_text.Start - 1])) text = " " + text;
        _text.Insert(text);
        Typed();
    }

    public void TextInput(char character)
    {
        if (_focus is null) return;
        _text.Type(character);
        Typed();
    }

    public void KeyDown(Key key, bool control, bool shift)
    {
        Lay(null);
        if (control)
            switch (key)
            {
                case Key.Z when !shift: Undo(); return;
                case Key.Z or Key.Y: Redo(); return;
                case Key.S: Save(shift); return;
                case Key.O: Open(); return;
                case Key.N: Choose(Section.Examples, 0); return;
            }
        else
            switch (key)
            {
                case Key.Escape when _focus is not null: Blur(); return;
                case Key.Escape or Key.F2 or Key.F4: Leave(); return;
                case Key.F8: NextProblem(); return;
                case Key.Tab when _focus is not { Lines: true, Id: not "about" }:
                    var fields = _spots.Where(s => s.Field is not null && s.Field.Id != "try").Select(s => s.Field!).ToList();
                    if (fields.Count == 0) return;
                    var at = fields.FindIndex(f => f.Id == _focus?.Id);
                    Focus(fields[(at + (shift ? fields.Count - 1 : 1) + (at < 0 && shift ? 1 : 0)) % fields.Count]);
                    _text.Select(0, _text.Text.Length);
                    return;
                case Key.Up or Key.Down when _focus is null && _section is >= Section.Commands and <= Section.Routines:
                    Choose(_section, _index + (key == Key.Up ? -1 : 1));
                    return;
            }
        if (_focus is not { } field) return;

        if (control)
            switch (key)
            {
                case Key.A: _text.Select(0, _text.Text.Length); break;
                case Key.C or Key.X:
                    if (!_text.HasSelection) return;
                    WriteClipboard(_text.Selected.Replace("\n", Environment.NewLine));
                    if (key == Key.X) _text.Insert("");
                    break;
                case Key.V: _text.Insert(ReadClipboard() ?? ""); break;
                case Key.Left or Key.Right: _text.MoveTo(_text.NextWord(_text.Caret, key == Key.Right), shift); break;
                case Key.Home: _text.MoveTo(0, shift); break;
                case Key.End: _text.MoveTo(_text.Text.Length, shift); break;
                case Key.Backspace or Key.Delete: _text.Erase(key == Key.Delete, true); break;
                default: return;
            }
        else
            switch (key)
            {
                case Key.Left: _text.MoveTo(_text.HasSelection && !shift ? _text.Start : _text.Caret - 1, shift); break;
                case Key.Right: _text.MoveTo(_text.HasSelection && !shift ? _text.End : _text.Caret + 1, shift); break;
                case Key.Home: _text.MoveTo(_text.StartOf(_text.CaretLine), shift); break;
                case Key.End: _text.MoveTo(_text.EndOf(_text.CaretLine), shift); break;
                case Key.Up or Key.Down:
                    var line = _text.CaretLine + (key == Key.Up ? -1 : 1);
                    var column = _text.ColumnOf(_text.Caret);
                    _text.MoveTo(line < 0 ? 0 : line >= _text.LineCount ? _text.Text.Length : _text.PositionAt(line, column), shift);
                    break;
                case Key.Backspace or Key.Delete: _text.Erase(key == Key.Delete, false); break;
                case Key.Enter or Key.KeypadEnter:
                    if (!field.Lines)
                    {
                        Blur();
                        return;
                    }
                    _text.Break();
                    break;
                case Key.Tab: _text.Tab(shift); break;
                default: return;
            }
        Typed();
    }

    private void NextProblem()
    {
        var items = Enumerable.Range((int)Section.Commands, 5).Select(s => (Section)s)
            .SelectMany(s => Enumerable.Range(0, CountOf(s)).Select(i => (Section: s, Index: i))).ToList();
        var from = items.IndexOf((_section, _index));
        for (var i = 1; i <= items.Count; i++)
        {
            var (section, index) = items[(from + i + items.Count) % items.Count];
            if (ProblemOf(ItemAt(section, index)) is null) continue;
            Choose(section, index);
            return;
        }
        if (_dialect.Problems.Count > 0) Choose(Section.Settings, 0);
    }

    // ---- mouse ----------------------------------------------------------------------------

    private Spot? SpotAt(Vector2 at) => _spots.LastOrDefault(s => s.Rect.Contains(at.X, at.Y));

    public bool OverText => (_held ?? SpotAt(_mouse))?.Field is not null;
    public bool OverButton => _held is null && SpotAt(_mouse) is { Enabled: true, Field: null, Id: not "" };

    /// <summary>Middle of something that can be pressed, for tests.</summary>
    internal Vector2 PositionOf(string id)
    {
        Lay(null);
        var rect = _spots.Last(s => s.Id == id).Rect;
        return new Vector2(rect.MidX, rect.MidY);
    }

    internal bool Has(string id)
    {
        Lay(null);
        return _spots.Exists(s => s.Id == id);
    }

    public void MouseDown(Vector2 at, bool shift)
    {
        MouseMove(at);
        Lay(null);
        _restedSince = long.MaxValue;
        var spot = SpotAt(at);
        if (spot?.Field is null && spot?.Id.StartsWith("put ") != true) Blur();
        if (spot is not { Enabled: true }) return;
        _held = spot;
        spot.Down(at, shift);
    }

    public void MouseMove(Vector2 at)
    {
        if (at != _mouse) _restedSince = Environment.TickCount64;
        _mouse = at;
        _held?.Dragged?.Invoke(at);
    }

    public void MouseUp()
    {
        _held = null;
        if (_lastChange == "paint") _lastChange = "";
    }

    public void Scroll(float amount)
    {
        if (_mouse.X < LeftWidth) _scrollLeft -= amount * 72;
        else if (_mouse.X < _size.X - RightWidth) _scrollPage -= amount * 72;
        else _scrollResult -= amount * 54;
        Lay(null);
    }

    private void PressField(Field field, Vector2 at, bool shift)
    {
        Focus(field);
        var place = PlaceIn(field, at);
        var now = Environment.TickCount64;
        if (now - _clicked.At < DoubleClickTime && Vector2.Distance(_clicked.Where, at) < 4)
        {
            var (from, to) = _text.WordAt(place);
            _text.Select(from, to);
            _held = null;
            _clicked = default;
        }
        else
        {
            _text.MoveTo(place, shift);
            _clicked = (now, at);
        }
        _touched = now;
    }

    private int PlaceIn(Field field, Vector2 at)
    {
        var (left, top) = OriginOf(field, _text);
        var line = Math.Clamp((int)MathF.Floor((at.Y - top) / field.LineHeight), 0, _text.LineCount - 1);
        if (field.Font != _font) return _text.PositionAt(line, (at.X - left) / field.Font.MeasureText("0"));
        var (from, to) = (_text.StartOf(line), _text.EndOf(line)); // letters that differ in width
        var best = from;
        for (var i = from; i <= to; i++)
            if (Math.Abs(field.Font.MeasureText(_text.Text[from..i]) - (at.X - left)) < Math.Abs(field.Font.MeasureText(_text.Text[from..best]) - (at.X - left))) best = i;
        return best;
    }

    public override void Dispose()
    {
        _large.Dispose();
        _heading.Dispose();
        base.Dispose();
    }
}
