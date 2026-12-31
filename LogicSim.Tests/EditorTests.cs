using System.Numerics;
using LogicSim.Core;
using SkiaSharp;
using Xunit;

namespace LogicSim.Tests;

public class EditorTests
{
    private static void Click(Editor editor, Vector2 at, PointerButton button = PointerButton.Left)
    {
        editor.MouseMove(at);
        editor.MouseDown(at, button);
        editor.MouseUp(at, button);
    }

    private static void Drag(Editor editor, Vector2 from, Vector2 to)
    {
        editor.MouseMove(from);
        editor.MouseDown(from, PointerButton.Left);
        editor.MouseMove(to);
        editor.MouseUp(to, PointerButton.Left);
    }

    private static Node Place(Editor editor, string item, float x, float y)
    {
        if (!editor.HasButton("list." + item)) // folded away in a group
            Click(editor, editor.PalettePosition(item.StartsWith("DECODER") ? "@decoders" : "@math"));
        Click(editor, editor.PalettePosition(item));
        Click(editor, editor.ToScreen(new Vector2(x, y)));
        return editor.Project.Canvas.Nodes[^1];
    }

    private static void Join(Editor editor, Node from, Node to, int toPin = 0, int fromPin = 0) =>
        Drag(editor, editor.ToScreen(editor.PinPosition(from, fromPin, true)),
            editor.ToScreen(editor.PinPosition(to, toPin, false)));

    private static void Toggle(Editor editor, Node input) =>
        Click(editor, editor.ToScreen(new Vector2(input.X + 35, input.Y + 17)));

    private static bool ValueInto(Editor editor, Node output)
    {
        editor.Session.Advance(1, 500);
        return editor.ValueOf(output) != 0;
    }

    /// <summary>Builds an AND out of two NANDs by clicking, then saves it as a chip.</summary>
    private static void BuildAnd(Editor editor)
    {
        var a = Place(editor, "IN", 100, 100);
        var b = Place(editor, "IN", 100, 200);
        var nand = Place(editor, "NAND", 300, 150);
        var not = Place(editor, "NAND", 450, 150);
        var result = Place(editor, "OUT", 600, 150);
        Join(editor, a, nand, 0);
        Join(editor, b, nand, 1);
        Join(editor, nand, not, 0);
        Join(editor, nand, not, 1);
        Join(editor, not, result);

        foreach (var (x, y) in new[] { (false, false), (true, false), (true, true), (false, true) })
        {
            if (a.Value != 0 != x) Toggle(editor, a);
            if (b.Value != 0 != y) Toggle(editor, b);
            Assert.Equal(x && y, ValueInto(editor, result));
        }
        SaveAs(editor, "AND");
    }

    [Fact]
    public void BuildAChipByClickingAndUseIt()
    {
        using var editor = new Editor(new Project());
        BuildAnd(editor);

        Assert.Empty(editor.Project.Canvas.Nodes);
        Assert.Equal(["NAND", "AND"], editor.Project.ChipNames);

        var a = Place(editor, "IN", 100, 100);
        var b = Place(editor, "IN", 100, 200);
        var and = Place(editor, "AND", 300, 150);
        var result = Place(editor, "OUT", 500, 150);
        Join(editor, a, and, 0);
        Join(editor, b, and, 1);
        Join(editor, and, result);
        Toggle(editor, a);
        Toggle(editor, b);
        Assert.True(ValueInto(editor, result));
    }

    [Fact]
    public void RightClickOffersDelete()
    {
        using var editor = new Editor(new Project());
        var a = Place(editor, "IN", 100, 100);
        var result = Place(editor, "OUT", 400, 100);
        Join(editor, a, result);
        Assert.Single(editor.Project.Canvas.Wires);

        Click(editor, editor.ToScreen(editor.PinPosition(result, 0, false)), PointerButton.Right);
        Assert.Single(editor.Project.Canvas.Wires); // a menu first, nothing destroyed yet
        Press(editor, "menu.delete");
        Assert.Empty(editor.Project.Canvas.Wires);
        RightClick(editor, a);
        Press(editor, "menu.delete");
        Assert.Equal([result], editor.Project.Canvas.Nodes);
    }

