using LogicSim.Core;
using Xunit;

namespace LogicSim.Tests;

public class GateTests
{
    [Theory]
    [InlineData("gate:NOT", "1010")]
    [InlineData("gate:AND", "0001")]
    [InlineData("gate:OR", "0111")]
    [InlineData("gate:NOR", "1000")]
    [InlineData("gate:XOR", "0110")]
    [InlineData("gate:XNOR", "1001")]
    public void BuiltInGatesFollowTheirTruthTables(string gate, string outputs)
    {
        var simulation = new Simulation(Compiler.Compile(new Project().ChipNamed(gate)));
        for (var row = 0; row < 4; row++)
        {
            simulation.SetInput(0, (row & 1) != 0);
            if (gate != "gate:NOT") simulation.SetInput(1, (row & 2) != 0);
            simulation.Step();
            Assert.Equal(outputs[row] == '1', simulation.GetOutput(0));
        }
    }

    [Fact]
    public void DraggingBetweenTwoInputsSharesTheSignal()
    {
        var project = new Project();
        var source = project.Canvas.Add(NodeKind.Input, 100, 100, label: "d");
        var first = project.Canvas.Add(NodeKind.Chip, 300, 100, "NAND");
        var second = project.Canvas.Add(NodeKind.Chip, 300, 300, "NAND");
        using var editor = new Editor(project);

        void DragPins()
        {
            var from = editor.ToScreen(editor.PinPosition(first, 1, false));
            var to = editor.ToScreen(editor.PinPosition(second, 0, false));
            editor.MouseMove(from);
            editor.MouseDown(from, PointerButton.Left);
            editor.MouseMove(to);
            editor.MouseUp(to, PointerButton.Left);
        }

        DragPins(); // nothing feeds either yet
        Assert.Empty(project.Canvas.Wires);

        project.Canvas.Connect(source.Id, 0, first.Id, 1);
        DragPins();
        Assert.Contains(project.Canvas.Wires, w => w.From == source.Id && w.To == second.Id && w.ToPin == 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public void MuxPassesTheSelectedInput(int width)
    {
        var chip = new Project().ChipNamed("MUX", width);
        var simulation = new Simulation(Compiler.Compile(chip));
        for (var i = 0; i < width; i++) simulation.SetInput(i, true); // I0 all ones, I1 all zeros

        foreach (var select in new[] { false, true })
        {
            simulation.SetInput(2 * width, select);
            simulation.Step();
            for (var i = 0; i < width; i++) Assert.Equal(!select, simulation.GetOutput(i));
        }
    }

    [Fact]
    public void AGateSitsBesideAChipOfTheSameName()
    {
        var project = new Project();
        project.Canvas.Add(NodeKind.Output, 0, 0, label: "mine");
        project.SaveCanvasAsChip("AND");
        project.Canvas.Add(NodeKind.Chip, 0, 0, type: "gate:AND");

        var loaded = Project.Deserialize(project.Serialize());
        Assert.Equal(2, loaded.ChipNamed("gate:AND").Inputs.Count);
        Assert.Empty(loaded.ChipNamed("AND").Inputs);
    }
}
