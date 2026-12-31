using System.Numerics;
using LogicSim.Asm;
using SkiaSharp;
using static LogicSim.Editor;

namespace LogicSim;

// What is where, the mouse, and the drawing.
internal sealed partial class AssemblerView : Sheet
{
    private const float SideWidth = 300;
    private const float HeaderHeight = 24;
    private const float RowHeight = 24;
    private const float ByteRow = 18;
    private const int BytesAcross = 8;
    private const int BytesBeside = 3; // how many of a line's bytes fit beside it
    private const long DoubleClickTime = 400;

    private sealed record Button(string Id, string Label, string? Icon, SKRect Rect, Action Run, string Tip)
    {
        public bool Enabled { get; init; } = true;
        public bool Primary { get; init; }
        public bool Framed { get; init; }
    }

    private enum Drag { None, Text, Lines, Scrollbar, CommandBar, ByteBar }

    private Vector2 _size = new(1100, 700);
    private Vector2 _mouse = new(-1);
    private Vector2 _scroll;        // of the program, in pixels
    private float _commandScroll;
    private float _byteScroll;
    private Drag _drag;
    private float _grabbed;         // where on the thumb of a scrollbar the mouse took hold
    private long _touched;          // the caret stays solid for a moment after each change
    private (long At, Vector2 Where) _clicked;
    private long _restedSince;

    // ---- arranging ------------------------------------------------------------------------

    private float LineHeight => MathF.Round(_code.Size * 1.57f);
    private float Advance => _code.MeasureText("0");
    private float NumberRight => 12 + 4 * Advance;
    private float BytesLeft => NumberRight + 16;
    private float GutterWidth => BytesLeft + (4 + 3 * BytesBeside) * Advance + 14;
    private float SideLeft => _size.X - SideWidth;
    private const float CodeTop = ToolbarHeight + HeaderHeight;

    /// <summary>Where the program is written, without what is beside it.</summary>
    private SKRect CodeArea => new(GutterWidth, CodeTop, SideLeft - 12, _size.Y - StatusHeight);
    private int LinesInView => Math.Max(1, (int)(CodeArea.Height / LineHeight) - 1);

    private SKRect CommandArea
    {
        get
        {
            var top = ToolbarHeight + HeaderHeight + 44 + HeaderHeight + LineRoom + HeaderHeight;
            var room = _size.Y - StatusHeight - HeaderHeight - top;
            // The commands get what they need, but always leave a few rows for the bytes.
            return new SKRect(SideLeft, top, _size.X, top + Math.Min(CommandLength, Math.Max(room * 0.6f, room - 200)));
        }
    }

    private SKRect ByteArea => new(SideLeft, CommandArea.Bottom + HeaderHeight, _size.X, _size.Y - StatusHeight);
    private int ByteRows => (Result.Program.Count + BytesAcross - 1) / BytesAcross;

    private float CodeLength => Code.LineCount * LineHeight + LineHeight * 2;
    private float CommandLength => Listed.Count * RowHeight + 8;

    // What a line becomes takes more room in a language where that can be more than a byte. It does not depend on the
    // line, or everything below would jump up and down with the caret.
    // A row for each byte of the longest command there is, as far as the window has room for them.
    private int LineRows => Math.Min(Language.Commands.Select(c => c.Bits.Count(b => b != ' ') / 8).DefaultIfEmpty().Max(), _size.Y > 760 ? 8 : 4);
    private float LineRoom => LineRows > 3 ? 35 + LineRows * 29 : Language.Statements.Count > 0 || LineRows > 1 ? 122 : 74;

    /// <summary>All that can be on a line: the commands, then the statements.</summary>
    private List<(string Write, string About, CommandRule? Command)> Listed { get; set; } = [];
    private float ByteLength => ByteRows * ByteRow + 12;

    private static float Most(float length, SKRect area) => Math.Max(0, length - area.Height);

    private (SKRect Track, SKRect Thumb)? BarOf(Drag which)
    {
        var (area, length, at) = which switch
        {
            Drag.Scrollbar => (new SKRect(0, CodeTop, SideLeft, _size.Y - StatusHeight), CodeLength, _scroll.Y),
            Drag.CommandBar => (CommandArea, CommandLength, _commandScroll),
            _ => (ByteArea, ByteLength, _byteScroll),
        };
        if (length <= area.Height || area.Height < 30) return null;
        var track = new SKRect(area.Right - 10, area.Top + 2, area.Right - 3, area.Bottom - 2);
        var size = Math.Max(24, track.Height * area.Height / length);
        var top = track.Top + (track.Height - size) * at / (length - area.Height);
        return (track, new SKRect(track.Left, top, track.Right, top + size));
    }

