using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

// What an empty canvas shows: how a circuit is made, in three pictures, and a few to begin with.
public sealed partial class Editor
{
    private static readonly SKPoint StepSize = new(170, 128);

    private bool ShowsStarter => _view is null && !ShowingProjects && Canvas.Nodes.Count == 0 && _placing is null;

    private static readonly (string Id, string Name, Func<Circuit> Make)[] Examples =
    [
        ("lamp", "Light a lamp", Lamp),
        ("adder", "Add two bits", HalfAdder),
        ("latch", "Remember a bit", Latch),
        ("sum", "Add two numbers", Sum),
    ];

    private static Circuit Lamp()
    {
        var c = new Circuit();
        var a = c.Add(NodeKind.Input, 0, 0, label: "a");
        var b = c.Add(NodeKind.Input, 0, 80, label: "b");
        (a.Value, b.Value) = (1, 1);
        var and = c.Add(NodeKind.Chip, 170, 35, "gate:AND");
        var led = c.Add(NodeKind.Led, 320, 35);
        c.Connect(a.Id, 0, and.Id, 0);
        c.Connect(b.Id, 0, and.Id, 1);
        c.Connect(and.Id, 0, led.Id, 0);
        c.Add(NodeKind.Note, 140, -90, label: "Click a and b. The lamp is lit only while both are on.");
        return c;
    }

    private static Circuit HalfAdder()
    {
        var c = new Circuit();
        var a = c.Add(NodeKind.Input, 0, 0, label: "a");
        var b = c.Add(NodeKind.Input, 0, 100, label: "b");
        a.Value = 1;
        var xor = c.Add(NodeKind.Chip, 200, 0, "gate:XOR");
        var and = c.Add(NodeKind.Chip, 200, 100, "gate:AND");
        var sum = c.Add(NodeKind.Output, 340, 5, label: "sum");
        var carry = c.Add(NodeKind.Output, 340, 105, label: "carry");
        foreach (var gate in new[] { xor, and })
        {
            c.Connect(a.Id, 0, gate.Id, 0);
            c.Connect(b.Id, 0, gate.Id, 1);
        }
        c.Connect(xor.Id, 0, sum.Id, 0);
        c.Connect(and.Id, 0, carry.Id, 0);
        c.Add(NodeKind.Note, 170, -110, label: "Adds two bits. Press Enter to save it as a chip, and use that to build more.");
        return c;
    }

    private static Circuit Latch()
    {
        var c = new Circuit();
        var reset = c.Add(NodeKind.Input, 0, 0, label: "reset");
        var set = c.Add(NodeKind.Input, 0, 120, label: "set");
        reset.Value = 1; // with both off from the start, neither gate would ever win
        var top = c.Add(NodeKind.Chip, 200, 0, "gate:NOR");
        var bottom = c.Add(NodeKind.Chip, 200, 110, "gate:NOR");
        var q = c.Add(NodeKind.Output, 380, 5, label: "q");
        c.Connect(reset.Id, 0, top.Id, 0);
        c.Connect(bottom.Id, 0, top.Id, 1);
        c.Connect(top.Id, 0, bottom.Id, 0);
        c.Connect(set.Id, 0, bottom.Id, 1);
        c.Connect(top.Id, 0, q.Id, 0);
        c.Add(NodeKind.Note, 170, -110, label: "Switch reset off, then set on and off: q stays on. Reset clears it.");
        return c;
    }

    private static Circuit Sum()
    {
        var c = new Circuit();
        var a = c.Add(NodeKind.Input, 0, 0, label: "a", width: 4);
        var b = c.Add(NodeKind.Input, 0, 90, label: "b", width: 4);
        (a.Value, b.Value) = (5, 3);
        var add = c.Add(NodeKind.Chip, 190, 25, "ADD", width: 4);
        var number = c.Add(NodeKind.Number, 370, 20, width: 4);
        number.ShowDecimal = true;
        c.Connect(a.Id, 0, add.Id, 0);
        c.Connect(b.Id, 0, add.Id, 1);
        c.Connect(add.Id, 0, number.Id, 0);
        c.Add(NodeKind.Note, 160, -90, label: "Wires can carry several bits. Click single bits of a and b.");
        return c;
    }

    private void OpenExample(Circuit example)
    {
        Insert(example, Vector2.Zero);
        foreach (var node in SelectedNodes()) SnapNode(node);
        ClearSelection();
        ZoomToFit();
    }

    // Top left of the three pictures.
    private Vector2 StarterCorner() => new(
        (CanvasLeft + CanvasRight - 3 * StepSize.X - 40) / 2,
        Math.Max(ToolbarHeight + 60, (ToolbarHeight + _viewport.Y - StatusHeight) / 2 - 150));

