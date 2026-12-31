using System.Numerics;
using LogicSim.Asm;
using SkiaSharp;
using static LogicSim.Editor;

namespace LogicSim;

// The pages in the middle: one for each kind of thing a language is made of.
internal sealed partial class LanguageView
{
    private int _brush;          // what clicking a bit makes of it: 0 for a fixed one, or which hole it is for
    private char _painting;
    private bool _reveal;        // what is chosen is to be brought into view in the list
    private readonly Dictionary<(CommandRule, string), int[]> _lost = []; // the bits of holes that went away, in case they come back

    private float PageLeft => LeftWidth + 24;
    private float PageRight => _size.X - RightWidth - 24;

    private void LayPage()
    {
        var area = new SKRect(LeftWidth, ToolbarHeight, _size.X - RightWidth, _size.Y - StatusHeight);
        Clipped(area, () =>
        {
            Paint(area, Card);
            _y = area.Top + 18 - _scrollPage;
            switch (_section)
            {
                case Section.Settings: SettingsPage(); break;
                case Section.Examples: ExamplesPage(); break;
                case Section.MoreStatements or Section.MoreMath: MorePage(); break;
                default:
                    switch (Item)
                    {
                        case CommandRule command: CommandPage(command); break;
                        case Asm.Rule rule: RulePage(rule); break;
                        case NameSet set: NamesPage(set); break;
                        case Routine routine: RoutinePage(routine); break;
                    }
                    break;
            }
            var length = _y + _scrollPage - area.Top + 24;
            _scrollPage = Math.Clamp(_scrollPage, 0, Math.Max(0, length - area.Height));
            Bar("scroll page", area, length, _scrollPage, to => _scrollPage = to);
        });
    }

    // ---- pieces of a page -----------------------------------------------------------------

    private void Title(string title, string icon)
    {
        Icon(icon, PageLeft + 8, _y + 12, IconColor);
        Words(title, PageLeft + 26, _y + 17, Text, _heading);
        var x = PageRight;
        void Tool(string id, string icon, Action run, string tip, bool enabled = true) =>
            Press(id, "", icon, SKRect.Create(x -= 32, _y, 28, 26), run, tip, enabled);
        Tool("remove", "trash", Remove, "Remove it. Ctrl+Z brings it back");
        Tool("duplicate", "duplicate", Duplicate, "Make another one like it");
        Tool("later", "later", () => Move(1), "Further down the list", _index + 1 < CountOf(_section));
        Tool("earlier", "earlier", () => Move(-1), _section is Section.Commands ? "Further up the list" : "Further up the list. Of two that fit, the first is taken", _index > 0);
        _y += 38;
        if (ProblemOf(Item) is not { } problem) return;
        var box = SKRect.Create(PageLeft, _y, PageRight - PageLeft, 30);
        Paint(box, new SKColor(253, 236, 236), 3);
        Icon("cross", box.Left + 16, box.MidY, Danger);
        Words(Shortened(problem, box.Width - 44, _font), box.Left + 32, box.MidY + 5, Danger);
        _y += 42;
    }

    private void Heading(string text, string more = "")
    {
        Words(text, PageLeft, _y + 10, Muted, _bold);
        if (more.Length > 0) Words(Shortened(more, PageRight - PageLeft - _bold.MeasureText(text) - 20, _small), PageLeft + _bold.MeasureText(text) + 12, _y + 10, Low, _small);
        _y += 18;
    }

    /// <summary>A row of small buttons that goes on below when it is full.</summary>
    private void Flow(IEnumerable<(string Id, string Label, SKColor? Color, bool Active, Action Run, string Tip)> chips, float left, float right, bool mono = false)
    {
        var (x, font) = (left, mono ? _mono : _font);
        foreach (var (id, label, color, active, run, tip) in chips)
        {
            var width = (label.Length == 0 ? 0 : Holed(label, font)) + (color is null ? 18 : 32);
            if (x + width > right && x > left) (x, _y) = (left, _y + 29);
            var rect = SKRect.Create(x, _y, width, 25);
            var over = _held is null && rect.Contains(_mouse.X, _mouse.Y);
            Paint(rect, active ? color ?? Accent : over ? Hover : Panel, 4);
            Outline(rect, active ? color ?? Accent : Edge, 4);
            var ink = active ? Card : Text;
            if (color is { } dot) Paint(SKRect.Create(x + 8, rect.MidY - 5, 10, 10), active ? Card : dot, 5);
            var at = x + (color is null ? 9 : 24);
            if (mono && _canvas is not null) Written(_canvas, label, at, rect.MidY + 4, 10_000, font, active ? Card : null);
            else Words(label, at, rect.MidY + 5, ink, font);
            Put(new Spot(id, rect, (_, _) => run(), tip));
            x += width + 6;
        }
        _y += 25;
    }

    private static float Holed(string write, SKFont font) => font.MeasureText(write.Contains('{') ? Pattern.Show(write, "...") : write);

    private void FieldBox(string id, float left, float right, Func<string> get, Action<string> set, Ink ink = Ink.Plain, int lines = 0, List<string>? holes = null,
        string placeholder = "", bool large = false)
    {
        var font = ink == Ink.Plain && !large ? _font : large ? _large : _code;
        var height = large ? 40 : lines == 0 ? 30 : 0;
        var row = lines == 0 ? height : 21f;
        if (lines > 0) height = (int)(Math.Max(lines, get().Count(c => c == '\n') + 1) * row + 14);
        var field = new Field(id, new SKRect(left, _y, right, _y + height), get, set, ink, lines > 0, font, row, holes);
        LayField(field, placeholder);
        _y += height;
    }

