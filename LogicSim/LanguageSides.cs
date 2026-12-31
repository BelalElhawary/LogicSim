using System.Numerics;
using LogicSim.Asm;
using SkiaSharp;
using static LogicSim.Editor;

namespace LogicSim;

// Putting things down, the text fields, and all that is around the page: the bars, the list and the place to try it.
internal sealed partial class LanguageView
{
    private const float LeftWidth = 264;
    private const float RightWidth = 344;
    private const float RowHeight = 25;

    private SKCanvas? _canvas;   // null while only finding out where everything is
    private SKRect _clip;
    private float _y;
    private float _scrollLeft;
    private float _scrollPage;
    private float _scrollResult;

    public void Draw(SKCanvas canvas, float width, float height)
    {
        _size = new Vector2(width, height);
        Update();
        Lay(null); // so that what was just changed is where it will be, and a field that is wanted is found
        if (_wanted is { } wanted)
        {
            _wanted = null;
            if (_spots.Find(s => s.Field?.Id == wanted)?.Field is { } field)
            {
                Focus(field);
                _text.Select(0, _text.Text.Length);
            }
        }
        canvas.Clear(Card);
        Lay(canvas);
        DrawTip(canvas);
        _canvas = null;
    }

    /// <summary>Puts everything down: on a canvas, or only to know what can be pressed.</summary>
    private void Lay(SKCanvas? canvas)
    {
        _canvas = canvas;
        _spots.Clear();
        _clip = new SKRect(0, 0, _size.X, _size.Y);
        LayPage();
        LayList();
        LayRight();
        LayBars();
        // What is in the field with the caret may have been changed by something else.
        if (_focus is not null)
        {
            if (_spots.Find(s => s.Field?.Id == _focus.Id)?.Field is { } field) _focus = field;
            else Blur();
        }
        _canvas = null;
    }

    // ---- putting down ---------------------------------------------------------------------

    private void Clipped(SKRect area, Action inside)
    {
        var before = _clip;
        _clip = area;
        _canvas?.Save();
        _canvas?.ClipRect(area);
        inside();
        _canvas?.Restore();
        _clip = before;
    }

    private void Put(Spot spot)
    {
        var rect = spot.Rect;
        if (rect.IntersectsWith(_clip)) _spots.Add(spot with { Rect = SKRect.Intersect(rect, _clip) });
        else if (spot.Field is not null) _spots.Add(spot with { Rect = default }); // out of sight, but it can still have the caret
    }

    private void Paint(SKRect rect, SKColor color, float round = 0)
    {
        if (_canvas is not null) Fill(_canvas, rect, color, round);
    }

    private void Outline(SKRect rect, SKColor color, float round = 0, float width = 1)
    {
        if (_canvas is not null) Frame(_canvas, rect, color, round, width);
    }

    private void Words(string text, float x, float y, SKColor color, SKFont? font = null, SKTextAlign align = SKTextAlign.Left)
    {
        if (_canvas is not null) Say(_canvas, text, x, y, color, font, align);
    }

    private void Icon(string icon, float x, float y, SKColor color)
    {
        if (_canvas is not null) LineIcons.Draw(_canvas, icon, new Vector2(x, y), color, _bold);
    }

    private void Press(string id, string label, string? icon, SKRect rect, Action run, string tip, bool enabled = true, bool primary = false)
    {
        var over = _held is null && enabled && rect.Contains(_mouse.X, _mouse.Y);
        if (primary) Paint(rect, !enabled ? PanelHeader : over ? Pressed : Accent, 3);
        else if (over) Paint(rect, Hover, 3);
        var ink = !enabled ? Low : primary ? Card : Text;
        var wide = (icon is null ? 0 : LineIcons.Size) + (icon is null || label.Length == 0 ? 0 : 6) + _font.MeasureText(label);
        var left = rect.MidX - wide / 2;
        if (icon is not null)
        {
            Icon(icon, left + LineIcons.Size / 2, rect.MidY, enabled && !primary ? IconColor : ink);
            left += LineIcons.Size + 6;
        }
        Words(label, left, rect.MidY + 5, ink);
        Put(new Spot(id, rect, (_, _) => run(), tip, enabled));
    }

