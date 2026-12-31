using LogicSim.Core;
using Xunit;

namespace LogicSim.Tests;

/// <summary>The built-in parts, each checked against what it should do written out in C#.</summary>
public class PartTests
{
    // A part alone, with its pins set and read as whole numbers.
    private sealed class Bench
    {
        private readonly NodePins _pins;
        private readonly Simulation _simulation;

        public Bench(string name, int width, bool optimize = true)
        {
            var project = new Project();
            _pins = project.PinsOfChip(name, width);
            var chip = project.ChipNamed(name, width);
            Assert.Equal(_pins.Inputs.Sum(p => p.Width), chip.Inputs.Count);
            Assert.Equal(_pins.Outputs.Sum(p => p.Width), chip.Outputs.Count);
            _simulation = new Simulation(Compiler.Compile(chip, new CompileOptions { Optimize = optimize }));
        }

        public ulong this[string pin]
        {
            set
            {
                var at = _pins.Inputs.TakeWhile(p => p.Name != pin).Sum(p => p.Width);
                for (var i = 0; i < _pins.Inputs.First(p => p.Name == pin).Width; i++) _simulation.SetInput(at + i, (value >> i & 1) != 0);
            }
            get
            {
                var at = _pins.Outputs.TakeWhile(p => p.Name != pin).Sum(p => p.Width);
                return Enumerable.Range(0, _pins.Outputs.First(p => p.Name == pin).Width)
                    .Aggregate(0UL, (sum, i) => sum | (_simulation.GetOutput(at + i) ? 1UL << i : 0));
            }
        }

        public void Step()
        {
            _simulation.Step();
            Assert.True(_simulation.IsStable);
        }
    }

    private static ulong Any(Random random, int width) => (ulong)random.NextInt64(long.MinValue, long.MaxValue) & Node.Highest(width);

    public static TheoryData<int, bool> WidthsBothWays()
    {
        var data = new TheoryData<int, bool>();
        foreach (var width in Node.Widths) { data.Add(width, true); data.Add(width, false); }
        return data;
    }

    [Theory, MemberData(nameof(WidthsBothWays))]
    public void RegisterDoesAsItsModel(int width, bool optimize)
    {
        var bench = new Bench(Project.RegisterName, width, optimize);
        var random = new Random(width);
        var (stored, clock) = (0UL, false);
        bench.Step();
        Assert.Equal(0UL, bench["out"]);
        for (var i = 0; i < 2000; i++)
        {
            var (data, write, reset, next) = (Any(random, width), random.Next(2) == 0, random.Next(8) == 0, random.Next(2) == 0);
            // What is there when the clock rises counts, so it is set up while the clock still rests.
            (bench["data"], bench["write"], bench["reset"]) = (data, write ? 1UL : 0, reset ? 1UL : 0);
            bench.Step();
            if (reset) stored = 0;
            Assert.Equal(stored, bench["out"]);
            bench["clk"] = next ? 1UL : 0;
            bench.Step();
            if (next && !clock && write && !reset) stored = data;
            clock = next;
            Assert.Equal(stored, bench["out"]);
        }
    }

    [Theory, MemberData(nameof(WidthsBothWays))]
    public void CounterDoesAsItsModel(int width, bool optimize)
    {
        var bench = new Bench(Project.CounterName, width, optimize);
        var random = new Random(width);
        var (count, clock, mask) = (0UL, false, Node.Highest(width));
        bench.Step();
        Assert.Equal(0UL, bench["out"]);
        for (var i = 0; i < 2000; i++)
        {
            var (data, load, enable, reset, next) =
                (Any(random, width), random.Next(6) == 0, random.Next(4) != 0, random.Next(20) == 0, random.Next(4) != 0 ^ clock);
            (bench["data"], bench["load"], bench["enable"], bench["reset"]) = (data, load ? 1UL : 0, enable ? 1UL : 0, reset ? 1UL : 0);
            bench.Step();
            if (reset) count = 0;
            Assert.Equal(count, bench["out"]);
            bench["clk"] = next ? 1UL : 0;
            bench.Step();
            if (next && !clock && !reset) count = load ? data : enable ? (count + 1) & mask : count;
            clock = next;
            Assert.Equal(count, bench["out"]);
            Assert.Equal(enable && count == mask ? 1UL : 0, bench["carry"]);
        }
    }

