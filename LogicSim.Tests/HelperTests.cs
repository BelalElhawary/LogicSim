using System.Numerics;
using LogicSim.Core;
using SkiaSharp;
using Xunit;

namespace LogicSim.Tests;

/// <summary>The helpers around building a circuit: search, hints, examples, tidying up and notes.</summary>
public sealed class HelperTests : IDisposable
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
    private Vector2 Middle(Node node) => _editor.ToScreen(new Vector2(node.X + 32, node.Y + 20));

    private void Click(Vector2 at, bool shift = false)
    {
        _editor.MouseMove(at);
        _editor.MouseDown(at, PointerButton.Left, shift);
        _editor.MouseUp(at, PointerButton.Left);
    }

    private void Press(string button) => Click(_editor.ButtonPosition(button));

    private void Type(string text)
    {
        foreach (var letter in text) _editor.TextInput(letter);
    }

    private Node Place(string item, float x, float y)
    {
        _editor.KeyDown(EditorKey.Find);
        Type(item);
        _editor.KeyDown(EditorKey.Enter);
        Click(_editor.ToScreen(new Vector2(x, y)));
        return Canvas.Nodes[^1];
    }

    // ---- truth tables ---------------------------------------------------------------------

    [Theory]
    [InlineData("NAND", "1110")]
    [InlineData("gate:NOT", "10")]
    [InlineData("gate:AND", "0001")]
    [InlineData("gate:OR", "0111")]
    [InlineData("gate:NOR", "1000")]
    [InlineData("gate:XOR", "0110")]
    [InlineData("gate:XNOR", "1001")]
    public void AGateHasItsTruthTable(string gate, string answers)
    {
        var table = TruthTable.Of(new Project().ChipNamed(gate))!;
        Assert.Equal(answers, string.Concat(Enumerable.Range(0, table.Rows).Select(r => table.Output(r, 0) ? '1' : '0')));
    }

    [Fact]
    public void TheFirstInputIsTheHighestDigitOfARow()
    {
        var table = TruthTable.Of(Library.FullAdder)!;
        for (var row = 0; row < 8; row++)
        {
            var count = Enumerable.Range(0, 3).Count(i => table.Input(row, i));
            Assert.Equal((row >> 2 & 1) != 0, table.Input(row, 0));
            Assert.Equal((count & 1) != 0, table.Output(row, 0));
            Assert.Equal(count > 1, table.Output(row, 1));
        }
    }

    [Fact]
    public void WhatRemembersOrIsTooLargeHasNoTable()
    {
        Assert.Null(TruthTable.Of(Library.DLatch));
        Assert.Null(TruthTable.Of(Library.DFlipFlop));
        Assert.Null(TruthTable.Of(Library.Adder(8)));
    }

    // ---- search ---------------------------------------------------------------------------

    [Fact]
    public void APartIsFoundByTypingAndPlacedWithoutTheList()
    {
        _editor.KeyDown(EditorKey.Find);
        Assert.True(_editor.IsPrompting); // so that letters are not shortcuts
        Type("xo");
        Assert.True(_editor.HasButton("list.gate:XOR"));
        Assert.False(_editor.HasButton("list.IN"));
        _editor.KeyDown(EditorKey.Enter);
        Assert.False(_editor.IsPrompting);
        Click(new Vector2(500, 300));
        Assert.Equal("gate:XOR", Assert.Single(Canvas.Nodes).Type);
        Assert.True(_editor.HasButton("list.IN")); // the whole list is back
    }

    [Theory]
    [InlineData("inverter", "gate:NOT")]
    [InlineData("lamp", "@led")]
    [InlineData("speaker", "@buzzer")]
    [InlineData("INPUT", "IN")]
    public void PartsGoByOtherNamesToo(string word, string item)
    {
        _editor.KeyDown(EditorKey.Find);
        Type(word);
        Assert.True(_editor.HasButton("list." + item));
    }

    [Fact]
    public void EscapeOrTheCrossEndsASearch()
    {
        _editor.KeyDown(EditorKey.Find);
        Type("nothing is called this");
        Assert.False(_editor.HasButton("list.IN"));
        _editor.KeyDown(EditorKey.Enter); // nothing to take
        Assert.True(_editor.IsPrompting);
        _editor.KeyDown(EditorKey.Escape);
        Assert.True(_editor.HasButton("list.IN"));

        _editor.KeyDown(EditorKey.Find);
        Type("or");
        Press("find.clear");
        Assert.True(_editor.HasButton("list.IN"));
        Assert.False(_editor.IsPrompting);
    }

    // ---- placing and moving ---------------------------------------------------------------

    [Fact]
    public void ShiftPlacesSeveral()
    {
        Press("list.NAND");
        Click(new Vector2(400, 200), shift: true);
        Click(new Vector2(400, 300), shift: true);
        Click(new Vector2(400, 400));
        Click(new Vector2(400, 500));
        Assert.Equal(3, Canvas.Nodes.Count);
    }

    [Fact]
    public void ThePartLandsWhereItsShadowWas()
    {
        Press("list.IN");
        _editor.MouseMove(new Vector2(503, 307));
        Draw();
        Click(new Vector2(503, 307));
        var pin = _editor.PinPosition(Canvas.Nodes[0], 0, true);
        Assert.Equal(pin, new Vector2(MathF.Round(pin.X / 10) * 10, MathF.Round(pin.Y / 10) * 10));
    }

    [Fact]
    public void ArrowsNudgeUnlessTheySteer()
    {
        var gate = Place("NAND", 300, 200);
        var x = gate.X;
        _editor.KeyDown(EditorKey.Right);
        _editor.KeyDown(EditorKey.Right);
        _editor.KeyDown(EditorKey.Left);
        Assert.Equal(x + 10, gate.X);
        _editor.Undo();
        Assert.Equal(x + 20, Canvas.Nodes[0].X);

        Place("Game pad", 300, 400);
        _editor.KeyDown(EditorKey.SelectAll);
        _editor.KeyDown(EditorKey.Right);
        Assert.Equal(x + 20, Canvas.Nodes[0].X);
    }

    [Fact]
    public void PartsLineUpByTheirPins()
    {
        var input = Place("Input", 100, 100);
        var led = Place("LED", 300, 140);
        var output = Place("Output", 500, 90);
        _editor.KeyDown(EditorKey.SelectAll);
        Press("side.align.row");
        var level = _editor.PinPosition(input, 0, true).Y;
        Assert.Equal(level, _editor.PinPosition(led, 0, false).Y);
        Assert.Equal(level, _editor.PinPosition(output, 0, false).Y);

        Press("side.align.column");
        Assert.Equal(input.X, led.X);
        Assert.Equal(input.X, output.X);
    }

    [Fact]
    public void GapsAreMadeEven()
    {
        var nodes = new[] { 0, 90, 400 }.Select(x => Place("NAND", 100 + x, 200)).ToArray();
        _editor.KeyDown(EditorKey.SelectAll);
        Press("side.spread.across");
        Assert.Equal(200, nodes[1].X - nodes[0].X);
        Assert.Equal(400, nodes[2].X - nodes[0].X);
    }

    [Fact]
    public void AGateTurnsIntoAnotherAndKeepsItsWires()
    {
        Press("start.adder");
        var gate = Canvas.Nodes.Single(n => n.Type == "gate:XOR");
        var wires = Canvas.Wires.Count;
        Click(Middle(gate));
        Press("side.gate.NOR");
        Assert.Equal("gate:NOR", gate.Type);
        Assert.Equal(wires, Canvas.Wires.Count);
        _editor.Undo();
        Assert.Contains(Canvas.Nodes, n => n.Type == "gate:XOR");
    }

    [Fact]
    public void ADoubleClickOpensAChip()
    {
        Place("Output", 100, 100);
        _editor.Project.SaveCanvasAsChip("MINE");
        using var editor = new Editor(_editor.Project);
        var chip = editor.Project.Canvas.Add(NodeKind.Chip, 300, 200, "MINE");
        var at = editor.ToScreen(new Vector2(chip.X + 40, chip.Y + 10));
        for (var i = 0; i < 2; i++)
        {
            editor.MouseMove(at);
            editor.MouseDown(at, PointerButton.Left);
            editor.MouseUp(at, PointerButton.Left);
        }
        Assert.Equal("MINE", editor.Project.Editing);
    }

    // ---- examples, notes and open inputs --------------------------------------------------

    [Theory]
    [InlineData("lamp")]
    [InlineData("adder")]
    [InlineData("latch")]
    [InlineData("sum")]
    public void EveryExampleWorksAndCanBeTakenBack(string example)
    {
        Draw();
        Press("start." + example);
        Assert.NotEmpty(Canvas.Wires);
        Assert.False(_editor.HasButton("start." + example));
        Assert.False(_editor.HasButton("status.open"));
        _editor.Session.Advance(5, 500);
        Assert.True(_editor.Session.IsStable);
        foreach (var wire in Canvas.Wires) // everything that is joined has pins of the same size
            Assert.Equal(_editor.Project.PinsOf(Canvas.Find(wire.From)!).Outputs[wire.FromPin].Width,
                _editor.Project.PinsOf(Canvas.Find(wire.To)!).Inputs[wire.ToPin].Width);
        Draw();

        _editor.Undo();
        Assert.Empty(Canvas.Nodes);
        Assert.True(_editor.HasButton("start." + example));
    }

    [Fact]
    public void TheLatchRemembers()
    {
        Press("start.latch");
        Node Named(string label) => Canvas.Nodes.Single(n => n.Label == label);
        void Flip(string label)
        {
            Click(_editor.ToScreen(new Vector2(Named(label).X + 30, Named(label).Y + 17)));
            _editor.Session.Advance(5, 500);
        }
        if (Named("reset").Value == 0) Flip("reset");
        Flip("reset");
        Assert.Equal(0UL, _editor.ValueOf(Named("q")));
        Flip("set");
        Flip("set");
        Assert.Equal(1UL, _editor.ValueOf(Named("q")));
    }

    [Fact]
    public void ANoteIsOnlyWriting()
    {
        Press("start.sum");
        var before = _editor.Transistors;
        Place("Note", 200, 300);
        Assert.True(_editor.IsPrompting);
        var text = string.Join(' ', Enumerable.Repeat("remember", 12));
        Type(text);
        _editor.KeyDown(EditorKey.Enter);
        var note = Canvas.Nodes[^1];
        Assert.Equal(NodeKind.Note, note.Kind);
        Assert.Equal(text, note.Label);
        Assert.Equal(before, _editor.Transistors);
        Draw();

        var loaded = Project.Deserialize(_editor.Project.Serialize());
        Assert.Equal(text, loaded.Canvas.Find(note.Id)!.Label);

        _editor.Project.Canvas.Add(NodeKind.Output, 0, 500, label: "out");
        _editor.Project.SaveCanvasAsChip("NOTED");
        Assert.Single(_editor.Project.PinsOfChip("NOTED").Outputs);
    }

    [Fact]
    public void AWireRunsStraightThroughANote()
    {
        var from = Place("Input", 100, 200);
        var to = Place("Output", 600, 200);
        var a = _editor.ToScreen(_editor.PinPosition(from, 0, true));
        var b = _editor.ToScreen(_editor.PinPosition(to, 0, false));
        _editor.MouseMove(a);
        _editor.MouseDown(a, PointerButton.Left);
        _editor.MouseMove(b);
        _editor.MouseUp(b, PointerButton.Left);
        var straight = _editor.WirePath(Canvas.Wires[0]);
        Canvas.Add(NodeKind.Note, 300, 190, label: "in between");
        Assert.Equal(straight, _editor.WirePath(Canvas.Wires[0]));
    }

    [Fact]
    public void OpenInputsAreCountedAndShown()
    {
        Assert.False(_editor.HasButton("status.open"));
        var gate = Place("NAND", 300, 200);
        _editor.KeyDown(EditorKey.Escape);
        _editor.MouseDown(new Vector2(900, 700), PointerButton.Right); // out of view
        _editor.MouseMove(new Vector2(-3000, 700));
        _editor.MouseUp(new Vector2(-3000, 700), PointerButton.Right);
        Assert.True(_editor.ToScreen(new Vector2(gate.X, gate.Y)).X < 0);
        Press("status.open");
        Draw();
        var at = _editor.ToScreen(new Vector2(gate.X, gate.Y));
        Assert.InRange(at.X, 180, 1050);
        Assert.InRange(at.Y, 58, 772);
        Assert.True(_editor.HasButton("side.delete"));
    }

    // ---- help -----------------------------------------------------------------------------

    [Fact]
    public void HintsFollowThePointer()
    {
        var gate = Place("NAND", 300, 200);
        string All() => string.Join(", ", _editor.Hints().Select(h => h.Text));
        _editor.MouseMove(Middle(gate));
        Draw();
        Assert.Contains("Move", All());
        _editor.MouseMove(_editor.ToScreen(_editor.PinPosition(gate, 0, true)));
        Assert.Contains("Draw a wire", All());
        Click(_editor.ToScreen(_editor.PinPosition(gate, 0, true)));
        Assert.Contains("ringed pin", All());
        _editor.KeyDown(EditorKey.Escape);
        Press("list.IN");
        Assert.Contains("Place it", All());
    }

    [Fact]
    public void TheHelpSheetClosesWithAnythingAndDoesNothingElse()
    {
        Place("NAND", 300, 200);
        _editor.KeyDown(EditorKey.Help);
        Draw();
        _editor.KeyDown(EditorKey.Delete);
        Assert.Single(Canvas.Nodes);
        _editor.KeyDown(EditorKey.Help);
        Click(new Vector2(600, 400));
        Assert.True(_editor.HasButton("side.delete")); // still selected
    }

    [Fact]
    public void EverythingInTheListAndEveryButtonCanBeExplained()
    {
        _editor.HintDelay = 0;
        _editor.Project.Canvas.Add(NodeKind.Output, 0, 0, label: "out");
        _editor.Project.SaveCanvasAsChip("MINE");
        foreach (var word in new[] { "", "a", "e", "i", "o", "n", "display", "memory" })
        {
            _editor.KeyDown(EditorKey.Find);
            Type(word);
            for (var y = 5f; y < 800; y += 13)
                foreach (var x in new[] { 60f, 300, 700, 1100, 1265 })
                {
                    _editor.MouseMove(new Vector2(x, y));
                    Draw();
                }
            _editor.KeyDown(EditorKey.Escape);
        }
    }
}