    // ---- fields ---------------------------------------------------------------------------

    /// <summary>Where the first letter of a field is, moved so that the caret is in view.</summary>
    private (float Left, float Top) OriginOf(Field field, CodeText? text)
    {
        var left = field.Rect.Left + 10;
        var top = field.Lines ? field.Rect.Top + 7 : field.Rect.Top;
        if (text is null) return (left, top);
        var caret = field.Font.MeasureText(text.Text[text.StartOf(text.CaretLine)..text.Caret]);
        left -= Math.Max(0, caret - (field.Rect.Width - 26));
        if (field.Lines) top -= Math.Max(0, (text.CaretLine + 1) * field.LineHeight - (field.Rect.Height - 14));
        return (left, top);
    }

    private void LayField(Field field, string placeholder)
    {
        Put(new Spot(field.Id, field.Rect, (at, shift) => PressField(field, at, shift))
        {
            Field = field,
            Dragged = at =>
            {
                if (_focus?.Id != field.Id) return;
                _text.MoveTo(PlaceIn(_focus, at), true);
                _touched = Environment.TickCount64;
            },
        });
        if (_canvas is not { } canvas || !field.Rect.IntersectsWith(_clip)) return;

        var focused = _focus?.Id == field.Id;
        var whole = focused ? _text.Text : field.Get();
        var lines = whole.Split('\n');
        Fill(canvas, field.Rect, Card, 4);
        Frame(canvas, field.Rect, focused ? Accent : Edge, 4, focused ? 1.5f : 1);
        canvas.Save();
        canvas.ClipRect(new SKRect(field.Rect.Left + 2, field.Rect.Top + 1, field.Rect.Right - 2, field.Rect.Bottom - 1));
        var (left, top) = OriginOf(field, focused ? _text : null);
        var drop = field.LineHeight / 2 + field.Font.Size * 0.36f;
        if (whole.Length == 0) Say(canvas, placeholder, left, top + drop, Low, field.Font);
        for (var i = 0; i < lines.Length; i++)
        {
            var (line, y) = (lines[i], top + i * field.LineHeight);
            if (field.Ink == Ink.Template && line.Trim() is "..." or "…")
            {
                // A band in place of the dots, which are the lines of whoever uses it.
                var band = new SKRect(left - 4, y + 2, field.Rect.Right - 60, y + field.LineHeight - 2);
                Fill(canvas, band, AccentSoft, 3);
                Say(canvas, "the lines in between", band.MidX, y + drop - 1, IconColor, _small, SKTextAlign.Center);
            }
            if (focused && _text.HasSelection && _text.Start <= _text.EndOf(i) && _text.End > _text.StartOf(i))
            {
                var (from, to) = (Math.Max(_text.Start, _text.StartOf(i)), Math.Min(_text.End, _text.EndOf(i)));
                Fill(canvas, new SKRect(left + X(line, from - _text.StartOf(i)), y + 3, left + X(line, to - _text.StartOf(i)) + (_text.End > to ? 5 : 0), y + field.LineHeight - 3), Accent.WithAlpha(90));
            }
            var plain = 0;
            foreach (var (from, to, color, pill) in Inks(field, line))
            {
                Say(canvas, line[plain..from], left + X(line, plain), y + drop, Text, field.Font);
                if (pill) Fill(canvas, new SKRect(left + X(line, from) - 1, y + field.LineHeight / 2 - field.Font.Size * 0.72f, left + X(line, to) + 1, y + field.LineHeight / 2 + field.Font.Size * 0.72f), color.WithAlpha(30), 3);
                Say(canvas, line[from..to], left + X(line, from), y + drop, color, field.Font);
                plain = to;
            }
            Say(canvas, line[plain..], left + X(line, plain), y + drop, Text, field.Font);
        }
        if (field.Ink == Ink.Template) DrawJumps(canvas, field, lines, top);
        if (focused && (Environment.TickCount64 - _touched) / 530 % 2 == 0)
        {
            var line = _text.CaretLine;
            var height = field.Font.Size * 1.3f;
            Fill(canvas, SKRect.Create(left + X(lines[line], _text.Caret - _text.StartOf(line)) - 0.75f, top + (line + 0.5f) * field.LineHeight - height / 2, 1.5f, height), Text);
        }
        canvas.Restore();

        float X(string line, int to) => field.Font.MeasureText(line[..to]);
    }

