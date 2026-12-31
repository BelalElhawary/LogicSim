using System.Numerics;
using LogicSim.Core;
using SkiaSharp;
using Xunit;

namespace LogicSim.Tests;

/// <summary>Placing, wiring and changing the parts of a computer, constants and labels in the editor.</summary>
public sealed class PartEditingTests : IDisposable
{
    private readonly Editor _editor = new(new Project());
    private readonly SKSurface _surface = SKSurface.Create(new SKImageInfo(1280, 800));

    public void Dispose()
    {
        _editor.Dispose();
        _surface.Dispose();
    }

    private Circuit Canvas => _editor.Project.Canvas;
    private void Draw() => _editor.Draw(_surface.Canvas, 1280, 800);
    private Vector2 Middle(Node node) => _editor.ToScreen(new Vector2(node.X + 24, node.Y + 12));

    private void Click(Vector2 at)
    {
        _editor.MouseMove(at);
        _editor.MouseDown(at, PointerButton.Left);
        _editor.MouseUp(at, PointerButton.Left);
    }

    private void Press(string button) => Click(_editor.ButtonPosition(button));

    // Over what the box holds already.
    private void Answer(string text)
    {
        Assert.True(_editor.IsPrompting);
        _editor.KeyDown(EditorKey.SelectAll);
        Say(text);
        _editor.KeyDown(EditorKey.Enter);
    }

    private void Say(string text)
    {
        foreach (var letter in text) _editor.TextInput(letter);
    }

    private Node Place(string name, float x, float y)
    {
        _editor.KeyDown(EditorKey.Find);
        Say(name);
        _editor.KeyDown(EditorKey.Enter);
        Click(_editor.ToScreen(new Vector2(x, y)));
        return Canvas.Nodes[^1];
    }

    private Node Label(string name, float x, float y)
    {
        var label = Place("label", x, y);
        Answer(name);
        return label;
    }

    private Node Constant(string value, float x, float y)
    {
        var constant = Place("constant", x, y);
        Answer(value);
        return constant;
    }

    private void Join(Node from, int fromPin, Node to, int toPin)
    {
        _editor.KeyDown(EditorKey.Escape);
        var (a, b) = (_editor.ToScreen(_editor.PinPosition(from, fromPin, true)), _editor.ToScreen(_editor.PinPosition(to, toPin, false)));
        _editor.MouseMove(a);
        _editor.MouseDown(a, PointerButton.Left);
        _editor.MouseMove(b);
        _editor.MouseUp(b, PointerButton.Left);
    }

    [Theory]
    [InlineData("register", "part:REGISTER", 8)]
    [InlineData("counter", "part:COUNTER", 8)]
    [InlineData("program", "part:COUNTER", 8)]
    [InlineData("rotate", "part:SHIFTER", 8)]
    [InlineData("mux 4", "part:MUX 4-1", 8)]
    [InlineData("demultiplexer", "part:DECODER 2-4 EN", 1)]
    [InlineData("encoder 8", "part:ENCODER 8-3", 1)]
    [InlineData("and", "gate:AND", 1)]
    public void PartsAreFoundAndPlaced(string words, string type, int width)
    {
        var node = Place(words, 300, 200);
        Assert.Equal((NodeKind.Chip, type, width), (node.Kind, node.Type, node.Width));
        Draw();
    }

    [Fact]
    public void AGateCanWorkOnABus()
    {
        var gate = Place("and", 300, 200);
        Press("side.width.8");
        Assert.Equal(8, _editor.Project.PinsOf(gate).Inputs[1].Width);
        Press("side.gate.XOR");
        Assert.Equal(("gate:XOR", 8), (gate.Type, gate.Width));
        _editor.Undo();
        _editor.Undo();
        Assert.Equal(1, Canvas.Nodes[0].Width);
    }

    [Fact]
    public void AConstantTakesNumbersInAnyNotation()
    {
        foreach (var (text, value) in new[] { ("200", 200UL), ("0xC8", 200UL), ("xff", 255UL), ("0b1010", 10UL), ("1010_1010", 10101010UL), ("0b1010_1010", 170UL) })
        {
            Assert.True(Editor.TryNumber(text, out var read));
            Assert.Equal(value, read);
        }
        foreach (var text in new[] { "", "-1", "ten", "0b12", "0x", "1.5" }) Assert.False(Editor.TryNumber(text, out _));
    }

