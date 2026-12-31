using LogicSim.Core;
using Xunit;

namespace LogicSim.Tests;

public class SimulationTests
{
    private static Simulation Simulate(Chip chip, bool optimize = true) =>
        new(Compiler.Compile(chip, new CompileOptions { Optimize = optimize }));

    private static void Step(Simulation simulation, params bool[] inputs)
    {
        for (var i = 0; i < inputs.Length; i++) simulation.SetInput(i, inputs[i]);
        simulation.Step();
        Assert.True(simulation.IsStable);
    }

    private static ulong Number(Simulation simulation, int bits)
    {
        ulong value = 0;
        for (var i = 0; i < bits; i++)
            if (simulation.GetOutput(i)) value |= 1UL << i;
        return value;
    }

    [Theory, InlineData(true), InlineData(false)]
    public void GatesMatchTheirTruthTables(bool optimize)
    {
        (Chip Chip, Func<bool, bool, bool> Expected)[] gates =
        [
            (Chip.Nand, (a, b) => !(a && b)),
            (Library.And, (a, b) => a && b),
            (Library.Or, (a, b) => a || b),
            (Library.Xor, (a, b) => a != b),
        ];
        foreach (var (chip, expected) in gates)
        {
            var wrapper = new Chip("wrapper");
            var part = wrapper.Add(chip, wrapper.AddInput("a"), wrapper.AddInput("b"));
            wrapper.AddOutput("out", part.Out);
            var simulation = Simulate(wrapper, optimize);
            foreach (var a in new[] { false, true })
            foreach (var b in new[] { false, true })
            {
                Step(simulation, a, b);
                Assert.Equal(expected(a, b), simulation.GetOutput(0));
            }
        }
    }

