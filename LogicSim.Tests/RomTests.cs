using LogicSim.Core;
using Xunit;

namespace LogicSim.Tests;

public class RomTests
{
    [Fact]
    public void EveryAddressGivesItsByte()
    {
        var bytes = new byte[Rom.Size];
        new Random(1).NextBytes(bytes.AsSpan(0, 200)); // the rest stays zero
        var simulation = new Simulation(Compiler.Compile(Rom.Build(bytes)));

        for (var address = 0; address < Rom.Size; address++)
        {
            for (var i = 0; i < 8; i++) simulation.SetInput(i, (address >> i & 1) != 0);
            simulation.Step();
            var data = 0;
            for (var i = 0; i < 8; i++)
                if (simulation.GetOutput(i)) data |= 1 << i;
            Assert.Equal(bytes[address], data);
        }
    }

    [Fact]
    public void HexIsReadWithCommentsAndMistakesAreReported()
    {
        Assert.Equal(new byte[] { 1, 10, 255, 7 }, Rom.Parse("01 0A, 0xFF ; load\n# nothing\n7", out _)!);
        Assert.Equal(new byte[] { 255, 0, 255 }, Rom.Parse("FF00FF", out _)!);
        Assert.Null(Rom.Parse("ABC", out _));
        Assert.Null(Rom.Parse("01 XY", out var problem));
        Assert.Contains("XY", problem);
    }

    [Fact]
    public void PastedBytesAreSavedAndWorkInsideAChip()
    {
        var project = new Project();
        var rom = project.Canvas.Add(NodeKind.Chip, 200, 200, Project.RomName);
        using var editor = new Editor(project) { ReadClipboard = () => "2A 2B" };

        var at = editor.ToScreen(new System.Numerics.Vector2(rom.X + 40, rom.Y + 8));
        editor.MouseMove(at);
        editor.MouseDown(at, PointerButton.Left);
        editor.MouseUp(at, PointerButton.Left);
        var paste = editor.ButtonPosition("side.rom.paste");
        editor.MouseDown(paste, PointerButton.Left);
        editor.MouseUp(paste, PointerButton.Left);
        Assert.Equal("2A2B", rom.Data);

        var output = project.Canvas.Add(NodeKind.Output, 500, 200, label: "out", width: 8);
        project.Canvas.Connect(rom.Id, 0, output.Id, 0);
        project.SaveCanvasAsChip("PROGRAM");
        var loaded = Project.Deserialize(project.Serialize());
        var simulation = new Simulation(Compiler.Compile(loaded.ChipNamed("PROGRAM")));
        simulation.Step();
        Assert.True(simulation.GetOutput(1) && simulation.GetOutput(3) && simulation.GetOutput(5)); // 0x2A
    }
}