    [Fact]
    public void ARegisterStaysEmptyIfTheClockIsHighFromTheStart()
    {
        var bench = new Bench(Project.RegisterName, 8) { ["data"] = 0xFF, ["write"] = 1, ["clk"] = 1 };
        bench.Step();
        Assert.Equal(0UL, bench["out"]);
    }

    [Theory, InlineData(4), InlineData(8)]
    public void WideMultiplexersPassTheChosenInput(int ways)
    {
        foreach (var width in Node.Widths)
        {
            var bench = new Bench($"part:MUX {ways}-1", width);
            var values = Enumerable.Range(0, ways).Select(i => (ulong)(i + 1) * 0x9E3779B97F4A7C15 & Node.Highest(width)).ToArray();
            for (var i = 0; i < ways; i++) bench[$"I{i}"] = values[i];
            for (var chosen = 0; chosen < ways; chosen++)
            {
                for (var line = 0; 1 << line < ways; line++) bench[$"S{line}"] = (ulong)(chosen >> line & 1);
                bench.Step();
                Assert.Equal(values[chosen], bench["out"]);
            }
        }
    }

    [Theory, InlineData("part:DECODER 2-4 EN", 2), InlineData("part:DECODER 3-8 EN", 3), InlineData("part:DECODER 4-16", 4)]
    public void DecodersCanBeSwitchedOff(string name, int lines)
    {
        var bench = new Bench(name, 1);
        for (var value = 0; value < 1 << lines; value++)
            for (var enable = 0UL; enable < 2; enable++)
            {
                for (var i = 0; i < lines; i++) bench[$"a{i}"] = (ulong)(value >> i & 1);
                bench["enable"] = enable;
                bench.Step();
                for (var y = 0; y < 1 << lines; y++) Assert.Equal(y == value ? enable : 0, bench[$"y{y}"]);
            }
    }

    [Theory, InlineData("part:ENCODER 4-2", 2), InlineData("part:ENCODER 8-3", 3)]
    public void EncodersNumberTheHighestInput(string name, int lines)
    {
        var bench = new Bench(name, 1);
        for (var asked = 0; asked < 1 << (1 << lines); asked++)
        {
            for (var i = 0; i < 1 << lines; i++) bench[$"d{i}"] = (ulong)(asked >> i & 1);
            bench.Step();
            Assert.Equal(asked == 0 ? 0UL : 1, bench["valid"]);
            var number = Enumerable.Range(0, lines).Sum(i => (int)bench[$"a{i}"] << i);
            Assert.Equal(asked == 0 ? 0 : (int)Math.Log2(asked), number);
        }
    }

    [Theory, InlineData(4), InlineData(8), InlineData(16), InlineData(32), InlineData(64)]
    public void ShifterShiftsBothWays(int width)
    {
        var bench = new Bench(Project.ShifterName, width);
        var random = new Random(1);
        var mask = Node.Highest(width);
        for (var i = 0; i < 40; i++)
        {
            var data = Any(random, width);
            foreach (var amount in width <= 16 ? Enumerable.Range(0, 16) : [.. Enumerable.Range(0, width + 1), 128, 255])
            {
                (bench["data"], bench["amount"]) = (data, (ulong)amount);
                bench["right"] = 0;
                bench.Step();
                Assert.Equal(amount >= width ? 0 : data << amount & mask, bench["out"]);
                bench["right"] = 1;
                bench.Step();
                Assert.Equal(amount >= width ? 0 : data >> amount, bench["out"]);
            }
        }
    }

