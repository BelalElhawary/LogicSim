using System.Numerics;
using System.Text.RegularExpressions;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

/// <summary>How the values on buses are written beside them.</summary>
public enum ValueDisplay { Decimal, Hex, Off }

// The signs a circuit is read by: which way a signal goes, what is on a bus, which pins are open and
// what a chip is for.
public sealed partial class Editor
{
    public ValueDisplay Values { get; private set; }

    private HashSet<(int Node, int Pin)> _used = []; // output pins that some wire starts from
    private (int Node, int Pin)? _followed;          // the signal shown from end to end, by its output pin

    private void NextValues() => Values = (ValueDisplay)(((int)Values + 1) % 3);

    // ---- wires ----------------------------------------------------------------------------

    /// <summary>A small head where a wire goes into a part, since signals only go one way.</summary>
    private void DrawArrow(SKCanvas canvas, ReadOnlySpan<Vector2> path, int width, SKColor color)
    {
        var (end, before) = (path[^1], path[^2]);
        var way = end - before;
        if (way.Length() < 14) return;
        way /= way.Length();
        var tip = end - way * (width == 1 ? PinRadius : 6);
        var back = tip - way * (width == 1 ? 8 : 10);
        var side = new Vector2(-way.Y, way.X) * (width == 1 ? 4 : 6.5f);
        using var head = Polygon((tip.X, tip.Y), (back.X + side.X, back.Y + side.Y), (back.X - side.X, back.Y - side.Y));
        _fill.Color = color;
        canvas.DrawPath(head, _fill);
    }

    /// <summary>Beads that run along a wire from where its signal comes from.</summary>
    private void DrawFlow(SKCanvas canvas, ReadOnlySpan<Vector2> path, int width, SKColor color)
    {
        const float apart = 18;
        var moved = Environment.TickCount64 % 100_000 * 0.04f % apart;
        using var beads = SKPathEffect.CreateDash([0.1f, apart], apart - moved);
        _stroke.PathEffect = beads;
        // On a thin line they stand out from it; in a bus they run inside.
        DrawLines(canvas, path, width is 4 or 64 ? Card : Mix(color, SKColors.Black, 0.25f), width == 1 ? 5.5f : width == 4 ? 2.8f : 3.6f);
        _stroke.PathEffect = null;
    }

    private string Written(ulong value, int width) => Values == ValueDisplay.Hex
        ? "x" + value.ToString($"X{Math.Max(1, width / 4)}") : value.ToString();

    /// <summary>What is on each bus, once for each signal, where there is room beside the parts.</summary>
    private void DrawValues(SKCanvas canvas, SKRect visible)
    {
        if (Values == ValueDisplay.Off || _zoom < 0.35f) return;
        // Far out they are drawn larger, so that they can still be read.
        var scale = Math.Clamp(0.8f / _zoom, 1, 1.6f);
        using var font = new SKFont(Mono, 11 * scale);
        var height = 15 * scale;
        var shown = new HashSet<(int, int)>();
        var taken = new List<SKRect>();
        if (Canvas.Nodes.Count <= 400)
            foreach (var node in Canvas.Nodes)
                taken.Add(SKRect.Create(node.X - 4, node.Y - 4, SizeOf(node).X + 8, SizeOf(node).Y + 8));

        foreach (var wire in Canvas.Wires)
        {
            var width = WidthOf(wire);
            if (width == 1 || shown.Contains((wire.From, wire.FromPin))) continue;
            // As wide as its largest value, so that it stays put while counting.
            var room = font.MeasureText(Written(Node.Highest(width), width)) + 8 * scale;
            var value = ReadWire(wire);
            var spot = PlaceFor(_router[wire].Points, room, height, taken, visible);
            // That is a lot of room for many bits; most of the time what is there now needs far less.
            if (spot is null && width > 16)
                spot = PlaceFor(_router[wire].Points, font.MeasureText(Written(value, width)) + 8 * scale, height, taken, visible);
            if (spot is not { } place) continue;

            shown.Add((wire.From, wire.FromPin));
            taken.Add(place);
            var color = ColorOf(wire, value != 0);
            _fill.Color = Card;
            canvas.DrawRoundRect(place, 3 * scale, 3 * scale, _fill);
            _stroke.Color = color;
            _stroke.StrokeWidth = 1.25f;
            canvas.DrawRoundRect(place, 3 * scale, 3 * scale, _stroke);
            DrawText(canvas, Written(value, width), new Vector2(place.MidX, place.MidY + 4 * scale),
                value == 0 ? Muted : Text, SKTextAlign.Center, font);
        }
    }

