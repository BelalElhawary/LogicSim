using System.Numerics;
using SkiaSharp;

namespace LogicSim.Asm;

// What is where, the mouse, and the drawing. The look is that of LogicSim's own window.
internal sealed partial class AssemblerView
{
    private const float ToolbarHeight = 58;
    private const float StatusHeight = 28;
    private const float SideWidth = 300;
    private const float HeaderHeight = 24;
    private const float RowHeight = 24;
    private const float ByteRow = 18;
    private const int BytesAcross = 8;
    private const int BytesBeside = 3; // how many of a line's bytes fit beside it
    private const long DoubleClickTime = 400;

    private static readonly SKColor Paper = new(255, 255, 255);
    private static readonly SKColor Panel = new(250, 250, 251);
    private static readonly SKColor PanelHeader = new(235, 236, 238);
    private static readonly SKColor Edge = new(209, 212, 216);
    private static readonly SKColor Rim = new(150, 158, 170);
    private static readonly SKColor Accent = new(6, 150, 215);
    private static readonly SKColor AccentSoft = new(204, 233, 247);
    private static readonly SKColor Hover = new(227, 233, 239);
    private static readonly SKColor Here = new(240, 247, 252); // the line with the caret
    private static readonly SKColor Low = new(148, 155, 166);
    private static readonly SKColor Text = new(50, 54, 60);
    private static readonly SKColor Muted = new(108, 115, 125);
    private static readonly SKColor Danger = new(197, 48, 48);
    private static readonly SKColor Good = new(22, 130, 62);
    private static readonly SKColor CommandColor = new(0, 98, 160); // the same in the program, the list and the bytes
    private static readonly SKColor ValueColor = new(10, 120, 110);
    private static readonly SKColor NameColor = new(125, 65, 190);
    private static readonly SKColor IconColor = new(21, 118, 164);

    private static readonly SKTypeface Sans = Plex("IBMPlexSans-Regular.ttf");
    private static readonly SKTypeface SansBold = Plex("IBMPlexSans-SemiBold.ttf");
    private static readonly SKTypeface MonoFace = Plex("IBMPlexMono-Regular.ttf");

    private static SKTypeface Plex(string file)
    {
        using var stream = typeof(AssemblerView).Assembly.GetManifestResourceStream(file)
                           ?? throw new InvalidOperationException($"The font {file} is missing.");
        return SKTypeface.FromStream(stream);
    }

    private readonly SKPaint _fill = new() { IsAntialias = true };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly SKFont _font = new(Sans, 13);
    private readonly SKFont _small = new(Sans, 11);
    private readonly SKFont _bold = new(SansBold, 11);
    private readonly SKFont _mono = new(MonoFace, 12);
    private readonly SKFont _code = new(MonoFace, 14);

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

    /// <summary>Where the program is written, without what is beside it.</summary>
    private SKRect CodeArea => new(GutterWidth, ToolbarHeight, SideLeft - 12, _size.Y - StatusHeight);
    private int LinesInView => Math.Max(1, (int)(CodeArea.Height / LineHeight) - 1);

    private SKRect CommandArea
    {
        get
        {
            var top = ToolbarHeight + HeaderHeight + 44 + HeaderHeight + 74 + HeaderHeight;
            var room = _size.Y - StatusHeight - HeaderHeight - top;
            // The commands get what they need, but always leave a few rows for the bytes.
            return new SKRect(SideLeft, top, _size.X, top + Math.Min(Cpu.Commands.Count * RowHeight + 8, Math.Max(room * 0.6f, room - 200)));
        }
    }

    private SKRect ByteArea => new(SideLeft, CommandArea.Bottom + HeaderHeight, _size.X, _size.Y - StatusHeight);
    private int ByteRows => (Result.Program.Count + BytesAcross - 1) / BytesAcross;

    private float CodeLength => Code.LineCount * LineHeight + LineHeight * 2;
    private float CommandLength => Cpu.Commands.Count * RowHeight + 8;
    private float ByteLength => ByteRows * ByteRow + 12;