    [Fact]
    public void WiresCanBeBentAndStraightened()
    {
        using var editor = new Editor(new Project());
        var a = Place(editor, "IN", 100, 100);
        var result = Place(editor, "OUT", 400, 100);
        Join(editor, a, result);

        editor.KeyDown(EditorKey.ToggleOrtho); // at any angle; the wiring tests are about right angles
        var from = editor.PinPosition(a, 0, true);
        var middle = (from + editor.PinPosition(result, 0, false)) / 2;
        var lower = middle + new Vector2(0, 120);
        Drag(editor, editor.ToScreen(middle), editor.ToScreen(lower));

        var wire = Assert.Single(editor.Project.Canvas.Wires);
        var bend = Assert.Single(wire.Bends!);
        Assert.True(Vector2.Distance(lower, new Vector2(bend.X, bend.Y)) <= 7.1f); // on the grid
        var loaded = Project.Deserialize(editor.Project.Serialize());
        Assert.Equal([bend], Assert.Single(loaded.Canvas.Wires).Bends!);

        // Dragging the point again moves it instead of adding another.
        Drag(editor, editor.ToScreen(lower), editor.ToScreen(lower + new Vector2(40, 0)));
        Assert.Equal(bend.X + 40, Assert.Single(wire.Bends!).X, 0.1f);

        Click(editor, editor.ToScreen(lower + new Vector2(40, 0)), PointerButton.Right);
        Press(editor, "menu.unbend");
        Assert.Null(wire.Bends);

        Drag(editor, editor.ToScreen(middle), editor.ToScreen(lower));
        Press(editor, "side.straighten");
        Assert.Null(wire.Bends);
        Assert.Single(editor.Project.Canvas.Wires);
    }

