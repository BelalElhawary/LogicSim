using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

public sealed partial class Editor
{
    private const float PointLength = 14; // the pointed end of Input and Output tags

    // The light look of Fusion: a pale drawing sheet, white chrome, grey rules and one blue.
    private static readonly SKColor Background = new(240, 242, 244);
    private static readonly SKColor GridMinor = new(226, 229, 233);
    private static readonly SKColor GridMajor = new(207, 212, 218);
    private static readonly SKColor GridAxis = new(160, 168, 178);
    private static readonly SKColor Crosshair = new(70, 80, 95, 100);
    internal static readonly SKColor Panel = new(250, 250, 251);
    internal static readonly SKColor PanelHeader = new(235, 236, 238);
    private static readonly SKColor Body = new(228, 231, 235);
    internal static readonly SKColor Edge = new(209, 212, 216);
    private static readonly SKColor Outline = new(120, 128, 140);
    internal static readonly SKColor Accent = new(6, 150, 215);
    internal static readonly SKColor AccentSoft = new(204, 233, 247);
    internal static readonly SKColor Hover = new(227, 233, 239);
    private static readonly SKColor Crossing = new(46, 150, 90);
    internal static readonly SKColor Low = new(148, 155, 166);
    internal static readonly SKColor Text = new(50, 54, 60);
    internal static readonly SKColor Muted = new(108, 115, 125);
    private static readonly SKColor Warning = new(176, 108, 0);
    internal static readonly SKColor Danger = new(197, 48, 48);
    internal static readonly SKColor Card = new(255, 255, 255);   // the body of a part
    internal static readonly SKColor Rim = new(150, 158, 170);    // and its border
    private static readonly SKColor Ink = new(84, 92, 104);      // gate symbols
    private static readonly SKColor Shade = new(30, 40, 60, 28); // the shadow parts cast

    private static readonly SKColor InputColor = new(13, 148, 136);
    private static readonly SKColor OutputColor = new(214, 62, 140);
    private static readonly SKColor NandColor = new(214, 140, 10);
    private static readonly SKColor BusPartColor = new(100, 116, 139);

    private static readonly SKColor[] ChipColors =
    [
        new(59, 130, 246), new(139, 92, 246), new(236, 72, 153), new(239, 68, 68),
        new(234, 120, 22), new(22, 163, 74), new(13, 148, 136), new(100, 116, 139),
    ];

    private static readonly SKColor[] LedColors =
    [
        new(248, 70, 70), new(74, 222, 128), new(70, 140, 255),
        new(250, 204, 21), new(251, 146, 60), new(240, 244, 255),
    ];
    // The kinds of LCD glass: green, blue and black, each with the color of what is on it.
    private static readonly (SKColor Glass, SKColor Ink)[] LcdColors =
    [
        (new(158, 190, 60), new(36, 52, 22)),
        (new(34, 84, 196), new(232, 242, 255)),
        (new(24, 27, 32), new(108, 224, 255)),
    ];
    private static readonly SKColor Glass = new(32, 36, 42);   // behind every display
    private static readonly SKColor Unlit = new(62, 56, 60);

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    internal static readonly SKTypeface Sans = Plex("IBMPlexSans-Regular.ttf");
    internal static readonly SKTypeface SansBold = Plex("IBMPlexSans-SemiBold.ttf");
    internal static readonly SKTypeface Mono = Plex("IBMPlexMono-Regular.ttf");

    private static SKTypeface Plex(string file)
    {
        using var stream = typeof(Editor).Assembly.GetManifestResourceStream(file)
                           ?? throw new InvalidOperationException($"The font {file} is missing.");
        return SKTypeface.FromStream(stream);
    }

    private readonly SKFont _font = new(Sans, 13);
    private readonly SKFont _small = new(Sans, 11);
    private readonly SKFont _bold = new(SansBold, 11);
    private readonly SKFont _mono = new(Mono, 12);
    private readonly SKFont _lcd = new(Mono, 18);

    // Color says only whether a signal is high. How many bits a wire carries shows in its shape.
    private static SKColor WireColor(bool on) => on ? new SKColor(22, 163, 74) : Low;

    private static SKColor ColorOf(Wire wire, bool on) =>
        wire.Color is not { } chosen ? WireColor(on)
        : on ? ChipColors[(uint)chosen % ChipColors.Length]
        : Mix(ChipColors[(uint)chosen % ChipColors.Length], Background, 0.55f);

    private static SKColor Mix(SKColor a, SKColor b, float amount) => new(
        (byte)(a.Red + (b.Red - a.Red) * amount),
        (byte)(a.Green + (b.Green - a.Green) * amount),
        (byte)(a.Blue + (b.Blue - a.Blue) * amount));

    private SKColor ChipColor(string chip) => ChipColors[(uint)Project.ColorOf(chip) % ChipColors.Length];

    public void Draw(SKCanvas canvas, float width, float height)
    {
        Resize(width, height);
        using var _ = Indexed();
        // A frame never waits long for wires to find their way; the rest of them follow in the next ones.
        if (!ShowingProjects) RouteWires(milliseconds: 8);
        _routed = true;
        try { DrawFrame(canvas); }
        finally { _routed = false; }
    }

    private readonly Writing _writing = new();
    private bool _unreadable; // so far out that writing on the parts is only specks, and slow ones

    private void DrawFrame(SKCanvas canvas)
    {
        LookUnderPointer();

        canvas.Clear(Background);
        canvas.Save();
        canvas.Translate(_pan.X, _pan.Y);
        canvas.Scale(_zoom);
        if (ShowingProjects) { } // the projects screen covers the window
        else
        {
            DrawGrid(canvas);
            var (from, to) = (ToWorld(Vector2.Zero), ToWorld(_viewport));
            var visible = new SKRect(from.X, from.Y, to.X, to.Y);
            _unreadable = _zoom < 0.3f;
            foreach (var note in Canvas.Nodes.Where(n => n.Kind == NodeKind.Note)) DrawNode(canvas, note);
            DrawWires(canvas, visible);
            DrawLabelLinks(canvas);
            visible.Inflate(80, 40); // names and glows reach a little outside their parts
            foreach (var node in Canvas.Nodes)
            {
                if (node.Kind == NodeKind.Note) continue; // drawn already, under the wires
                var size = SizeOf(node);
                if (visible.IntersectsWith(SKRect.Create(node.X, node.Y, size.X, size.Y))) DrawNode(canvas, node);
            }
            DrawValues(canvas, visible);
            _unreadable = false;
            DrawOverlays(canvas);
        }
        canvas.Restore();

        DrawInterface(canvas);
    }

    // ---- canvas ---------------------------------------------------------------------------

    private static float ThicknessOf(int width) => width switch { 1 => 2, 4 => 4.5f, 8 => 7, 16 => 9.5f, 32 => 10.5f, _ => 11.5f };