    [Theory]
    [InlineData("AND", OpCode.And), InlineData("OR", OpCode.Or), InlineData("XOR", OpCode.Xor)]
    public void NandPatternsBecomeOneInstruction(string name, OpCode expected)
    {
        var chip = name == "AND" ? Library.And : name == "OR" ? Library.Or : Library.Xor;
        var program = Compiler.Compile(chip, new CompileOptions { Probes = false });
        Assert.Equal(expected, Assert.Single(program.Instructions).Op);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void AdderAdds(bool optimize)
    {
        var simulation = Simulate(Library.Adder(16), optimize);
        var random = new Random(1);
        for (var round = 0; round < 200; round++)
        {
            var a = random.Next(1 << 16);
            var b = random.Next(1 << 16);
            for (var i = 0; i < 16; i++)
            {
                simulation.SetInput(i, (a >> i & 1) != 0);
                simulation.SetInput(16 + i, (b >> i & 1) != 0);
            }
            simulation.Step();
            Assert.Equal((ulong)(a + b), Number(simulation, 17));
        }
    }

    [Fact]
    public void SrLatchRemembers()
    {
        var latch = new Chip("SR");
        var notSet = latch.AddInput("notSet");
        var notReset = latch.AddInput("notReset");
        var q = latch.Add(Chip.Nand, notSet);
        var notQ = latch.Add(Chip.Nand, notReset, q.Out);
        latch.Connect(notQ.Out, q.Input(1));
        latch.AddOutput("q", q.Out);

        var simulation = Simulate(latch);
        Step(simulation, true, true); // power on with neither pressed: must still settle
        Step(simulation, false, true);
        Assert.True(simulation.GetOutput(0));
        Step(simulation, true, true);
        Assert.True(simulation.GetOutput(0));
        Step(simulation, true, false);
        Step(simulation, true, true);
        Assert.False(simulation.GetOutput(0));
    }

    [Fact]
    public void FlipFlopOnlyTakesDataOnTheRisingEdge()
    {
        var simulation = Simulate(Library.DFlipFlop);
        Step(simulation, false, false);
        Step(simulation, false, true);
        Assert.False(simulation.GetOutput(0));
        Step(simulation, true, true); // data changes while the clock is high
        Assert.False(simulation.GetOutput(0));
        Step(simulation, true, false); // falling edge
        Assert.False(simulation.GetOutput(0));
        Step(simulation, true, true); // rising edge
        Assert.True(simulation.GetOutput(0));
        Step(simulation, false, false);
        Assert.True(simulation.GetOutput(0));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void CounterCounts(bool optimize)
    {
        var simulation = Simulate(Library.Counter(8), optimize);
        Step(simulation, false);
        var start = Number(simulation, 8);
        for (var i = 1UL; i <= 600; i++)
        {
            Step(simulation, true);
            Assert.Equal((start + i) % 256, Number(simulation, 8));
            Step(simulation, false);
        }
    }

    [Fact]
    public void RingOfFlipFlopsShiftsOneStagePerClock()
    {
        // The whole Johnson counter is one big loop, so a race would show up here.
        const int stages = 4;
        var ring = new Chip("JOHNSON");
        var clock = ring.AddInput("clock");
        var flipFlops = Enumerable.Range(0, stages).Select(_ => ring.Add(Library.DFlipFlop)).ToArray();
        for (var i = 0; i < stages; i++)
        {
            ring.Connect(clock, flipFlops[i].Input(1));
            var data = i > 0
                ? flipFlops[i - 1].Out
                : ring.Add(Library.Not, flipFlops[stages - 1].Out).Out;
            ring.Connect(data, flipFlops[i].Input(0));
            ring.AddOutput($"q{i}", flipFlops[i].Out);
        }

        var simulation = Simulate(ring);
        Step(simulation, false);
        var state = Number(simulation, stages);
        for (var i = 0; i < 40; i++)
        {
            Step(simulation, true);
            state = ((state << 1) | (~state >> (stages - 1) & 1)) & ((1 << stages) - 1);
            Assert.Equal(state, Number(simulation, stages));
            Step(simulation, false);
        }
    }

    [Fact]
    public void OscillatorIsReportedUnstable()
    {
        var chip = new Chip("OSCILLATOR");
        var nand = chip.Add(Chip.Nand);
        chip.Connect(nand.Out, nand.Input(0));
        chip.Connect(chip.AddInput("run"), nand.Input(1));
        chip.AddOutput("out", nand.Out);

        var simulation = Simulate(chip);
        simulation.SetInput(0, true);
        simulation.Step();
        Assert.False(simulation.IsStable);
        Step(simulation, false);
    }

    [Fact]
    public void ProbesReadInternalWires()
    {
        var chip = new Chip("probe");
        var a = chip.AddInput("a");
        var first = chip.Add(Chip.Nand, a, a);
        var second = chip.Add(Chip.Nand, first.Out, first.Out); // no chip output at all

        var simulation = Simulate(chip);
        Step(simulation, true);
        Assert.True(simulation.Read(a));
        Assert.False(simulation.Read(first.Out));
        Assert.True(simulation.Read(second.Out));
    }

    [Fact]
    public void ChipCannotContainItself()
    {
        var outer = new Chip("outer");
        var inner = new Chip("inner");
        outer.Add(inner);
        Assert.Throws<InvalidOperationException>(() => inner.Add(outer));
        Assert.Throws<InvalidOperationException>(() => outer.Add(outer));
    }

    [Fact]
    public void OptimizerNeverChangesBehaviour()
    {
        const int inputCount = 6;
        for (var seed = 0; seed < 2000; seed++)
        {
            var random = new Random(seed);
            var chip = new Chip("random");
            var sources = Enumerable.Range(0, inputCount).Select(i => chip.AddInput($"i{i}")).ToList();
            var parts = new List<Part>();
            for (var i = 0; i < 30; i++)
            {
                var type = random.Next(4) switch { 0 => Library.Not, 1 => Library.Xor, _ => Chip.Nand };
                var part = chip.Add(type);
                for (var pin = 0; pin < type.Inputs.Count; pin++)
                    chip.Connect(sources[random.Next(sources.Count)], part.Input(pin));
                sources.Add(part.Out);
                parts.Add(part);
            }
            // Some seeds get a few backward wires, which create loops.
            for (var i = 0; i < seed % 3; i++)
                chip.Connect(parts[random.Next(30)].Out, parts[random.Next(30)].Input(0));
            for (var i = 0; i < parts.Count; i++) chip.AddOutput($"o{i}", parts[i].Out);

            var plain = Simulate(chip, optimize: false);
            var optimized = Simulate(chip, optimize: true);
            for (var round = 0; round < 20; round++)
            {
                for (var i = 0; i < inputCount; i++)
                {
                    var value = random.Next(2) == 1;
                    plain.SetInput(i, value);
                    optimized.SetInput(i, value);
                }
                plain.Step();
                optimized.Step();
                // An oscillating loop has no defined value to compare.
                if (!plain.IsStable || !optimized.IsStable) break;
                for (var i = 0; i < parts.Count; i++)
                    Assert.True(plain.GetOutput(i) == optimized.GetOutput(i), $"seed {seed}, output {i}");
            }
        }
    }

    [Fact]
    public void ALargeLoopThatNeverSettlesIsGivenUpQuickly()
    {
        var chip = new Chip("ring");
        var first = chip.Add(Chip.Nand);
        var last = first;
        for (var i = 0; i < 20_000; i++) last = chip.Add(Chip.Nand, last.Out, last.Out);
        chip.Connect(last.Out, first.Input(0)); // an odd number of inversions, going round
        chip.Connect(last.Out, first.Input(1));
        chip.AddOutput("out", last.Out);
        var simulation = new Simulation(Compiler.Compile(chip));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var tick = 0; tick < 20; tick++) simulation.Step();
        Assert.False(simulation.IsStable);
        Assert.True(watch.Elapsed.TotalSeconds < 5);
    }
}