    /// <summary>The pieces of a line in a field that have a color of their own.</summary>
    private IEnumerable<(int From, int To, SKColor Color, bool Pill)> Inks(Field field, string line)
    {
        if (field.Ink == Ink.Plain) yield break;
        if (field.Ink == Ink.Program)
        {
            foreach (var (from, to, color) in AssemblerView.Colors(line, _dialect)) yield return (from, to, color, false);
            yield break;
        }
        if (field.Ink == Ink.Pattern)
        {
            var at = 0;
            var holes = HolesOf(line);
            for (var i = 0; i < holes.Count; i++)
            {
                if (holes[i].From > at) yield return (at, holes[i].From, CommandColor, false);
                yield return (holes[i].From, holes[i].To, HoleColor(i), true);
                at = holes[i].To;
            }
            if (at < line.Length) yield return (at, line.Length, CommandColor, false);
            yield break;
        }
        var tokens = _dialect.Lexer.Split(line, true, out var end);
        foreach (var token in tokens)
        {
            if (token.Kind == TokenKind.Hole)
            {
                var index = field.Holes?.FindIndex(h => h.Equals(token.Text, StringComparison.OrdinalIgnoreCase)) ?? -1;
                yield return (token.From, token.To, index < 0 ? Danger : HoleColor(index), true);
            }
            else if (token.Kind == TokenKind.Block) yield return (token.From, token.To, SKColors.Transparent, false);
            else if (token.Kind == TokenKind.Word && token.Text[0] == '@') yield return (token.From, token.To, NameColor, false);
            else if (token.Kind == TokenKind.Word && (token.Text[0] == '.' || _dialect.Keywords.Contains(token.Text))) yield return (token.From, token.To, CommandColor, false);
        }
        if (end < line.Length) yield return (end, line.Length, Low, false);
    }

    /// <summary>An arrow from each line that names a place to where that place is.</summary>
    private void DrawJumps(SKCanvas canvas, Field field, string[] lines, float top)
    {
        var places = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var words = lines.Select(l => _dialect.Lexer.Split(l, true)).ToList();
        for (var i = 0; i < words.Count; i++)
            if (words[i] is [{ Kind: TokenKind.Word } first, { Text: ":" }, ..] && first.Text[0] == '@') places.TryAdd(first.Text, i);
        var lane = 0;
        for (var i = 0; i < words.Count; i++)
        {
            foreach (var word in words[i].Where(t => t.Kind == TokenKind.Word && t.Text[0] == '@'))
            {
                if (!places.TryGetValue(word.Text, out var to) || to == i) continue;
                var x = field.Rect.Right - 16 - lane++ % 4 * 9;
                var (y1, y2) = (top + (i + 0.5f) * field.LineHeight, top + (to + 0.5f) * field.LineHeight);
                _stroke.Color = NameColor.WithAlpha(170);
                _stroke.StrokeWidth = 1.3f;
                var start = field.Rect.Right - 54;
                canvas.DrawLine(start, y1, x, y1, _stroke);
                canvas.DrawLine(x, y1, x, y2, _stroke);
                canvas.DrawLine(x, y2, start, y2, _stroke);
                canvas.DrawLine(start, y2, start + 4, y2 - 3.5f, _stroke);
                canvas.DrawLine(start, y2, start + 4, y2 + 3.5f, _stroke);
            }
        }
    }

    // ---- the list -------------------------------------------------------------------------

