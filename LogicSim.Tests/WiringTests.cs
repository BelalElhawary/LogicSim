using System.Numerics;
using LogicSim.Core;
using SkiaSharp;
using Xunit;

namespace LogicSim.Tests;

public sealed class WiringTests : IDisposable
{
    private readonly Editor _editor = new(new Project());

    public void Dispose() => _editor.Dispose();

    private Circuit Canvas => _editor.Project.Canvas;
    private Vector2 Out(Node node, int pin = 0) => _editor.PinPosition(node, pin, true);
    private Vector2 In(Node node, int pin = 0) => _editor.PinPosition(node, pin, false);
    private static Vector2[] BendsOf(Wire wire) => (wire.Bends ?? []).Select(b => new Vector2(b.X, b.Y)).ToArray();

    private void Click(Vector2 world, PointerButton button = PointerButton.Left, bool adding = false)
    {
        var at = _editor.ToScreen(world);
        _editor.MouseMove(at);
        _editor.MouseDown(at, button, adding);
        _editor.MouseUp(at, button);
    }

    private void Hold(Vector2 from, Vector2 to)
    {
        _editor.MouseMove(_editor.ToScreen(from));
        _editor.MouseDown(_editor.ToScreen(from), PointerButton.Left);
        _editor.MouseMove(_editor.ToScreen((from + to) / 2));
        _editor.MouseMove(_editor.ToScreen(to));
    }

    private void Drag(Vector2 from, Vector2 to)
    {
        Hold(from, to);
        _editor.MouseUp(_editor.ToScreen(to), PointerButton.Left);
    }

    private void Press(string button)
    {
        var at = _editor.ButtonPosition(button);
        _editor.MouseMove(at);
        _editor.MouseDown(at, PointerButton.Left);
        _editor.MouseUp(at, PointerButton.Left);
    }

    private Node Place(string item, float x, float y)
    {
        Press("list." + item);
        Click(new Vector2(x, y));
        return Canvas.Nodes[^1];
    }

    private Wire Join(Node from, Node to, int toPin = 0, int fromPin = 0)
    {
        Drag(Out(from, fromPin), In(to, toPin));
        return Canvas.Wires.Single(w => w.To == to.Id && w.ToPin == toPin);
    }

    private SKRect BoxOf(Node node)
    {
        var (left, right) = (node.X, node.X + 70);
        return new SKRect(left, node.Y, right, node.Y + 44); // a NAND
    }

    private static void AssertSquare(IReadOnlyList<Vector2> path)
    {
        for (var i = 1; i < path.Count; i++)
            Assert.True(WireRouter.Level(path[i].X, path[i - 1].X) || WireRouter.Level(path[i].Y, path[i - 1].Y),
                $"{path[i - 1]} to {path[i]} is slanted");
    }

    private static bool Crosses(IReadOnlyList<Vector2> path, SKRect box) => Enumerable.Range(1, path.Count - 1).Any(i =>
        Math.Max(path[i].X, path[i - 1].X) > box.Left && Math.Min(path[i].X, path[i - 1].X) < box.Right &&
        Math.Max(path[i].Y, path[i - 1].Y) > box.Top && Math.Min(path[i].Y, path[i - 1].Y) < box.Bottom);

    // ---- finding a way --------------------------------------------------------------------

    [Fact]
    public void AWireGoesAroundAPartInItsWayAndStraightAgainOnceItIsGone()
    {
        var a = Place("IN", 100, 200);
        var result = Place("OUT", 600, 200);
        var wire = Join(a, result);
        Assert.Equal([Out(a), In(result)], _editor.WirePath(wire));

        var nand = Place("NAND", 350, 200);
        var around = _editor.WirePath(wire);
        AssertSquare(around);
        Assert.False(Crosses(around, BoxOf(nand)));
        Assert.Equal((Out(a), In(result)), (around[0], around[^1]));
        Assert.Null(wire.Bends); // it is still free to find another way

        _editor.KeyDown(EditorKey.Delete); // the NAND, which is selected
        Assert.Equal([Out(a), In(result)], _editor.WirePath(wire));
    }