    /// <summary>
    /// One bit is a thin line and four a heavy one; eight is a double line and sixteen a triple. From there on
    /// it fills up: 32 has a heavy line in the middle, and of 64 only the two gaps are left.
    /// </summary>
    private void DrawWire(SKCanvas canvas, ReadOnlySpan<Vector2> path, int width, SKColor color, bool on)
    {
        // A line that is on is also heavier, for whoever cannot tell the colors apart.
        var thickness = width == 1 ? on ? 2.8f : 1.6f : ThicknessOf(width);
        using var line = LineOf(path);
        DrawLine(canvas, line, color, thickness);
        if (width < 8) return;
        DrawLine(canvas, line, Card, thickness - (width switch { 8 => 4, 64 => 3, _ => 3.5f }));
        if (width >= 16) DrawLine(canvas, line, color, width switch { 16 => 2, 32 => 4, _ => 6 });
    }

    /// <summary>The stroke across a bus, with its number of bits, halfway along its longest stretch.</summary>
    private void DrawBusMark(SKCanvas canvas, ReadOnlySpan<Vector2> path, int width, SKColor color)
    {
        var (from, to) = (path[0], path[0]);
        for (var i = 1; i < path.Length; i++)
            if (Vector2.DistanceSquared(path[i - 1], path[i]) > Vector2.DistanceSquared(from, to))
                (from, to) = (path[i - 1], path[i]);
        if (Vector2.Distance(from, to) < 30) return;

        var middle = (from + to) / 2;
        var upright = Math.Abs(to.Y - from.Y) > Math.Abs(to.X - from.X);
        DrawLines(canvas, [middle + new Vector2(-4, 7), middle + new Vector2(4, -7)], color, 1.5f);
        DrawText(canvas, width.ToString(), middle + (upright ? new Vector2(10, -3) : new Vector2(3, -9)),
            Muted, SKTextAlign.Left, _small);
    }

    private void DrawLines(SKCanvas canvas, ReadOnlySpan<Vector2> points, SKColor color, float thickness)
    {
        using var line = LineOf(points);
        DrawLine(canvas, line, color, thickness);
    }

    private static SKPath LineOf(ReadOnlySpan<Vector2> points)
    {
        using var builder = new SKPathBuilder();
        builder.MoveTo(points[0].X, points[0].Y);
        foreach (var point in points[1..]) builder.LineTo(point.X, point.Y);
        return builder.Detach();
    }

    private void DrawLine(SKCanvas canvas, SKPath path, SKColor color, float thickness)
    {
        _stroke.Color = color;
        _stroke.StrokeWidth = thickness;
        canvas.DrawPath(path, _stroke);
    }

    private static SKPath Polygon(params ReadOnlySpan<(float X, float Y)> points)
    {
        using var builder = new SKPathBuilder();
        builder.MoveTo(points[0].X, points[0].Y);
        foreach (var (x, y) in points[1..]) builder.LineTo(x, y);
        builder.Close();
        return builder.Detach();
    }

    /// <summary>The outline that tells each kind of part apart.</summary>
    // How far a splitter or merger narrows towards the bus. With writing at its pins it cannot be by much.
    private static float Slant(Node node, float height) => node.Leg == 1 ? 0.3f * height : Math.Min(0.12f * height, 10);

    private static SKPath Shape(Node node, SKRect r)
    {
        var point = Math.Min(PointLength, r.Width / 3);
        switch (node.Kind)
        {
            case NodeKind.Input: // points the way its signal leaves
                return Polygon((r.Left, r.Top), (r.Right - point, r.Top), (r.Right, r.MidY),
                    (r.Right - point, r.Bottom), (r.Left, r.Bottom));
            case NodeKind.Output:
                return Polygon((r.Left, r.MidY), (r.Left + point, r.Top), (r.Right, r.Top),
                    (r.Right, r.Bottom), (r.Left + point, r.Bottom));
            case NodeKind.Split: // narrow where the bus is, wide where the bits are
                return Polygon((r.Left, r.Top + Slant(node, r.Height)), (r.Right, r.Top),
                    (r.Right, r.Bottom), (r.Left, r.Bottom - Slant(node, r.Height)));
            case NodeKind.Merge:
                return Polygon((r.Left, r.Top), (r.Right, r.Top + Slant(node, r.Height)),
                    (r.Right, r.Bottom - Slant(node, r.Height)), (r.Left, r.Bottom));
        }

        using var builder = new SKPathBuilder();
        var middle = r.Left + r.Width * 0.45f; // the D of a NAND gate
        var bulge = r.Right - 16; // room for the bubble and a short lead to the pin
        builder.MoveTo(r.Left, r.Top);
        builder.LineTo(middle, r.Top);
        builder.CubicTo(bulge + 3, r.Top, bulge + 3, r.Bottom, middle, r.Bottom);
        builder.LineTo(r.Left, r.Bottom);
        builder.Close();
        return builder.Detach();
    }

    /// <summary>A part's outline filled white, lifted off the sheet by a shadow.</summary>
    private void DrawShape(SKCanvas canvas, SKPath path, SKColor fill, SKColor edge, bool selected)
    {
        canvas.Save();
        canvas.Translate(0, 2);
        _fill.Color = Shade;
        canvas.DrawPath(path, _fill);
        canvas.Restore();

        _fill.Color = fill;
        canvas.DrawPath(path, _fill);
        _stroke.Color = selected ? Accent : edge;
        _stroke.StrokeWidth = selected ? 2 : 1.25f;
        canvas.DrawPath(path, _stroke);
    }

    private void DrawCard(SKCanvas canvas, SKRect rect, bool selected)
    {
        _fill.Color = Shade;
        canvas.DrawRoundRect(SKRect.Create(rect.Left, rect.Top + 2, rect.Width, rect.Height), 4, 4, _fill);
        _fill.Color = Card;
        canvas.DrawRoundRect(rect, 4, 4, _fill);
        _stroke.Color = selected ? Accent : Rim;
        _stroke.StrokeWidth = selected ? 2 : 1;
        canvas.DrawRoundRect(rect, 4, 4, _stroke);
    }