    private void ArrangeStarter(Layout layout)
    {
        var corner = StarterCorner();
        var each = (3 * StepSize.X + 40 - 3 * 10) / 4;
        for (var i = 0; i < Examples.Length; i++)
        {
            var (id, name, make) = Examples[i];
            layout.Widgets.Add(new Widget(new Command("start." + id, name, () => OpenExample(make())),
                SKRect.Create(corner.X + i * (each + 10), corner.Y + StepSize.Y + 66, each, 32)));
        }
    }

    private void DrawStarter(SKCanvas canvas)
    {
        var corner = StarterCorner();
        var middle = (CanvasLeft + CanvasRight) / 2;
        DrawText(canvas, "Build a circuit", new Vector2(middle, corner.Y - 18), Text, SKTextAlign.Center);
        string[] steps = ["Pick a part, click to place it", "Drag from pin to pin", "Click an input to try it"];
        for (var i = 0; i < steps.Length; i++)
        {
            var card = SKRect.Create(corner.X + i * (StepSize.X + 20), corner.Y, StepSize.X, StepSize.Y);
            DrawFloat(canvas, card, 5);
            _fill.Color = Accent;
            canvas.DrawCircle(card.Left + 16, card.Top + 16, 9, _fill);
            DrawText(canvas, $"{i + 1}", new Vector2(card.Left + 16, card.Top + 20), SKColors.White, SKTextAlign.Center, _bold);
            DrawText(canvas, steps[i], new Vector2(card.MidX, card.Bottom - 12), Text, SKTextAlign.Center, _small);
            DrawStep(canvas, i, new Vector2(card.MidX, card.MidY - 2));
            if (i == 0) continue;
            using var next = Polygon((card.Left - 14, card.MidY - 5), (card.Left - 6, card.MidY), (card.Left - 14, card.MidY + 5));
            _fill.Color = Low;
            canvas.DrawPath(next, _fill);
        }
        DrawText(canvas, "or start from one of these", new Vector2(middle, corner.Y + StepSize.Y + 48), Muted, SKTextAlign.Center);
    }

    private void DrawStep(SKCanvas canvas, int step, Vector2 at)
    {
        // Slowly on and off, the last picture in step with its lamp.
        var on = step == 2 && Environment.TickCount64 / 900 % 2 == 0;
        var gate = SKRect.Create(at.X - 19, at.Y - 15, 44, 30);
        if (step == 0)
        {
            DrawGate(canvas, gate, Symbol.And, Ink, Card, Ink, 1);
            DrawPointer(canvas, new Vector2(at.X + 14, at.Y + 8));
            return;
        }
        var live = WireColor(on);
        var tag = SKRect.Create(at.X - 66, at.Y - 11, 34, 22);
        using (var shape = Shape(new Node { Kind = NodeKind.Input }, tag))
            DrawShape(canvas, shape, on ? InputColor : Card, InputColor, false);
        DrawText(canvas, on ? "1" : "0", new Vector2(tag.MidX - 4, tag.MidY + 4), on ? Card : Text, SKTextAlign.Center, _mono);
        var lamp = new Vector2(at.X + 50, at.Y);
        if (step == 1)
        {
            using var dash = SKPathEffect.CreateDash([5, 4], 0);
            _stroke.PathEffect = dash;
            DrawLines(canvas, [new(tag.Right, at.Y), new(lamp.X - 14, at.Y)], Accent, 2);
            _stroke.PathEffect = null;
        }
        else DrawLines(canvas, [new(tag.Right, at.Y), new(lamp.X - 12, at.Y)], live, on ? 2.5f : 1.5f);
        if (on)
        {
            _fill.Color = LedColors[0].WithAlpha(70);
            canvas.DrawCircle(lamp.X, lamp.Y, 18, _fill);
        }
        _fill.Color = on ? LedColors[0] : Mix(LedColors[0], Card, 0.75f);
        canvas.DrawCircle(lamp.X, lamp.Y, 11, _fill);
        DrawPin(canvas, new Vector2(tag.Right, at.Y), 1, on, true);
        DrawPin(canvas, new Vector2(lamp.X - 12, at.Y), 1, on, step == 2);
        DrawPointer(canvas, step == 1 ? new Vector2(lamp.X - 11, at.Y + 1) : new Vector2(tag.MidX, tag.MidY + 5));
    }

    private void DrawPointer(SKCanvas canvas, Vector2 at)
    {
        using var arrow = Polygon((at.X, at.Y), (at.X, at.Y + 15), (at.X + 4, at.Y + 11.5f), (at.X + 7, at.Y + 17),
            (at.X + 9.5f, at.Y + 16), (at.X + 6.8f, at.Y + 10.5f), (at.X + 11, at.Y + 10.5f));
        _fill.Color = Text;
        canvas.DrawPath(arrow, _fill);
        _stroke.Color = Card;
        _stroke.StrokeWidth = 1;
        canvas.DrawPath(arrow, _stroke);
    }
}