    private void LayList()
    {
        var area = new SKRect(0, ToolbarHeight, LeftWidth, _size.Y - StatusHeight);
        Clipped(area, () =>
        {
            Paint(area, Panel);
            var y = area.Top - _scrollLeft;
            Row(ref y, "choose settings", "properties", "Settings", _section == Section.Settings, false, () => Choose(Section.Settings, 0));
            Group(ref y, Section.Commands, "COMMANDS", "The bits your CPU understands", () => AddCommand(), _language.Commands.Select(c => c.Write));
            Group(ref y, Section.Statements, "STATEMENTS", "What a program can say, made of commands", () => Choose(Section.MoreStatements, 0), _language.Statements.Select(s => s.Write));
            Group(ref y, Section.Math, "CALCULATIONS", "What can stand in for a value", () => Choose(Section.MoreMath, 0), _language.Math.Select(m => m.Write));
            Group(ref y, Section.Names, "NAMES", "Such as those of registers", () =>
                Add(Section.Names, _language.Sets, new NameSet { Name = FreeSet(), Names = [("A", 0), ("B", 1)] }, "name"), _language.Sets.Select(s => s.Name));
            Group(ref y, Section.Routines, "ROUTINES", "Code that is added to programs that need it", () =>
                Add(Section.Routines, _language.Routines, new Routine { Name = FreeRoutine(), Code = "" }, "name"), _language.Routines.Select(r => r.Name));
            var length = y + _scrollLeft - area.Top + 12;
            _scrollLeft = Math.Clamp(_scrollLeft, 0, Math.Max(0, length - area.Height));
            Bar("scroll list", area, length, _scrollLeft, to => _scrollLeft = to);
        });
        _reveal = false;
        if (_canvas is not null) Rule(_canvas, LeftWidth, ToolbarHeight, LeftWidth, _size.Y - StatusHeight);
    }

    private string FreeSet() => new[] { "register", "condition", "port" }.Concat(Enumerable.Range(2, 99).Select(i => $"group{i}")).First(n => !_language.Sets.Exists(s => s.Name == n));
    private string FreeRoutine() => Enumerable.Range(1, 999).Select(i => $"routine{i}").First(n => !_language.Routines.Exists(r => r.Name == n));

    private void Row(ref float y, string id, string? icon, string text, bool chosen, bool wrong, Action run, string detail = "")
    {
        var row = SKRect.Create(6, y + 1, LeftWidth - 12, RowHeight - 2);
        if (chosen) Paint(row, AccentSoft, 3);
        else if (_held is null && row.Contains(_mouse.X, _mouse.Y) && _clip.Contains(_mouse.X, _mouse.Y)) Paint(row, Hover, 3);
        if (icon is not null)
        {
            Icon(icon, row.Left + 16, row.MidY, IconColor);
            Words(text, row.Left + 32, row.MidY + 5, Text);
        }
        else if (_canvas is not null)
        {
            var room = detail.Length == 0 ? 0 : _small.MeasureText(detail) + 6;
            Written(_canvas, text.Length == 0 ? "?" : text, row.Left + 12, row.MidY + 4, row.Right - 20 - room, _mono);
            Words(detail, row.Right - 20, row.MidY + 4, Low, _small, SKTextAlign.Right);
        }
        if (wrong) Paint(SKRect.Create(row.Right - 14, row.MidY - 4, 8, 8), Danger, 4);
        Put(new Spot(id, row, (_, _) => run()));
        y += RowHeight;
    }

    private void Group(ref float y, Section section, string title, string about, Action add, IEnumerable<string> items)
    {
        var header = SKRect.Create(0, y, LeftWidth, 26);
        Paint(header, PanelHeader);
        Words(title, 12, header.MidY + 4, Text, _bold);
        if (items.Any()) Words($"{items.Count()}", 20 + _bold.MeasureText(title), header.MidY + 4, Low, _small);
        Put(new Spot("", header, (_, _) => { }, about));
        Press($"add {section}", "", "plus", SKRect.Create(LeftWidth - 34, y + 1, 26, 24), add, "Add one");
        y += 28;
        var index = 0;
        foreach (var item in items)
        {
            var at = index++;
            var chosen = _section == section && _index == at;
            if (chosen && _reveal)
            {
                var (top, bottom) = (ToolbarHeight, _size.Y - StatusHeight);
                if (y < top) _scrollLeft -= top - y;
                else if (y + RowHeight > bottom) _scrollLeft += y + RowHeight - bottom + 20;
            }
            Row(ref y, $"choose {section} {at}", null, item, chosen, ProblemOf(ItemAt(section, at)) is not null, () => Choose(section, at), section == Section.Math ? DetailOf(item) : "");
        }
        y += 6;
    }

