using System.Numerics;
using LogicSim.Core;
using SkiaSharp;
using Xunit;

namespace LogicSim.Tests;

/// <summary>Numbers in hex on inputs and outputs, choosing the size of memory, and the window that shows what is in it.</summary>
public sealed class MemoryViewTests : IDisposable
{
    private readonly Project _project = new();
    private readonly SKSurface _surface = SKSurface.Create(new SKImageInfo(1280, 800));
    private Editor? _editor;
    private string _clipboard = "";

    public void Dispose()
    {
        _editor?.Dispose();
        _surface.Dispose();
    }

    private Circuit Canvas => _project.Canvas;
    private Editor Editor
    {
        get
        {
            if (_editor is not null) return _editor;
            _editor = new Editor(_project) { ReadClipboard = () => _clipboard, WriteClipboard = t => _clipboard = t };
            _editor.KeyDown(EditorKey.Space); // time stands still unless a test moves it
            return _editor;
        }
    }

    private void Draw() => Editor.Draw(_surface.Canvas, 1280, 800);

    private void Click(Vector2 at)
    {
        Editor.MouseMove(at);
        Editor.MouseDown(at, PointerButton.Left);
        Editor.MouseUp(at, PointerButton.Left);
        Draw();
    }

    private void Press(string button) => Click(Editor.ButtonPosition(button));
    private void ClickDigit(Node node, int digit) => Click(Editor.ToScreen(Editor.DigitPosition(node, digit)));
    private void Select(Node node) => Click(Editor.ToScreen(new Vector2(node.X + 40, node.Y + 8)));

    private void Type(string text)
    {
        foreach (var letter in text) Editor.TextInput(letter);
    }

    // ---- hex ------------------------------------------------------------------------------

    [Theory, InlineData(32), InlineData(64)]
    public void WideInputsAreTypedInHex(int width)
    {
        var input = Canvas.Add(NodeKind.Input, 100, 100, label: "in", width: width);
        var output = Canvas.Add(NodeKind.Output, 500, 100, label: "out", width: width);
        Canvas.Connect(input.Id, 0, output.Id, 0);
        Draw();

        ClickDigit(input, 7);
        Assert.True(Editor.IsPrompting); // so that A to F are not shortcuts
        Type("dEadx B3ef");
        Assert.Equal(0xDEADB3EFUL, input.Value);
        Editor.Session.Advance(1, 500);
        Assert.Equal(0xDEADB3EFUL, Editor.ValueOf(output));

        ClickDigit(input, 2);
        Type("0");
        Assert.Equal(0xDEADB0EFUL, input.Value);
        Editor.KeyDown(EditorKey.Up); // now on digit 1
        Assert.Equal(0xDEADB0FFUL, input.Value);
        Editor.KeyDown(EditorKey.Up); // carries
        Assert.Equal(0xDEADB10FUL, input.Value);
        Editor.KeyDown(EditorKey.Left);
        Editor.KeyDown(EditorKey.Backspace);
        Assert.Equal(0xDEADB00FUL, input.Value);
        Editor.KeyDown(EditorKey.Backspace);
        Assert.Equal(0xDEAD000FUL, input.Value);

        Editor.KeyDown(EditorKey.Escape);
        Assert.False(Editor.IsPrompting);
        ClickDigit(output, 0); // only shows
        Assert.False(Editor.IsPrompting);
        Draw();
    }

    [Fact]
    public void AWholeNumberIsPastedOrTyped()
    {
        var input = Canvas.Add(NodeKind.Input, 100, 100, label: "in", width: 32);
        Draw();
        ClickDigit(input, 0);
        _clipboard = " 0x1234_5678\n";
        Editor.KeyDown(EditorKey.Paste);
        Assert.Equal(0x12345678UL, input.Value);
        _clipboard = "100";
        Editor.KeyDown(EditorKey.Paste);
        Assert.Equal(0x100UL, input.Value); // the digits are hex
        _clipboard = "123456789";
        Editor.KeyDown(EditorKey.Paste);
        _clipboard = "hello";
        Editor.KeyDown(EditorKey.Paste);
        Assert.Equal(0x100UL, input.Value);
        Editor.KeyDown(EditorKey.Copy);
        Assert.Equal("00000100", _clipboard);

        Press("side.value");
        Assert.Equal("0x00000100", Editor.PromptText);
        Type("4294967296");
        Editor.KeyDown(EditorKey.Enter);
        Assert.NotNull(Editor.PromptText); // one too many
        Editor.KeyDown(EditorKey.SelectAll);
        Type("4294967295");
        Editor.KeyDown(EditorKey.Enter);
        Assert.Null(Editor.PromptText);
        Assert.Equal(uint.MaxValue, input.Value);
    }