    [Fact]
    public void AConstantIsPartOfTheCircuitAndCanBeUndone()
    {
        var constant = Constant("0x2A", 200, 200);
        Assert.Equal(42UL, constant.Value);
        var output = Place("output", 500, 200);
        Press("side.width.8");
        Join(constant, 0, output, 0);
        Thread.Sleep(60);
        Assert.Equal(42UL, _editor.ValueOf(output));

        Click(Middle(constant));
        _editor.KeyDown(EditorKey.Rename);
        Answer("300"); // too much for 8 bits, and it is wired, so it cannot grow
        Assert.True(_editor.IsPrompting);
        Answer("7");
        Assert.False(_editor.IsPrompting);
        Thread.Sleep(60);
        Assert.Equal(7UL, _editor.ValueOf(output));
        _editor.Undo();
        Thread.Sleep(60);
        Assert.Equal(42UL, Canvas.Nodes[0].Value);
        Assert.Equal(42UL, _editor.ValueOf(Canvas.Nodes[1]));
    }

    [Fact]
    public void AConstantGrowsToHoldItsNumberAndFitsWhatItIsWiredTo()
    {
        var constant = Constant("1000", 200, 200);
        Assert.Equal(16, constant.Width);
        _editor.Undo();
        constant = Constant("5", 200, 400);
        var output = Place("output", 500, 400);
        Press("side.width.4");
        Join(constant, 0, output, 0);
        Assert.Equal(4, constant.Width);
        Assert.Single(Canvas.Wires);
    }

    [Fact]
    public void LabelsJoinByNameAndTakeOnTheWidthOfTheirWire()
    {
        var constant = Constant("0x5A", 100, 100);
        var from = Label("DATA", 300, 100);
        Join(constant, 0, from, 0);
        Assert.Equal(8, from.Width);

        var to = Label("DATA", 100, 300); // called like one that is 8 bits wide
        Assert.Equal(8, to.Width);
        var output = Place("output", 400, 300);
        Press("side.width.8");
        Join(to, 0, output, 0);
        Assert.Equal(2, Canvas.Wires.Count);
        Thread.Sleep(60);
        Assert.Equal(0x5AUL, _editor.ValueOf(output));
        Draw();

        // Renamed on its own it is cut off; joined again it is not.
        Click(Middle(to));
        _editor.KeyDown(EditorKey.Rename);
        Answer("OTHER");
        Thread.Sleep(60);
        Assert.Equal(0UL, _editor.ValueOf(output));
        Assert.True(_editor.HasButton("status.open"));
        Press("side.join.DATA");
        Thread.Sleep(60);
        Assert.Equal(0x5AUL, _editor.ValueOf(output));
        Assert.False(_editor.HasButton("status.open"));

        Press("side.renameall");
        Answer("BUS");
        Assert.All(Canvas.Nodes.Where(n => n.Kind == NodeKind.Label), n => Assert.Equal("BUS", n.Label));
        Thread.Sleep(60);
        Assert.Equal(0x5AUL, _editor.ValueOf(output));

        Press("side.width.4"); // all of them, though the wires no longer fit
        Assert.Equal([4, 4], Canvas.Nodes.Where(n => n.Kind == NodeKind.Label).Select(n => n.Width));
        _editor.Undo();
        Assert.Equal(2, Canvas.Wires.Count);
    }

    [Fact]
    public void ACopyOfADrivenLabelGetsANameOfItsOwn()
    {
        var constant = Constant("3", 100, 100);
        var from = Label("N", 300, 100);
        Label("N", 300, 200);
        Join(constant, 0, from, 0);
        _editor.KeyDown(EditorKey.SelectAll);
        _editor.KeyDown(EditorKey.Duplicate);
        var labels = Canvas.Nodes.Where(n => n.Kind == NodeKind.Label).Select(n => n.Label).ToArray();
        Assert.Equal(["N", "N", "N2", "N2"], labels);

        // One that only takes the signal goes on doing so.
        _editor.Undo();
        Click(Middle(Canvas.Nodes[2]));
        _editor.KeyDown(EditorKey.Duplicate);
        Assert.Equal("N", Canvas.Nodes[^1].Label);
    }