    // Calculations that look the same differ in what they are for.
    private static string DetailOf(string write) => HolesOf(write) switch
    {
        [.., { Kind: "number" }] => "a number",
        [.., { Kind: "memory" }] => "in RAM",
        [{ Kind: "variable" }] => "a variable",
        [.., { Kind: { Length: > 0 } kind }] when Pattern.Range(kind) is not null => kind.Replace("-", " to "),
        [{ Kind: { Length: > 0 } kind }, ..] when Pattern.Range(kind) is not null => kind.Replace("-", " to "),
        _ => "",
    };

    /// <summary>A scrollbar at the right of an area, if what is in it is longer.</summary>
    private void Bar(string id, SKRect area, float length, float at, Action<float> move)
    {
        if (length <= area.Height + 1 || area.Height < 40) return;
        var size = Math.Max(26, area.Height * area.Height / length);
        var thumb = SKRect.Create(area.Right - 9, area.Top + (area.Height - size) * at / (length - area.Height), 6, size);
        Paint(thumb, _held?.Id == id ? Accent : Rim.WithAlpha(150), 3);
        var grabbed = 0f;
        Put(new Spot(id, SKRect.Create(area.Right - 11, thumb.Top, 11, size), (point, _) => grabbed = point.Y - thumb.Top)
        {
            Dragged = point => move(Math.Clamp((point.Y - grabbed - area.Top) / (area.Height - size), 0, 1) * (length - area.Height)),
        });
    }

    // ---- trying it ------------------------------------------------------------------------

    /// <summary>Writes a few lines that use what is chosen, unless the user wrote something there.</summary>
    private void MakeExample()
    {
        var lines = new List<string>();
        var needed = new List<string>();
        var note = _language.Comment;
        string Filled(string write, bool command)
        {
            var holes = HolesOf(write);
            for (var i = holes.Count - 1; i >= 0; i--)
            {
                var kind = holes[i].Kind.Length > 0 ? holes[i].Kind : command ? "number" : "value";
                string value;
                if (_language.Sets.Find(s => s.Name.Equals(kind, StringComparison.OrdinalIgnoreCase)) is { } set) value = set.Names.ElementAtOrDefault(Math.Min(i, set.Names.Count - 1)).Name ?? "A";
                else if (Pattern.Range(kind) is var (from, to)) value = $"{Math.Clamp(5, from, to)}";
                else
                    value = kind switch
                    {
                        "relative" => "$", "signed" => "-1", "number" => "5", "size" => "4", "text" => "\"Hi\"",
                        "new" => $"new{(i == 0 ? "" : i)}", "name" => "place",
                        "memory" => "y", _ => "x",
                    };
                if (value is "x" or "y" && !needed.Contains(value)) needed.Insert(0, value);
                if (kind == "name" && !write.Contains("...") && !needed.Contains("place")) needed.Add("place");
                write = write[..holes[i].From] + value + write[holes[i].To..];
            }
            return write.Replace("{{", "{").Replace("}}", "}");
        }
        switch (Item)
        {
            case CommandRule command: lines.Add(Filled(command.Write, true)); break;
            case Asm.Rule rule when _section == Section.Statements:
                foreach (var part in Filled(rule.Write, false).Split("...")) lines.AddRange([part.Trim(), $"    {note} lines"]);
                lines.RemoveAt(lines.Count - 1);
                break;
            case Asm.Rule rule:
                // A calculation needs a statement around it.
                var show = _language.Statements.Find(s => !s.Write.Contains("...") && HolesOf(s.Write) is [{ Kind: "" or "value", From: > 0 }] && !s.Write.Contains('('))
                           ?? _language.Statements.Find(s => !s.Write.Contains("...") && HolesOf(s.Write) is [{ Kind: "variable" }, { Kind: "" or "value" }]);
                var sum = Filled(rule.Write, false);
                if (show is null) lines.Add($"{note} Make a statement that takes a calculation, to try this one");
                else
                {
                    var last = HolesOf(show.Write)[^1];
                    lines.Add(Filled(show.Write[..last.From], false) + sum + show.Write[last.To..]);
                }
                break;
            case Routine routine: lines.Add($".word {routine.Name}"); break;
        }
        if (Item is not null && _language.Comment.Length > 0)
            lines = [.. needed.Where(n => n != "place").Select(n => $".var {n}"), .. lines, .. needed.Contains("place") ? new[] { "place:" } : []];
        var text = string.Join('\n', lines);
        if (_focus?.Id != "try" && text != _try.Text) _try.Load(text);
        _triedRevision = -1;
        _scrollResult = 0;
    }