    [Fact]
    public void HexOrBitsIsAChoiceAndTheWireStaysPut()
    {
        var input = Canvas.Add(NodeKind.Input, 100, 100, label: "in", width: 16);
        var output = Canvas.Add(NodeKind.Output, 600, 100, label: "out", width: 16);
        Canvas.Connect(input.Id, 0, output.Id, 0);
        Assert.False(input.ShowsHex);
        Draw();
        var before = (Editor.PinPosition(input, 0, true), Editor.PinPosition(output, 0, false));

        Select(input);
        Press("side.hex");
        Select(output);
        Press("side.hex");
        Assert.True(input.ShowsHex && output.ShowsHex);
        Assert.Equal(before, (Editor.PinPosition(input, 0, true), Editor.PinPosition(output, 0, false)));
        Assert.True(Project.Deserialize(_project.Serialize()).Canvas.Nodes.All(n => n.ShowsHex));

        Editor.KeyDown(EditorKey.Undo);
        Assert.False(Canvas.Find(output.Id)!.ShowsHex);
        Select(Canvas.Find(input.Id)!);
        Press("side.bits");
        Assert.False(Canvas.Find(input.Id)!.ShowsHex);
        Assert.Null(Canvas.Find(input.Id)!.Hex);
    }

    // ---- sizes ----------------------------------------------------------------------------

    [Fact]
    public void SizesOfMemoryAreChosenAndUndone()
    {
        var address = Canvas.Add(NodeKind.Input, 100, 100, label: "a", width: 8);
        var rom = Canvas.Add(NodeKind.Chip, 400, 100, Project.RomName, width: 8);
        rom.Data = string.Concat(Enumerable.Repeat("AB", 100));
        Canvas.Connect(address.Id, 0, rom.Id, 0);
        Draw();
        Assert.Equal(256 * 8, Editor.Transistors);

        Select(rom);
        Press("side.width.32");
        Assert.Equal((8, 32), Project.SizeOfMemory(rom));
        Assert.Single(Canvas.Wires); // the address is as wide as before
        Press("side.address.16");
        Assert.Equal((16, 32), Project.SizeOfMemory(rom));
        Assert.Empty(Canvas.Wires);
        Assert.Equal(65536L * 32, Editor.Transistors);
        Assert.Equal(200, rom.Data!.Length);

        Press("side.address.4");
        Assert.Equal(128, rom.Data.Length); // 16 of 4 bytes each
        Editor.KeyDown(EditorKey.Undo);
        Assert.Equal(200, Canvas.Find(rom.Id)!.Data!.Length);
        Editor.KeyDown(EditorKey.Undo);
        Assert.Single(Canvas.Wires);
    }

    [Fact]
    public void AsMuchCanBePastedAsFits()
    {
        var rom = Canvas.Add(NodeKind.Chip, 400, 100, Project.RomName, width: 16);
        Draw();
        Select(rom);
        _clipboard = string.Concat(Enumerable.Repeat("0102", 256));
        Press("side.rom.paste");
        Assert.Equal(1024, rom.Data!.Length);
        _clipboard += "03";
        Press("side.rom.paste");
        Assert.Equal(1024, rom.Data.Length);
        Press("side.rom.copy");
        Assert.StartsWith("0102 0102 0102 0102\n", _clipboard);
        Assert.NotNull(Editor.LoadRom(rom.Id, new byte[513]));
        Assert.Null(Editor.LoadRom(rom.Id, new byte[512]));
    }

    // ---- looking inside -------------------------------------------------------------------

    private (Node Address, Node Data, Node Write, Node Ram) Writable()
    {
        var address = Canvas.Add(NodeKind.Input, 0, 0, label: "address", width: 8);
        var data = Canvas.Add(NodeKind.Input, 0, 100, label: "data", width: 8);
        var write = Canvas.Add(NodeKind.Input, 0, 200, label: "write");
        var ram = Canvas.Add(NodeKind.Chip, 250, 60, Project.RamName, width: 8);
        Canvas.Connect(address.Id, 0, ram.Id, 0);
        Canvas.Connect(data.Id, 0, ram.Id, 1);
        Canvas.Connect(write.Id, 0, ram.Id, 2);
        return (address, data, write, ram);
    }