    private void ScrollBarTo(Drag which, float top)
    {
        if (BarOf(which) is not var (track, thumb)) return;
        var part = Math.Clamp((top - track.Top) / Math.Max(1, track.Height - thumb.Height), 0, 1);
        if (which == Drag.Scrollbar) _scroll.Y = part * Most(CodeLength, CodeArea);
        else if (which == Drag.CommandBar) _commandScroll = part * Most(CommandLength, CommandArea);
        else _byteScroll = part * Most(ByteLength, ByteArea);
    }

    private void Resize(float width, float height)
    {
        _size = new Vector2(width, height);
        _scroll = Vector2.Clamp(_scroll, Vector2.Zero, new Vector2(100_000, Most(CodeLength, CodeArea)));
        _commandScroll = Math.Clamp(_commandScroll, 0, Most(CommandLength, CommandArea));
        _byteScroll = Math.Clamp(_byteScroll, 0, Most(ByteLength, ByteArea));
    }

    private readonly List<(string Name, float Middle)> _groups = [];
    private readonly List<float> _rules = [];

    private List<Button> Buttons()
    {
        var buttons = new List<Button>();
        _groups.Clear();
        _rules.Clear();
        var x = 10f;
        void Add(string id, string label, string icon, Action run, string tip, bool enabled = true, bool primary = false)
        {
            var width = LineIcons.Size + 6 + _font.MeasureText(label) + 20;
            buttons.Add(new Button(id, label, icon, SKRect.Create(x, 6, width, 28), run, tip) { Enabled = enabled, Primary = primary });
            x += width + 4;
        }
        void Close(string name, float from)
        {
            _groups.Add((name, (from + x - 4) / 2));
            _rules.Add(x + 4);
            x += 13;
        }
        var start = x;
        Add("back", "Back to circuit", "back", () => _later.Enqueue(Leave), "The program stays as it is  ·  Esc", primary: true);
        Close("ASSEMBLER", start);
        start = x;
        Add("new", "New", "page", () => _later.Enqueue(New), "Start an empty program  ·  Ctrl+N");
        Add("open", "Open", "folder", () => _later.Enqueue(Open), "Open a program  ·  Ctrl+O");
        Add("save", "Save", "disk", () => _later.Enqueue(() => Save(false)), "Save the program  ·  Ctrl+S, or Ctrl+Shift+S for another place", Dirty || ProgramPath is null);
        Close("FILE", start);
        start = x;
        Add("undo", "Undo", "undo", () => { Code.Undo(); ShowCaret(); }, "Ctrl+Z", Code.CanUndo);
        Add("redo", "Redo", "redo", () => { Code.Redo(); ShowCaret(); }, "Ctrl+Y", Code.CanRedo);
        Add("comment", "Comment", "comment", () => { Code.ToggleComment(); ShowCaret(); }, "Set the selected lines aside, or bring them back  ·  Ctrl+/");
        Close("EDIT", start);
        start = x;
        Add("copy", "Copy hex", "copy", CopyBytes, "Copy the bytes, for Paste hex in a ROM  ·  Ctrl+Shift+C", Ready);
        Add("export", "Write files", "export", () => _later.Enqueue(Export), "Write a .hex and a .bin beside the program  ·  Ctrl+E", Ready);
        Close("OUTPUT", start);

        buttons.Add(new Button("rom", "Put in ROM", "memory", SKRect.Create(_size.X - 138, 7, 128, 30), () => _later.Enqueue(PutInRom),
            !Ready ? "There is a mistake to put right first" : FillRom is null ? "Select a ROM in the circuit first" : "Fill the ROM with this program and go back to the circuit  ·  F5")
            { Enabled = Ready && FillRom is not null, Primary = true });

        var top = ToolbarHeight + HeaderHeight + 9;
        buttons.Add(new Button("cpu.edit", "Build", "pencil", SKRect.Create(_size.X - 80, top, 70, 26), BuildLanguage,
            "Build your own commands, statements and calculations  ·  F2") { Framed = true });
        buttons.Add(new Button("cpu.choose", "Open", "folder", SKRect.Create(_size.X - 160, top, 76, 26), () => _later.Enqueue(ChooseCpu),
            "Use another language that you have in a file") { Framed = true });
        if (!Ready && (_problemOf.Count > 0))
            buttons.Add(new Button("problem", "", null, SKRect.Create(0, _size.Y - StatusHeight, SideLeft - 120, StatusHeight), GoToProblem,
                "Go to the next mistake  ·  F8"));
        return buttons;
    }