    private void LayRight()
    {
        var left = _size.X - RightWidth;
        var bottom = _size.Y - StatusHeight;
        Paint(new SKRect(left, ToolbarHeight, _size.X, bottom), Panel);
        var y = ToolbarHeight;
        Header(y, "TRY IT", "");
        _y = y + 26 + 8;
        var room = bottom - ToolbarHeight;
        var field = new Field("try", new SKRect(left + 10, _y, _size.X - 10, _y + (room > 560 ? 132 : 92)), () => _try.Text, text =>
        {
            _tried = true;
            _try.Load(text);
            _triedRevision = -1;
        }, Ink.Program, true, _mono, 18, null);
        LayField(field, "Write something in your language");
        y = field.Rect.Bottom + 8;

        // The codes at the bottom take what they need, and the result has the rest.
        var cell = Math.Clamp((room * 0.42f - 40) / 16, 8, 17.5f);
        var map = bottom - cell * 16 - 26 - 24;
        var problem = _result.Problems.FirstOrDefault();
        Header(y, "BECOMES", problem is null ? $"{_result.Program.Count} {(_result.Program.Count == 1 ? "byte" : "bytes")}" : "");
        y += 26;
        Clipped(new SKRect(left, y, _size.X, map), () =>
        {
            var at = y + 6 - _scrollResult;
            if (problem is not null)
            {
                foreach (var line in Wrapped(problem.Message, RightWidth - 28))
                {
                    Words(line, left + 14, at + 13, Danger);
                    at += 18;
                }
                at += 4;
            }
            var steps = _result.Steps.ToDictionary(s => s.Address);
            for (var address = 0; address < _result.Program.Count;)
            {
                var step = steps.GetValueOrDefault(address);
                var count = step?.Bytes.Length ?? 1;
                if (at > y - 20 && at < map)
                {
                    var own = step is not null && ReferenceEquals(step.Command, Item);
                    if (own) Paint(SKRect.Create(left + 6, at, RightWidth - 12, 18), AccentSoft, 3);
                    var number = _result.Program[address].Number;
                    Words($"{address / _language.AddressBytes:X2}", left + 14, at + 13, Low, _mono);
                    Words(string.Join(' ', _result.Program.Skip(address).Take(Math.Min(count, 4)).Select(b => $"{b.Byte:X2}")), left + 44, at + 13, number == 0 ? Low : Text, _mono);
                    Words(Shortened(step?.Text ?? _result.Program[address].Source, RightWidth - 138, _mono), left + 128, at + 13, number == 0 ? Low : CommandColor, _mono);
                }
                at += 18;
                address += Math.Max(1, count);
            }
            foreach (var variable in _result.Variables)
            {
                Words($"{variable.Address:X2}", left + 14, at + 13, Low, _mono);
                Words("RAM", left + 44, at + 13, Muted, _small);
                Words(variable.Size > 1 ? $"{variable.Name}, {variable.Size} places" : variable.Name, left + 128, at + 13, NameColor, _mono);
                at += 18;
            }
            var length = at + _scrollResult - y + 6;
            _scrollResult = Math.Clamp(_scrollResult, 0, Math.Max(0, length - (map - y)));
            Bar("scroll result", new SKRect(left, y, _size.X, map), length, _scrollResult, to => _scrollResult = to);
        });

        LayMap(left, map, cell);
        if (_canvas is not null) Rule(_canvas, left, ToolbarHeight, left, bottom);

        void Header(float top, string text, string more)
        {
            Paint(SKRect.Create(left, top, RightWidth, 26), PanelHeader);
            Words(text, left + 12, top + 17, Text, _bold);
            Words(more, _size.X - 12, top + 17, Muted, _small, SKTextAlign.Right);
        }
    }

