using LogicSim.Core;
using Xunit;

namespace LogicSim.Tests;

/// <summary>ROM and RAM in all their sizes, and looking into them while they run.</summary>
public class MemoryTests
{
    public static TheoryData<int, int> Sizes()
    {
        var all = new TheoryData<int, int>();
        foreach (var address in Memory.AddressSizes)
            foreach (var width in Memory.Widths) all.Add(address, width);
        return all;
    }

    private static void Set(Simulation simulation, int first, int width, ulong value)
    {
        for (var i = 0; i < width; i++) simulation.SetInput(first + i, (value >> i & 1) != 0);
    }

    private static ulong Out(Simulation simulation, int width)
    {
        var value = 0UL;
        for (var i = 0; i < width; i++)
            if (simulation.GetOutput(i)) value |= 1UL << i;
        return value;
    }

    private static int[] Some(int addressBits) =>
        [0, 1, 5, (1 << addressBits - 1) - 1, 1 << addressBits - 1, (1 << addressBits) - 2, (1 << addressBits) - 1];

    [Theory, MemberData(nameof(Sizes))]
    public void RomOfEverySizeGivesWhatItHolds(int addressBits, int width)
    {
        var bytes = new byte[Memory.BytesIn(addressBits, width)];
        new Random(5).NextBytes(bytes);
        var simulation = new Simulation(Compiler.Compile(Rom.Build(bytes, addressBits, width)));
        foreach (var address in Some(addressBits))
        {
            Set(simulation, 0, addressBits, (ulong)address);
            simulation.Step();
            var each = width / 8;
            // The first byte is the highest, so it reads as it was written.
            Assert.Equal(Convert.ToHexString(bytes, address * each, each), Out(simulation, width).ToString($"X{width / 4}"));
        }
    }

    [Theory, MemberData(nameof(Sizes))]
    public void RamOfEverySizeKeepsWhatIsWritten(int addressBits, int width)
    {
        var simulation = new Simulation(Compiler.Compile(Ram.Of(addressBits, width)));
        ulong Word(int address) => ((ulong)address * 0x9E3779B97F4A7C15 + 0x8000000000000001) & Node.Highest(width);
        void Drive(int address, ulong data, bool write)
        {
            Set(simulation, 0, addressBits, (ulong)address);
            Set(simulation, addressBits, width, data);
            simulation.SetInput(addressBits + width, write);
            simulation.Step();
        }
        foreach (var address in Some(addressBits))
        {
            Drive(address, Word(address), false);
            Assert.Equal(0UL, Out(simulation, width)); // nothing is written yet
            Drive(address, Word(address), true);
            Assert.Equal(Word(address), Out(simulation, width));
            Drive(address, 0, false);
        }
        foreach (var address in Some(addressBits))
        {
            Drive(address, 0, false);
            Assert.Equal(Word(address), Out(simulation, width));
        }
        simulation.Reset();
        Drive(1, 0, false);
        Assert.Equal(0UL, Out(simulation, width));
    }

    private static int Pin(IReadOnlyList<PinInfo> pins, string name) => Enumerable.Range(0, pins.Count).First(i => pins[i].Name == name);

    // Adds one to what is at address 2 at every tick of the clock, by way of a register.
    private static (Node Ram, Node Output) CountInMemory(Project project)
    {
        var canvas = project.Canvas;
        var address = canvas.Add(NodeKind.Constant, 0, 0, width: 8);
        address.Value = 2;
        var one = canvas.Add(NodeKind.Constant, 0, 100, width: 16);
        one.Value = 1;
        var on = canvas.Add(NodeKind.Constant, 0, 200);
        on.Value = 1;
        var ram = canvas.Add(NodeKind.Chip, 300, 0, Project.RamName, width: 16);
        var register = canvas.Add(NodeKind.Chip, 500, 0, Project.RegisterName, width: 16);
        var add = canvas.Add(NodeKind.Chip, 100, 0, "ADD", width: 16);
        var output = canvas.Add(NodeKind.Output, 700, 0, label: "out", width: 16);
        canvas.Connect(address.Id, 0, ram.Id, 0);
        canvas.Connect(add.Id, 0, ram.Id, 1);
        canvas.Connect(on.Id, 0, ram.Id, 2);
        canvas.Connect(ram.Id, 0, register.Id, Pin(project.PinsOf(register).Inputs, "data"));
        canvas.Connect(register.Id, 0, add.Id, Pin(project.PinsOf(add).Inputs, "a"));
        canvas.Connect(one.Id, 0, add.Id, Pin(project.PinsOf(add).Inputs, "b"));
        canvas.Connect(ram.Id, 0, output.Id, 0);
        return (ram, output);
    }