    private Button? ButtonAt(Vector2 at) => Buttons().LastOrDefault(b => b.Rect.Contains(at.X, at.Y));

    private int CommandAt(Vector2 at)
    {
        var area = CommandArea;
        if (!area.Contains(at.X, at.Y) || BarOf(Drag.CommandBar) is { } bar && at.X >= bar.Track.Left) return -1;
        var row = (int)MathF.Floor((at.Y - area.Top - 4 + _commandScroll) / RowHeight);
        return row >= 0 && row < Listed.Count ? row : -1;
    }

    private float ByteWidth => 27;
    private float BytesFrom => SideLeft + 46;

    private Line? ByteAt(Vector2 at)
    {
        var area = ByteArea;
        if (!area.Contains(at.X, at.Y)) return null;
        var column = (int)MathF.Floor((at.X - BytesFrom) / ByteWidth);
        var row = (int)MathF.Floor((at.Y - area.Top - 6 + _byteScroll) / ByteRow);
        var index = row * BytesAcross + column;
        return column is >= 0 and < BytesAcross && row >= 0 && index < Result.Program.Count ? Result.Program[index] : null;
    }

    /// <summary>Middle of a button or of something in the lists, for tests.</summary>
    internal Vector2 PositionOf(string id)
    {
        if (Listed.FindIndex(l => l.Write == id || l.Write.Split(' ')[0] == id) is var row and >= 0)
            return new Vector2(SideLeft + 40, CommandArea.Top + 4 + (row + 0.5f) * RowHeight - _commandScroll);
        var rect = Buttons().Single(b => b.Id == id).Rect;
        return new Vector2(rect.MidX, rect.MidY);
    }

    // ---- mouse ----------------------------------------------------------------------------

    private int LineAt(float y) => Math.Clamp((int)MathF.Floor((y - CodeTop + _scroll.Y) / LineHeight), 0, Code.LineCount - 1);

    private int PositionAt(Vector2 at) => Code.PositionAt(LineAt(at.Y), (at.X - GutterWidth - 8 + _scroll.X) / Advance);

    public bool OverText => Builder is not null ? Builder.OverText : _drag == Drag.Text || _drag == Drag.None && CodeArea.Contains(_mouse.X, _mouse.Y);
    public bool OverButton => Builder is not null ? Builder.OverButton : _drag == Drag.None && (ButtonAt(_mouse) is { Enabled: true } || CommandAt(_mouse) >= 0 || ByteAt(_mouse) is { Number: > 0 });

    public void MouseDown(Vector2 at, bool shift)
    {
        if (Builder is not null)
        {
            Builder.MouseDown(at, shift);
            return;
        }
        MouseMove(at);
        _restedSince = long.MaxValue; // no tip over what was just pressed
        if (ButtonAt(at) is { } button)
        {
            if (button.Enabled) button.Run();
            return;
        }
        foreach (var which in new[] { Drag.Scrollbar, Drag.CommandBar, Drag.ByteBar })
            if (BarOf(which) is var (track, thumb) && track.Contains(at.X, at.Y))
            {
                _drag = which;
                _grabbed = thumb.Contains(at.X, at.Y) ? at.Y - thumb.Top : thumb.Height / 2;
                ScrollBarTo(which, at.Y - _grabbed);
                return;
            }
        if (CommandAt(at) is >= 0 and var command) Write(Listed[command].Write);
        else if (ByteAt(at) is { Number: > 0 } line) GoToLine(line.Number - 1);
        else if (at.Y >= CodeTop && at.Y < _size.Y - StatusHeight && at.X < CodeArea.Right)
        {
            if (at.X < GutterWidth) // beside the program: whole lines
            {
                _drag = Drag.Lines;
                if (shift) DragLines(at);
                else
                {
                    var pressed = LineAt(at.Y);
                    Code.Select(Code.StartOf(pressed), Math.Min(Code.EndOf(pressed) + 1, Code.Text.Length));
                }
                Touch();
                return;
            }
            var now = Environment.TickCount64;
            var again = now - _clicked.At < DoubleClickTime && Vector2.Distance(_clicked.Where, at) < 4;
            _clicked = (again ? 0 : now, at);
            if (again)
            {
                var (from, to) = Code.WordAt(PositionAt(at));
                Code.Select(from, to);
            }
            else
            {
                Code.MoveTo(PositionAt(at), shift);
                _drag = Drag.Text;
            }
            Touch();
        }
    }