    [Fact]
    public void AWireGoingBackLeavesItsOwnPartsAlone()
    {
        var first = Place("NAND", 200, 200);
        var second = Place("NAND", 450, 200);
        Join(first, second);
        var back = Join(second, first, toPin: 1);

        var path = _editor.WirePath(back);
        AssertSquare(path);
        Assert.False(Crosses(path, BoxOf(first)));
        Assert.False(Crosses(path, BoxOf(second)));
    }

    [Fact]
    public void WiresOfDifferentSignalsDoNotShareALine()
    {
        var split = Place("SPLIT", 200, 150);
        var merge = Place("MERGE", 500, 290);
        var wires = Enumerable.Range(0, 8).Select(i => Join(split, merge, i, i)).ToArray();

        var turns = wires.Select(w => _editor.WirePath(w)).Select(p => p[1].X).ToArray();
        for (var i = 0; i < turns.Length; i++)
            for (var j = 0; j < i; j++)
                if (Math.Abs(turns[i] - turns[j]) < 4)
                    Assert.True(Math.Abs(i - j) * 20 >= 140, $"wires {j} and {i} run on top of each other");
    }

    [Fact]
    public void RandomCircuitsAreRoutedSquarelyFromPinToPin()
    {
        var random = new Random(7);
        var router = new WireRouter();
        for (var round = 0; round < 40; round++)
        {
            var parts = Enumerable.Range(0, 25).Select(i => (i, SKRect.Create(random.Next(120) * 10, random.Next(90) * 10,
                40 + random.Next(12) * 10, 40 + random.Next(12) * 10))).ToArray();
            var wires = Enumerable.Range(0, 30).Select(i =>
            {
                var (from, to) = (parts[random.Next(25)].Item2, parts[random.Next(25)].Item2);
                return new WireRouter.Request(new Wire(i, 0, i, 0), new(from.Right, from.MidY), new(to.Left, to.MidY), 2);
            }).ToArray();
            router.Update(parts, wires, ortho: true);
            foreach (var request in wires)
            {
                var path = router[request.Wire].Points;
                Assert.Equal((request.Start, request.End), (path[0], path[^1]));
                AssertSquare(path);
            }
        }
    }

    [Fact]
    public void BetweenPointsLaidByHandAWireTurnsClearOfParts()
    {
        var a = Place("IN", 100, 100);
        var nand = Place("NAND", 280, 250);
        var result = Place("OUT", 700, 400);
        Click(Out(a));
        Click(new Vector2(440, 400));
        Click(In(result));
        var wire = Assert.Single(Canvas.Wires);
        Assert.Single(wire.Bends!);
        Assert.False(Crosses(_editor.WirePath(wire), BoxOf(nand)));
    }

    // ---- moving runs and points -----------------------------------------------------------