    [Theory, InlineData("gate:AND"), InlineData("gate:OR"), InlineData("gate:XOR"), InlineData("gate:NOR"), InlineData("gate:XNOR"), InlineData("NAND"), InlineData("gate:NOT")]
    public void GatesComeInEveryWidth(string gate)
    {
        var one = new Bench(gate, 1);
        foreach (var width in Node.Widths.Skip(1))
        {
            var bench = new Bench(gate, width);
            var (a, b) = (0x1B0F_C5D2_93E4_35A6UL & Node.Highest(width), 0xD327_6A1E_48F1_5C93UL & Node.Highest(width));
            var names = new Project().PinsOfChip(gate, width).Inputs.Select(p => p.Name).ToArray();
            bench[names[0]] = a;
            if (names.Length > 1) bench[names[1]] = b;
            bench.Step();
            for (var i = 0; i < width; i++)
            {
                one[names[0]] = a >> i & 1;
                if (names.Length > 1) one[names[1]] = b >> i & 1;
                one.Step();
                Assert.Equal(one["out"], bench["out"] >> i & 1);
            }
        }
    }

    // ---- wired together on a canvas -----------------------------------------------------------

    private static (Session Session, BuiltCircuit Built) Start(Project project, bool optimize = true)
    {
        var built = project.Build(project.Canvas);
        var session = new Session(Compiler.Compile(built.Chip, new CompileOptions { Optimize = optimize }));
        if (built.ClockInput is { } clock) session.SetClock(clock, true);
        return (session, built);
    }

    private static ulong Read(Session session, BuiltCircuit built, Node node, int width, int pin = 0) =>
        session.Read(Enumerable.Range(0, width).Select(i => built.SourceOf(node.Id, pin, i)).ToArray());

    [Theory, InlineData(true), InlineData(false)]
    public void RegistersInARowPassValuesOnOneStepAtATime(bool optimize)
    {
        // A counter into three registers, all on the main clock: each is one behind the one before.
        var project = new Project();
        var canvas = project.Canvas;
        var parts = new List<Node> { canvas.Add(NodeKind.Chip, 0, 0, Project.CounterName, width: 8) };
        for (var i = 1; i < 4; i++)
        {
            parts.Add(canvas.Add(NodeKind.Chip, i * 200, 0, Project.RegisterName, width: 8));
            canvas.Connect(parts[i - 1].Id, 0, parts[i].Id, 0);
        }
        var (session, built) = Start(project, optimize);
        for (var cycle = 1; cycle < 300; cycle++)
        {
            session.Advance(2, 1); // low, then high
            Assert.True(session.IsStable);
            for (var i = 0; i < 4; i++) Assert.Equal((ulong)Math.Max(0, cycle - i) & 0xFF, Read(session, built, parts[i], 8));
        }
    }

    [Theory, InlineData(true), InlineData(false)]
    public void ACounterMayResetItself(bool optimize)
    {
        // 0 to 9: when bits 1 and 3 are both high, which first happens at ten, it starts over.
        var project = new Project();
        var canvas = project.Canvas;
        var counter = canvas.Add(NodeKind.Chip, 0, 0, Project.CounterName, width: 4);
        var split = canvas.Add(NodeKind.Split, 200, 0, width: 4);
        var and = canvas.Add(NodeKind.Chip, 400, 0, "gate:AND");
        canvas.Connect(counter.Id, 0, split.Id, 0);
        canvas.Connect(split.Id, 1, and.Id, 0);
        canvas.Connect(split.Id, 3, and.Id, 1);
        canvas.Connect(and.Id, 0, counter.Id, 3);
        var (session, built) = Start(project, optimize);
        for (var cycle = 1; cycle < 100; cycle++)
        {
            session.Advance(2, 1);
            Assert.Equal((ulong)cycle % 10, Read(session, built, counter, 4));
        }
    }

    [Theory, InlineData(8, 200), InlineData(16, 9), InlineData(16, 5000)]
    public void ACounterMayBeResetByAComparison(int width, int end)
    {
        // The carry inside the comparison takes long to come to rest, and passes "equal" on the way.
        var project = new Project();
        var canvas = project.Canvas;
        var counter = canvas.Add(NodeKind.Chip, 0, 0, Project.CounterName, width: width);
        var constant = canvas.Add(NodeKind.Constant, 0, 200, width: width);
        constant.Value = (ulong)end;
        var compare = canvas.Add(NodeKind.Chip, 200, 0, "COMPARE", width: width);
        canvas.Connect(counter.Id, 0, compare.Id, 0);
        canvas.Connect(constant.Id, 0, compare.Id, 1);
        canvas.Connect(compare.Id, 1, counter.Id, 3);
        var (session, built) = Start(project);
        for (var cycle = 1; cycle < 6000; cycle++)
        {
            session.Advance(2, 1);
            Assert.Equal((ulong)(cycle % end), Read(session, built, counter, width));
        }
    }

