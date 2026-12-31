using LogicSim.Core;
using Xunit;

namespace LogicSim.Tests;

public class DefaultTests
{
    // Saves a chip that passes its one input straight through.
    private static Project Buffer(ulong? value = null, bool clock = false, int width = 1)
    {
        var project = new Project();
        var input = project.Canvas.Add(NodeKind.Input, 0, 0, label: "in", width: width);
        (input.Default, input.DefaultClock) = (value, clock);
        var output = project.Canvas.Add(NodeKind.Output, 200, 0, label: "out", width: width);
        project.Canvas.Connect(input.Id, 0, output.Id, 0);
        project.SaveCanvasAsChip("PASS");
        return project;
    }

    private static (Session Session, BuiltCircuit Built, Node Out) Run(Project project, int width = 1, string chip = "PASS")
    {
        var part = project.Canvas.Add(NodeKind.Chip, 0, 0, chip);
        var output = project.Canvas.Add(NodeKind.Output, 200, 0, label: "out", width: width);
        project.Canvas.Connect(part.Id, 0, output.Id, 0);
        var built = project.Build(project.Canvas);
        var session = new Session(Compiler.Compile(built.Chip));
        if (built.ClockInput is { } clock) session.SetClock(clock, true);
        return (session, built, output);
    }

    private static ulong Read((Session Session, BuiltCircuit Built, Node Out) run, int width = 1)
    {
        ulong value = 0;
        for (var i = 0; i < width; i++)
            if (run.Session.Read(run.Built.Chip.Wires[new Sink(Chip.Self, i)])) value |= 1UL << i;
        return value;
    }

    [Theory]
    [InlineData(1, 1UL)]
    [InlineData(8, 170UL)]
    public void UnwiredPinReadsItsDefault(int width, ulong value)
    {
        var run = Run(Project.Deserialize(Buffer(value, width: width).Serialize()), width);
        run.Session.Advance(1, 1);
        Assert.Equal(value, Read(run, width));
    }

    [Fact]
    public void UnwiredPinCanFollowTheClockThroughChipsInsideChips()
    {
        var project = Buffer(clock: true);
        var inner = project.Canvas.Add(NodeKind.Chip, 0, 0, "PASS");
        var output = project.Canvas.Add(NodeKind.Output, 200, 0, label: "out");
        project.Canvas.Connect(inner.Id, 0, output.Id, 0);
        project.SaveCanvasAsChip("OUTER");

        var run = Run(project, chip: "OUTER");
        var seen = new List<ulong>();
        for (var tick = 0; tick < 4; tick++)
        {
            run.Session.Advance(1, 1);
            seen.Add(Read(run));
        }
        Assert.Equal([0UL, 1, 0, 1], seen);
    }
}