    private void DragLines(Vector2 at)
    {
        var line = LineAt(at.Y);
        Code.MoveTo(Code.StartOf(line) >= Code.Anchor ? Math.Min(Code.EndOf(line) + 1, Code.Text.Length) : Code.StartOf(line), true);
    }

    public void MouseMove(Vector2 at)
    {
        Builder?.MouseMove(at);
        if (at != _mouse) _restedSince = Environment.TickCount64;
        _mouse = at;
        if (_drag == Drag.Text)
        {
            Code.MoveTo(PositionAt(at), true);
            ShowCaret();
        }
        else if (_drag == Drag.Lines) DragLines(at);
        else if (_drag != Drag.None) ScrollBarTo(_drag, at.Y - _grabbed);
    }

    public void MouseUp()
    {
        _drag = Drag.None;
        Builder?.MouseUp();
    }

    /// <summary>Up is positive. With control held, the program is written larger or smaller.</summary>
    public void Scroll(float amount, bool control)
    {
        if (Builder is not null) Builder.Scroll(amount);
        else if (control) Zoom(Math.Sign(amount));
        else if (CommandArea.Contains(_mouse.X, _mouse.Y)) _commandScroll -= amount * RowHeight * 2;
        else if (ByteArea.Contains(_mouse.X, _mouse.Y)) _byteScroll -= amount * ByteRow * 3;
        else _scroll.Y -= amount * LineHeight * 3;
        Resize(_size.X, _size.Y);
    }

    private void Zoom(int step)
    {
        var top = _scroll.Y / LineHeight;
        _code.Size = Math.Clamp(_code.Size + step, 10, 28);
        _scroll.Y = top * LineHeight;
        Resize(_size.X, _size.Y);
    }

    private void Touch()
    {
        _touched = Environment.TickCount64;
        _column = null;
    }

    private void ShowCaret()
    {
        Touch();
        var top = Code.CaretLine * LineHeight;
        var left = Code.ColumnOf(Code.Caret) * Advance;
        var area = CodeArea;
        if (top < _scroll.Y) _scroll.Y = top;
        else if (top + 2 * LineHeight > _scroll.Y + area.Height) _scroll.Y = top + 2 * LineHeight - area.Height;
        if (left < _scroll.X + 2 * Advance) _scroll.X = Math.Max(0, left - 8 * Advance);
        else if (left + 40 > _scroll.X + area.Width) _scroll.X = left + 40 - area.Width;
        Resize(_size.X, _size.Y);
    }

    // ---- drawing --------------------------------------------------------------------------

    public void Draw(SKCanvas canvas, float width, float height)
    {
        Recheck();
        Resize(width, height);
        if (Builder is not null)
        {
            Builder.Draw(canvas, width, height);
            return;
        }
        canvas.Clear(Card);
        DrawProgram(canvas);
        DrawSide(canvas);
        DrawBars(canvas);
        foreach (var which in new[] { Drag.Scrollbar, Drag.CommandBar, Drag.ByteBar })
        {
            if (BarOf(which) is not var (track, thumb)) continue;
            Fill(canvas, track, PanelHeader, 3);
            Fill(canvas, thumb, _drag == which ? Accent : Rim, 3);
        }
        DrawMessage(canvas);
        DrawTip(canvas);
    }