    [Fact]
    public void DraggingALineMovesItSidewaysAndKeepsRightAngles()
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 500, 300);
        var wire = Join(a, result);
        var before = _editor.WirePath(wire);
        Assert.Equal(4, before.Count);
        var upright = (before[1] + before[2]) / 2;

        Drag(upright, upright + new Vector2(70, 15)); // only the way across counts
        var after = _editor.WirePath(wire);
        AssertSquare(after);
        Assert.Equal(4, after.Count); // no new corners
        Assert.Equal(upright.X + 70, after[1].X, 5.1f);
        Assert.Equal((before[0], before[^1]), (after[0], after[^1]));

        // The line that starts at the pin leaves a short piece there.
        Drag((after[0] + after[1]) / 2, (after[0] + after[1]) / 2 + new Vector2(0, -60));
        AssertSquare(_editor.WirePath(wire));
        Assert.Equal(Out(a), _editor.WirePath(wire)[0]);
        Assert.Contains(_editor.WirePath(wire), p => Math.Abs(p.Y - (after[0].Y - 60)) <= 5.1f);

        _editor.KeyDown(EditorKey.Undo);
        _editor.KeyDown(EditorKey.Undo);
        Assert.Equal(before, _editor.WirePath(Assert.Single(Canvas.Wires)));
    }

    [Fact]
    public void AStraightWireCanBePulledAsideAndPutBack()
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 500, 100);
        var wire = Join(a, result);
        var middle = (Out(a) + In(result)) / 2;

        Drag(middle, middle + new Vector2(0, 80));
        Assert.Equal(6, _editor.WirePath(wire).Count);
        AssertSquare(_editor.WirePath(wire));

        Drag(middle + new Vector2(0, 80), middle);
        Assert.Null(wire.Bends);
        Assert.Equal([Out(a), In(result)], _editor.WirePath(wire));
    }

    [Theory]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(50)]
    public void EvenAVeryShortWireCanBeMoved(float gap)
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 500, 100);
        result.X += Out(a).X + gap - In(result).X;
        var wire = Join(a, result);
        var middle = (Out(a) + In(result)) / 2;

        // From outside the reach of the pins.
        Drag(middle, middle + new Vector2(0, 60));
        var path = _editor.WirePath(wire);
        AssertSquare(path);
        Assert.Equal((Out(a), In(result)), (path[0], path[^1]));
        Assert.All(path, p => Assert.InRange(p.X, Out(a).X, In(result).X));
    }

    [Fact]
    public void ADoubleClickAddsAPointAndAnotherRemovesIt()
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 500, 300);
        var wire = Join(a, result);
        var before = _editor.WirePath(wire);
        var place = new Vector2(before[1].X, (before[1].Y + before[2].Y) / 2);

        Click(place);
        Assert.Null(wire.Bends); // one click only selects
        Click(place);
        Assert.Equal(3, wire.Bends!.Count); // with the two corners it had
        Assert.Equal(before, _editor.WirePath(wire)); // and nothing moved

        // Pulled out of line, the point stays where it is put and all is still square.
        var point = BendsOf(wire)[1];
        Drag(point, point + new Vector2(60, 0));
        var after = _editor.WirePath(wire);
        AssertSquare(after);
        Assert.Equal(before.Count + 4, after.Count); // a bump in the line, and the rest as it was
        Assert.Equal(before, after.Where(before.Contains));
        Assert.Contains(after, p => Math.Abs(p.X - (point.X + 60)) <= 5.1f);

        _editor.KeyDown(EditorKey.Undo);
        wire = Canvas.Wires[0];
        Click(point);
        Click(point);
        Assert.Equal([before[1], before[2]], BendsOf(wire));
    }

    [Fact]
    public void PointsCanBeAddedFromTheMenuAndDeletedWithTheKeyboard()
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 500, 100);
        var wire = Join(a, result);
        var middle = (Out(a) + In(result)) / 2;

        Click(middle, PointerButton.Right);
        Press("menu.bend");
        var point = Assert.Single(BendsOf(wire));
        Assert.Equal(middle.Y, point.Y);

        Click(point);
        _editor.KeyDown(EditorKey.Delete); // the point that was clicked, not the wire
        Assert.Null(wire.Bends);
        Assert.Single(Canvas.Wires);
        _editor.KeyDown(EditorKey.Delete);
        Assert.Empty(Canvas.Wires);
    }

    [Fact]
    public void DraggingACornerTakesTheLinesOnBothSidesAlong()
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 600, 300);
        var wire = Join(a, result);
        var corners = _editor.WirePath(wire);
        Drag((corners[1] + corners[2]) / 2, (corners[1] + corners[2]) / 2 + new Vector2(-50, 0));
        Drag((corners[2] + corners[3]) / 2, (corners[2] + corners[3]) / 2 + new Vector2(0, 80));
        var bends = BendsOf(wire);
        var count = _editor.WirePath(wire).Count;

        Drag(bends[1], bends[1] + new Vector2(30, 20));
        var after = BendsOf(wire);
        Assert.Equal((after[1].X, after[1].Y), (after[0].X, after[2].Y)); // still a corner of the same two lines
        Assert.NotEqual(bends[1], after[1]);
        AssertSquare(_editor.WirePath(wire));
        Assert.Equal(count, _editor.WirePath(wire).Count);
    }

    [Fact]
    public void EscapeCallsOffADrag()
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 500, 300);
        Join(a, result);
        var before = Canvas.ToJson();
        var corners = _editor.WirePath(Canvas.Wires[0]);

        Hold((corners[1] + corners[2]) / 2, (corners[1] + corners[2]) / 2 + new Vector2(60, 0));
        Assert.NotEqual(before, Canvas.ToJson());
        _editor.KeyDown(EditorKey.Escape);
        _editor.MouseUp(new Vector2(700, 400), PointerButton.Left);
        Assert.Equal(before, Canvas.ToJson());

        Hold(new Vector2(a.X + 20, a.Y + 15), new Vector2(300, 400));
        _editor.KeyDown(EditorKey.Escape);
        Assert.Equal(before, Canvas.ToJson());
    }

    [Fact]
    public void AWireLaidByHandStaysSquareWhenAPartMoves()
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 500, 300);
        var wire = Join(a, result);
        var corners = _editor.WirePath(wire);
        Drag((corners[1] + corners[2]) / 2, (corners[1] + corners[2]) / 2 + new Vector2(50, 0));
        var count = _editor.WirePath(wire).Count;

        Drag(new Vector2(a.X + 20, a.Y + 15), new Vector2(a.X + 20, a.Y + 65));
        Assert.Equal(count, _editor.WirePath(wire).Count); // the line follows its pin instead of growing a step
        AssertSquare(_editor.WirePath(wire));
        Assert.Equal(Out(a).Y, wire.Bends![0].Y);
    }

    // ---- joining --------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWireCanBeDrawnPointByPointFromEitherEnd(bool backwards)
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 600, 100);
        Vector2[] points = [new(300, 250), new(450, 250)];

        Click(backwards ? In(result) : Out(a));
        foreach (var point in backwards ? points.Reverse() : points) Click(point);
        Click(new Vector2(500, 400)); // one too many
        _editor.KeyDown(EditorKey.Backspace);
        Assert.Empty(Canvas.Wires);
        Click(backwards ? Out(a) : In(result));

        Assert.Equal(points, BendsOf(Assert.Single(Canvas.Wires)));
        _editor.KeyDown(EditorKey.Undo);
        Assert.Empty(Canvas.Wires); // all of it was one step
    }

    [Fact]
    public void EscapeDropsAWireBeingDrawn()
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 600, 100);
        Click(Out(a));
        Click(new Vector2(300, 250));
        _editor.KeyDown(EditorKey.Escape);
        Click(In(result));
        Assert.Empty(Canvas.Wires);
    }

    [Fact]
    public void EitherEndOfTheSelectedWireCanBePutOnAnotherPin()
    {
        var a = Place("IN", 100, 100);
        var b = Place("IN", 100, 300);
        var first = Place("OUT", 600, 100);
        var second = Place("OUT", 600, 300);
        Join(a, first);
        Click((Out(a) + In(first)) / 2);

        Drag(In(first), In(second));
        var wire = Assert.Single(Canvas.Wires);
        Assert.Equal((a.Id, second.Id), (wire.From, wire.To));

        Drag(Out(a), Out(b)); // it stays selected
        wire = Assert.Single(Canvas.Wires);
        Assert.Equal((b.Id, second.Id), (wire.From, wire.To));

        Drag(In(second), new Vector2(400, 500)); // dropped nowhere, it stays
        Assert.Equal((b.Id, second.Id), (Canvas.Wires[0].From, Canvas.Wires[0].To));

        _editor.KeyDown(EditorKey.Undo);
        _editor.KeyDown(EditorKey.Undo);
        wire = Assert.Single(Canvas.Wires);
        Assert.Equal((a.Id, first.Id), (wire.From, wire.To));
    }

    [Fact]
    public void ReconnectingKeepsColorAndPointsAndRefusesAnotherWidth()
    {
        var a = Place("IN", 100, 100);
        var first = Place("OUT", 600, 100);
        var second = Place("OUT", 600, 300);
        var bus = Place("SPLIT", 600, 450);
        var wire = Join(a, first);
        var middle = (Out(a) + In(first)) / 2;
        Drag(middle, middle + new Vector2(0, 60));
        Press("side.wirecolor.3");

        Drag(In(first), In(bus));
        Assert.Same(wire, Assert.Single(Canvas.Wires)); // 1 bit does not fit 8

        Drag(In(first), In(second));
        wire = Assert.Single(Canvas.Wires);
        Assert.Equal((second.Id, 3), (wire.To, wire.Color));
        Assert.NotEmpty(wire.Bends!);
    }

    [Fact]
    public void ASignalCanBeBranchedWhileItsWireIsSelected()
    {
        var a = Place("IN", 100, 100);
        var first = Place("OUT", 600, 100);
        var second = Place("OUT", 600, 300);
        Join(a, first);
        Click((Out(a) + In(first)) / 2);
        Drag(Out(a), In(second));
        Assert.Equal(2, Canvas.Wires.Count);
        Assert.All(Canvas.Wires, w => Assert.Equal(a.Id, w.From));
    }

    [Fact]
    public void AnInputCanTakeItsSignalFromAWire()
    {
        var a = Place("IN", 100, 100);
        var first = Place("OUT", 600, 100);
        var second = Place("OUT", 600, 300);
        Join(a, first);
        Drag(In(second), new Vector2(400, Out(a).Y));
        Assert.Contains(Canvas.Wires, w => w.From == a.Id && w.To == second.Id);
    }

    [Fact]
    public void WiringTheSamePinsAgainChangesNothing()
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 500, 100);
        var wire = Join(a, result);
        var middle = (Out(a) + In(result)) / 2;
        Drag(middle, middle + new Vector2(0, 80));
        var session = _editor.Session;
        Click(new Vector2(300, 500)); // nothing is selected now

        Drag(Out(a), In(result));
        Assert.Same(wire, Assert.Single(Canvas.Wires));
        Assert.NotNull(wire.Bends);
        Assert.Same(session, _editor.Session); // so what is in memory is kept too
    }

    // ---- selecting ------------------------------------------------------------------------

    [Fact]
    public void ShiftAddsToTheSelectionAndEverythingCanBeSelected()
    {
        var a = Place("IN", 100, 100);
        var b = Place("IN", 100, 200);
        Place("OUT", 500, 100);
        Vector2 Middle(Node node) => new(node.X + 20, node.Y + 15);

        Click(Middle(a));
        Click(Middle(b), adding: true);
        _editor.KeyDown(EditorKey.Duplicate);
        Assert.Equal(5, Canvas.Nodes.Count);
        _editor.KeyDown(EditorKey.Undo);

        Click(Middle(a));
        Click(Middle(b), adding: true);
        Click(Middle(a), adding: true); // and out again
        _editor.KeyDown(EditorKey.Delete);
        Assert.DoesNotContain(Canvas.Nodes, n => n.Id == b.Id);
        Assert.Contains(Canvas.Nodes, n => n.Id == a.Id);

        _editor.KeyDown(EditorKey.SelectAll);
        _editor.KeyDown(EditorKey.Delete);
        Assert.Empty(Canvas.Nodes);
    }

    [Fact]
    public void EveryStateOfAWireCanBeDrawn()
    {
        var a = Place("IN", 100, 100);
        var result = Place("OUT", 500, 300);
        Join(a, result);
        using var surface = SKSurface.Create(new SKImageInfo(1280, 800));
        void Draw() => _editor.Draw(surface.Canvas, 1280, 800);

        var corners = _editor.WirePath(Canvas.Wires[0]);
        _editor.MouseMove(_editor.ToScreen((corners[1] + corners[2]) / 2));
        Draw();
        Assert.Equal(PointerShape.LeftRight, _editor.Pointer);
        Hold((corners[1] + corners[2]) / 2, (corners[1] + corners[2]) / 2 + new Vector2(60, 0));
        Draw();
        _editor.MouseUp(_editor.ToScreen(new Vector2(400, 200)), PointerButton.Left);
        Draw();
        Hold(In(result), new Vector2(400, 400));
        Draw();
        _editor.KeyDown(EditorKey.Escape);
        _editor.MouseUp(new Vector2(400, 400), PointerButton.Left);
        Click(new Vector2(300, 500));
        Click(Out(a));
        Click(new Vector2(300, 400));
        _editor.MouseMove(_editor.ToScreen(In(result)));
        Draw();
        Assert.Equal(PointerShape.Cross, _editor.Pointer);
    }
}