    // On a level stretch if there is one long enough, or else across an upright one.
    private static SKRect? PlaceFor(Vector2[] path, float width, float height, List<SKRect> taken, SKRect visible)
    {
        foreach (var level in new[] { true, false })
            for (var i = 1; i < path.Length; i++)
            {
                var (a, b) = (path[i - 1], path[i]);
                if (WireRouter.Level(a.Y, b.Y) != level || Vector2.Distance(a, b) < (level ? width + 26 : height + 20)) continue;
                foreach (var along in new[] { 0.5f, 0.3f, 0.7f })
                {
                    var middle = Vector2.Lerp(a, b, along);
                    var place = SKRect.Create(middle.X - width / 2, middle.Y - height / 2, width, height);
                    if (visible.Contains(place) && !taken.Exists(place.IntersectsWith)) return place;
                }
            }
        return null;
    }

    /// <summary>Which signal to show from end to end: the selected wire's, or that of what is pointed at.</summary>
    private (int, int)? SignalToFollow(PinRef? pin) =>
        _selectedWire is { } picked ? (picked.From, picked.FromPin)
        : _hovered is { } wire ? (wire.From, wire.FromPin)
        : pin is not { } end || _wireStart is not null ? null
        : end.IsOutput ? (end.Node, end.Pin)
        : WireInto(end.Node, end.Pin) is { } into ? (into.From, into.FromPin) : null;

    /// <summary>Rings around the pins that the wire in hand could go to.</summary>
    private void DrawOffers(SKCanvas canvas)
    {
        var end = _drag == Drag.End ? _movingEnd : null;
        if ((end ?? _wireStart) is not { } held) return;
        var wanted = end is null ? !held.IsOutput : held.IsOutput; // an end that is moved goes to its own kind of pin
        var pulse = 0.5f + 0.5f * MathF.Sin(Environment.TickCount64 % 1200 / 1200f * MathF.Tau);
        foreach (var node in Canvas.Nodes)
        {
            var pins = wanted ? PinsOf(node).Outputs : PinsOf(node).Inputs;
            for (var pin = 0; pin < pins.Count; pin++)
            {
                var there = new PinRef(node.Id, pin, wanted);
                if (there == held || !Fits(there, held)) continue;
                var at = PinPosition(node, pin, wanted);
                _fill.Color = Accent.WithAlpha((byte)(45 + 40 * pulse));
                canvas.DrawCircle(at.X, at.Y, 9 + 2 * pulse, _fill);
                _stroke.Color = Accent;
                _stroke.StrokeWidth = 1.5f;
                canvas.DrawCircle(at.X, at.Y, 9 + 2 * pulse, _stroke);
            }
        }
    }

    // ---- what a chip is for ---------------------------------------------------------------

    /// <summary>The sign for what a chip does, as far as its name tells; null if it does not.</summary>
    private static string? FunctionOf(string chip)
    {
        var name = Project.TitleOf(chip).ToLowerInvariant();
        bool Says(string words) => Regex.IsMatch(name, $@"(?<![a-z])({words})(?![a-z])", RegexOptions.CultureInvariant);

        return Says("not|and|or|nor|xor|xnor|nand") && Enum.TryParse<Symbol>(name, true, out _) ? "gate"
            : Says("mux|multiplexer|selector") ? "mux"
            : Says("encoder") ? "encoder"
            : Says("shift|shifter") ? "shift"
            : Says("decoder|demux|demultiplexer|7-seg") ? "decoder"
            : Says("rom|ram|memory|register|registers|latch|flip-flop|flipflop") ? "memory"
            : Says("counter|count") ? "counter"
            : Says("add|adder") ? "plus"
            : Says("sub|subtract|subtractor") ? "minus"
            : Says("multiply|multiplier") ? "times"
            : Says("divide|divider") ? "divide"
            : Says("compare|comparator|equal|equals") ? "equals"
            : Says("alu|math|arithmetic") ? "math"
            : Says("clock|oscillator") ? "wave"
            : Says("cpu|computer|processor") ? "chip"
            : null;
    }