    private void DrawNode(SKCanvas canvas, Node node)
    {
        var size = SizeOf(node);
        var rect = SKRect.Create(node.X, node.Y, size.X, size.Y);
        var selected = _selected.Contains(node.Id);
        var center = new Vector2(rect.MidX, rect.MidY + 5);

        if (IsCustomChip(node)) DrawCustomChip(canvas, node, rect, selected);
        else if (node.Kind == NodeKind.Chip && Project.IsGate(node.Type))
        {
            var symbol = SymbolOf(node.Type);
            var edge = selected ? Accent : Ink;
            // Drawn a little short of the output pin, so that a bubble shows beside it as on the NAND.
            var body = new SKRect(rect.Left, rect.Top, rect.Right - 6, rect.Bottom);
            DrawGate(canvas, body, symbol, Ink, Card, edge, 0.8f);
            DrawLines(canvas, [new(body.Right, rect.MidY), new(rect.Right, rect.MidY)], Ink, 1.5f);
            if (symbol is Symbol.Not or Symbol.Nor or Symbol.Xnor)
            {
                var bubble = body.Right - 4 * body.Width / GateSize.X;
                _fill.Color = Card;
                canvas.DrawCircle(bubble, rect.MidY, 5, _fill);
                _stroke.Color = edge;
                _stroke.StrokeWidth = 1.5f;
                canvas.DrawCircle(bubble, rect.MidY, 5, _stroke);
            }
            var inside = symbol == Symbol.Not ? -12 : -8; // where the shape is widest
            DrawGateName(canvas, node, new Vector2(rect.MidX + inside, rect.MidY + 4));
        }
        else if (node.Kind == NodeKind.Chip)
        {
            using var path = Shape(node, rect);
            DrawShape(canvas, path, Card, Ink, selected);
            _stroke.Color = Ink;
            _stroke.StrokeWidth = 1.5f;
            canvas.DrawLine(rect.Right - 11, rect.MidY, rect.Right, rect.MidY, _stroke);
            _fill.Color = Card; // the bubble that makes it "not and"
            canvas.DrawCircle(rect.Right - 15, rect.MidY, 4, _fill);
            canvas.DrawCircle(rect.Right - 15, rect.MidY, 4, _stroke);
            DrawGateName(canvas, node, new Vector2(rect.MidX - 12, rect.MidY + 4));
        }
        else if (node.Kind is NodeKind.Split or NodeKind.Merge)
        {
            using var path = Shape(node, rect);
            DrawShape(canvas, path, Card, Rim, selected);
            _fill.Color = Ink;
            var (narrow, inset) = (node.Kind == NodeKind.Split ? rect.Left : rect.Right - 4, Slant(node, rect.Height));
            canvas.DrawRect(narrow, rect.Top + inset, 4, rect.Height - 2 * inset, _fill);
            if (node.Leg == 1) DrawText(canvas, node.Width.ToString(), center, Text, SKTextAlign.Center, _mono);
            else
            {
                // Which bits go through each pin, highest first as in a written number.
                var split = node.Kind == NodeKind.Split;
                DrawText(canvas, node.Width.ToString(), new Vector2(split ? rect.Left + 14 : rect.Right - 14, center.Y), Text, SKTextAlign.Center, _mono);
                for (var pin = 0; pin < node.Width / node.Leg; pin++)
                    DrawText(canvas, $"{(pin + 1) * node.Leg - 1}-{pin * node.Leg}", PinPosition(node, pin, split) + new Vector2(split ? -9 : 9, 4),
                        Muted, split ? SKTextAlign.Right : SKTextAlign.Left, _small);
            }
        }
        else if (node.Kind is NodeKind.Input or NodeKind.Output) DrawPinNode(canvas, node, rect, selected);
        else if (node.Kind == NodeKind.Note) DrawNote(canvas, node, rect, selected);
        else if (node.Kind == NodeKind.Constant) DrawConstant(canvas, node, rect, selected);
        else if (node.Kind == NodeKind.Label) DrawLabelNode(canvas, node, rect, selected);
        else DrawDevice(canvas, node, rect, selected);
        if (selected) DrawGrips(canvas, rect);

        var pins = PinsOf(node);
        for (var pin = 0; pin < pins.Inputs.Count && ShowsPin(node, false); pin++)
            DrawPin(canvas, PinPosition(node, pin, false), pins.Inputs[pin].Width, ReadInputPin(node.Id, pin) != 0,
                WireInto(node.Id, pin) is not null);
        for (var pin = 0; pin < pins.Outputs.Count && ShowsPin(node, true); pin++)
            DrawPin(canvas, PinPosition(node, pin, true), pins.Outputs[pin].Width,
                ReadSource(node.Id, pin, pins.Outputs[pin].Width) != 0, _used.Contains((node.Id, pin)));
    }

    // On a bus it is one gate for every bit.
    private void DrawGateName(SKCanvas canvas, Node node, Vector2 at)
    {
        var several = node.Width > 1;
        DrawText(canvas, Project.TitleOf(node.Type), at - new Vector2(0, several ? 5 : 0), Muted, SKTextAlign.Center, _small);
        if (several) DrawText(canvas, $"×{node.Width}", at + new Vector2(0, 7), Text, SKTextAlign.Center, _bold);
    }

    private void DrawCustomChip(SKCanvas canvas, Node node, SKRect rect, bool selected)
    {
        var color = ChipColor(node.Type);
        var afar = _zoom < 0.62f; // the names of the pins cannot be read, but that of the chip can if it is large
        DrawCard(canvas, rect, false);

        // A tinted title block with the chip's color along its top.
        canvas.Save();
        using (var round = new SKRoundRect(rect, 4, 4))
            canvas.ClipRoundRect(round, antialias: true);
        _fill.Color = Mix(color, Card, 0.86f);
        canvas.DrawRect(rect.Left, rect.Top, rect.Width, afar ? rect.Height : ChipHeader, _fill);
        _fill.Color = color;
        canvas.DrawRect(rect.Left, rect.Top, rect.Width, 3, _fill);
        canvas.Restore();

        _stroke.Color = selected ? Accent : Rim;
        _stroke.StrokeWidth = selected ? 2 : 1;
        canvas.DrawRoundRect(rect, 4, 4, _stroke);
        if (afar)
        {
            DrawChipFromAfar(canvas, ChipTitle(node), new SKRect(rect.Left, rect.Top + 3, rect.Right, rect.Bottom));
            return;
        }
        canvas.DrawLine(rect.Left, rect.Top + ChipHeader, rect.Right, rect.Top + ChipHeader, _stroke);
        DrawText(canvas, ChipTitle(node), new Vector2(rect.MidX, rect.Top + 15), Text, SKTextAlign.Center);

        var pins = PinsOf(node);
        for (var i = 0; i < pins.Inputs.Count; i++)
            DrawText(canvas, pins.Inputs[i].Name + (WireInto(node.Id, i) is null ? Fallback(pins.Inputs[i]) : ""),
                PinPosition(node, i, false) + new Vector2(9, 4), Text, SKTextAlign.Left, _small);
        for (var i = 0; i < pins.Outputs.Count; i++)
            DrawText(canvas, pins.Outputs[i].Name, PinPosition(node, i, true) + new Vector2(-9, 4), Text, SKTextAlign.Right, _small);

        // What it does, in the space the names leave free.
        float Widest(IReadOnlyList<PinInfo> side, bool inputs) => side.Select((p, i) => _small.MeasureText(
            p.Name + (inputs && WireInto(node.Id, i) is null ? Fallback(p) : ""))).DefaultIfEmpty().Max();
        var (from, to) = (rect.Left + 11 + Widest(pins.Inputs, true), rect.Right - 11 - Widest(pins.Outputs, false));
        if (to - from >= 18)
            DrawFunction(canvas, node.Type, new Vector2((from + to) / 2, (rect.Top + ChipHeader + rect.Bottom) / 2), Mix(color, Card, 0.25f));
    }