    [Fact]
    public void ALabelCannotTakeANameOfAnotherWidthWhileItIsWired()
    {
        var wide = Constant("9", 100, 100);
        var first = Label("A", 300, 100);
        Join(wide, 0, first, 0);
        var bit = Place("input", 100, 300);
        var second = Label("B", 300, 300);
        Join(bit, 0, second, 0);
        Click(Middle(second));
        _editor.KeyDown(EditorKey.Rename);
        Answer("A");
        Assert.True(_editor.IsPrompting); // it says why
        Assert.Equal("B", second.Label);
        Assert.Equal(2, Canvas.Wires.Count);
    }

    [Fact]
    public void EveryBitOfAWideInputCanBeClicked()
    {
        var input = Place("input", 300, 200);
        Press("side.width.64");
        Press("side.bits");
        var output = Place("output", 300, 400);
        Press("side.width.64");
        Join(input, 0, output, 0);
        Assert.Single(Canvas.Wires);
        var expected = 0UL;
        foreach (var bit in new[] { 0, 15, 16, 31, 32, 40, 63 })
        {
            Click(_editor.ToScreen(_editor.BitPosition(input, bit)));
            Assert.Equal(expected |= 1UL << bit, input.Value);
        }
        Draw();
        _editor.Session.Advance(1, 500);
        Assert.Equal(expected, _editor.ValueOf(output));
        Assert.Equal(64, Enumerable.Range(0, 64).Select(b => _editor.BitPosition(input, b)).Distinct().Count());

        Click(Middle(input) + new Vector2(0, 60));
        Press("side.width.32"); // what no longer fits is gone
        Assert.Equal(expected & 0xFFFF_FFFF, Canvas.Find(input.Id)!.Value);
    }

    [Theory, InlineData("4294967295", 32), InlineData("4294967296", 64), InlineData("18446744073709551615", 64), InlineData("0xFFFFFFFFFFFFFFFF", 64),
     InlineData("0b1000000000000000000000000000000000000000000000000000000000000000", 64)]
    public void AConstantHoldsUpTo64Bits(string number, int width)
    {
        var constant = Constant(number, 300, 200);
        Assert.Equal(width, constant.Width);
        Assert.True(Editor.TryNumber(number, out var value));
        Assert.Equal(value, constant.Value);
        Assert.Equal(value, Project.Deserialize(_editor.Project.Serialize()).Canvas.Nodes[0].Value);
        Draw();
    }

    [Fact]
    public void AWideSplitStartsWithAPinForEachByte()
    {
        var split = Place("split", 300, 200);
        Press("side.width.64");
        Assert.Equal(8, _editor.Project.PinsOf(split).Outputs.Count);
        Press("side.group.32");
        Assert.Equal(2, _editor.Project.PinsOf(split).Outputs.Count);
        Press("side.group.1"); // still there for whoever wants it
        Assert.Equal(64, _editor.Project.PinsOf(split).Outputs.Count);
        Draw();
    }

    [Fact]
    public void SplitWorksInGroupsOfBits()
    {
        var split = Place("split", 300, 200);
        Press("side.width.16");
        Press("side.group.4");
        Assert.Equal(4, _editor.Project.PinsOf(split).Outputs.Count);
        Assert.All(_editor.Project.PinsOf(split).Outputs, p => Assert.Equal(4, p.Width));
        Draw();
        Press("side.width.4"); // as wide as a group: back to single bits
        Assert.Equal(0, split.Group);
        Assert.False(_editor.HasButton("side.group.4"));
        _editor.Undo();
        Assert.Equal(4, Canvas.Nodes[0].Group);
    }

    [Fact]
    public void WhatAPartCanDoWithoutIsNotCalledOpen()
    {
        var counter = Place("counter", 300, 200);
        Assert.False(_editor.HasButton("status.open"));
        var input = Place("input", 100, 200);
        Join(input, 0, counter, 1); // load, which now needs its data
        Assert.True(_editor.HasButton("status.open"));
    }

    [Fact]
    public void TheListLeavesRoomForMyChips()
    {
        _editor.Resize(1280, 800);
        _editor.Project.Canvas.Add(NodeKind.Output, 0, 0, label: "out");
        _editor.Project.SaveCanvasAsChip("MINE");
        Assert.True(_editor.HasButton("list.MINE"));
    }
}
