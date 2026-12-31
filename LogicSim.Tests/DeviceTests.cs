using System.Numerics;
using LogicSim.Core;
using Xunit;

namespace LogicSim.Tests;

public class DeviceTests
{
    /// <summary>One input pin of the chip for every bit of a device.</summary>
    private static (Session Session, Source[] Pins) Harness(int bits)
    {
        var chip = new Chip("harness");
        var pins = Enumerable.Range(0, bits).Select(i => chip.AddInput($"i{i}")).ToArray();
        return (new Session(Compiler.Compile(chip)), pins);
    }

    private static void Drive(Session session, int bits, int count)
    {
        for (var i = 0; i < count; i++) session.SetInput(i, (bits >> i & 1) != 0);
        session.Advance(1, 500);
    }

    private static int Pixel(int x, int y, bool on = true, bool write = false, bool clear = false) =>
        x | y << 4 | (on ? 1 << 8 : 0) | (write ? 1 << 9 : 0) | (clear ? 1 << 10 : 0);

    [Fact]
    public void ScreenKeepsPixelsWrittenOnTheRisingEdge()
    {
        var (session, pins) = Harness(11);
        var screen = new PixelScreen([.. pins.Select(p => (Source?)p)]);
        session.Attach(screen);

        Drive(session, Pixel(3, 5), 11);
        Assert.False(screen[3, 5]);
        Drive(session, Pixel(3, 5, write: true), 11);
        Assert.True(screen[3, 5]);

        // Holding write high and moving does nothing more.
        Drive(session, Pixel(7, 1, write: true), 11);
        Assert.False(screen[7, 1]);
        Assert.True(screen[3, 5]);

        // The address is the one from before the edge, as a flip-flop would see it.
        Drive(session, Pixel(7, 1), 11);
        Drive(session, Pixel(8, 1, write: true), 11);
        Assert.True(screen[7, 1]);
        Assert.False(screen[8, 1]);

        Drive(session, Pixel(3, 5, on: false), 11);
        Drive(session, Pixel(3, 5, on: false, write: true), 11);
        Assert.False(screen[3, 5]);

        Drive(session, Pixel(0, 0, clear: true), 11);
        Assert.False(screen[7, 1]);
    }

    [Fact]
    public void LcdDrawsOnlyWhatFitsItsSize()
    {
        var (session, pins) = Harness(19);
        var screen = new PixelLcd([.. pins.Select(p => (Source?)p)], 6); // 128 by 64
        session.Attach(screen);

        void Write(int x, int y)
        {
            Drive(session, x | y << 8 | 1 << 16, 19);
            Drive(session, x | y << 8 | 1 << 16 | 1 << 17, 19);
        }
        Write(127, 63);
        Write(200, 10);

        Assert.True(screen[127, 63]);
        Assert.False(screen[200 - 128, 11]); // not wrapped round on to the next line
    }

    [Fact]
    public void RgbLcdKeepsTheColorOfEachDot()
    {
        var (session, pins) = Harness(42);
        var screen = new RgbLcd([.. pins.Select(p => (Source?)p)], 1); // 16 by 16
        session.Attach(screen);

        void Set(long bits)
        {
            for (var i = 0; i < 42; i++) session.SetInput(i, (bits >> i & 1) != 0);
            session.Advance(1, 500);
        }
        var dot = 3L | 5L << 8 | 0x12L << 16 | 0x34L << 24 | 0xABL << 32;
        Set(dot);
        Set(dot | 1L << 40); // write
        Assert.Equal(0x1234AB, screen[3, 5]);

        Set(1L << 41); // clear
        Assert.Equal(0, screen[3, 5]);
    }

    [Fact]
    public void TextLcdWritesLinesAndScrolls()
    {
        var (session, pins) = Harness(10);
        var screen = new TextLcd([.. pins.Select(p => (Source?)p)], 0); // 16 by 2
        session.Attach(screen);

        void Type(string text)
        {
            foreach (var c in text)
            {
                Drive(session, c, 10);
                Drive(session, c | 1 << 8, 10);
            }
        }
        Type("one\ntwx\bo");
        Assert.Equal("one", screen.Line(0).TrimEnd());
        Assert.Equal("two", screen.Line(1).TrimEnd());

        Type("\nthree");
        Assert.Equal("two", screen.Line(0).TrimEnd());
        Assert.Equal("three", screen.Line(1).TrimEnd());

        Drive(session, 1 << 9, 10);
        Assert.Equal("", screen.Line(0).TrimEnd());
    }