    private void DrawPinNode(SKCanvas canvas, Node node, SKRect rect, bool selected)
    {
        var kind = node.Kind == NodeKind.Input ? InputColor : OutputColor;
        var value = ValueOf(node);
        var lit = node.Width == 1 && value != 0;

        using var path = Shape(node, rect);
        DrawShape(canvas, path, lit ? kind : Card, kind, selected);

        var body = node.Kind == NodeKind.Output ? rect.MidX + PointLength / 2 : rect.MidX - PointLength / 2;
        if (node.Width > 1)
        {
            if (node.ShowsHex) DrawDigits(canvas, node, value, kind);
            for (var bit = 0; bit < node.Width && !node.ShowsHex; bit++)
            {
                var at = BitPosition(node, bit);
                var on = (value >> bit & 1) != 0;
                _fill.Color = on ? kind : Body;
                canvas.DrawRoundRect(SKRect.Create(at.X - CellWidth / 2 + 1, at.Y - 10, CellWidth - 2, 20), 2, 2, _fill);
                DrawText(canvas, on ? "1" : "0", at + new Vector2(0, 4), on ? SKColors.White : Text, SKTextAlign.Center, _mono);
                if (Gutter(node) > 0 && bit % BitsInARow == BitsInARow - 1)
                    DrawText(canvas, bit.ToString(), at + new Vector2(-CellWidth / 2 - 4, 4), Muted, SKTextAlign.Right, _small);
            }
        }
        else if (node.IsClock) DrawClockWave(canvas, new Vector2(body, rect.MidY), lit ? Card : kind);
        else DrawText(canvas, value.ToString(), new Vector2(body, rect.MidY + 5), lit ? Card : Text, SKTextAlign.Center, _mono);

        var label = node.Width == 1 ? node.Label : $"{node.Label} = {value}";
        DrawText(canvas, label, new Vector2(rect.MidX, rect.Top - 5), Muted, SKTextAlign.Center);
    }

    // ---- devices --------------------------------------------------------------------------

    private void DrawDevice(SKCanvas canvas, Node node, SKRect rect, bool selected)
    {
        DrawCard(canvas, rect, selected);

        switch (node.Kind)
        {
            case NodeKind.Led: DrawLed(canvas, node, rect); break;
            case NodeKind.Segments: DrawSegments(canvas, node, rect); break;
            case NodeKind.Number: DrawNumber(canvas, node, rect); break;
            case NodeKind.Matrix: DrawMatrix(canvas, node, rect); break;
            case NodeKind.Screen: DrawScreen(canvas, node, rect); break;
            case NodeKind.Lcd: DrawLcd(canvas, node, rect); break;
            case NodeKind.TextLcd: DrawTextLcd(canvas, node, rect); break;
            case NodeKind.RgbLcd: DrawRgbLcd(canvas, node, rect); break;
            case NodeKind.Buzzer: DrawBuzzer(canvas, node, rect); break;
            case NodeKind.Pad: DrawPad(canvas, node); break;
            case NodeKind.Keyboard: DrawKeyboard(canvas, node, rect); break;
            case NodeKind.Switch: DrawSwitch(canvas, node); break;
            case NodeKind.Button: DrawPushButton(canvas, node); break;
            case NodeKind.NumberPad: DrawNumberPad(canvas, node); break;
        }
    }

    private void DrawLed(SKCanvas canvas, Node node, SKRect rect)
    {
        var color = LedColors[(uint)node.Color % LedColors.Length];
        var on = ReadInputPin(node.Id, 0) != 0;
        if (on)
        {
            _fill.Color = color.WithAlpha(70); // glow
            canvas.DrawCircle(rect.MidX, rect.MidY, 27, _fill);
        }
        _fill.Color = on ? color : Mix(color, Card, 0.75f);
        canvas.DrawCircle(rect.MidX, rect.MidY, 15, _fill);
        _stroke.Color = Mix(color, Text, 0.3f);
        _stroke.StrokeWidth = 1;
        canvas.DrawCircle(rect.MidX, rect.MidY, 15, _stroke);
    }

    /// <summary>One digit; bits 0 to 6 are segments a to g.</summary>
    private void DrawDigit(SKCanvas canvas, float x, float y, float width, float height, int segments)
    {
        var t = width * 0.16f;
        var half = height / 2;
        SKRect[] bars =
        [
            SKRect.Create(x + t, y, width - 2 * t, t),                     // a, top
            SKRect.Create(x + width - t, y + t, t, half - 1.5f * t),       // b
            SKRect.Create(x + width - t, y + half + t / 2, t, half - 1.5f * t), // c
            SKRect.Create(x + t, y + height - t, width - 2 * t, t),        // d, bottom
            SKRect.Create(x, y + half + t / 2, t, half - 1.5f * t),        // e
            SKRect.Create(x, y + t, t, half - 1.5f * t),                   // f
            SKRect.Create(x + t, y + half - t / 2, width - 2 * t, t),      // g, middle
        ];
        for (var i = 0; i < bars.Length; i++)
        {
            _fill.Color = (segments >> i & 1) != 0 ? LedColors[0] : Unlit;
            canvas.DrawRoundRect(bars[i], t / 3, t / 3, _fill);
        }
    }

    private void DrawSegments(SKCanvas canvas, Node node, SKRect rect)
    {
        _fill.Color = Glass;
        canvas.DrawRoundRect(new SKRect(rect.Left + 28, rect.Top + 8, rect.Right - 8, rect.Bottom - 8), 4, 4, _fill);

        var segments = 0;
        for (var i = 0; i < 8; i++)
        {
            if (ReadInputPin(node.Id, i) != 0) segments |= 1 << i;
            DrawText(canvas, i < 7 ? ((char)('a' + i)).ToString() : ".", PinPosition(node, i, false) + new Vector2(10, 4),
                Muted, SKTextAlign.Left, _small);
        }
        DrawDigit(canvas, rect.Left + 38, rect.Top + 30, 42, 100, segments);
        _fill.Color = (segments & 0x80) != 0 ? LedColors[0] : Unlit;
        canvas.DrawCircle(rect.Right - 17, rect.Top + 126, 4, _fill);
    }

    private static readonly int[] Glyphs = // 0-9, A, b, C, d, E, F
        [0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F, 0x77, 0x7C, 0x39, 0x5E, 0x79, 0x71];