    private IEnumerable<string> Wrapped(string text, float room)
    {
        var line = "";
        foreach (var word in text.Split(' '))
        {
            if (line.Length > 0 && _font.MeasureText($"{line} {word}") > room)
            {
                yield return line;
                line = word;
            }
            else line = line.Length == 0 ? word : $"{line} {word}";
        }
        yield return line;
    }

    /// <summary>Every first byte there can be, and which command has it.</summary>
    private void LayMap(float left, float top, float cell)
    {
        var taken = new int[256];
        Array.Fill(taken, -1);
        var twice = new bool[256];
        for (var c = 0; c < _language.Commands.Count; c++)
        {
            var bits = Plain(_language.Commands[c].Bits);
            var (mask, value) = (0, 0);
            for (var i = 0; i < 8; i++)
                if (bits[i] is '0' or '1') (mask, value) = (mask | 0x80 >> i, bits[i] == '1' ? value | 0x80 >> i : value);
            for (var code = 0; code < 256; code++)
                if ((code & mask) == value)
                {
                    twice[code] |= taken[code] >= 0;
                    taken[code] = c;
                }
        }
        Paint(SKRect.Create(left, top, RightWidth, 26), PanelHeader);
        Words("CODES", left + 12, top + 17, Text, _bold);
        Words($"{taken.Count(t => t < 0)} of 256 free", _size.X - 12, top + 17, Muted, _small, SKTextAlign.Right);

        var chosen = _section == Section.Commands ? _index : -1;
        var from = new Vector2(left + (RightWidth - cell * 16) / 2 + 6, top + 26 + 15);
        for (var i = 0; i < 16; i++)
        {
            Words($"{i:X}", from.X + (i + 0.5f) * cell, from.Y - 4, Low, _small, SKTextAlign.Center);
            Words($"{i:X}", from.X - 10, from.Y + (i + 0.5f) * cell + 4, Low, _small, SKTextAlign.Center);
        }
        for (var code = 0; code < 256; code++)
        {
            var (at, owner) = (code, taken[code]);
            var box = SKRect.Create(from.X + code % 16 * cell + 0.5f, from.Y + code / 16 * cell + 0.5f, cell - 1, cell - 1);
            // Colors alternate, so that the border between two commands shows.
            Paint(box, twice[code] ? Danger : owner < 0 ? Card : owner == chosen ? Accent : owner % 2 == 0 ? new SKColor(158, 193, 214) : new SKColor(190, 214, 228), 2);
            if (owner < 0) Outline(box, Edge, 2);
            if (_held is null && box.Contains(_mouse.X, _mouse.Y)) Outline(box, Text, 2, 1.5f);
            Put(new Spot($"code {code}", box, (_, _) =>
            {
                if (owner >= 0) Choose(Section.Commands, owner);
                else AddCommand(Convert.ToString(at, 2).PadLeft(8, '0'));
            }, owner < 0 ? $"{code:X2} is free. Click to make a command of it" : twice[code] ? $"{code:X2} means more than one command" : $"{code:X2}  ·  {Pattern.Show(_language.Commands[owner].Write, "...")}"));
        }
    }

    // ---- the bars -------------------------------------------------------------------------