    private readonly Dictionary<string, string?> _functions = []; // by chip name

    private string? KnownFunction(string chip)
    {
        if (!_functions.TryGetValue(chip, out var sign)) _functions[chip] = sign = FunctionOf(chip);
        return sign;
    }

    private void DrawFunction(SKCanvas canvas, string chip, Vector2 at, SKColor color, float scale = 1)
    {
        if (KnownFunction(chip) is not { } sign) return;
        if (sign == "gate")
        {
            var size = new Vector2(18, 13) * scale;
            DrawGate(canvas, SKRect.Create(at.X - size.X / 2 + scale, at.Y - size.Y / 2, size.X, size.Y),
                Enum.Parse<Symbol>(Project.TitleOf(chip), true), color, SKColors.Transparent, color, 2.4f);
            return;
        }
        canvas.Save();
        canvas.Translate(at.X, at.Y);
        canvas.Scale(scale);
        DrawGlyph(canvas, sign, Vector2.Zero, color);
        canvas.Restore();
    }

    /// <summary>The body of a chip seen from far away: only its name, as large as it fits, on its color.</summary>
    private void DrawChipFromAfar(SKCanvas canvas, string title, SKRect body)
    {
        // Two lines hold a long name at a larger size than one.
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var best = (Lines: new[] { title }, Size: 0f);
        for (var split = 0; split < words.Length; split++)
        {
            string[] lines = split == 0 ? [title] : [string.Join(' ', words[..split]), string.Join(' ', words[split..])];
            var widest = lines.Max(l => _bold.MeasureText(l)) / _bold.Size;
            var size = Math.Min((body.Width - 14) / widest, (body.Height - 6) / (lines.Length * 1.15f));
            if (size > best.Size) best = (lines, size);
        }
        var fitted = Math.Clamp(best.Size, 4, 15 / _zoom); // no larger on screen than it needs to be
        using var font = new SKFont(SansBold, fitted);
        var y = body.MidY - best.Lines.Length * fitted * 1.15f / 2 + fitted * 0.92f;
        foreach (var line in best.Lines)
        {
            DrawText(canvas, line, new Vector2(body.MidX, y), Text, SKTextAlign.Center, font);
            y += fitted * 1.15f;
        }
    }

    // ---- notes ----------------------------------------------------------------------------

    private const float NoteWidth = 180;
    private const int NoteLimit = 160;

    private static readonly SKColor[] NoteColors = [new(255, 236, 150), new(190, 226, 250), new(200, 236, 200), new(250, 208, 222)];

    private List<string> NoteLines(string text) => Wrapped(text.Length == 0 ? "Empty note" : text, NoteWidth - 20, _font);

    /// <summary>A text broken into lines that fit; a word too long for one is cut.</summary>
    private static List<string> Wrapped(string text, float width, SKFont font)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var rest = word;
            if (line.Length > 0 && font.MeasureText($"{line} {rest}") <= width)
            {
                line += " " + rest;
                continue;
            }
            if (line.Length > 0) lines.Add(line);
            while (rest.Length > 1 && font.MeasureText(rest) > width)
            {
                var fits = rest.Length;
                while (fits > 1 && font.MeasureText(rest[..fits]) > width) fits--;
                lines.Add(rest[..fits]);
                rest = rest[fits..];
            }
            line = rest;
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    private void DrawNote(SKCanvas canvas, Node node, SKRect rect, bool selected)
    {
        var color = NoteColors[(uint)node.Color % NoteColors.Length];
        using var sheet = Polygon((rect.Left, rect.Top), (rect.Right, rect.Top), (rect.Right, rect.Bottom - 10),
            (rect.Right - 10, rect.Bottom), (rect.Left, rect.Bottom));
        DrawShape(canvas, sheet, Mix(color, Card, 0.35f), Mix(color, Text, 0.3f), selected);
        using var fold = Polygon((rect.Right, rect.Bottom - 10), (rect.Right - 10, rect.Bottom), (rect.Right - 10, rect.Bottom - 10));
        _fill.Color = Mix(color, Text, 0.15f);
        canvas.DrawPath(fold, _fill);
        var y = rect.Top + 21;
        foreach (var line in NoteLines(node.Label))
        {
            DrawText(canvas, line, new Vector2(rect.Left + 10, y), node.Label.Length == 0 ? Muted : Text);
            y += 17;
        }
    }