    private void DrawNumber(SKCanvas canvas, Node node, SKRect rect)
    {
        _fill.Color = Glass;
        canvas.DrawRoundRect(new SKRect(rect.Left + 8, rect.Top + 6, rect.Right - 8, rect.Bottom - 6), 4, 4, _fill);

        var value = ReadInputPin(node.Id, 0);
        var radix = node.ShowDecimal ? 10UL : 16UL;
        for (var i = Digits(node) - 1; i >= 0; i--)
        {
            DrawDigit(canvas, rect.Left + 16 + i * DigitWidth, rect.Top + 12, 18, 32, Glyphs[value % radix]);
            value /= radix;
        }
    }

    private void DrawMatrix(SKCanvas canvas, Node node, SKRect rect)
    {
        for (var row = 0; row < 8; row++)
        {
            var bits = ReadInputPin(node.Id, row);
            var y = PinPosition(node, row, false).Y; // each row of dots sits level with its pin
            for (var column = 0; column < 8; column++)
            {
                _fill.Color = (bits >> column & 1) != 0 ? LedColors[0] : Unlit;
                canvas.DrawCircle(rect.Left + 18 + column * 19, y, 7.5f, _fill);
            }
        }
    }

    private void DrawScreen(SKCanvas canvas, Node node, SKRect rect)
    {
        const float size = PixelScreen.Size * ScreenCell;
        var glass = SKRect.Create(rect.Left + 44, rect.Top + 8, size, size);
        _fill.Color = Glass;
        canvas.DrawRect(glass, _fill);

        if (_devices.GetValueOrDefault(node.Id) is PixelScreen screen)
        {
            _fill.Color = LedColors[1];
            for (var y = 0; y < PixelScreen.Size; y++)
            for (var x = 0; x < PixelScreen.Size; x++)
                if (screen[x, y])
                    canvas.DrawRect(glass.Left + x * ScreenCell + 0.5f, glass.Top + y * ScreenCell + 0.5f,
                        ScreenCell - 1, ScreenCell - 1, _fill);
        }

        DrawPinNames(canvas, node);
    }

    private void DrawLcd(SKCanvas canvas, Node node, SKRect rect)
    {
        var (across, down) = PixelLcd.SizeAt(node.Size);
        var cell = DotSize(across);
        var (back, ink) = LcdColors[(uint)node.Color % LcdColors.Length];
        var glass = SKRect.Create(rect.Left + 44, rect.MidY - down * cell / 2, across * cell, down * cell);
        _fill.Color = back;
        canvas.DrawRect(glass, _fill);

        if (_devices.GetValueOrDefault(node.Id) is PixelLcd screen)
        {
            _fill.Color = ink;
            for (var y = 0; y < screen.Height; y++)
            for (var x = 0; x < screen.Width; x++)
                if (screen[x, y])
                    canvas.DrawRect(glass.Left + x * cell + 0.25f, glass.Top + y * cell + 0.25f, cell - 0.5f, cell - 0.5f, _fill);
        }
        DrawPinNames(canvas, node);
    }

    private void DrawRgbLcd(SKCanvas canvas, Node node, SKRect rect)
    {
        var (across, down) = PixelLcd.SizeAt(node.Size);
        var cell = DotSize(across);
        var glass = SKRect.Create(rect.Left + 44, rect.MidY - down * cell / 2, across * cell, down * cell);
        _fill.Color = SKColors.Black;
        canvas.DrawRect(glass, _fill);

        if (_devices.GetValueOrDefault(node.Id) is RgbLcd screen)
            for (var y = 0; y < screen.Height; y++)
            for (var x = 0; x < screen.Width; x++)
                if (screen[x, y] is var color and not 0)
                {
                    _fill.Color = new SKColor(0xFF000000 | (uint)color);
                    canvas.DrawRect(glass.Left + x * cell + 0.25f, glass.Top + y * cell + 0.25f, cell - 0.5f, cell - 0.5f, _fill);
                }
        DrawPinNames(canvas, node);
    }

    private void DrawTextLcd(SKCanvas canvas, Node node, SKRect rect)
    {
        var (columns, lines) = TextLcd.SizeAt(node.Size);
        var (back, ink) = LcdColors[(uint)node.Color % LcdColors.Length];
        var glass = SKRect.Create(rect.Left + 52, rect.MidY - lines * CharHeight / 2 - 6,
            columns * CharWidth + 8, lines * CharHeight + 12);
        _fill.Color = back;
        canvas.DrawRoundRect(glass, 3, 3, _fill);

        var screen = _devices.GetValueOrDefault(node.Id) as TextLcd;
        for (var row = 0; row < lines; row++)
        for (var column = 0; column < columns; column++)
        {
            var at = new Vector2(glass.Left + 4 + column * CharWidth, glass.Top + 6 + row * CharHeight);
            _fill.Color = ink.WithAlpha(22); // where each character goes
            canvas.DrawRect(at.X + 0.5f, at.Y + 1, CharWidth - 1, CharHeight - 2, _fill);
            if (screen?.Line(row)[column] is { } letter and not ' ')
                DrawText(canvas, letter.ToString(), at + new Vector2(CharWidth / 2, CharHeight - 5), ink,
                    SKTextAlign.Center, _lcd);
        }
        DrawPinNames(canvas, node);
    }

    private void DrawPinNames(SKCanvas canvas, Node node)
    {
        var pins = PinsOf(node).Inputs;
        for (var i = 0; i < pins.Count; i++)
            DrawText(canvas, pins[i].Name, PinPosition(node, i, false) + new Vector2(9, 4), Muted, SKTextAlign.Left, _small);
    }

    private void DrawBuzzer(SKCanvas canvas, Node node, SKRect rect)
    {
        var on = ReadInputPin(node.Id, 0) != 0 && !SoundOff;
        var color = on ? Warning : Outline;
        var at = new Vector2(rect.Left + 40, rect.MidY);

        using var speaker = Polygon((at.X - 10, at.Y - 6), (at.X - 2, at.Y - 6), (at.X + 8, at.Y - 14),
            (at.X + 8, at.Y + 14), (at.X - 2, at.Y + 6), (at.X - 10, at.Y + 6));
        _fill.Color = color;
        canvas.DrawPath(speaker, _fill);

        _stroke.Color = color;
        _stroke.StrokeWidth = 2;
        if (on)
            foreach (var radius in new[] { 8f, 15f })
                canvas.DrawArc(SKRect.Create(at.X + 12 - radius, at.Y - radius, radius * 2, radius * 2), -45, 90, false, _stroke);
    }