    private void About(Func<string> get, Action<string> set)
    {
        _y += 20;
        Heading("WHAT IT DOES", "Shown beside it in the assembler");
        FieldBox("about", PageLeft, PageRight, get, set, placeholder: "A = A + value");
    }

    // ---- holes ----------------------------------------------------------------------------

    private static readonly Dictionary<string, string> KindTips = new()
    {
        ["number"] = "A number that is known while the program is written",
        ["signed"] = "A number that can be below zero",
        ["relative"] = "A place in the program, given to the CPU as how far away it is",
        ["value"] = "Anything that can be worked out, such as x * 2 + 1",
        ["memory"] = "Anything, put in RAM first. Here stands the place where it is",
        ["variable"] = "A variable. Here stands its place in RAM",
        ["new"] = "Makes a new variable",
        ["size"] = "How many places the new variable takes",
        ["name"] = "A name, such as that of a function",
        ["text"] = "Something in quotes, for .text",
    };

    private IEnumerable<string> KindsFor(bool command) =>
        (command ? Pattern.CommandKinds : _section == Section.Math ? Pattern.RuleKinds.Where(k => k is not ("new" or "size")) : Pattern.RuleKinds).Concat(_language.Sets.Select(s => s.Name)).Distinct();

    /// <summary>Where each hole is in how something is written.</summary>
    private static List<(int From, int To, string Name, string Kind)> HolesOf(string write)
    {
        var holes = new List<(int, int, string, string)>();
        for (var at = 0; at < write.Length; at++)
        {
            if (write[at] != '{') continue;
            if (at + 1 < write.Length && write[at + 1] == '{')
            {
                at++;
                continue;
            }
            var close = write.IndexOf('}', at);
            if (close < 0) break;
            var inside = write[(at + 1)..close];
            var colon = inside.IndexOf(':');
            holes.Add((at, close + 1, (colon < 0 ? inside : inside[..colon]).Trim(), colon < 0 ? "" : inside[(colon + 1)..].Trim()));
            at = close;
        }
        return holes;
    }

    private static string WithHole(string write, int index, string name, string kind, string usual)
    {
        var hole = HolesOf(write)[index];
        return write[..hole.From] + (kind.Length == 0 || kind == usual ? $"{{{name}}}" : $"{{{name}:{kind}}}") + write[hole.To..];
    }

    private static string FreeName(string kind, List<string> taken)
    {
        var plain = kind switch { "number" or "signed" or "value" => "value", "relative" => "place", "memory" => "with", "variable" => "x", "new" => "x", "name" => "name", _ when Lexer.IsName(kind) => kind, _ => "value" };
        return taken.Contains(plain) ? Enumerable.Range(2, 99).Select(i => $"{plain}{i}").First(n => !taken.Contains(n)) : plain;
    }

    /// <summary>The buttons that put a hole where the caret is.</summary>
    private void HoleButtons(string write, bool command)
    {
        var usual = command ? "number" : "value";
        var taken = HolesOf(write).Select(h => h.Name).ToList();
        _y += 8;
        Flow(KindsFor(command).Select(kind =>
        {
            var name = FreeName(kind, taken);
            return ($"put {kind}", $"+ {Kind(kind)}", (SKColor?)null, false, (Action)(() => Put("write", kind == usual ? $"{{{name}}}" : $"{{{name}:{kind}}}")),
                KindTips.GetValueOrDefault(kind, $"One of {kind}"));
        }).Concat(command || _section == Section.Math ? [] : [("put block", "+ block of lines", null, false, () => Put("write", "... end"), "Lines that go in between, up to an end")]), PageLeft, PageRight);
    }

    private static string Kind(string kind) => kind switch
    {
        "signed" => "± number", "relative" => "distance", "value" => "calculation", "memory" => "calculation in RAM", "new" => "new variable", "size" => "size", _ => kind,
    };

    /// <summary>A line for each hole, with its name and what may go in it.</summary>
    private void HoleRows(string write, bool command, Action<string> set, Action<string, string>? renamed)
    {
        var holes = HolesOf(write);
        if (holes.Count == 0) return;
        _y += 14;
        for (var i = 0; i < holes.Count; i++)
        {
            var (_, _, name, kind) = holes[i];
            var (index, usual) = (i, command ? "number" : "value");
            var shown = kind.Length == 0 ? usual : kind;
            var top = _y;
            Paint(SKRect.Create(PageLeft, top, 5, 27), HoleColor(i), 2);
            FieldBox($"hole {i}", PageLeft + 12, PageLeft + 122, () => HolesOf(Written()) is var now && index < now.Count ? now[index].Name : "", text =>
            {
                var now = HolesOf(Written());
                if (index >= now.Count || !Lexer.IsName(text) || now.Exists(h => h.Name.Equals(text, StringComparison.OrdinalIgnoreCase) && h != now[index])) return;
                var before = now[index].Name;
                set(WithHole(Written(), index, text, now[index].Kind, usual));
                renamed?.Invoke(before, text);
            });
            _y = top + 2;
            var range = Pattern.Range(shown) is not null;
            void Kinds(string to) => Change("", () => set(WithHole(Written(), index, HolesOf(Written())[index].Name, to, usual)));
            Flow(KindsFor(command).Select(k => ($"kind {index} {k}", Kind(k), (SKColor?)HoleColor(index), k == shown, (Action)(() => Kinds(k)), KindTips.GetValueOrDefault(k, $"One of {k}")))
                .Append(($"kind {index} range", range ? $"from {shown.Replace("-", " to ")}" : "from ... to", HoleColor(index), range, () => Kinds("0-15"), "Only numbers from one to another. Change them above, as in {n:0-15}")),
                PageLeft + 132, PageRight);
            _y = Math.Max(_y, top + 30) + 8;
        }
        _y -= 6;

        // As it is now, and not as it was when this was drawn.
        string Written() => Item switch { CommandRule c => c.Write, Asm.Rule r => r.Write, _ => "" };
    }