    /// <summary>The pieces of a line that have a color of their own.</summary>
    internal static IEnumerable<(int From, int To, SKColor Color)> Colors(string line, Dialect dialect)
    {
        var tokens = dialect.Lexer.Split(line, false, out var end);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            SKColor? color = token.Kind switch
            {
                TokenKind.Number or TokenKind.Text => ValueColor,
                TokenKind.Symbol => null,
                _ when i + 1 < tokens.Count && tokens[i + 1].Is(":") || token.Text[0] == '@' => NameColor,
                _ when token.Text[0] == '.' || dialect.Keywords.Contains(token.Text) => CommandColor,
                _ when char.IsAsciiDigit(token.Text[0]) => ValueColor,
                _ when i == 0 && tokens.Count > 1 && !tokens[1].Is("=") && !tokens[1].Is("(") && !tokens[1].Is("[") || tokens.Count == 1 => null, // it should be a command, and is none
                _ => NameColor,
            };
            if (color is { } ink) yield return (token.From, token.To, ink);
        }
        if (end < line.Length) yield return (end, line.Length, Low);
    }

    private void DrawProgram(SKCanvas canvas)
    {
        Fill(canvas, new SKRect(0, ToolbarHeight, SideLeft, CodeTop), PanelHeader);
        Say(canvas, "LINE", NumberRight, ToolbarHeight + 16, Muted, _bold, SKTextAlign.Right);
        Say(canvas, "AT", BytesLeft, ToolbarHeight + 16, Muted, _bold);
        Say(canvas, "BYTES", BytesLeft + 4 * Advance, ToolbarHeight + 16, Muted, _bold);
        Say(canvas, ProgramName + (Dirty ? "  •  not saved" : ""), GutterWidth + 8, ToolbarHeight + 16, Text, _bold);

        var area = new SKRect(0, CodeTop, SideLeft, _size.Y - StatusHeight);
        canvas.Save();
        canvas.ClipRect(area);
        Fill(canvas, new SKRect(0, area.Top, GutterWidth, area.Bottom), Panel);

        var (first, last) = (LineAt(area.Top), LineAt(area.Bottom));
        var drop = LineHeight * 0.7f;
        var here = Code.CaretLine;
        for (var line = first; line <= last; line++)
        {
            var top = area.Top + line * LineHeight - _scroll.Y;
            var problem = _problemOf.GetValueOrDefault(line + 1);
            if (line == here && !Code.HasSelection) Fill(canvas, new SKRect(0, top, area.Right, top + LineHeight), Here);

            // Beside the program: the line's number, then where its bytes are in the ROM, and what they are.
            Say(canvas, $"{line + 1}", NumberRight, top + drop, line == here ? Text : Low, _code, SKTextAlign.Right);
            if (problem is not null)
            {
                _fill.Color = Danger;
                canvas.DrawCircle(7, top + LineHeight / 2, 3.5f, _fill);
            }
            if (!_bytesOf.TryGetValue(line + 1, out var bytes)) continue;
            Say(canvas, $"{bytes[0].Address / Language.AddressBytes:X2}", BytesLeft, top + drop, Low, _code);
            var x = BytesLeft + 4 * Advance;
            if (problem is not null) Say(canvas, "??", x, top + drop, Danger, _code);
            else if (bytes.Count > BytesBeside) // the last place tells how many there are
            {
                var shown = string.Join(' ', bytes.Take(BytesBeside - 1).Select(b => $"{b.Byte:X2}"));
                Say(canvas, $"{shown} +{bytes.Count - BytesBeside + 1}", x, top + drop, Text, _code);
            }
            else Say(canvas, string.Join(' ', bytes.Select(b => $"{b.Byte:X2}")), x, top + drop, Text, _code);
        }
        Rule(canvas, GutterWidth, area.Top, GutterWidth, area.Bottom);

        canvas.ClipRect(new SKRect(GutterWidth + 1, area.Top, area.Right, area.Bottom));
        var left = GutterWidth + 8 - _scroll.X;
        for (var line = first; line <= last; line++)
        {
            var top = area.Top + line * LineHeight - _scroll.Y;
            var start = Code.StartOf(line);
            var end = Code.EndOf(line);
            if (Code.HasSelection && Code.Start <= end && Code.End > start)
            {
                var from = Code.ColumnOf(Math.Max(Code.Start, start));
                var to = Code.ColumnOf(Math.Min(Code.End, end)) + (Code.End > end ? 0.6f : 0); // the end of the line is taken too
                Fill(canvas, new SKRect(left + from * Advance, top, left + to * Advance, top + LineHeight), AccentSoft);
            }

            var text = Code.Line(line);
            var plain = 0;
            foreach (var (from, to, color) in Colors(text, Dialect))
            {
                Piece(plain, from, Text);
                Piece(from, to, color);
                plain = to;
            }
            Piece(plain, text.Length, Text);

            if (_problemOf.TryGetValue(line + 1, out var problem))
            {
                var code = CodeOf(text).TrimEnd();
                var from = left + Code.ColumnOf(start + code.Length - code.TrimStart().Length) * Advance;
                var to = left + Code.ColumnOf(start + code.Length) * Advance;
                Wave(canvas, from, Math.Max(to, from + Advance), top + LineHeight - 3);
                Say(canvas, problem, left + (Code.ColumnOf(end) + 3) * Advance, top + drop, Danger);
            }

            // One piece of the line, a character's width at a time only where there are tabs.
            void Piece(int from, int to, SKColor color)
            {
                while (from < to)
                {
                    if (text[from] == '\t')
                    {
                        from++;
                        continue;
                    }
                    var stop = text.IndexOf('\t', from, to - from);
                    if (stop < 0) stop = to;
                    Say(canvas, text[from..stop], left + Code.ColumnOf(start + from) * Advance, top + drop, color, _code);
                    from = stop;
                }
            }
        }
        if ((Environment.TickCount64 - _touched) / 530 % 2 == 0)
            Fill(canvas, SKRect.Create(left + Code.ColumnOf(Code.Caret) * Advance - 0.75f, area.Top + here * LineHeight - _scroll.Y + 2, 1.5f, LineHeight - 4), Text);
        if (Code.Text.Length == 0)
            Say(canvas, "Write a command on each line, or click one in the list.", left + 10, area.Top + drop, Low);
        canvas.Restore();
    }

    private void Wave(SKCanvas canvas, float from, float to, float y)
    {
        using var builder = new SKPathBuilder();
        builder.MoveTo(from, y);
        for (var (x, up) = (from + 2.5f, true); x < to + 2.5f; x += 2.5f, up = !up) builder.LineTo(x, up ? y - 2.5f : y);
        using var path = builder.Detach();
        _stroke.Color = Danger;
        _stroke.StrokeWidth = 1.2f;
        canvas.DrawPath(path, _stroke);
    }

    private void Header(SKCanvas canvas, string text, float top, string more = "", bool alarming = false)
    {
        Fill(canvas, new SKRect(SideLeft, top, _size.X, top + HeaderHeight), PanelHeader);
        Say(canvas, text, SideLeft + 12, top + 16, Text, _bold);
        Say(canvas, more, _size.X - 12, top + 16, alarming ? Danger : Muted, _small, SKTextAlign.Right);
    }

    private void DrawSide(SKCanvas canvas)
    {
        Fill(canvas, new SKRect(SideLeft, ToolbarHeight, _size.X, _size.Y), Panel);

        var top = ToolbarHeight;
        Header(canvas, "LANGUAGE", top, LanguageDirty ? "not saved" : "");
        LineIcons.Draw(canvas, "chip", new Vector2(SideLeft + 20, top + HeaderHeight + 22), _languageProblem is null ? IconColor : Danger, _bold);
        Say(canvas, Shortened(LanguageName, 96, _font), SideLeft + 34, top + HeaderHeight + 27, Text);

        top += HeaderHeight + 44;
        var steps = _problemOf.ContainsKey(Code.CaretLine + 1) ? [] : _stepsOf.GetValueOrDefault(Code.CaretLine + 1) ?? [];
        var shown = _problemOf.ContainsKey(Code.CaretLine + 1) ? null : _bytesOf.GetValueOrDefault(Code.CaretLine + 1);
        Header(canvas, "WHAT THIS LINE BECOMES", top, shown is null ? "" : steps.Count > 1 ? $"{steps.Count} commands" : Count(shown.Count));
        DrawLine(canvas, top + HeaderHeight, steps, shown);

        var area = CommandArea;
        Header(canvas, Language.Statements.Count > 0 ? "COMMANDS AND STATEMENTS" : "COMMANDS", area.Top - HeaderHeight, "Click to add");
        canvas.Save();
        canvas.ClipRect(area);
        var y = area.Top + 4 - _commandScroll;
        var pointed = CommandAt(_mouse);
        for (var i = 0; i < Listed.Count; i++)
        {
            var (write, about, command) = Listed[i];
            var row = new SKRect(area.Left + 6, y, area.Right - 12, y + RowHeight);
            y += RowHeight;
            if (row.Bottom < area.Top || row.Top > area.Bottom) continue;
            if (command is not null && steps.Exists(s => s.Command == command)) Fill(canvas, row, AccentSoft, 3);
            else if (i == pointed) Fill(canvas, row, Hover, 3);
            var end = Written(canvas, write, row.Left + 8, row.MidY + 4, about.Length == 0 ? row.Right : row.Left + 172, _mono);
            end = Math.Max(end + 10, row.Left + 106);
            Say(canvas, Shortened(about, row.Right - 4 - end, _small), end, row.MidY + 4, Muted, _small);
        }
        if (Listed.Count == 0) Say(canvas, "None. Press Build to make some.", area.Left + 14, area.Top + 20, Muted);
        canvas.Restore();

        area = ByteArea;
        var full = Result.Program.Count > Language.RomSize;
        Header(canvas, "IN THE ROM", area.Top - HeaderHeight, $"{Result.Program.Count} of {Language.RomSize} bytes", full);
        Fill(canvas, SKRect.Create(area.Left, area.Top - 2, SideWidth * Math.Min(1, (float)Result.Program.Count / Language.RomSize), 2), full ? Danger : Accent);
        canvas.Save();
        canvas.ClipRect(area);
        var (firstRow, lastRow) = ((int)(_byteScroll / ByteRow), (int)((_byteScroll + area.Height) / ByteRow));
        var under = ByteAt(_mouse);
        for (var row = firstRow; row <= lastRow && row < ByteRows; row++)
        {
            var middle = area.Top + 6 + (row + 0.5f) * ByteRow - _byteScroll;
            Say(canvas, $"{row * BytesAcross / Language.AddressBytes:X2}", area.Left + 14, middle + 4, Low, _mono);
            for (var column = 0; column < BytesAcross && row * BytesAcross + column < Result.Program.Count; column++)
            {
                var item = Result.Program[row * BytesAcross + column];
                var cell = SKRect.Create(BytesFrom + column * ByteWidth, middle - ByteRow / 2, ByteWidth, ByteRow);
                if (item.Number == Code.CaretLine + 1) Fill(canvas, cell, AccentSoft, 2);
                else if (item == under && item.Number > 0) Fill(canvas, cell, Hover, 2);
                var wrong = _problemOf.ContainsKey(item.Number);
                Say(canvas, wrong ? "??" : $"{item.Byte:X2}", cell.MidX, middle + 4, wrong ? Danger : item.Number == 0 ? Low : Text, _mono, SKTextAlign.Center);
            }
        }
        canvas.Restore();
        Rule(canvas, SideLeft, ToolbarHeight, SideLeft, _size.Y - StatusHeight);
    }

    /// <summary>The bits of a command and which of them are for what, or the commands a statement turns into.</summary>
    private void DrawLine(SKCanvas canvas, float top, List<Step> steps, List<Line>? bytes)
    {
        if (bytes is null)
        {
            Say(canvas, "Nothing goes into the ROM for this line.", SideLeft + 14, top + 40, Muted);
            return;
        }
        if (steps.Count > 1)
        {
            var most = (int)((LineRoom - 10) / 18);
            for (var i = 0; i < Math.Min(steps.Count, most); i++)
            {
                var y = top + 19 + i * 18;
                if (i == most - 1 && steps.Count > most)
                {
                    Say(canvas, $"and {steps.Count - i} more", SideLeft + 14, y, Muted, _small);
                    break;
                }
                Say(canvas, $"{steps[i].Address / Language.AddressBytes:X2}", SideLeft + 14, y, Low, _mono);
                Say(canvas, Shortened(steps[i].Text, 150, _mono), SideLeft + 42, y, CommandColor, _mono);
                Say(canvas, string.Join(' ', steps[i].Bytes.Select(b => $"{b:X2}")), _size.X - 16, y, Text, _mono, SKTextAlign.Right);
            }
            return;
        }

        var bits = steps.Count == 0 ? "" : string.Concat(steps[0].Command.Bits.Where(b => b != ' '));
        var values = steps.Count == 0 ? [.. bytes.Take(1).Select(b => b.Byte)] : steps[0].Bytes;
        const float cell = 24;
        var left = SideLeft + 14;
        var rows = Math.Min(values.Length, LineRoom > 100 ? Math.Max(3, LineRows) : 1);
        for (var row = 0; row < rows; row++)
        {
            var y = top + 10 + row * 29;
            for (var i = 0; i < 8; i++)
            {
                var at = row * 8 + i;
                var color = at >= bits.Length ? ValueColor : bits[at] is '0' or '1' ? CommandColor : HoleColor(char.ToLowerInvariant(bits[at]) - 'a');
                var on = (values[row] >> (7 - i) & 1) != 0;
                var box = SKRect.Create(left + i * cell, y, cell - 3, 25);
                Fill(canvas, box, on ? color : Card, 3);
                Frame(canvas, box, color.WithAlpha(150), 3);
                Say(canvas, on ? "1" : "0", box.MidX, box.MidY + 5, on ? Card : color, _mono, SKTextAlign.Center);
            }
            Say(canvas, "=", left + 8 * cell + 10, y + 18, Muted, _mono, SKTextAlign.Center);
            Say(canvas, $"{values[row]:X2}", left + 8 * cell + 36, y + 19, Text, _code, SKTextAlign.Center);
        }
        if (steps.Count > 0) Written(canvas, steps[0].Command.Write, left, top + 14 + rows * 29 + 9, _size.X - 12, _small);
    }

    private void DrawBars(SKCanvas canvas)
    {
        var bar = new SKRect(0, 0, _size.X, ToolbarHeight);
        Fill(canvas, bar, Panel);
        Rule(canvas, 0, ToolbarHeight, _size.X, ToolbarHeight);
        var buttons = Buttons();
        foreach (var x in _rules) Rule(canvas, x, 5, x, ToolbarHeight - 5);
        foreach (var (name, middle) in _groups) Say(canvas, name, middle, 50, Muted, _bold, SKTextAlign.Center);

        var status = new SKRect(0, _size.Y - StatusHeight, _size.X, _size.Y);
        Fill(canvas, status, Panel);
        Rule(canvas, 0, status.Top, _size.X, status.Top);
        var baseline = status.Top + 18;
        var problem = _languageProblem ?? Result.Problems.FirstOrDefault()?.Message;
        if (problem is not null)
        {
            if (_languageProblem is null && Result.Problems.Count > 1) problem += $"   ({Result.Problems.Count - 1} more)";
            LineIcons.Draw(canvas, "cross", new Vector2(18, status.MidY), Danger, _bold);
            Say(canvas, Shortened(problem.ReplaceLineEndings(" "), SideLeft - 160, _font), 32, baseline, Danger);
        }
        else if (Ready)
        {
            LineIcons.Draw(canvas, "check", new Vector2(18, status.MidY), Good, _bold);
            Say(canvas, $"{Count(Result.Program.Count)}, {(FillRom is null ? "no mistakes. Select a ROM in the circuit to put it there" : "ready for the ROM")}", 32, baseline, Good);
        }
        Say(canvas, $"Line {Code.CaretLine + 1}   Column {Code.ColumnOf(Code.Caret) + 1}", _size.X - 14, baseline, Muted, align: SKTextAlign.Right);

        foreach (var button in buttons)
        {
            var over = _drag == Drag.None && button.Enabled && button.Rect.Contains(_mouse.X, _mouse.Y);
            if (button.Icon is null) continue; // the mistake in the status bar is drawn above
            if (button.Primary) Fill(canvas, button.Rect, !button.Enabled ? PanelHeader : over ? new SKColor(5, 132, 189) : Accent, 3);
            else if (over) Fill(canvas, button.Rect, Hover, 3);
            else if (button.Framed) Fill(canvas, button.Rect, Card, 3);
            if (button.Framed) Frame(canvas, button.Rect, Edge, 3);
            var ink = !button.Enabled ? Low : button.Primary ? Card : Text;
            var left = button.Rect.MidX - (LineIcons.Size + 6 + _font.MeasureText(button.Label)) / 2;
            LineIcons.Draw(canvas, button.Icon, new Vector2(left + LineIcons.Size / 2, button.Rect.MidY),
                button.Enabled && !button.Primary ? IconColor : ink, _bold);
            Say(canvas, button.Label, left + LineIcons.Size + 6, button.Rect.MidY + 5, ink);
        }
    }

    private void DrawMessage(SKCanvas canvas)
    {
        if (Message.Length == 0) return;
        var text = Shortened(Message, SideLeft - 80, _font);
        var width = _font.MeasureText(text) + 32;
        var box = SKRect.Create((SideLeft - width) / 2, _size.Y - StatusHeight - 46, width, 32);
        Fill(canvas, box, Text, 4);
        Say(canvas, text, box.Left + 16, box.MidY + 5, Card);
    }

    private void DrawTip(SKCanvas canvas)
    {
        if (_drag != Drag.None || Environment.TickCount64 - _restedSince < 500) return;
        var text = ButtonAt(_mouse)?.Tip;
        if (text is null && CommandAt(_mouse) is >= 0 and var row)
            text = Pattern.Show(Listed[row].Write, "...") + (Listed[row].Command is { } command ? $"  ·  {command.Bits}" : "") + (Listed[row].About is { Length: > 0 } about ? $"  ·  {about}" : "");
        if (text is null && ByteAt(_mouse) is { } item)
            text = item.Number == 0 ? $"{item.Source}: the language adds this" : $"Line {item.Number}: {item.Source}";
        if (text is null && _mouse.X >= 0 && _mouse.X < GutterWidth && _mouse.Y > CodeTop && _mouse.Y < _size.Y - StatusHeight)
            text = "The line, where its bytes are in the ROM, and the bytes";
        if (text is null) return;
        text = Shortened(text, _size.X - 40, _small);
        var width = _small.MeasureText(text) + 16;
        var top = _mouse.Y + 48 > _size.Y ? _mouse.Y - 34 : _mouse.Y + 20;
        var box = SKRect.Create(Math.Clamp(_mouse.X - 10, 6, _size.X - width - 6), top, width, 24);
        Fill(canvas, box, Text, 3);
        Say(canvas, text, box.Left + 8, box.MidY + 4, Card, _small);
    }
}