    [Fact]
    public void BuzzerDoesNotMissAShortPulse()
    {
        var (session, pins) = Harness(5);
        var buzzer = new Buzzer([.. pins.Select(p => (Source?)p)]);
        session.Attach(buzzer);

        Drive(session, 0, 5);
        Assert.Equal(-1, buzzer.TakeNote());
        Drive(session, 1 | 7 << 1, 5); // on, note 7
        Drive(session, 0, 5);          // and off again before anyone looks
        Assert.Equal(7, buzzer.TakeNote());
        Assert.Equal(-1, buzzer.TakeNote());
        Drive(session, 1, 5);
        Assert.Equal(0, buzzer.TakeNote());
        Assert.Equal(0, buzzer.TakeNote()); // still held
    }

    private static void Press(Editor editor, string button)
    {
        var at = editor.ButtonPosition(button);
        editor.MouseMove(at);
        editor.MouseDown(at, PointerButton.Left);
        editor.MouseUp(at, PointerButton.Left);
    }

    [Fact]
    public void BuzzerOnTheCanvasSoundsUnlessTurnedOff()
    {
        var project = new Project();
        var input = project.Canvas.Add(NodeKind.Input, 0, 0, label: "a");
        var buzzer = project.Canvas.Add(NodeKind.Buzzer, 200, 0);
        project.Canvas.Connect(input.Id, 0, buzzer.Id, 0);
        input.Value = 1;

        using var editor = new Editor(project);
        Assert.Equal(1, editor.SoundingNotes());
        Press(editor, "tool.mute");
        Assert.Equal(0, editor.SoundingNotes());
    }

    [Fact]
    public void DevicesArePlacedFromTheListAndSurviveSaving()
    {
        using var editor = new Editor(new Project());
        Press(editor, "list.@lcds");
        string[] items = ["@led", "@segments", "@number", "@matrix", "@screen", "@buzzer"];
        for (var i = 0; i < items.Length; i++)
        {
            if (items[i] == "@buzzer") Press(editor, "list.@lcds"); // folded again, to bring this one up
            Press(editor, "list." + items[i]);
            var at = editor.ToScreen(new Vector2(100 + i % 3 * 220, 100 + i / 3 * 220));
            editor.MouseMove(at);
            editor.MouseDown(at, PointerButton.Left);
            editor.MouseUp(at, PointerButton.Left);
        }

        var loaded = Project.Deserialize(editor.Project.Serialize());
        Assert.Equal(
            [NodeKind.Led, NodeKind.Segments, NodeKind.Number, NodeKind.Matrix, NodeKind.Screen, NodeKind.Buzzer],
            loaded.Canvas.Nodes.Select(n => n.Kind));
        Assert.Equal(4, loaded.Canvas.Nodes[2].Width);
    }

    [Fact]
    public void LcdSizeIsChosenInThePropertiesAndSaved()
    {
        using var editor = new Editor(new Project());
        Press(editor, "list.@lcds");
        Press(editor, "list.@lcd");
        var at = editor.ToScreen(new Vector2(200, 100));
        editor.MouseMove(at);
        editor.MouseDown(at, PointerButton.Left);
        editor.MouseUp(at, PointerButton.Left);

        Press(editor, "side.size.6");
        Assert.Equal(6, Project.Deserialize(editor.Project.Serialize()).Canvas.Nodes[0].Size);
        editor.Undo();
        Assert.Equal(4, editor.Project.Canvas.Nodes[0].Size);
    }

    [Fact]
    public void DevicesInsideAChipAreIgnored()
    {
        var project = new Project();
        var a = project.Canvas.Add(NodeKind.Input, 0, 0, label: "a");
        var led = project.Canvas.Add(NodeKind.Led, 100, 0);
        var q = project.Canvas.Add(NodeKind.Output, 200, 0, label: "q");
        project.Canvas.Connect(a.Id, 0, led.Id, 0);
        project.Canvas.Connect(a.Id, 0, q.Id, 0);
        project.SaveCanvasAsChip("WITH LED");

        var chip = project.ChipNamed("WITH LED");
        Assert.Single(chip.Inputs);
        Assert.Single(chip.Outputs);
        Assert.Empty(chip.Parts);
    }
}