    [Fact]
    public void RamWorksInALoopAndCanBeLookedInto()
    {
        var project = new Project();
        CountInMemory(project);
        var built = project.Build(project.Canvas);
        var session = new Session(Compiler.Compile(built.Chip));
        session.SetClock(built.ClockInput!.Value, true);
        var port = Assert.Single(session.Program.Memories);
        Assert.Equal((256, 16, true), (port.Memory.Count, port.Memory.Width, port.Memory.Writable));

        session.Advance(1, 5);
        Span<ulong> words = stackalloc ulong[4];
        Assert.Equal((2, true), session.Peek(0, 0, words));
        Assert.Equal([0UL, 0UL, 1UL, 0UL], words.ToArray());
        session.Advance(100, 5); // ten periods of the clock
        session.Peek(0, 0, words);
        Assert.True(session.IsStable);
        Assert.Equal([0UL, 0UL, 11UL, 0UL], words.ToArray());
    }

    [Fact]
    public void MemoryInsideChipsIsFoundWithTheWayToIt()
    {
        var project = new Project();
        CountInMemory(project);
        project.SaveCanvasAsChip("INNER");
        var inner = project.Canvas.Add(NodeKind.Chip, 0, 0, "INNER");
        var end = project.Canvas.Add(NodeKind.Output, 400, 0, label: "out", width: 16);
        project.Canvas.Connect(inner.Id, 0, end.Id, 0);
        project.SaveCanvasAsChip("OUTER");
        project.Canvas.Add(NodeKind.Chip, 0, 0, "OUTER");
        project.Canvas.Add(NodeKind.Chip, 0, 300, "OUTER");
        var rom = project.Canvas.Add(NodeKind.Chip, 0, 600, Project.RomName, width: 8); // wired to nothing, and still there to look at
        rom.Data = "0A0B";

        var built = project.Build(project.Canvas);
        var session = new Session(Compiler.Compile(built.Chip));
        session.SetClock(built.ClockInput!.Value, true);
        session.Advance(100, 5);
        Assert.Equal(["OUTER/INNER/RAM", "OUTER/INNER/RAM", "ROM"], session.Program.Memories.Select(m => string.Join('/', m.Names)));
        Assert.Equal(3, session.Program.Memories.Select(m => m.Path[0]).Distinct().Count());
        Span<ulong> words = stackalloc ulong[3];
        Assert.Equal((2, true), session.Peek(1, 0, words));
        Assert.Equal([0UL, 0UL, 11UL], words.ToArray()); // 1, and then ten rises of the clock
        Assert.Equal((0, false), session.Peek(2, 0, words));
        Assert.Equal([10UL, 11UL, 0UL], words.ToArray());
    }

    [Fact]
    public void SizesAreSavedAndOldFilesKeepTheirs()
    {
        var project = new Project();
        var old = project.Canvas.Add(NodeKind.Chip, 0, 0, Project.RomName); // as saved before there was a choice
        old.Data = string.Concat(Enumerable.Repeat("FF", 256));
        var large = project.Canvas.Add(NodeKind.Chip, 0, 300, Project.RomName, width: 32);
        (large.Address, large.Data) = (16, string.Concat(Enumerable.Repeat("0102", 100_000)));

        var loaded = Project.Deserialize(project.Serialize());
        var (first, second) = (loaded.Canvas.Nodes[0], loaded.Canvas.Nodes[1]);
        Assert.Equal((8, 8), Project.SizeOfMemory(first));
        Assert.Equal([8, 8], new[] { loaded.PinsOf(first).Inputs[0].Width, loaded.PinsOf(first).Outputs[0].Width });
        Assert.Equal((16, 32), Project.SizeOfMemory(second));
        Assert.Equal([16, 32], new[] { loaded.PinsOf(second).Inputs[0].Width, loaded.PinsOf(second).Outputs[0].Width });

        old.Data += "FF"; // one byte too many for it
        Assert.ThrowsAny<Exception>(() => Project.Deserialize(project.Serialize()));
        (old.Data, old.Address) = (null, 5);
        Assert.ThrowsAny<Exception>(() => Project.Deserialize(project.Serialize()));
    }
}