    private void DrawClockWave(SKCanvas canvas, Vector2 at, SKColor color)
    {
        using var builder = new SKPathBuilder();
        builder.MoveTo(at.X - 16, at.Y + 6);
        foreach (var (x, y) in new[] { (-8, 6), (-8, -6), (0, -6), (0, 6), (8, 6), (8, -6), (16, -6) })
            builder.LineTo(at.X + x, at.Y + y);
        using var path = builder.Detach();
        _stroke.Color = color;
        _stroke.StrokeWidth = 2;
        canvas.DrawPath(path, _stroke);
    }

    /// <summary>Single bits are round pins, buses are square ones. One without a wire is only a ring.</summary>
    private void DrawPin(SKCanvas canvas, Vector2 at, int width, bool on, bool wired)
    {
        void Pin(float size)
        {
            if (width == 1) canvas.DrawCircle(at.X, at.Y, size, _fill);
            else canvas.DrawRoundRect(SKRect.Create(at.X - size, at.Y - size, 2 * size, 2 * size), 1.5f, 1.5f, _fill);
        }
        var half = width == 1 ? PinRadius : 6;
        _fill.Color = Card;
        Pin(half);
        _fill.Color = WireColor(on);
        Pin(half - (wired ? 1.25f : 0.5f));
        if (wired) return;
        _fill.Color = Card;
        Pin(half - 2);
    }

    /// <summary>Selection box and the ghost of what is being placed, in world space.</summary>
    private void DrawOverlays(SKCanvas canvas)
    {
        DrawWireGrips(canvas);
        DrawOffers(canvas);
        DrawLooseWire(canvas);

        if (_drag == Drag.Box && _moved)
        {
            // Left to right takes what is wholly inside (solid); right to left takes all it touches (dashed).
            var a = ToWorld(_pressedAt);
            var b = ToWorld(_mouse);
            var crossing = b.X < a.X;
            var window = new SKRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
            var color = crossing ? Crossing : Accent;
            _fill.Color = color.WithAlpha(35);
            canvas.DrawRect(window, _fill);
            using var dash = SKPathEffect.CreateDash([6 / _zoom, 4 / _zoom], 0);
            _stroke.Color = color;
            _stroke.StrokeWidth = 1 / _zoom;
            _stroke.PathEffect = crossing ? dash : null;
            canvas.DrawRect(window, _stroke);
            _stroke.PathEffect = null;
        }
        if (_placing is null || !IsOnCanvas(_mouse)) return;

        // The part itself, faint, exactly where it would land.
        if (_ghost is null || _ghost.Value.Item != _placing) _ghost = (_placing, MakePart(_placing));
        var ghost = _ghost.Value.Part;
        PutAt(ghost, ToWorld(_mouse));
        using var faint = new SKPaint { Color = SKColors.White.WithAlpha(150) };
        canvas.SaveLayer(faint);
        DrawNode(canvas, ghost);
        canvas.Restore();
        _stroke.Color = Accent;
        _stroke.StrokeWidth = 1 / _zoom;
        canvas.DrawRect(SKRect.Create(ghost.X - 4, ghost.Y - 4, SizeOf(ghost).X + 8, SizeOf(ghost).Y + 8), _stroke);
    }

    private (string Item, Node Part)? _ghost; // what is being placed

    // ---- interface ------------------------------------------------------------------------

    private void DrawInterface(SKCanvas canvas)
    {
        var layout = Arrange();
        // Layers are drawn bottom up: panels, then whatever floats above them.
        var floating = (_menu is null ? 0 : 1) + (_dialog is null ? 0 : 1);
        var basePanels = layout.Panels.Count - floating;
        var overlayWidget = layout.Widgets.FindIndex(w => w.Command.Id.StartsWith("menu.") || w.Command.Id.StartsWith("dialog."));
        var baseWidgets = overlayWidget < 0 ? layout.Widgets.Count : overlayWidget;
        bool Floating(Label label) => floating > 0 && layout.Panels.Skip(basePanels).Any(p => p.Contains(label.At.X, label.At.Y));

        if (ShowingProjects)
        {
            DrawProjects(canvas, layout);
            DrawFloating();
            return;
        }
        if (ShowsStarter) DrawStarter(canvas);
        else DrawCrosshair(canvas);
        DrawBadges(canvas);
        var bottom = _viewport.Y - StatusHeight - 10;
        DrawHintStrip(canvas, bottom);
        DrawToast(canvas, bottom - (ShowHints ? 34 : 0));

        foreach (var panel in layout.Panels.Take(basePanels))
        {
            _fill.Color = Panel;
            canvas.DrawRect(panel, _fill);
            _stroke.Color = Edge;
            _stroke.StrokeWidth = 1;
            canvas.DrawRect(panel, _stroke);
        }

        foreach (var header in layout.Headers)
        {
            _fill.Color = PanelHeader;
            canvas.DrawRect(header, _fill);
        }
        _stroke.Color = Edge;
        _stroke.StrokeWidth = 1;
        foreach (var x in layout.Separators) canvas.DrawLine(x, 5, x, ToolbarHeight - 5, _stroke);

        foreach (var widget in layout.Widgets.Take(baseWidgets).Where(w => !w.Command.Id.StartsWith("peek."))) DrawWidget(canvas, widget);
        foreach (var label in layout.Labels.Where(l => !Floating(l))) DrawLabel(canvas, label);
        foreach (var (icon, at) in layout.Icons) DrawGlyph(canvas, icon, at, Mix(Accent, Text, 0.35f));
        DrawSearch(canvas);
        foreach (var widget in layout.Widgets.Where(w => w.Command.Id == "find.clear")) DrawWidget(canvas, widget);
        if (Properties().Rows.Count == 0) DrawReadingGuide(canvas);
        DrawPeek(canvas, layout);
        if (layout.Scrollbar is { } bar)
        {
            _fill.Color = PanelHeader;
            canvas.DrawRoundRect(bar.Track, 3, 3, _fill);
            _fill.Color = _drag == Drag.Scrollbar ? Accent : bar.Track.Contains(_mouse.X, _mouse.Y) ? Outline : Rim;
            canvas.DrawRoundRect(bar.Thumb, 3, 3, _fill);
        }
        DrawStatus(canvas);
        DrawTips(canvas, layout);
        DrawFloating();
        DrawHelp(canvas);

        // Menus and dialogs, over everything else.
        void DrawFloating()
        {
            if (_dialog is not null)
            {
                _fill.Color = new SKColor(40, 45, 55, 90);
                canvas.DrawRect(0, 0, _viewport.X, _viewport.Y, _fill);
            }
            foreach (var panel in layout.Panels.Skip(basePanels))
            {
                _fill.Color = Panel;
                canvas.DrawRect(panel, _fill);
                _stroke.Color = Outline;
                _stroke.StrokeWidth = 1;
                canvas.DrawRect(panel, _stroke);
            }
            if (_dialog is { HasText: true } prompt)
                DrawField(canvas, prompt.Field, FieldRect(), prompt.Placeholder, prompt.Error.Length > 0 ? Danger : Accent, true);
            foreach (var widget in layout.Widgets.Skip(baseWidgets)) DrawWidget(canvas, widget);
            foreach (var label in layout.Labels.Where(Floating)) DrawLabel(canvas, label);
        }
    }