    [Fact]
    public void TheMemoryWindowFollowsWhatIsWritten()
    {
        var (address, data, write, ram) = Writable();
        (address.Value, data.Value, write.Value) = (0xC5, 0x41, 1);
        Assert.Null(Editor.Peeked);
        Select(ram);
        Press("side.peek");
        Assert.Equal(0, Editor.Peeked);
        Editor.Session.Advance(1, 500);
        Draw();
        Assert.Null(Editor.PeekPosition(0)); // it went to where the writing is
        var at = Editor.PeekPosition(0xC5)!.Value;
        Editor.HintDelay = 0;
        Editor.MouseMove(at);
        Draw();
        Span<ulong> words = stackalloc ulong[1];
        Assert.Equal((0xC5, true), Editor.Session.Peek(0, 0xC5, words));
        Assert.Equal(0x41UL, words[0]);

        Editor.Scroll(200); // up to the start, and it stays there
        Draw();
        Assert.NotNull(Editor.PeekPosition(0));
        Assert.Null(Editor.PeekPosition(0xC5));
        Press("peek.follow");
        Draw();
        Assert.NotNull(Editor.PeekPosition(0xC5));

        Press("peek.goto");
        Type("1f");
        Editor.KeyDown(EditorKey.Enter);
        Draw();
        Assert.NotNull(Editor.PeekPosition(0x1F));
        Press("peek.goto");
        Type("100");
        Editor.KeyDown(EditorKey.Enter);
        Assert.NotNull(Editor.PromptText);
        Editor.KeyDown(EditorKey.Escape);

        Press("peek.close");
        Assert.Null(Editor.Peeked);
    }

    [Fact]
    public void ClicksOnTheMemoryWindowDoNotReachTheCircuit()
    {
        var (_, _, _, ram) = Writable();
        Draw();
        Select(ram);
        Editor.KeyDown(EditorKey.Memory);
        Draw();
        var before = Editor.ToScreen(Vector2.Zero);
        var cell = Editor.PeekPosition(20)!.Value;
        Click(cell);
        Editor.MouseMove(cell);
        Editor.Scroll(-1);
        Assert.Equal(before, Editor.ToScreen(Vector2.Zero));
        Assert.True(Editor.HasButton("side.peek")); // it is still selected

        // Dragged by its title.
        var close = Editor.ButtonPosition("peek.close");
        var title = close - new Vector2(150, 0);
        Editor.MouseMove(title);
        Editor.MouseDown(title, PointerButton.Left);
        Editor.MouseMove(title + new Vector2(-100, 60));
        Editor.MouseUp(title + new Vector2(-100, 60), PointerButton.Left);
        Assert.Equal(close + new Vector2(-100, 60), Editor.ButtonPosition("peek.close"));
        Editor.KeyDown(EditorKey.Memory);
        Assert.Null(Editor.Peeked);
    }

    [Fact]
    public void DoubleClickLooksIntoMemoryAndTheRestIsAStepAway()
    {
        var (_, _, _, ram) = Writable();
        var rom = Canvas.Add(NodeKind.Chip, 250, 400, Project.RomName, width: 64);
        (rom.Address, rom.Data) = (16, "0123456789ABCDEF");
        Draw();
        var on = Editor.ToScreen(new Vector2(rom.X + 40, rom.Y + 8));
        Click(on);
        Click(on);
        var first = Editor.Peeked;
        Assert.Equal(64, Editor.Session.Program.Memories[first!.Value].Memory.Width);
        Press("peek.after");
        Assert.NotEqual(first, Editor.Peeked);
        Press("peek.before");
        Assert.Equal(first, Editor.Peeked);

        // It is the same one after the circuit was changed, and another one once it is gone.
        Select(ram);
        Editor.KeyDown(EditorKey.Delete);
        Draw();
        Assert.Equal(64, Editor.Session.Program.Memories[Editor.Peeked!.Value].Memory.Width);
        Editor.KeyDown(EditorKey.Undo);
        Select(Canvas.Find(rom.Id)!);
        Editor.KeyDown(EditorKey.Delete);
        Draw();
        Assert.Equal(8, Editor.Session.Program.Memories[Editor.Peeked!.Value].Memory.Width);
        Editor.KeyDown(EditorKey.SelectAll);
        Editor.KeyDown(EditorKey.Delete);
        Draw();
        Assert.Null(Editor.Peeked);
        Assert.False(Editor.HasButton("peek.close"));
    }

    [Fact]
    public void MemoryInsideAChipCanBeLookedAt()
    {
        var rom = Canvas.Add(NodeKind.Chip, 0, 0, Project.RomName, width: 8);
        rom.Data = "2A";
        var output = Canvas.Add(NodeKind.Output, 300, 0, label: "out", width: 8);
        Canvas.Connect(rom.Id, 0, output.Id, 0);
        _project.SaveCanvasAsChip("STORE");
        var chip = _project.Canvas.Add(NodeKind.Chip, 100, 100, "STORE");
        Draw();
        Select(chip);
        Press("side.peek");
        Assert.Equal(["STORE", "ROM"], Editor.Session.Program.Memories[Editor.Peeked!.Value].Names.Select(Project.TitleOf));
        Draw();
    }
}