    // ---- commands -------------------------------------------------------------------------

    private static string Grouped(string bits) => string.Join(' ', bits.Chunk(8).Select(b => new string(b)));

    private static string Plain(string bits)
    {
        bits = string.Concat(bits.Where(b => !char.IsWhiteSpace(b))).ToLowerInvariant();
        return bits.PadRight(Math.Max(8, (bits.Length + 7) / 8 * 8), '0');
    }

    /// <summary>Changes how a command is written. Its bits go along: each hole keeps those it had, and a new one is given some.</summary>
    private void SetWrite(CommandRule command, string write)
    {
        var (before, now) = (HolesOf(command.Write), HolesOf(write));
        command.Write = write;
        if (before.Count == now.Count) return;
        var old = Plain(command.Bits);
        var bits = string.Concat(old.Select(b => b is '0' or '1' ? b : '0')).ToList();
        for (var i = 0; i < before.Count; i++)
            _lost[(command, before[i].Name)] = [.. Enumerable.Range(0, old.Length).Where(b => old[b] == 'a' + i)];
        for (var i = 0; i < now.Count; i++)
        {
            var letter = (char)('a' + i);
            int[] places;
            if (_lost.TryGetValue((command, now[i].Name), out var had) && had.Length > 0 && had.All(p => p < bits.Count && bits[p] == '0')) places = had;
            else if (_language.Sets.Find(s => s.Name.Equals(now[i].Kind, StringComparison.OrdinalIgnoreCase)) is { } set)
            {
                // A register needs only a few bits: the last that are free in the first byte.
                var need = Enumerable.Range(1, 8).First(n => n == 8 || set.Names.All(v => v.Value < 1 << n));
                var free = Enumerable.Range(0, 8).Where(p => bits[p] == '0').Reverse().Take(need).ToArray();
                places = free.Length == need ? free : [];
            }
            else
            {
                places = [.. Enumerable.Range(bits.Count, 8)];
                bits.AddRange(Enumerable.Repeat('0', 8));
            }
            foreach (var place in places) bits[place] = letter;
        }
        command.Bits = Grouped(new string([.. bits]));
    }

    private void CommandPage(CommandRule command)
    {
        Title("Command", "chip");
        Heading("HOW IT IS WRITTEN", "Words and signs as they are, and a {hole} for what changes");
        FieldBox("write", PageLeft, PageRight, () => command.Write, text => SetWrite(command, text), Ink.Pattern, placeholder: "ADD {value}", large: true);
        HoleButtons(command.Write, true);
        HoleRows(command.Write, true, text => SetWrite(command, text), null);

        var (bits, holes) = (Plain(command.Bits), HolesOf(command.Write));
        _y += 22;
        Heading("WHAT GOES INTO THE ROM", "Choose what a bit is for, then paint");
        _brush = Math.Min(_brush, holes.Count);
        Flow(holes.Select((h, i) => ($"brush {i + 1}", h.Name, (SKColor?)HoleColor(i), _brush == i + 1, (Action)(() => _brush = i + 1), $"The bits that hold {h.Name}"))
            .Prepend(("brush 0", "0 1  the command itself", CommandColor, _brush == 0, () => _brush = 0, "Always the same, so that the CPU knows the command by them")), PageLeft, PageRight);
        _y += 12;

        var cell = Math.Min(44, (PageRight - PageLeft - 150) / 8);
        for (var row = 0; row < bits.Length / 8; row++)
        {
            Words($"byte {row + 1}", PageLeft, _y + cell / 2 + 4, Muted, _small);
            var first = row * 8;
            for (var i = 0; i < 8; i++)
            {
                var at = first + i;
                var box = SKRect.Create(PageLeft + 44 + i * cell + (i > 3 ? 6 : 0), _y, cell - 4, cell - 4);
                var hole = bits[at] is '0' or '1' ? -1 : bits[at] - 'a';
                var color = hole < 0 ? CommandColor : hole < holes.Count ? HoleColor(hole) : Danger;
                var over = _held is null && box.Contains(_mouse.X, _mouse.Y);
                Paint(box, hole < 0 ? bits[at] == '1' ? color : Card : color.WithAlpha(40), 4);
                Outline(box, over ? _brush == 0 ? CommandColor : HoleColor(_brush - 1) : color.WithAlpha(150), 4, over ? 2 : 1);
                // In a hole's bit is which of the number's bits it holds, so that the order can be seen.
                Words(hole < 0 ? bits[at].ToString() : $"{BitOf(bits, at)}", box.MidX, box.MidY + 6, hole < 0 && bits[at] == '1' ? Card : color, hole < 0 ? _code : _mono, SKTextAlign.Center);
                Put(new Spot($"bit {at}", box, (_, _) =>
                {
                    var now = Plain(command.Bits)[at];
                    _painting = _brush == 0 ? now == '0' ? '1' : '0' : now == 'a' + _brush - 1 ? '0' : (char)('a' + _brush - 1);
                    Colour(command, at);
                }, hole < 0 ? "" : hole < holes.Count ? $"Bit {BitOf(bits, at)} of {holes[hole].Name}" : "") { Dragged = point => PaintAt(command, point) });
            }
            var whole = bits[first..(first + 8)];
            Words(whole.All(b => b is '0' or '1') ? $"{Convert.ToInt32(whole, 2):X2}" : whole.Take(4).All(b => b is '0' or '1') ? $"{Convert.ToInt32(whole[..4], 2):X}…" : "",
                PageLeft + 62 + 8 * cell, _y + cell / 2 + 3, Muted, _code);
            _y += cell + 2;
        }
        _y += 4;
        Flow([
            ("byte more", "+ byte", null, false, () => Change("", () => command.Bits = Grouped(bits + "00000000")), "A longer command"),
            .. bits.Length > 8 ? new[] { ("byte less", "− byte", (SKColor?)null, false, (Action)(() => Change("", () => command.Bits = Grouped(bits[..^8]))), "Leave out the last byte") } : [],
            ("free code", "Find a free code", null, false, () => Change("", () => command.Bits = FreeCode(command.Bits)), "Changes the fixed bits so that no other command has them"),
        ], PageLeft + 44, PageRight);

        var same = _language.Commands.FindIndex(c => c != command && Dialect.Overlap(c.Bits, command.Bits));
        if (same >= 0)
        {
            _y += 10;
            var other = _language.Commands[same];
            Icon("hint", PageLeft + 52, _y + 12, Warm);
            Words("Some of its codes also mean", PageLeft + 68, _y + 17, Warm);
            var left = PageLeft + 68 + _font.MeasureText("Some of its codes also mean") + 8;
            Flow([("overlap", Pattern.Show(other.Write, "..."), null, false, () => Choose(Section.Commands, same), "Go to the other one")], left, PageRight);
        }
        About(() => command.About, text => command.About = text);
    }