    private void DrawWidget(SKCanvas canvas, Widget widget)
    {
        var (command, rect) = widget;
        var hover = rect.Contains(_mouse.X, _mouse.Y);

        if (command.Style == Style.Swatch)
        {
            _fill.Color = command.Tint;
            canvas.DrawRoundRect(rect, 5, 5, _fill);
            if (command.Active || hover)
            {
                _stroke.Color = command.Active ? Text : Outline;
                _stroke.StrokeWidth = 2.5f;
                canvas.DrawRoundRect(rect, 5, 5, _stroke);
            }
            return;
        }

        var blue = command.Style == Style.Primary;
        var framed = command.Id.StartsWith("side.") || command.Id.StartsWith("menu.") || command.Id.StartsWith("dialog.ok") ||
                     command.Id.StartsWith("dialog.cancel") || command.Id.StartsWith("start.");
        var flat = command.Id.StartsWith("dialog.clear") || command.Style == Style.ListItem;

        // Toolbar and list entries are bare until pointed at; buttons in panels have a frame.
        SKColor? fill = blue ? Accent : command.Active ? AccentSoft : framed ? SKColors.White : null;
        if (hover && !command.Dimmed)
            fill = blue ? Mix(Accent, SKColors.Black, 0.12f) : command.Active ? AccentSoft : flat || !framed ? Hover : Mix(Hover, SKColors.White, 0.4f);
        if (fill is { } shade)
        {
            _fill.Color = command.Dimmed ? Mix(shade, Panel, 0.6f) : shade;
            canvas.DrawRoundRect(rect, 3, 3, _fill);
        }
        if (framed && !blue || command.Active && command.Style != Style.ListItem)
        {
            _stroke.Color = command.Active ? Accent : command.Style == Style.Danger ? Mix(Danger, Panel, 0.5f) : Edge;
            _stroke.StrokeWidth = 1;
            canvas.DrawRoundRect(rect, 3, 3, _stroke);
        }

        var ink = command.Dimmed ? Low : blue ? SKColors.White : command.Style == Style.Danger ? Danger : Text;
        if (command.Style == Style.ListItem)
        {
            DrawIcon(canvas, command.Id["list.".Length..], new Vector2(rect.Left + 18, rect.MidY));
            DrawText(canvas, Shortened(command.Text, rect.Width - 38), new Vector2(rect.Left + 34, rect.MidY + 5), ink);
            return;
        }

        var middle = new Vector2(rect.MidX, rect.MidY);
        if (command.Gate is { } gate)
        {
            DrawGate(canvas, SKRect.Create(middle.X - 12, middle.Y - 9, 27, 18), SymbolOf(gate), Ink, Card, Ink);
            return;
        }
        if (IconFor(command.Id) is not { } icon)
        {
            DrawText(canvas, Shortened(command.Text, rect.Width - 4), middle + new Vector2(0, 5), ink, SKTextAlign.Center);
            return;
        }
        var iconInk = command.Dimmed || blue || command.Style == Style.Danger ? ink : Mix(Accent, Text, 0.35f);
        if (command.Text.Length == 0)
        {
            DrawGlyph(canvas, icon, middle, iconInk);
            return;
        }
        var width = IconSize + 6 + _font.MeasureText(command.Text);
        var left = rect.MidX - width / 2;
        DrawGlyph(canvas, icon, new Vector2(left + IconSize / 2, rect.MidY), iconInk);
        DrawText(canvas, command.Text, new Vector2(left + IconSize + 6, rect.MidY + 5), ink);
    }

    /// <summary>A small version of the part's shape and color, for the list.</summary>
    private void DrawIcon(SKCanvas canvas, string item, Vector2 at)
    {
        var rect = SKRect.Create(at.X - 9, at.Y - 7, 18, 14);
        if (item.StartsWith('@'))
        {
            DrawDeviceIcon(canvas, item, at);
            return;
        }
        if (Project.IsGate(item))
        {
            DrawGate(canvas, rect, SymbolOf(item), NandColor, NandColor, NandColor);
            return;
        }
        var (kind, color) = item switch
        {
            "IN" => (NodeKind.Input, InputColor),
            "OUT" => (NodeKind.Output, OutputColor),
            "SPLIT" => (NodeKind.Split, BusPartColor),
            "MERGE" => (NodeKind.Merge, BusPartColor),
            _ => (NodeKind.Chip, item == Chip.Nand.Name ? NandColor : ChipColor(item)),
        };
        _fill.Color = color;
        if (kind == NodeKind.Chip && item != Chip.Nand.Name) {
            // A tile in the chip's color, with the sign for what it does or else its first letter.
            canvas.DrawRoundRect(SKRect.Create(at.X - 10, at.Y - 8, 20, 16), 3, 3, _fill);
            if (KnownFunction(item) is not null) DrawFunction(canvas, item, at, SKColors.White, 0.75f);
            else DrawText(canvas, Project.TitleOf(item)[..1].ToUpperInvariant(), at + new Vector2(0, 4), SKColors.White, SKTextAlign.Center, _bold);
        }
        else if (kind == NodeKind.Chip)
        {
            using var gate = Shape(new Node { Kind = kind }, new SKRect(rect.Left, rect.Top, rect.Right + 12, rect.Bottom));
            canvas.DrawPath(gate, _fill);
            canvas.DrawCircle(rect.Right + 1, rect.MidY, 2.5f, _fill);
        }
        else
        {
            using var path = Shape(new Node { Kind = kind }, rect);
            canvas.DrawPath(path, _fill);
        }
    }