    [Fact]
    public void MemoryInALoopStillStartsEmpty()
    {
        // What it holds goes through a register to its own address, so all of it is one loop.
        var project = new Project();
        var canvas = project.Canvas;
        var ram = canvas.Add(NodeKind.Chip, 0, 0, Project.RamName);
        var register = canvas.Add(NodeKind.Chip, 200, 0, Project.RegisterName, width: 8);
        canvas.Connect(ram.Id, 0, register.Id, 0);
        canvas.Connect(register.Id, 0, ram.Id, 0);
        canvas.Connect(register.Id, 0, ram.Id, 1);
        var (session, built) = Start(project);
        session.Advance(1, 1);
        Assert.True(session.IsStable);
        Assert.Equal(0UL, Read(session, built, ram, 8));
    }

    [Fact]
    public void ARegisterAddsUp()
    {
        // The register feeds the adder that feeds it: one loop through both.
        var project = new Project();
        var canvas = project.Canvas;
        var register = canvas.Add(NodeKind.Chip, 0, 0, Project.RegisterName, width: 16);
        var adder = canvas.Add(NodeKind.Chip, 200, 0, "ADD", width: 16);
        var constant = canvas.Add(NodeKind.Constant, 0, 200, width: 16);
        constant.Value = 777;
        canvas.Connect(register.Id, 0, adder.Id, 0);
        canvas.Connect(constant.Id, 0, adder.Id, 1);
        canvas.Connect(adder.Id, 0, register.Id, 0);
        var (session, built) = Start(project);
        for (var cycle = 1; cycle < 200; cycle++)
        {
            session.Advance(2, 1);
            Assert.Equal((ulong)(cycle * 777) & 0xFFFF, Read(session, built, register, 16));
        }
    }

    [Fact]
    public void InsideAChipItStillFollowsTheMainClock()
    {
        var project = new Project();
        var counter = project.Canvas.Add(NodeKind.Chip, 0, 0, Project.CounterName, width: 8);
        var end = project.Canvas.Add(NodeKind.Output, 200, 0, label: "q", width: 8);
        project.Canvas.Connect(counter.Id, 0, end.Id, 0);
        project.SaveCanvasAsChip("TIMER");
        var timer = project.Canvas.Add(NodeKind.Chip, 0, 0, "TIMER");
        var (session, built) = Start(project);
        session.Advance(10, 1);
        Assert.Equal(5UL, Read(session, built, timer, 8));
    }

    [Theory, InlineData(8, 4), InlineData(16, 4), InlineData(16, 8), InlineData(4, 1), InlineData(8, 0), InlineData(8, 8),
     InlineData(32, 8), InlineData(32, 1), InlineData(64, 32), InlineData(64, 8), InlineData(64, 0)]
    public void SplitAndMergeWorkInGroups(int width, int group)
    {
        var project = new Project();
        var canvas = project.Canvas;
        var constant = canvas.Add(NodeKind.Constant, 0, 0, width: width);
        constant.Value = 0x91C3_5E0A_D86F_B72C & Node.Highest(width);
        var (split, merge) = (canvas.Add(NodeKind.Split, 100, 0, width: width), canvas.Add(NodeKind.Merge, 200, 0, width: width));
        split.Group = merge.Group = group;
        var leg = group is 0 || group == width ? 1 : group;
        canvas.Connect(constant.Id, 0, split.Id, 0);
        var count = project.PinsOf(split).Outputs.Count;
        Assert.Equal(width / leg, count);
        Assert.All(project.PinsOf(merge).Inputs, p => Assert.Equal(leg, p.Width));
        for (var i = 0; i < count; i++) canvas.Connect(split.Id, i, merge.Id, count - 1 - i); // the other way round

        project = Project.Deserialize(project.Serialize());
        Assert.Equal(count + 1, project.Canvas.Wires.Count);
        var (session, built) = Start(project);
        session.Advance(1, 1);
        var expected = 0UL;
        for (var i = 0; i < count; i++) expected |= (constant.Value >> i * leg & Node.Highest(leg)) << (count - 1 - i) * leg;
        Assert.Equal(expected, Read(session, built, merge, width));
        for (var i = 0; i < count; i++)
            Assert.Equal(constant.Value >> i * leg & Node.Highest(leg), Read(session, built, split, leg, i));
    }