    private static readonly SKColor Warm = new(176, 108, 0);

    private int BitOf(string bits, int at)
    {
        var letter = bits[at];
        var bytes = Enumerable.Range(0, bits.Length).Where(i => bits[i] == letter).GroupBy(i => i / 8);
        if (!_language.LowFirst) bytes = bytes.Reverse();
        return bytes.SelectMany(b => b.Reverse()).ToList().IndexOf(at);
    }

    private void PaintAt(CommandRule command, Vector2 at)
    {
        if (_spots.Find(s => s.Id.StartsWith("bit ") && s.Rect.Contains(at.X, at.Y)) is { } spot) Colour(command, int.Parse(spot.Id[4..]));
    }

    private void Colour(CommandRule command, int at)
    {
        var bits = Plain(command.Bits).ToCharArray();
        if (at >= bits.Length || bits[at] == _painting) return;
        Change("paint", () =>
        {
            bits[at] = _painting;
            command.Bits = Grouped(new string(bits));
        });
    }

    // ---- statements and calculations ------------------------------------------------------

    private void RulePage(Asm.Rule rule)
    {
        var math = _section == Section.Math;
        Title(math ? "Calculation" : "Statement", math ? "math" : "code");
        Heading("HOW IT IS WRITTEN", math ? "A sign between two calculations, or a function" : "Words and signs as they are, and a {hole} for what changes");
        FieldBox("write", PageLeft, PageRight, () => rule.Write, text => rule.Write = text, Ink.Pattern, placeholder: math ? "{a} + {b:memory}" : "show {value}", large: true);
        HoleButtons(rule.Write, false);
        HoleRows(rule.Write, false, text => rule.Write = text, (from, to) => rule.Becomes = rule.Becomes.Replace($"{{{from}}}", $"{{{to}}}", StringComparison.OrdinalIgnoreCase));

        _y += 22;
        var holes = HolesOf(rule.Write).Select(h => h.Name).ToList();
        Heading("WHAT IT TURNS INTO", math ? "The answer must be where your CPU keeps what it works out" : "Commands, and other statements");
        var blocks = rule.Write.Split("...").Length - 1;
        FieldBox("becomes", PageLeft, PageRight, () => rule.Becomes, text => rule.Becomes = text, Ink.Template, 4, holes, "The lines that take its place");
        _y += 8;
        Flow(holes.Select((name, i) => ($"put {{{name}}}", name, (SKColor?)HoleColor(i), false, (Action)(() => Put("becomes", $"{{{name}}}")),
                "On its own line a calculation is worked out there; in a command it is the number, or the place in RAM"))
            .Concat(blocks == 0 ? [] : [("put ...", "... block", null, false, () => Put("becomes", "...", true), "The lines in between go here")])
            .Concat([
                ("put @", "@place:", null, false, () => Put("becomes", $"@{FreePlace(rule.Becomes)}:", true), "A place of its own to jump to"),
                .. PlacesIn(rule.Becomes).Select(p => ($"put {p}", p, (SKColor?)null, false, (Action)(() => Put("becomes", p)), "To jump there")),
            ]), PageLeft, PageRight);
        _y += 8;
        CommandChips("becomes");

        if (!math)
        {
            _y += 18;
            Tick("own", "Variables made in it are its own", "As in a function: the same name outside is another variable", rule.Own, () => rule.Own = !rule.Own);
        }
        else if (HolesOf(rule.Write) is [{ From: 0 }, ..] and { Count: > 1 })
        {
            _y += 18;
            Heading("WHAT GOES FIRST", "2 + 3 * 4 works out the higher number first");
            var top = _y;
            FieldBox("rank", PageLeft, PageLeft + 80, () => rule.Rank?.ToString() ?? "", text => rule.Rank = int.TryParse(text, out var rank) ? Math.Clamp(rank, 0, 200) : null, placeholder: "as usual");
            Words("or 10    and 20    == 60    < > 70    + − 90    * / 100", PageLeft + 94, top + 20, Low, _small);
        }
        About(() => rule.About, text => rule.About = text);
    }