    private void DrawDeviceIcon(SKCanvas canvas, string item, Vector2 at)
    {
        _fill.Color = Glass;
        if (item is not ("@led" or "@buzzer" or "@decoders" or "@math" or "@memory" or "@gates" or "@pad" or "@keyboard" or "@controls" or "@switch" or "@button" or "@note" or "@constant" or "@label")) canvas.DrawRoundRect(SKRect.Create(at.X - 10, at.Y - 9, 20, 18), 3, 3, _fill);

        switch (item)
        {
            case "@gates":
                DrawGate(canvas, SKRect.Create(at.X - 9, at.Y - 7, 18, 14), Symbol.Or, Ink, Card, Ink);
                break;
            case "@memory": // rows of cells
                _fill.Color = Ink;
                for (var row = 0; row < 3; row++)
                    canvas.DrawRect(at.X - 8, at.Y - 7 + row * 5, 16, 3.5f, _fill);
                break;
            case "@constant":
                _stroke.Color = Ink;
                _stroke.StrokeWidth = 1.5f;
                canvas.DrawRect(at.X - 8, at.Y - 6, 16, 12, _stroke);
                DrawText(canvas, "1", at + new Vector2(0, 4), Text, SKTextAlign.Center, _bold);
                break;
            case "@label":
                _fill.Color = ChipColors[6];
                using (var flag = Polygon((at.X - 9, at.Y - 5), (at.X + 4, at.Y - 5), (at.X + 9, at.Y), (at.X + 4, at.Y + 5), (at.X - 9, at.Y + 5)))
                    canvas.DrawPath(flag, _fill);
                break;
            case "@math":
                DrawText(canvas, "±", at + new Vector2(0, 5), Text, SKTextAlign.Center);
                break;
            case "@decoders": // one line in, several out
                _stroke.Color = Text;
                _stroke.StrokeWidth = 1.5f;
                canvas.DrawLine(at.X - 8, at.Y, at.X - 1, at.Y, _stroke);
                for (var line = -1; line <= 1; line++)
                    canvas.DrawLine(at.X - 1, at.Y, at.X + 8, at.Y + line * 6, _stroke);
                break;
            case "@lcds" or "@lcd": // a few dots on green glass
                _fill.Color = LcdColors[0].Glass;
                canvas.DrawRect(at.X - 8, at.Y - 6, 16, 12, _fill);
                _fill.Color = LcdColors[0].Ink;
                for (var dot = 0; dot < 4; dot++)
                    canvas.DrawRect(at.X - 6 + dot * 3, at.Y + 1 - dot % 2 * 4, 3, 3, _fill);
                break;
            case "@rgblcd": // red, green and blue side by side
                for (var stripe = 0; stripe < 3; stripe++)
                {
                    _fill.Color = LedColors[stripe];
                    canvas.DrawRect(at.X - 8 + stripe * 5.4f, at.Y - 6, 5.2f, 12, _fill);
                }
                break;
            case "@textlcd":
                _fill.Color = LcdColors[1].Glass;
                canvas.DrawRect(at.X - 8, at.Y - 6, 16, 12, _fill);
                _fill.Color = LcdColors[1].Ink;
                canvas.DrawRect(at.X - 6, at.Y - 3, 12, 2, _fill);
                canvas.DrawRect(at.X - 6, at.Y + 2, 8, 2, _fill);
                break;
            case "@led":
                _fill.Color = LedColors[0];
                canvas.DrawCircle(at.X, at.Y, 7, _fill);
                break;
            case "@segments":
                DrawDigit(canvas, at.X - 4, at.Y - 7, 8, 14, Glyphs[8]);
                break;
            case "@number":
                DrawDigit(canvas, at.X - 7, at.Y - 6, 6, 12, Glyphs[4]);
                DrawDigit(canvas, at.X + 1, at.Y - 6, 6, 12, Glyphs[2]);
                break;
            case "@buzzer":
                _fill.Color = Warning;
                using (var speaker = Polygon((at.X - 8, at.Y - 4), (at.X - 3, at.Y - 4), (at.X + 4, at.Y - 9),
                           (at.X + 4, at.Y + 9), (at.X - 3, at.Y + 4), (at.X - 8, at.Y + 4)))
                    canvas.DrawPath(speaker, _fill);
                break;
            case "@note":
                _fill.Color = NoteColors[0];
                canvas.DrawRect(at.X - 8, at.Y - 8, 16, 16, _fill);
                _fill.Color = Ink;
                canvas.DrawRect(at.X - 5, at.Y - 4, 10, 1.5f, _fill);
                canvas.DrawRect(at.X - 5, at.Y, 10, 1.5f, _fill);
                canvas.DrawRect(at.X - 5, at.Y + 4, 6, 1.5f, _fill);
                break;
            case "@switch":
                _fill.Color = Accent;
                canvas.DrawRoundRect(SKRect.Create(at.X - 10, at.Y - 5, 20, 10), 5, 5, _fill);
                _fill.Color = Card;
                canvas.DrawCircle(at.X + 5, at.Y, 3.5f, _fill);
                break;
            case "@button":
                _fill.Color = Danger;
                canvas.DrawCircle(at.X, at.Y, 6, _fill);
                _stroke.Color = Ink;
                _stroke.StrokeWidth = 1.5f;
                canvas.DrawCircle(at.X, at.Y, 8.5f, _stroke);
                break;
            case "@controls":
            case "@pad":
                _fill.Color = Ink;
                canvas.DrawRect(at.X - 9, at.Y - 2.5f, 13, 5, _fill);
                canvas.DrawRect(at.X - 5, at.Y - 6.5f, 5, 13, _fill);
                canvas.DrawCircle(at.X + 8, at.Y, 2.5f, _fill);
                break;
            case "@keyboard":
                _fill.Color = Ink;
                for (var x = 0; x < 4; x++)
                for (var y = 0; y < 2; y++)
                    canvas.DrawRect(at.X - 10 + x * 5.3f, at.Y - 7 + y * 5, 4, 4, _fill);
                canvas.DrawRect(at.X - 6, at.Y + 3, 12, 4, _fill);
                break;
            default: // dot displays
                _fill.Color = item == "@matrix" ? LedColors[0] : LedColors[1];
                for (var x = -1; x <= 1; x++)
                for (var y = -1; y <= 1; y++)
                    canvas.DrawRect(at.X + x * 5 - 1.5f, at.Y + y * 5 - 1.5f, 3, 3, _fill);
                break;
        }
    }

    private void DrawLabel(SKCanvas canvas, Label label) =>
        DrawText(canvas, label.Text, label.At, label.Color, label.Centered ? SKTextAlign.Center : SKTextAlign.Left,
            label.Bold ? _bold : label.Mono ? _mono : label.Small ? _small : _font);

    private void DrawStatus(SKCanvas canvas)
    {
        var y = _viewport.Y - 8;
        var state = _runner.Paused ? "Paused" : $"{_runner.MeasuredTicksPerSecond:N0} ticks/s";
        DrawText(canvas, $"{Transistors:N0} transistors   |   {state}   |   {_session.Program.Instructions.Count:N0} instructions",
            new Vector2(12, y), Muted);
    }

    /// <summary>As much of a text as there is room for.</summary>
    private string Shortened(string text, float room)
    {
        if (_font.MeasureText(text) <= room) return text;
        var length = text.Length;
        while (length > 0 && _font.MeasureText(text[..length] + "…") > room) length--;
        return text[..length].TrimEnd() + "…";
    }

    private void DrawText(SKCanvas canvas, string text, Vector2 at, SKColor color,
        SKTextAlign align = SKTextAlign.Left, SKFont? font = null)
    {
        if (_unreadable) return;
        _fill.Color = color;
        _writing.Draw(canvas, text, at, align, font ?? _font, _fill);
    }
}