    private void LayBars()
    {
        var (file, changed, canSave, message) = FileState();
        Paint(new SKRect(0, 0, _size.X, ToolbarHeight), Panel);
        if (_canvas is not null) Rule(_canvas, 0, ToolbarHeight, _size.X, ToolbarHeight);
        var x = 10f;
        void Tool(string id, string label, string icon, Action run, string tip, bool enabled = true, bool primary = false)
        {
            var width = LineIcons.Size + 6 + _font.MeasureText(label) + 20;
            Press(id, label, icon, SKRect.Create(x, 6, width, 28), run, tip, enabled, primary);
            x += width + 4;
        }
        void Close(string name, float from)
        {
            Words(name, (from + x - 4) / 2, 50, Muted, _bold, SKTextAlign.Center);
            if (_canvas is not null) Rule(_canvas, x + 4, 5, x + 4, ToolbarHeight - 5);
            x += 13;
        }
        var start = x;
        Tool("back", "Back to program", "back", Leave, "The language is in use as it is  ·  Esc", primary: true);
        Close("LANGUAGE", start);
        start = x;
        Tool("new", "New", "page", () => Choose(Section.Examples, 0), "Start from an example, or from nothing  ·  Ctrl+N");
        Tool("open", "Open", "folder", Open, "Open a language  ·  Ctrl+O");
        Tool("save", "Save", "disk", () => Save(false), "Save the language  ·  Ctrl+S, or Ctrl+Shift+S for another place", canSave);
        Close("FILE", start);
        start = x;
        Tool("undo", "Undo", "undo", Undo, "Ctrl+Z", _undo.Count > 0);
        Tool("redo", "Redo", "redo", Redo, "Ctrl+Y", _redo.Count > 0);
        Close("EDIT", start);
        var name = _language.Name.Length == 0 ? "New language" : _language.Name;
        Words(Shortened(name, 260, _heading), _size.X - 16, 25, Text, _heading, SKTextAlign.Right);
        Words((file.Length == 0 ? "no file yet" : file) + (changed ? "  •  not saved" : ""), _size.X - 16, 43, Muted, _small, SKTextAlign.Right);

        var status = new SKRect(0, _size.Y - StatusHeight, _size.X, _size.Y);
        Paint(status, Panel);
        if (_canvas is not null) Rule(_canvas, 0, status.Top, _size.X, status.Top);
        var baseline = status.Top + 18;
        if (_dialect.Problems is [var first, ..])
        {
            Icon("cross", 18, status.MidY, Danger);
            var more = _dialect.Problems.Count > 1 ? $"   ({_dialect.Problems.Count - 1} more)" : "";
            Words(Shortened(first.Text + more, _size.X * 0.7f, _font), 32, baseline, Danger);
            Put(new Spot("problem", new SKRect(0, status.Top, _size.X * 0.7f, status.Bottom), (_, _) => NextProblem(), "Go to the next mistake  ·  F8"));
        }
        else
        {
            Icon("check", 18, status.MidY, Good);
            Words($"{Counted(_language.Commands.Count, "command")}, {Counted(_language.Statements.Count, "statement")} and {Counted(_language.Math.Count, "calculation")}, and nothing wrong with them", 32, baseline, Good);
        }
        if (message.Length > 0) Words(Shortened(message, 400, _font), _size.X - 14, baseline, Text, align: SKTextAlign.Right);

        static string Counted(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
    }

    private void DrawTip(SKCanvas canvas)
    {
        if (_held is not null || _restedSince == long.MaxValue || Environment.TickCount64 - _restedSince < 500 || SpotAt(_mouse) is not { Tip.Length: > 0 } spot) return;
        var text = Shortened(spot.Tip, _size.X - 40, _small);
        var width = _small.MeasureText(text) + 16;
        var top = _mouse.Y + 48 > _size.Y ? _mouse.Y - 34 : _mouse.Y + 20;
        var box = SKRect.Create(Math.Clamp(_mouse.X - 10, 6, _size.X - width - 6), top, width, 24);
        Fill(canvas, box, Text, 3);
        Say(canvas, text, box.Left + 8, box.MidY + 4, Card, _small);
    }
}