    private static float Most(float length, SKRect area) => Math.Max(0, length - area.Height);

    private (SKRect Track, SKRect Thumb)? BarOf(Drag which)
    {
        var (area, length, at) = which switch
        {
            Drag.Scrollbar => (new SKRect(0, ToolbarHeight, SideLeft, _size.Y - StatusHeight), CodeLength, _scroll.Y),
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
        void Add(string id, string label, string icon, Action run, string tip, bool enabled = true)
        {
            var width = LineIcons.Size + 6 + _font.MeasureText(label) + 20;
            buttons.Add(new Button(id, label, icon, SKRect.Create(x, 6, width, 28), run, tip) { Enabled = enabled });
            x += width + 4;
        }
        void Close(string name, float from)
        {
            _groups.Add((name, (from + x - 4) / 2));
            _rules.Add(x + 4);
            x += 13;
        }
        var start = x;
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
        Add("export", "Write files", "export", () => _later.Enqueue(Export), "Write a .hex and a .bin beside the program  ·  Ctrl+E", Ready);
        Close("OUTPUT", start);

        buttons.Add(new Button("copy", "Copy for ROM", "copy", SKRect.Create(_size.X - 158, 7, 148, 30), () => _later.Enqueue(CopyForRom),
            Ready ? "Copy the bytes, to paste into a ROM in LogicSim  ·  F5" : "There is a mistake to put right first") { Enabled = Ready, Primary = true });

        var top = ToolbarHeight + HeaderHeight + 9;
        buttons.Add(new Button("cpu.edit", "Edit", "pencil", SKRect.Create(_size.X - 74, top, 64, 26), () => _later.Enqueue(EditCpu),
            CpuPath is null ? "Make a copy of this example and change it to fit your CPU" : "Open the file that says what your CPU understands") { Framed = true });
        buttons.Add(new Button("cpu.choose", "Choose", "folder", SKRect.Create(_size.X - 160, top, 82, 26), () => _later.Enqueue(ChooseCpu),
            "Use another CPU's file") { Framed = true });
        if (!Ready && (_problemOf.Count > 0))
            buttons.Add(new Button("problem", "", null, SKRect.Create(0, _size.Y - StatusHeight, SideLeft - 120, StatusHeight), GoToProblem,
                "Go to the next mistake  ·  F8"));
        return buttons;
    }

    private Button? ButtonAt(Vector2 at) => Buttons().LastOrDefault(b => b.Rect.Contains(at.X, at.Y));

    private string? CommandAt(Vector2 at)
    {
        var area = CommandArea;
        if (!area.Contains(at.X, at.Y) || BarOf(Drag.CommandBar) is { } bar && at.X >= bar.Track.Left) return null;
        var row = (int)MathF.Floor((at.Y - area.Top - 4 + _commandScroll) / RowHeight);
        return row >= 0 && row < Cpu.Commands.Count ? Cpu.Commands.Keys.ElementAt(row) : null;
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
        if (Cpu.Commands.Keys.ToList().FindIndex(c => c == id) is var row and >= 0)
            return new Vector2(SideLeft + 40, CommandArea.Top + 4 + (row + 0.5f) * RowHeight - _commandScroll);
        var rect = Buttons().Single(b => b.Id == id).Rect;
        return new Vector2(rect.MidX, rect.MidY);
    }

    // ---- mouse ----------------------------------------------------------------------------

    private int LineAt(float y) => Math.Clamp((int)MathF.Floor((y - ToolbarHeight + _scroll.Y) / LineHeight), 0, Code.LineCount - 1);

    private int PositionAt(Vector2 at) => Code.PositionAt(LineAt(at.Y), (at.X - GutterWidth - 8 + _scroll.X) / Advance);

    public bool OverText => _drag == Drag.Text || _drag == Drag.None && CodeArea.Contains(_mouse.X, _mouse.Y);
    public bool OverButton => _drag == Drag.None && (ButtonAt(_mouse) is { Enabled: true } || CommandAt(_mouse) is not null || ByteAt(_mouse) is { Number: > 0 });

    public void MouseDown(Vector2 at, bool shift)
    {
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
        if (CommandAt(at) is { } command) Write(command);
        else if (ByteAt(at) is { Number: > 0 } line) GoToLine(line.Number - 1);
        else if (at.Y >= ToolbarHeight && at.Y < _size.Y - StatusHeight && at.X < CodeArea.Right)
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

    public void MouseUp() => _drag = Drag.None;

    /// <summary>Up is positive. With control held, the program is written larger or smaller.</summary>
    public void Scroll(float amount, bool control)
    {
        if (control) Zoom(Math.Sign(amount));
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
        canvas.Clear(Paper);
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

    private void Fill(SKCanvas canvas, SKRect rect, SKColor color, float round = 0)
    {
        _fill.Color = color;
        canvas.DrawRoundRect(rect, round, round, _fill);
    }

    private void Frame(SKCanvas canvas, SKRect rect, SKColor color, float round = 0)
    {
        _stroke.Color = color;
        _stroke.StrokeWidth = 1;
        canvas.DrawRoundRect(rect, round, round, _stroke);
    }

    private void Rule(SKCanvas canvas, float x1, float y1, float x2, float y2)
    {
        _stroke.Color = Edge;
        _stroke.StrokeWidth = 1;
        canvas.DrawLine(x1, y1, x2, y2, _stroke);
    }

    private void Say(SKCanvas canvas, string text, float x, float y, SKColor color, SKFont? font = null, SKTextAlign align = SKTextAlign.Left)
    {
        _fill.Color = color;
        canvas.DrawText(text, x, y, align, font ?? _font, _fill);
    }

    private static string Shortened(string text, float room, SKFont font)
    {
        if (font.MeasureText(text) <= room) return text;
        var length = text.Length;
        while (length > 0 && font.MeasureText(text[..length] + "…") > room) length--;
        return text[..length].TrimEnd() + "…";
    }

    /// <summary>The pieces of a line that have a color of their own.</summary>
    private IEnumerable<(int From, int To, SKColor Color)> Colors(string line)
    {
        var end = line.IndexOf(';') is var comment and >= 0 ? comment : line.Length;
        var naming = line[..end].Contains('=');
        var command = !naming; // the first word is one, unless it turns out to be a name for this place
        for (var at = 0; at < end;)
        {
            if (!CodeText.IsWord(line[at]) && line[at] != '.')
            {
                at++;
                continue;
            }
            var from = at++;
            while (at < end && CodeText.IsWord(line[at])) at++;
            var word = line[from..at];
            if (line[at..end].TrimStart().StartsWith(':')) yield return (from, at, NameColor);
            else if (command)
            {
                command = false;
                if (Cpu.Commands.ContainsKey(word) || word.Equals(".byte", StringComparison.OrdinalIgnoreCase)) yield return (from, at, CommandColor);
            }
            else yield return (from, at, char.IsAsciiDigit(word[0]) ? ValueColor : NameColor);
        }
        if (end < line.Length) yield return (end, line.Length, Low);
    }

    private void DrawProgram(SKCanvas canvas)
    {
        var area = new SKRect(0, ToolbarHeight, SideLeft, _size.Y - StatusHeight);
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
            Say(canvas, $"{bytes[0].Address:X2}", BytesLeft, top + drop, Low, _code);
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
            foreach (var (from, to, color) in Colors(text))
            {
                Piece(plain, from, Text);
                Piece(from, to, color);
                plain = to;
            }
            Piece(plain, text.Length, Text);

            if (_problemOf.TryGetValue(line + 1, out var problem))
            {
                var code = text.Split(';')[0].TrimEnd();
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
        Header(canvas, "CPU", top);
        LineIcons.Draw(canvas, "chip", new Vector2(SideLeft + 20, top + HeaderHeight + 22), _cpuProblem is null ? IconColor : Danger, _bold);
        Say(canvas, Shortened(CpuPath is null ? BuiltIn : Path.GetFileName(CpuPath), 96, _font), SideLeft + 34, top + HeaderHeight + 27, Text);

        // The byte of the line with the caret, bit by bit, so that it shows how a command becomes a number.
        top += HeaderHeight + 44;
        var words = Code.Line(Code.CaretLine).Split(';')[0];
        words = words[(words.IndexOf(':') + 1)..].Trim();
        var shown = _problemOf.ContainsKey(Code.CaretLine + 1) ? null : _bytesOf.GetValueOrDefault(Code.CaretLine + 1);
        var name = words.Split([' ', '\t', ','])[0];
        var command = Cpu.Commands.GetValueOrDefault(name);
        Header(canvas, "THIS LINE AS A BYTE", top, shown is null ? "" : shown.Count > 1 ? $"first of {shown.Count}" : "");
        DrawBits(canvas, top + HeaderHeight, shown?[0].Byte, name, command);

        var area = CommandArea;
        Header(canvas, "COMMANDS", area.Top - HeaderHeight, "Click to add");
        canvas.Save();
        canvas.ClipRect(area);
        var y = area.Top + 4 - _commandScroll;
        var pointed = CommandAt(_mouse);
        foreach (var (key, value) in Cpu.Commands)
        {
            var row = new SKRect(area.Left + 6, y, area.Right - 12, y + RowHeight);
            y += RowHeight;
            if (row.Bottom < area.Top || row.Top > area.Bottom) continue;
            if (ReferenceEquals(value, command)) Fill(canvas, row, AccentSoft, 3);
            else if (key == pointed) Fill(canvas, row, Hover, 3);
            Say(canvas, Shortened(key, 56, _mono), row.Left + 8, row.MidY + 4, CommandColor, _mono);
            if (value.Value) Say(canvas, "value", row.Left + 68, row.MidY + 4, ValueColor, _small);
            Say(canvas, Shortened(value.About ?? "", row.Width - 112, _small), row.Left + 106, row.MidY + 4, Muted, _small);
        }
        if (Cpu.Commands.Count == 0) Say(canvas, "None. Press Edit to add some.", area.Left + 14, area.Top + 20, Muted);
        canvas.Restore();

        area = ByteArea;
        var full = Result.Program.Count > Cpu.RomSize;
        Header(canvas, "IN THE ROM", area.Top - HeaderHeight, $"{Result.Program.Count} of {Cpu.RomSize} bytes", full);
        Fill(canvas, SKRect.Create(area.Left, area.Top - 2, SideWidth * Math.Min(1, (float)Result.Program.Count / Cpu.RomSize), 2), full ? Danger : Accent);
        canvas.Save();
        canvas.ClipRect(area);
        var (firstRow, lastRow) = ((int)(_byteScroll / ByteRow), (int)((_byteScroll + area.Height) / ByteRow));
        var under = ByteAt(_mouse);
        for (var row = firstRow; row <= lastRow && row < ByteRows; row++)
        {
            var middle = area.Top + 6 + (row + 0.5f) * ByteRow - _byteScroll;
            Say(canvas, $"{row * BytesAcross:X2}", area.Left + 14, middle + 4, Low, _mono);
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

    private void DrawBits(SKCanvas canvas, float top, byte? value, string name, Command? command)
    {
        if (value is not { } bits)
        {
            Say(canvas, "Nothing goes into the ROM for this line.", SideLeft + 14, top + 40, Muted);
            return;
        }
        const float cell = 24;
        var left = SideLeft + 14;
        var split = command is null ? 0 : 8 - Cpu.ValueBits; // raw bytes are all value
        for (var i = 0; i < 8; i++)
        {
            var color = i < split ? CommandColor : ValueColor;
            var on = (bits >> (7 - i) & 1) != 0;
            var box = SKRect.Create(left + i * cell + (i < split ? 0 : split == 0 ? 0 : 6), top + 12, cell - 3, 26);
            Fill(canvas, box, on ? color : Paper, 3);
            Frame(canvas, box, color.WithAlpha(150), 3);
            Say(canvas, on ? "1" : "0", box.MidX, box.MidY + 5, on ? Paper : color, _mono, SKTextAlign.Center);
        }
        Say(canvas, "=", left + 8 * cell + 16, top + 30, Muted, _mono, SKTextAlign.Center);
        Say(canvas, $"{bits:X2}", left + 8 * cell + 42, top + 31, Text, _code, SKTextAlign.Center);
        if (split > 0) Say(canvas, Shortened($"{name.ToUpperInvariant()} is {bits >> Cpu.ValueBits}", split * cell, _small), left, top + 56, CommandColor, _small);
        if (split < 8 && (command is null || command.Value))
            Say(canvas, $"value {(command is null ? bits : bits & (1 << Cpu.ValueBits) - 1)}", left + split * cell + (split == 0 ? 0 : 6), top + 56, ValueColor, _small);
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
        var problem = _cpuProblem ?? Result.Problems.FirstOrDefault()?.Message;
        if (problem is not null)
        {
            if (_cpuProblem is null && Result.Problems.Count > 1) problem += $"   ({Result.Problems.Count - 1} more)";
            LineIcons.Draw(canvas, "cross", new Vector2(18, status.MidY), Danger, _bold);
            Say(canvas, Shortened(problem.ReplaceLineEndings(" "), SideLeft - 160, _font), 32, baseline, Danger);
        }
        else if (Ready)
        {
            LineIcons.Draw(canvas, "check", new Vector2(18, status.MidY), Good, _bold);
            Say(canvas, $"{Count(Result.Program.Count)}, ready for the ROM", 32, baseline, Good);
        }
        Say(canvas, $"Line {Code.CaretLine + 1}   Column {Code.ColumnOf(Code.Caret) + 1}", _size.X - 14, baseline, Muted, align: SKTextAlign.Right);

        foreach (var button in buttons)
        {
            var over = _drag == Drag.None && button.Enabled && button.Rect.Contains(_mouse.X, _mouse.Y);
            if (button.Icon is null) continue; // the mistake in the status bar is drawn above
            if (button.Primary) Fill(canvas, button.Rect, !button.Enabled ? PanelHeader : over ? new SKColor(5, 132, 189) : Accent, 3);
            else if (over) Fill(canvas, button.Rect, Hover, 3);
            else if (button.Framed) Fill(canvas, button.Rect, Paper, 3);
            if (button.Framed) Frame(canvas, button.Rect, Edge, 3);
            var ink = !button.Enabled ? Low : button.Primary ? Paper : Text;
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
        Say(canvas, text, box.Left + 16, box.MidY + 5, Paper);
    }

    private void DrawTip(SKCanvas canvas)
    {
        if (_drag != Drag.None || Environment.TickCount64 - _restedSince < 500) return;
        var text = ButtonAt(_mouse)?.Tip;
        if (text is null && CommandAt(_mouse) is { } name)
        {
            var command = Cpu.Commands[name];
            text = $"{name}{(command.Value ? $" and a value from 0 to {(1 << Cpu.ValueBits) - 1}" : "")}  ·  code {command.Code}" +
                   (command.About is { } about ? $"  ·  {about}" : "");
        }
        if (text is null && ByteAt(_mouse) is { } item)
            text = item.Number == 0 ? $"{item.Source}: the CPU's file puts this first" : $"Line {item.Number}: {item.Source}";
        if (text is null && _mouse.X >= 0 && _mouse.X < GutterWidth && _mouse.Y > ToolbarHeight && _mouse.Y < _size.Y - StatusHeight)
            text = "The line, where its bytes are in the ROM, and the bytes";
        if (text is null) return;
        text = Shortened(text, _size.X - 40, _small);
        var width = _small.MeasureText(text) + 16;
        var top = _mouse.Y + 48 > _size.Y ? _mouse.Y - 34 : _mouse.Y + 20;
        var box = SKRect.Create(Math.Clamp(_mouse.X - 10, 6, _size.X - width - 6), top, width, 24);
        Fill(canvas, box, Text, 3);
        Say(canvas, text, box.Left + 8, box.MidY + 4, Paper, _small);
    }

    public void Dispose()
    {
        foreach (var thing in new IDisposable[] { _fill, _stroke, _font, _small, _bold, _mono, _code }) thing.Dispose();
    }
}