    private static IEnumerable<string> PlacesIn(string becomes) =>
        becomes.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('@') && l.Contains(':')).Select(l => l[..l.IndexOf(':')]).Distinct();

    private static string FreePlace(string becomes) => new[] { "again", "done", "no", "place" }.Concat(Enumerable.Range(2, 99).Select(i => $"place{i}")).First(n => !becomes.Contains($"@{n}:"));

    private void CommandChips(string field)
    {
        if (_language.Commands.Count == 0) return;
        Heading("YOUR COMMANDS", "Click to put one in");
        Flow(_language.Commands.Select((c, i) => ($"put command {i}", c.Write, (SKColor?)null, false, (Action)(() => Put(field, Pattern.Show(c.Write, ""), true)), c.About)), PageLeft, PageRight, true);
    }

    private void Tick(string id, string label, string more, bool on, Action change)
    {
        var box = SKRect.Create(PageLeft, _y + 3, 18, 18);
        Paint(box, on ? Accent : Card, 3);
        Outline(box, on ? Accent : Rim, 3);
        if (on) Icon("check", box.MidX, box.MidY, Card);
        Words(label, PageLeft + 28, _y + 17, Text);
        Words(Shortened(more, PageRight - PageLeft - 44 - _font.MeasureText(label), _small), PageLeft + 40 + _font.MeasureText(label), _y + 17, Low, _small);
        Put(new Spot(id, SKRect.Create(PageLeft, _y, 28 + _font.MeasureText(label), 24), (_, _) => Change("", change)));
        _y += 26;
    }

    // ---- names, routines and settings -----------------------------------------------------

    private void NamesPage(NameSet set)
    {
        Title("Names", "library");
        Heading("WHAT THEY ARE", "The kind to choose for a hole");
        FieldBox("name", PageLeft, PageLeft + 240, () => set.Name, text =>
        {
            // A name that cannot be is not taken over, or the holes that ask for one would lose it on the way to the next.
            if (!Lexer.IsName(text) || _language.Sets.Exists(s => s != set && s.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) ||
                Pattern.CommandKinds.Contains(text) || Pattern.RuleKinds.Contains(text)) return;
            foreach (var command in _language.Commands) command.Write = command.Write.Replace($":{set.Name}}}", $":{text}}}");
            foreach (var rule in _language.Statements.Concat(_language.Math)) rule.Write = rule.Write.Replace($":{set.Name}}}", $":{text}}}");
            set.Name = text;
        }, placeholder: "register");
        _y += 22;
        Heading("NAMES AND THEIR NUMBERS", "The number is what goes into the bits");
        for (var i = 0; i < set.Names.Count; i++)
        {
            var (index, top) = (i, _y);
            FieldBox($"entry {i}", PageLeft, PageLeft + 130, () => set.Names.ElementAtOrDefault(index).Name ?? "", text => set.Names[index] = (text, set.Names[index].Value), Ink.Pattern);
            _y = top;
            Words("=", PageLeft + 146, _y + 20, Muted, _code, SKTextAlign.Center);
            FieldBox($"number {i}", PageLeft + 162, PageLeft + 232, () => $"{set.Names.ElementAtOrDefault(index).Value}", text =>
            {
                if (Lexer.Number(text) is <= 65535 and var value) set.Names[index] = (set.Names[index].Name, (int)value);
            });
            var bits = Math.Max(2, set.Names.Max(n => 32 - BitOperations.LeadingZeroCount((uint)Math.Max(0, n.Value))));
            for (var b = 0; b < Math.Min(bits, 8); b++)
            {
                var on = (set.Names[i].Value >> (Math.Min(bits, 8) - 1 - b) & 1) != 0;
                var box = SKRect.Create(PageLeft + 246 + b * 22, top + 5, 19, 20);
                Paint(box, on ? HoleColor(1) : Card, 3);
                Outline(box, HoleColor(1).WithAlpha(150), 3);
                Words(on ? "1" : "0", box.MidX, box.MidY + 4, on ? Card : HoleColor(1), _mono, SKTextAlign.Center);
            }
            Press($"forget {i}", "", "cross", SKRect.Create(PageLeft + 254 + Math.Min(bits, 8) * 22, top + 2, 26, 26), () => Change("", () => set.Names.RemoveAt(index)), "Remove this name");
            _y = top + 36;
        }
        Flow([("more name", "+ name", null, false, () =>
        {
            var name = Enumerable.Range(0, 999).Select(n => n < 26 ? ((char)('A' + n)).ToString() : $"R{n}").First(n => !set.Names.Exists(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase)));
            Change("", () => set.Names.Add((name, set.Names.Count == 0 ? 0 : set.Names.Max(n => n.Value) + 1)));
            _wanted = $"entry {set.Names.Count - 1}";
        }, "One more")], PageLeft, PageRight);
    }

    private void RoutinePage(Routine routine)
    {
        Title("Routine", "row");
        Heading("ITS NAME", "Whatever mentions it gets the routine added at the end of the program");
        FieldBox("name", PageLeft, PageLeft + 240, () => routine.Name, text => routine.Name = text, Ink.Pattern, placeholder: "multiply");
        _y += 22;
        Heading("ITS LINES", "It must find its own way back");
        FieldBox("code", PageLeft, PageRight, () => routine.Code, text => routine.Code = text, Ink.Template, 8, []);
        _y += 8;
        CommandChips("code");
        About(() => routine.About, text => routine.About = text);
    }

    private void SettingsPage()
    {
        Icon("properties", PageLeft + 8, _y + 12, IconColor);
        Words("Language", PageLeft + 26, _y + 17, Text, _heading);
        _y += 38;
        if (_dialect.Problems.Find(p => p.Item is null) is { } problem)
        {
            Words(Shortened(problem.Text, PageRight - PageLeft, _font), PageLeft, _y + 10, Danger);
            _y += 26;
        }
        Heading("ITS NAME");
        FieldBox("name", PageLeft, PageLeft + 300, () => _language.Name, text => _language.Name = text, placeholder: "My language");

        void Number(string id, string label, float left, Func<int> get, Action<int> set, int least, int most, string after = "")
        {
            var top = _y;
            Words(label, left, _y + 20, Text);
            FieldBox(id, left + 130, left + 200, () => $"{get()}", text =>
            {
                if (int.TryParse(text, out var value) && value >= least && value <= most) set(value);
            });
            if (after.Length > 0) Words(after, left + 208, top + 20, Low, _small);
        }
        void Choice(string label, float left, params (string Id, string Label, bool On, Action Set, string Tip)[] options)
        {
            Words(label, left, _y + 18, Text);
            Flow(options.Select(o => (o.Id, o.Label, (SKColor?)null, o.On, (Action)(() => Change("", o.Set)), o.Tip)), left + 130, PageRight);
        }

        _y += 24;
        Heading("THE CPU");
        Number("rom", "ROM", PageLeft, () => _language.RomSize, v => _language.RomSize = v, 1, 65536 * _language.AddressBytes, "bytes");
        _y += 8;
        Choice("At each address", PageLeft, [.. Language.AddressSizes.Select(b => ($"address {b}", b == 1 ? "1 byte" : $"{b} bytes", _language.AddressBytes == b, (Action)(() => _language.AddressBytes = b),
            b == 1 ? "The ROM is 8 bits wide" : $"The ROM is {8 * b} bits wide, and labels count its addresses"))]);
        _y += 8;
        Choice("Calculates with", PageLeft, [.. new[] { 4, 8, 16, 32 }.Select(b => ($"bits {b}", $"{b} bits", _language.WordBits == b, (Action)(() => _language.WordBits = b), "What is larger goes round"))]);
        _y += 8;
        Choice("Numbers", PageLeft, ("unsigned", "0 and up", !_language.Signed, () => _language.Signed = false, "8 bits are 0 to 255"),
            ("signed", "below 0 as well", _language.Signed, () => _language.Signed = true, "8 bits are -128 to 127"));
        _y += 8;
        Choice("Two bytes", PageLeft, ("high first", "high byte first", !_language.LowFirst, () => _language.LowFirst = false, "0x1234 becomes 12 34"),
            ("low first", "low byte first", _language.LowFirst, () => _language.LowFirst = true, "0x1234 becomes 34 12"));

        _y += 24;
        Heading("VARIABLES", "Where they go in RAM");
        var row = _y;
        Number("ram from", "First place", PageLeft, () => _language.RamFrom, v => _language.RamFrom = v, 0, 65535);
        _y = row;
        Number("ram to", "Last place", PageLeft + 220, () => _language.RamTo, v => _language.RamTo = v, 0, 65535);
        _y += 8;
        Number("ram step", "Each takes", PageLeft, () => _language.RamStep, v => _language.RamStep = v, 1, 8, _language.RamStep == 1 ? "place" : "places");
        _y += 10;
        Tick("must make", "Variables must be made first", "Otherwise giving one a value makes it", _language.MustMake, () => _language.MustMake = !_language.MustMake);
        _y += 10;
        Heading("KEEPING SOMETHING IN RAM", "What was just worked out goes to {address}");
        FieldBox("store", PageLeft, PageRight, () => _language.Store, text => _language.Store = text, Ink.Template, 1, ["address"], "STA {address}");

        _y += 24;
        Heading("HOW PROGRAMS LOOK");
        row = _y;
        Words("Comments start with", PageLeft, _y + 20, Text);
        FieldBox("comment", PageLeft + 130, PageLeft + 200, () => _language.Comment, text => _language.Comment = text, Ink.Pattern);
        _y = row;
        Words("Between statements", PageLeft + 220, _y + 20, Text);
        FieldBox("separator", PageLeft + 350, PageLeft + 420, () => _language.Separator, text => _language.Separator = text.Trim(), Ink.Pattern, placeholder: "none");

        _y += 24;
        Heading("IN FRONT OF EVERY PROGRAM");
        FieldBox("start", PageLeft, PageRight, () => _language.Start, text => _language.Start = text, Ink.Template, 2, []);
        _y += 16;
        Heading("BEHIND EVERY PROGRAM", "Such as a command to stop");
        FieldBox("end", PageLeft, PageRight, () => _language.End, text => _language.End = text, Ink.Template, 2, []);

        _y += 24;
        Heading("IN EVERY LANGUAGE", "Directives, which need no making");
        foreach (var (write, about) in Dialect.Directives)
        {
            Words(write, PageLeft, _y + 13, CommandColor, _mono);
            Words(Shortened(about, PageRight - PageLeft - 250, _small), PageLeft + 250, _y + 13, Muted, _small);
            _y += 20;
        }
    }

    // ---- where to start -------------------------------------------------------------------

    private void ExamplesPage()
    {
        Words("Start a language", PageLeft, _y + 17, Text, _heading);
        _y += 34;
        Words("Take one that works and change it to fit your CPU, or begin with nothing.", PageLeft, _y + 8, Muted);
        _y += 28;
        foreach (var (name, title, about) in AssemblerView.Examples)
        {
            var card = SKRect.Create(PageLeft, _y, PageRight - PageLeft, 74);
            var over = _held is null && card.Contains(_mouse.X, _mouse.Y);
            Paint(card, over ? Here : Panel, 5);
            Outline(card, over ? Accent : Edge, 5);
            Icon(name switch { "cpu" => "chip", "tiny" => "code", "registers" => "memory", _ => "page" }, card.Left + 28, card.MidY, IconColor);
            Words(title, card.Left + 56, card.Top + 31, Text, _heading);
            Words(Shortened(about, card.Width - 76, _font), card.Left + 56, card.Top + 53, Muted);
            Put(new Spot($"start {name}", card, (_, _) => Start(name)));
            _y += 86;
        }
    }

    private void MorePage()
    {
        var math = _section == Section.MoreMath;
        Words(math ? "Teach it to calculate" : "Teach it to say something", PageLeft, _y + 17, Text, _heading);
        _y += 34;
        Words("Pick what to add. Where your commands are known by name, it is filled in already.", PageLeft, _y + 8, Muted);
        _y += 26;
        var ideas = Ideas(math);
        const float gap = 10;
        var across = Math.Max(1, (int)((PageRight - PageLeft + gap) / ((math ? 150 : 230) + gap)));
        var width = (PageRight - PageLeft + gap) / across - gap;
        for (var i = 0; i < ideas.Count; i++)
        {
            var (rule, there) = ideas[i];
            var tile = SKRect.Create(PageLeft + i % across * (width + gap), _y + i / across * 66, width, 56);
            var over = _held is null && tile.Contains(_mouse.X, _mouse.Y);
            Paint(tile, over ? Here : there ? AccentSoft : Panel, 4);
            Outline(tile, over || there ? Accent : Edge, 4);
            if (_canvas is not null) Written(_canvas, rule.Write, tile.Left + 12, tile.Top + 23, tile.Right - 26, _mono);
            Words(Shortened(rule.About, width - 24, _small), tile.Left + 12, tile.Top + 43, Muted, _small);
            if (there) Icon("check", tile.Right - 14, tile.Top + 14, Accent);
            Put(new Spot($"idea {rule.Write}", tile, (_, _) => Take(rule, math), there ? "It is there already" : "Add it", !there));
        }
        _y += (ideas.Count + across - 1) / across * 66 + 10;
        Flow([("idea own", "+ one of my own", null, false, () => Take(new Asm.Rule { Write = math ? "{a} op {b:memory}" : "say {value}", Becomes = math ? "{a}" : "{value}" }, math), "Start with nothing")], PageLeft, PageRight);
    }

    private void Take(Asm.Rule rule, bool math) => Add(math ? Section.Math : Section.Statements, math ? _language.Math : _language.Statements, rule, null);

    /// <summary>What languages usually have, written with the commands of this one as far as they can be told by their names.</summary>
    private List<(Asm.Rule Rule, bool There)> Ideas(bool math)
    {
        var note = _language.Comment.Length == 0 ? ";" : _language.Comment;
        // The command of one of these names, with a number or with what is at a place in RAM.
        string Command(string names, string hole, bool memory, string missing)
        {
            var known = _language.Commands.Where(c => names.Split(' ').Contains(c.Write.Split(' ')[0], StringComparer.OrdinalIgnoreCase) && HolesOf(c.Write).Count == (hole.Length > 0 ? 1 : 0)).ToList();
            var fitting = known.FindAll(c => c.Write.Contains('[') || c.Write.Contains('(') || HolesOf(c.Write).Exists(h => h.Name.StartsWith("addr", StringComparison.OrdinalIgnoreCase)));
            var command = memory ? fitting.FirstOrDefault() : known.Except(fitting).FirstOrDefault();
            if (command is null) return $"{note} {missing}";
            return HolesOf(command.Write) is [var only] ? command.Write[..only.From] + hole + command.Write[only.To..] : command.Write;
        }
        string Zero(string to) => Command("JZ JPZ JE BZ BEQ BRZ", to, false, $"your command that goes to {to} if the answer is 0");
        string Goto(string to) => Command("JMP JP BRA BR GOTO JUMP J", to, false, $"your command that goes to {to}");
        var back = Command("RET RTS RETURN", "", false, "your command that goes back");
        string Call(string to) => Command("CALL JSR CAL", to, false, $"your command that calls {to}");
        var store = _language.Store.Length > 0 ? _language.Store : Command("ST STA STO STORE", "{address}", true, "your command that puts the answer at {address} in RAM");

        List<Asm.Rule> ideas;
        if (math)
        {
            ideas =
            [
                new() { Write = "{n:number}", About = "a number", Becomes = Command("LD LDI LDA MOV LI LOAD", "{n}", false, "your command that gets the number {n}") },
                new() { Write = "{x:variable}", About = "a variable", Becomes = Command("LDA LD LDM MOV LOAD", "{x}", true, "your command that gets what is at {x} in RAM") },
            ];
            foreach (var (sign, names, about) in new[]
            {
                ("+", "ADD ADDI ADI ADC", "adds"), ("-", "SUB SUBI SBI SBC", "takes away"), ("*", "MUL MULT", "multiplies"), ("/", "DIV", "divides"), ("%", "MOD REM", "what remains"),
                ("&", "AND ANDI", "and, for each bit"), ("|", "OR ORI ORA", "or, for each bit"), ("^", "XOR XORI EOR", "either, for each bit"), ("<<", "SHL SLL LSL", "moves bits up"), (">>", "SHR SRL LSR", "moves bits down"),
                ("==", "EQ SEQ CEQ", "1 if they are the same"), ("<", "LT SLT CLT", "1 if it is less"), (">", "GT SGT CGT", "1 if it is more"),
            })
            {
                ideas.Add(new Asm.Rule { Write = $"{{a}} {sign} {{b:number}}", About = $"{about}, a number", Becomes = "{a}\n" + Command(names, "{b}", false, "your command, with the number {b}") });
                ideas.Add(new Asm.Rule { Write = $"{{a}} {sign} {{b:memory}}", About = about, Becomes = "{a}\n" + Command(names, "{b}", true, "your command, with what is at {b} in RAM") });
            }
            ideas.Add(new Asm.Rule { Write = "{f:name}({a})", About = "a function with an answer", Becomes = "{a}\n" + Call("{f}") });
        }
        else
            ideas =
            [
                new() { Write = "{x:variable} = {value}", About = "gives a variable a value", Becomes = "{value}\n" + store.Replace("{address}", "{x}") },
                new() { Write = "show {value}", About = "shows a value", Becomes = "{value}\n" + Command("OUT PRINT PRT SHOW DSP", "", false, "your command that shows it") },
                new() { Write = "if {test} ... end", About = "only if it is so", Becomes = $"{{test}}\n{Zero("@no")}\n...\n@no:" },
                new() { Write = "if {test} ... else ... end", About = "one or the other", Becomes = $"{{test}}\n{Zero("@no")}\n...\n{Goto("@done")}\n@no:\n...\n@done:" },
                new() { Write = "while {test} ... end", About = "as long as it is so", Becomes = $"@again:\n{{test}}\n{Zero("@leave")}\n...\n{Goto("@again")}\n@leave:" },
                new() { Write = "repeat ... until {test}", About = "until it is so", Becomes = $"@again:\n...\n{{test}}\n{Zero("@again")}\n@leave:" },
                new() { Write = "forever ... end", About = "again and again", Becomes = $"@again:\n...\n{Goto("@again")}\n@leave:" },
                new() { Write = "break", About = "out of the loop around it", Becomes = Goto("@@leave") },
                new() { Write = "goto {place:name}", About = "goes on somewhere else", Becomes = Goto("{place}") },
                new() { Write = "function {f:name}() ... end", About = "a part with a name", Own = true, Becomes = $"{Goto("@over")}\n{{f}}:\n...\n{back}\n@over:" },
                new() { Write = "function {f:name}({a:new}) ... end", About = "one that is given a value", Own = true, Becomes = $"{Goto("@over")}\n{{f}}:\n{store.Replace("{address}", "{a}")}\n...\n{back}\n@over:" },
                new() { Write = "return {value}", About = "back, with a value", Becomes = "{value}\n" + back },
                new() { Write = "{f:name}()", About = "does a function", Becomes = Call("{f}") },
                new() { Write = "{f:name}({a})", About = "one that is given a value", Becomes = "{a}\n" + Call("{f}") },
                new() { Write = "array {x:new}[{n:size}]", About = "a row of variables", Becomes = "" },
                new() { Write = "text {what:text}", About = "letters in the ROM", Becomes = ".text {what}" },
            ];
        var there = (math ? _language.Math : _language.Statements).Select(r => Shape(r.Write)).ToHashSet();
        return [.. ideas.Select(i => (i, there.Contains(Shape(i.Write))))];

        // The names of the holes make no difference, but in a calculation what may go in them does.
        string Shape(string write)
        {
            var holes = HolesOf(write);
            for (var i = holes.Count - 1; i >= 0; i--)
                write = write[..holes[i].From] + (math ? holes[i].Kind is "number" || Pattern.Range(holes[i].Kind) is not null ? "#" : "_" : "_") + write[holes[i].To..];
            return string.Concat(write.Where(c => c != ' '));
        }
    }
}