    [Fact]
    public void LabelsWithTheSameNameAreJoined()
    {
        var project = new Project();
        var canvas = project.Canvas;
        var constant = canvas.Add(NodeKind.Constant, 0, 0, width: 8);
        constant.Value = 0x5A;
        var from = canvas.Add(NodeKind.Label, 100, 0, label: "DATA", width: 8);
        var to = canvas.Add(NodeKind.Label, 100, 100, label: "DATA", width: 8);
        var narrow = canvas.Add(NodeKind.Label, 100, 200, label: "DATA", width: 4);
        var other = canvas.Add(NodeKind.Label, 100, 300, label: "data", width: 8);
        var not = canvas.Add(NodeKind.Chip, 300, 100, "gate:NOT", width: 8);
        canvas.Connect(constant.Id, 0, from.Id, 0);
        canvas.Connect(to.Id, 0, not.Id, 0);
        var (session, built) = Start(project);
        session.Advance(1, 1);
        Assert.Equal(0x5AUL, Read(session, built, from, 8));
        Assert.Equal(0x5AUL, Read(session, built, to, 8));
        Assert.Equal(0xA5UL, Read(session, built, not, 8));
        Assert.Null(built.SourceOf(narrow.Id, 0));
        Assert.Null(built.SourceOf(other.Id, 0));
    }

    [Fact]
    public void LabelsInACircleDriveNothing()
    {
        var project = new Project();
        var canvas = project.Canvas;
        var (a, b) = (canvas.Add(NodeKind.Label, 0, 0, label: "A"), canvas.Add(NodeKind.Label, 0, 100, label: "B"));
        canvas.Connect(a.Id, 0, b.Id, 0);
        canvas.Connect(b.Id, 0, a.Id, 0);
        Assert.Null(project.Build(canvas).SourceOf(a.Id, 0));
    }

    [Fact]
    public void WithTwoDriversTheOldestLabelCounts()
    {
        var project = new Project();
        var canvas = project.Canvas;
        var (one, zero) = (canvas.Add(NodeKind.Constant, 0, 0), canvas.Add(NodeKind.Constant, 0, 100));
        one.Value = 1;
        var labels = Enumerable.Range(0, 3).Select(i => canvas.Add(NodeKind.Label, 100, i * 100, label: "N")).ToArray();
        canvas.Connect(zero.Id, 0, labels[1].Id, 0);
        canvas.Connect(one.Id, 0, labels[0].Id, 0);
        var (session, built) = Start(project);
        session.Advance(1, 1);
        Assert.All(labels, l => Assert.Equal(1UL, Read(session, built, l, 1)));
    }

    [Fact]
    public void TheUsersOwnChipsKeepTheirNames()
    {
        // The new parts neither take nor reserve these.
        foreach (var name in new[] { "REGISTER", "COUNTER", "SHIFTER", "MUX 4-1", "DECODER 4-16", "ENCODER 8-3" })
        {
            var project = new Project();
            project.Canvas.Add(NodeKind.Output, 0, 0, label: "x");
            project.SaveCanvasAsChip(name);
            project.Canvas.Add(NodeKind.Chip, 0, 0, name);
            project.Canvas.Add(NodeKind.Chip, 0, 100, "part:" + name, width: 8);
            var loaded = Project.Deserialize(project.Serialize());
            Assert.False(loaded.IsStock(name));
            Assert.True(loaded.IsStock("part:" + name));
            Assert.Equal(name, Project.TitleOf("part:" + name));
            Assert.Empty(loaded.PinsOf(loaded.Canvas.Nodes[0]).Inputs);
        }
    }
}