    [Theory]
    [InlineData("DECODER 2-4", 2)]
    [InlineData("DECODER 3-8", 3)]
    [InlineData("DECODER 7-SEG", 4)]
    public void DecodersAreBuiltIn(string name, int bits)
    {
        int[] digits = [0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F, 0x77, 0x7C, 0x39, 0x5E, 0x79, 0x71];
        using var editor = new Editor(new Project());
        var inputs = Enumerable.Range(0, bits).Select(i => Place(editor, "IN", 100, 60 + i * 60)).ToArray();
        var decoder = Place(editor, name, 300, 60);
        var pins = editor.Project.PinsOf(decoder).Outputs.Count;
        var outputs = Enumerable.Range(0, pins).Select(i => Place(editor, "OUT", 600, 60 + i * 50)).ToArray();
        for (var i = 0; i < bits; i++) Join(editor, inputs[i], decoder, i);
        for (var i = 0; i < pins; i++) Join(editor, decoder, outputs[i], fromPin: i);

        for (var value = 0; value < 1 << bits; value++)
        {
            for (var i = 0; i < bits; i++)
                if (inputs[i].Value != 0 != ((value >> i & 1) != 0)) Toggle(editor, inputs[i]);
            var expected = name.EndsWith("7-SEG") ? digits[value] : 1 << value;
            for (var i = 0; i < pins; i++)
                Assert.Equal((expected >> i & 1) != 0, ValueInto(editor, outputs[i]));
        }
        Assert.NotNull(editor.Project.CheckNewChip(name));
        Assert.Equal(name, Project.Deserialize(editor.Project.Serialize()).Canvas.Find(decoder.Id)!.Type);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    public void MathChipsCalculate(int width)
    {
        var max = (1UL << width) - 1;
        var random = new Random(width);
        foreach (var name in Project.MathNames)
        {
            var project = new Project();
            var a = project.Canvas.Add(NodeKind.Input, 0, 0, label: "a", width: width);
            var b = project.Canvas.Add(NodeKind.Input, 0, 100, label: "b", width: width);
            var math = project.Canvas.Add(NodeKind.Chip, 200, 0, type: name, width: width);
            project.Canvas.Connect(a.Id, 0, math.Id, 0);
            project.Canvas.Connect(b.Id, 0, math.Id, 1);

            var built = project.Build(project.Canvas);
            var session = new Session(Compiler.Compile(built.Chip, new CompileOptions { Probes = true }));
            var pins = project.PinsOf(math).Outputs;

            ulong[] edges = [0, 1, max];
            var cases = edges.SelectMany(x => edges.Select(y => (x, y)))
                .Concat(Enumerable.Range(0, 100).Select(_ => ((ulong)random.NextInt64() & max, (ulong)random.NextInt64() & max)));
            foreach (var (x, y) in cases)
            {
                for (var i = 0; i < width; i++)
                {
                    session.SetInput(built.Inputs[a.Id][i], (x >> i & 1) != 0);
                    session.SetInput(built.Inputs[b.Id][i], (y >> i & 1) != 0);
                }
                session.Advance(1, 500);

                ulong[] expected = name switch
                {
                    "ADD" => [(x + y) & max, x + y >> width],
                    "SUBTRACT" => [(x - y) & max, x < y ? 1UL : 0],
                    "MULTIPLY" => [x * y & max, x * y >> width],
                    "DIVIDE" => y == 0 ? [max, x] : [x / y, x % y],
                    _ => [x < y ? 1UL : 0, x == y ? 1UL : 0, x > y ? 1UL : 0],
                };
                var actual = pins.Select((pin, p) => Enumerable.Range(0, pin.Width)
                    .Where(i => built.SourceOf(math.Id, p, i) is { } source && session.Read(source))
                    .Aggregate(0UL, (value, i) => value | 1UL << i));
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    public void EditsCanBeUndoneAndRedone()
    {
        using var editor = new Editor(new Project());
        var a = Place(editor, "IN", 100, 100);
        var result = Place(editor, "OUT", 400, 100);
        Join(editor, a, result);
        var canvas = editor.Project.Canvas;

        Toggle(editor, a); // using the circuit is not a step to undo
        editor.KeyDown(EditorKey.Undo);
        Assert.Empty(canvas.Wires);
        Assert.Equal(2, canvas.Nodes.Count);
        Assert.Equal(1UL, canvas.Find(a.Id)!.Value);
        editor.KeyDown(EditorKey.Redo);
        Assert.Single(canvas.Wires);
        Assert.True(ValueInto(editor, canvas.Find(result.Id)!));

        // A whole drag is one step.
        Drag(editor, editor.ToScreen(new Vector2(result.X + 40, 100)), editor.ToScreen(new Vector2(500, 300)));
        editor.KeyDown(EditorKey.Undo);
        Assert.Equal(result.X, canvas.Find(result.Id)!.X);

        Press(editor, "tool.undo");
        Press(editor, "tool.undo");
        Press(editor, "tool.undo");
        Assert.Empty(canvas.Nodes);
        Press(editor, "tool.redo");
        Assert.Single(canvas.Nodes);
    }

    [Fact]
    public void PartsCanBeCopiedAndDuplicatedWithTheirWires()
    {
        using var editor = new Editor(new Project());
        var a = Place(editor, "IN", 100, 100);
        var result = Place(editor, "OUT", 400, 100);
        Join(editor, a, result);
        var canvas = editor.Project.Canvas;
        Drag(editor, editor.ToScreen(new Vector2(50, 50)), editor.ToScreen(new Vector2(600, 300)));

        editor.KeyDown(EditorKey.Duplicate);
        Assert.Equal(4, canvas.Nodes.Count);
        Assert.Equal(2, canvas.Wires.Count);
        Assert.Equal(4, canvas.Nodes.Select(n => n.Id).Distinct().Count());
        Assert.Equal(2, canvas.Nodes.Where(n => n.Kind == NodeKind.Input).Select(n => n.Label).Distinct().Count());

        editor.KeyDown(EditorKey.Copy);
        editor.MouseMove(editor.ToScreen(new Vector2(100, 400)));
        editor.KeyDown(EditorKey.Paste);
        Assert.Equal(6, canvas.Nodes.Count);
        Assert.Equal(3, canvas.Wires.Count);
        Assert.Contains(canvas.Nodes, n => Math.Abs(n.Y - 400) <= 5); // to the nearest grid line

        editor.KeyDown(EditorKey.Cut);
        Assert.Equal(4, canvas.Nodes.Count);
        editor.KeyDown(EditorKey.Undo);
        Assert.Equal(6, canvas.Nodes.Count);
    }

    [Fact]
    public void ExpandedViewShowsInsideChipsAndChangesNothing()
    {
        using var editor = new Editor(new Project());
        BuildAnd(editor);
        var a = Place(editor, "IN", 100, 100);
        var and = Place(editor, "AND", 300, 150);
        var result = Place(editor, "OUT", 500, 150);
        Join(editor, a, and, 0);
        Join(editor, a, and, 1);
        Join(editor, and, result);
        Toggle(editor, a);
        var before = editor.Project.Serialize();

        Assert.Equal(8, editor.Transistors); // two NANDs of four each
        Press(editor, "tool.expand");
        Assert.True(editor.IsViewing);
        Assert.False(editor.HasButton("list.IN"));

        // The AND chip holds two NANDs, and their signals can be read.
        editor.Session.Advance(1, 500);
        var top = editor.Session.Program.Root!;
        var part = Assert.Single(top.Chip.Parts);
        var inside = top.Child(part.Id);
        var gates = inside.Chip.Parts.ToArray();
        Assert.Equal(2, gates.Length);
        Assert.False(editor.Session.ReadSlot(inside.SlotOf(gates[0].Out)));
        Assert.True(editor.Session.ReadSlot(inside.SlotOf(gates[1].Out)));

        editor.KeyDown(EditorKey.Delete);
        editor.KeyDown(EditorKey.Undo);
        Drag(editor, new Vector2(400, 300), new Vector2(500, 350));
        Click(editor, new Vector2(400, 300), PointerButton.Right);
        Assert.Equal(before, editor.Project.Serialize());

        editor.KeyDown(EditorKey.Escape);
        Assert.False(editor.IsViewing);
        Assert.True(editor.HasButton("list.IN"));
    }

    [Fact]
    public void KeyboardZoomsInAndOut()
    {
        using var editor = new Editor(new Project());
        float Scale() => editor.ToScreen(Vector2.UnitX).X - editor.ToScreen(Vector2.Zero).X;
        var start = Scale();
        editor.KeyDown(EditorKey.ZoomIn);
        Assert.True(Scale() > start);
        editor.KeyDown(EditorKey.ZoomOut);
        Assert.Equal(start, Scale(), 0.001f);
    }

    [Fact]
    public void PartsSnapSoThatTheirPinsAreOnTheGrid()
    {
        using var editor = new Editor(new Project());
        var a = Place(editor, "IN", 103, 98);
        var nand = Place(editor, "NAND", 297, 154);
        Drag(editor, editor.ToScreen(new Vector2(nand.X + 30, nand.Y + 20)), editor.ToScreen(new Vector2(347, 201)));

        foreach (var pin in new[] { editor.PinPosition(a, 0, true), editor.PinPosition(nand, 0, false) })
        {
            Assert.Equal(0, MathF.IEEERemainder(pin.X, 10), 0.001f);
            Assert.Equal(0, MathF.IEEERemainder(pin.Y, 10), 0.001f);
        }

        editor.KeyDown(EditorKey.ToggleSnap);
        var free = Place(editor, "OUT", 503.5f, 301.5f);
        Assert.NotEqual(0, MathF.IEEERemainder(editor.PinPosition(free, 0, false).X, 10));
    }

    [Fact]
    public void TheTextBoxCanBeEdited()
    {
        using var editor = new Editor(new Project());
        var pin = Place(editor, "IN", 100, 100);
        editor.KeyDown(EditorKey.Rename);
        Assert.Equal("in1", editor.PromptText);

        void Type(string text)
        {
            foreach (var character in text) editor.TextInput(character);
        }

        Type("data bus"); // the old name starts out selected, so this replaces it
        Assert.Equal("data bus", editor.PromptText);
        editor.KeyDown(EditorKey.Home);
        editor.KeyDown(EditorKey.Delete);
        Type("D");
        editor.KeyDown(EditorKey.End);
        editor.KeyDown(EditorKey.SelectWordLeft);
        editor.KeyDown(EditorKey.Cut);
        Assert.Equal("Data ", editor.PromptText);
        editor.KeyDown(EditorKey.Home);
        editor.KeyDown(EditorKey.Paste);
        Assert.Equal("busData ", editor.PromptText);
        editor.KeyDown(EditorKey.Left);
        editor.KeyDown(EditorKey.Backspace);
        Assert.Equal("bsData ", editor.PromptText);
        editor.KeyDown(EditorKey.SelectAll);
        Type(new string('x', 40));
        Assert.Equal(24, editor.PromptText!.Length);
        Press(editor, "dialog.clear");
        Type("sum");
        editor.KeyDown(EditorKey.Enter);

        Assert.Null(editor.PromptText);
        Assert.Equal("sum", editor.Project.Canvas.Find(pin.Id)!.Label);
    }

    [Fact]
    public void WiresCanBeGivenAColor()
    {
        using var editor = new Editor(new Project());
        var a = Place(editor, "IN", 100, 100);
        var first = Place(editor, "OUT", 400, 100);
        var second = Place(editor, "OUT", 400, 300);
        Join(editor, a, first);
        Click(editor, editor.ToScreen(editor.PinPosition(first, 0, false)), PointerButton.Right);
        Press(editor, "menu.wirecolor.3");
        Join(editor, a, second); // a later wire of the same signal takes the color too

        var canvas = editor.Project.Canvas;
        Assert.All(canvas.Wires, w => Assert.Equal(3, w.Color));
        Assert.All(Project.Deserialize(editor.Project.Serialize()).Canvas.Wires, w => Assert.Equal(3, w.Color));

        editor.KeyDown(EditorKey.Undo);
        editor.KeyDown(EditorKey.Undo);
        Assert.Null(Assert.Single(canvas.Wires).Color);
    }

    [Fact]
    public void ProjectSurvivesSavingAndLoading()
    {
        using var editor = new Editor(new Project());
        BuildAnd(editor);
        Place(editor, "AND", 300, 150);

        var path = Path.Combine(Path.GetTempPath(), $"logicsim-{Guid.NewGuid():N}.json");
        try
        {
            editor.Project.Save(path);
            var loaded = Project.Load(path);
            Assert.Equal(["NAND", "AND"], loaded.ChipNames);
            Assert.Equal(2, loaded.ChipNamed("AND").Inputs.Count);
            Assert.Equal("AND", Assert.Single(loaded.Canvas.Nodes).Type);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BadChipNamesAreRefused()
    {
        using var editor = new Editor(new Project());
        Place(editor, "OUT", 200, 100);
        SaveAs(editor, "nand");
        Assert.True(editor.IsPrompting);
        Assert.Empty(editor.Project.Chips);
        Assert.Single(editor.Project.Canvas.Nodes);
    }

    [Fact]
    public void DrawsWithoutAWindow()
    {
        using var editor = new Editor(new Project());
        BuildAnd(editor);
        Place(editor, "AND", 300, 150);
        using var surface = SKSurface.Create(new SKImageInfo(800, 600));
        editor.Draw(surface.Canvas, 800, 600);
    }

    [Fact]
    public void ClockInputTogglesByItself()
    {
        var chip = new Chip("clocked");
        var clock = chip.AddInput("clock");
        chip.AddOutput("q", clock);
        var session = new Session(Compiler.Compile(chip));
        session.SetClock(0, true);

        var seen = new List<bool>();
        for (var i = 0; i < 4; i++)
        {
            session.Advance(3, clockHalfPeriod: 3);
            seen.Add(session.Read(clock));
        }
        Assert.Equal([false, true, false, true], seen);
    }

    private static void Press(Editor editor, string button) => Click(editor, editor.ButtonPosition(button));

    private static void RightClick(Editor editor, Node node) =>
        Click(editor, editor.ToScreen(new Vector2(node.X + 20, node.Y + 15)), PointerButton.Right);

    private static void SetWidth(Editor editor, Node node, int width)
    {
        RightClick(editor, node);
        Press(editor, $"menu.width.{width}");
    }

    private static void EditFromList(Editor editor, string chip)
    {
        Press(editor, "list." + chip);
        Press(editor, "side.edit");
    }

    private static void SaveAs(Editor editor, string name)
    {
        Press(editor, "tool.chip");
        foreach (var character in name) editor.TextInput(character);
        Press(editor, "dialog.ok");
    }

    private static Vector2 Middle(Editor editor, Node node) => editor.ToScreen(new Vector2(node.X + 20, node.Y + 15));

    /// <summary>A chip with inputs top and bottom whose output is just "top".</summary>
    private static void BuildPassTop(Editor editor)
    {
        var top = Place(editor, "IN", 100, 100);
        Place(editor, "IN", 100, 200);
        var result = Place(editor, "OUT", 400, 100);
        Join(editor, top, result);
        SaveAs(editor, "PICK");
    }

    [Fact]
    public void WiresFollowPinsWhenAChipIsEdited()
    {
        using var editor = new Editor(new Project());
        BuildPassTop(editor);
        var first = Place(editor, "IN", 100, 100);
        var second = Place(editor, "IN", 100, 200);
        var pick = Place(editor, "PICK", 300, 150);
        var result = Place(editor, "OUT", 500, 150);
        Join(editor, first, pick, 0);
        Join(editor, second, pick, 1);
        Join(editor, pick, result);
        Toggle(editor, first);
        Assert.True(ValueInto(editor, result));

        // Inside the chip, drag the top input below the other one: the pins swap places.
        EditFromList(editor, "PICK");
        Assert.Equal("PICK", editor.Project.Editing);
        var top = editor.Project.Canvas.Nodes[0];
        Drag(editor, Middle(editor, top), Middle(editor, top) + new Vector2(0, 200));
        Press(editor, "tool.chip.save");

        Assert.Null(editor.Project.Editing);
        var wires = editor.Project.Canvas.Wires;
        Assert.Contains(new Wire(first.Id, 0, pick.Id, 1), wires);
        Assert.Contains(new Wire(second.Id, 0, pick.Id, 0), wires);
        Assert.True(ValueInto(editor, editor.Project.Canvas.Find(result.Id)!));
    }

    [Fact]
    public void RemovingAPinRemovesOnlyItsWires()
    {
        using var editor = new Editor(new Project());
        BuildPassTop(editor);
        var first = Place(editor, "IN", 100, 100);
        var second = Place(editor, "IN", 100, 200);
        var pick = Place(editor, "PICK", 300, 150);
        Join(editor, first, pick, 0);
        Join(editor, second, pick, 1);

        editor.Project.OpenChip("PICK");
        editor.Project.Canvas.Remove(editor.Project.Canvas.Nodes[1].Id);
        editor.Project.FinishEditing();

        Assert.Equal(new Wire(first.Id, 0, pick.Id, 0), Assert.Single(editor.Project.Canvas.Wires));
    }

    [Fact]
    public void CancellingAChangedChipAsksFirst()
    {
        using var editor = new Editor(new Project());
        BuildPassTop(editor);
        EditFromList(editor, "PICK");
        Place(editor, "NAND", 300, 300);

        Press(editor, "tool.chip.cancel");
        Press(editor, "dialog.cancel"); // keep working
        Assert.Equal("PICK", editor.Project.Editing);

        Press(editor, "tool.chip.cancel");
        Press(editor, "dialog.ok");
        Assert.Null(editor.Project.Editing);
        Assert.Equal(3, editor.Project.Chips[0].Circuit.Nodes.Count);
    }

    [Fact]
    public void AChipCannotBePutInsideItself()
    {
        using var editor = new Editor(new Project());
        BuildAnd(editor);
        Place(editor, "AND", 300, 150);
        var result = Place(editor, "OUT", 500, 150);
        SaveAs(editor, "WRAPPER");

        editor.Project.OpenChip("AND");
        Assert.False(editor.Project.CanPlace("AND"));
        Assert.False(editor.Project.CanPlace("WRAPPER"));
        Assert.True(editor.Project.CanPlace("NAND"));
    }

    [Fact]
    public void UsedChipsCannotBeDeletedAndRenamingUpdatesUsers()
    {
        using var editor = new Editor(new Project());
        BuildAnd(editor);
        Place(editor, "AND", 300, 150);
        Assert.NotNull(editor.Project.CheckDelete("AND"));

        editor.Project.RenameChip("AND", "BOTH");
        Assert.Equal("BOTH", editor.Project.Canvas.Nodes[0].Type);

        editor.Project.Canvas.Remove(editor.Project.Canvas.Nodes[0].Id);
        Press(editor, "list.BOTH");
        Press(editor, "side.deletechip");
        Assert.Single(editor.Project.Chips); // only asked
        Press(editor, "dialog.ok");
        Assert.Empty(editor.Project.Chips);
    }

    [Fact]
    public void BusValuesPassThroughSplittersAndMergers()
    {
        using var editor = new Editor(new Project());
        var input = Place(editor, "IN", 100, 100);
        var split = Place(editor, "SPLIT", 350, 100);
        var merge = Place(editor, "MERGE", 450, 100);
        var result = Place(editor, "OUT", 600, 100);
        foreach (var node in new[] { input, result })
        {
            SetWidth(editor, node, 8);
        }
        Assert.Equal(8, input.Width);

        Join(editor, input, split);
        for (var bit = 0; bit < 8; bit++) Join(editor, split, merge, toPin: 7 - bit, fromPin: bit); // reverse
        Join(editor, merge, result);
        Click(editor, editor.ToScreen(editor.BitPosition(input, 0)));
        Click(editor, editor.ToScreen(editor.BitPosition(input, 2)));

        editor.Session.Advance(1, 500);
        Assert.Equal(0b0000_0101UL, editor.ValueOf(input));
        Assert.Equal(0b1010_0000UL, editor.ValueOf(result));
    }

    [Fact]
    public void WiresOfDifferentWidthsDoNotConnect()
    {
        using var editor = new Editor(new Project());
        var input = Place(editor, "IN", 100, 100);
        var nand = Place(editor, "NAND", 350, 100);
        Join(editor, input, nand);
        Assert.Single(editor.Project.Canvas.Wires);

        SetWidth(editor, input, 4);
        Assert.Empty(editor.Project.Canvas.Wires); // the old wire no longer fits
        Join(editor, input, nand);
        Assert.Empty(editor.Project.Canvas.Wires);
    }

    [Fact]
    public void BusPinsOfChipsKeepTheirBitOrder()
    {
        var project = new Project();
        var a = project.Canvas.Add(NodeKind.Input, 0, 0, label: "a", width: 4);
        var q = project.Canvas.Add(NodeKind.Output, 200, 0, label: "q", width: 4);
        project.Canvas.Connect(a.Id, 0, q.Id, 0);
        project.SaveCanvasAsChip("BUFFER");

        var x = project.Canvas.Add(NodeKind.Input, 0, 0, label: "x", width: 4);
        var buffer = project.Canvas.Add(NodeKind.Chip, 100, 0, type: "BUFFER");
        var y = project.Canvas.Add(NodeKind.Output, 200, 0, label: "y", width: 4);
        project.Canvas.Connect(x.Id, 0, buffer.Id, 0);
        project.Canvas.Connect(buffer.Id, 0, y.Id, 0);
        x.Value = 0b0110;

        using var editor = new Editor(project);
        Assert.Equal(0b0110UL, editor.ValueOf(y));
    }

    [Fact]
    public void ProjectsFromBeforeBusesStillLoad()
    {
        const string old = """
            { "Chips": [], "Canvas": { "NextId": 3, "Wires": [ { "From": 1, "FromPin": 0, "To": 2, "ToPin": 0 } ],
              "Nodes": [ { "Id": 1, "Kind": "Input", "Type": "", "Label": "a", "X": 0, "Y": 0, "Value": true, "IsClock": false },
                         { "Id": 2, "Kind": "Output", "Type": "", "Label": "q", "X": 200, "Y": 0, "Value": false, "IsClock": false } ] } }
            """;
        using var editor = new Editor(Project.Deserialize(old));
        Assert.Equal(1UL, editor.ValueOf(editor.Project.Canvas.Find(2)!));
    }

    [Fact]
    public void SavingWhileEditingKeepsBothCircuits()
    {
        using var editor = new Editor(new Project());
        BuildAnd(editor);
        Place(editor, "OUT", 300, 150);
        editor.Project.OpenChip("AND");

        var loaded = Project.Deserialize(editor.Project.Serialize());
        Assert.Equal("AND", loaded.Editing);
        loaded.CancelEditing();
        Assert.Single(loaded.Canvas.Nodes);
    }

    [Fact]
    public void ChipsGetTheirOwnColorAndItCanBeChanged()
    {
        using var editor = new Editor(new Project());
        BuildAnd(editor);
        BuildPassTop(editor);
        Assert.NotEqual(editor.Project.ColorOf("AND"), editor.Project.ColorOf("PICK"));

        Press(editor, "list.AND");
        Press(editor, "side.color.5");
        Assert.Equal(5, Project.Deserialize(editor.Project.Serialize()).ColorOf("AND"));
    }

    [Fact]
    public void ClockAndRenameWorkFromThePanel()
    {
        using var editor = new Editor(new Project());
        var input = Place(editor, "IN", 200, 200);
        Press(editor, "side.clock");
        Assert.True(input.IsClock);

        Press(editor, "side.rename");
        for (var i = 0; i < 3; i++) editor.KeyDown(EditorKey.Backspace);
        foreach (var character in "tick") editor.TextInput(character);
        Press(editor, "dialog.ok");
        Assert.Equal("tick", input.Label);
    }

    [Fact]
    public void ClicksOnPanelsDoNotReachTheCanvas()
    {
        using var editor = new Editor(new Project());
        var input = Place(editor, "IN", 100, 100);
        editor.MouseMove(new Vector2(600, 10));
        editor.MouseDown(new Vector2(600, 10), PointerButton.Left); // empty toolbar
        editor.MouseUp(new Vector2(600, 10), PointerButton.Left);
        Assert.True(editor.HasButton("side.delete")); // still selected
        Assert.Equal([input], editor.Project.Canvas.Nodes);
    }
}