    private void AskNote(Node node) => _dialog = new Dialog
    {
        Title = "What should the note say?", ConfirmText = "Write", HasText = true, Limit = NoteLimit, Text = node.Label,
        Placeholder = "Type anything",
        Submit = text =>
        {
            if (Canvas.Find(node.Id) is not { } note) return null;
            note.Label = text;
            Dirty = true;
            _chipChanged = true;
            return null;
        },
    };

    // ---- how to read it -------------------------------------------------------------------

    /// <summary>Shown in the side panel while nothing is selected: a sample of every sign, and what it means.</summary>
    private void DrawReadingGuide(SKCanvas canvas)
    {
        var left = _viewport.X - InspectorWidth + 12;
        var y = ToolbarHeight + 46;
        var bottom = _viewport.Y - StatusHeight - 8;

        void Heading(string text)
        {
            if (y < bottom) DrawText(canvas, text, new Vector2(left, y), Muted, font: _bold);
            y += 20;
        }
        void Sign(string text, Action<Vector2> draw)
        {
            if (y < bottom)
            {
                draw(new Vector2(left, y - 4));
                DrawText(canvas, text, new Vector2(left + 62, y), Text, font: _small);
            }
            y += 21;
        }
        void Sample(Vector2 at, int width, bool on)
        {
            Vector2[] path = [at + new Vector2(2, 0), at + new Vector2(48, 0)];
            DrawWire(canvas, path, width, WireColor(on), on);
            DrawArrow(canvas, path, width, WireColor(on));
        }

        Heading("READING A CIRCUIT");
        Sign("On, 1. Flows along the arrow", at => Sample(at, 1, true));
        Sign("Off, 0", at => Sample(at, 1, false));
        Sign("Pin with a wire", at => DrawPin(canvas, at + new Vector2(25, 0), 1, true, true));
        Sign("Open pin, nothing wired", at => DrawPin(canvas, at + new Vector2(25, 0), 1, false, false));
        Sign("Dot: joined. No dot: crossing", at =>
        {
            foreach (var (x, joined) in new[] { (12, true), (38, false) })
            {
                DrawLines(canvas, [at + new Vector2(x - 9, 0), at + new Vector2(x + 9, 0)], Ink, 1.5f);
                DrawLines(canvas, [at + new Vector2(x, joined ? 0 : -8), at + new Vector2(x, 8)], Ink, 1.5f);
                _fill.Color = Ink;
                if (joined) canvas.DrawCircle(at.X + x, at.Y, 3.5f, _fill);
            }
        });
        Sign("Same name: joined", at =>
        {
            var color = ChipColors[6];
            _fill.Color = Mix(color, Card, 0.6f);
            using var from = Polygon((at.X, at.Y - 6), (at.X + 15, at.Y - 6), (at.X + 21, at.Y), (at.X + 15, at.Y + 6), (at.X, at.Y + 6));
            using var to = Polygon((at.X + 29, at.Y - 6), (at.X + 50, at.Y - 6), (at.X + 50, at.Y + 6), (at.X + 29, at.Y + 6), (at.X + 35, at.Y));
            canvas.DrawPath(from, _fill);
            canvas.DrawPath(to, _fill);
            DrawText(canvas, "A", at + new Vector2(9, 4), Text, SKTextAlign.Center, _bold);
            DrawText(canvas, "A", at + new Vector2(42, 4), Text, SKTextAlign.Center, _bold);
        });
        y += 6;
        Heading("BITS ON A WIRE");
        foreach (var width in Node.Widths)
            Sign(width switch
            {
                1 => "1 bit, round pins",
                4 => "4 bits, square pins, 0 to 15",
                64 => "64 bits, 0 to 18 quintillion",
                _ => $"{width} bits, 0 to {Node.Highest(width)}",
            }, at => Sample(at, width, false));
        y += 6;
        Heading("GETTING AROUND");
        foreach (var (keys, text) in new[]
                 {
                     ("wheel", "Zoom"), ("right-drag", "Move the view"), ("drag", "Select parts"), ("right", "Menu"),
                     ("Ctrl+F", "Find a part"), ("F1", "Every shortcut"),
                 })
            Sign(text, at => DrawKeys(canvas, keys, at));
    }
}
