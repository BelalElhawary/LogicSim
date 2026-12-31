using System.Diagnostics;
using LogicSim.Core;

namespace LogicSim;

/// <summary>Run with: dotnet run -c Release --project LogicSim -- --bench</summary>
internal static class Benchmark
{
    public static void Run()
    {
        // Chained, so that no two adders compute the same thing and get merged by the optimizer.
        var adders = new Chip("ADDER CHAIN");
        var a = Enumerable.Range(0, 64).Select(i => adders.AddInput($"a{i}")).ToArray();
        var b = Enumerable.Range(0, 64).Select(i => adders.AddInput($"b{i}")).ToArray();
        var sum = a;
        var carry = adders.AddInput("carry");
        for (var i = 0; i < 64; i++)
        {
            var adder = adders.Add(Library.Adder(64), [.. sum, .. b, carry]);
            sum = Enumerable.Range(0, 64).Select(adder.Output).ToArray();
            carry = adder.Output(64);
        }
        for (var i = 0; i < 64; i++) adders.AddOutput($"s{i}", sum[i]);

        var counters = new Chip("COUNTERS");
        var clock = counters.AddInput("clock");
        for (var i = 0; i < 64; i++)
            counters.AddOutput($"q{i}", counters.Add(Library.Counter(16), clock).Output(15));

        Measure("64 chained 64-bit adders (no loops)", adders, optimize: false);
        Measure("64 chained 64-bit adders (no loops)", adders, optimize: true);
        Measure("64 16-bit counters (loops)", counters, optimize: true);
    }

    private static void Measure(string name, Chip chip, bool optimize)
    {
        var program = Compiler.Compile(chip, new CompileOptions { Optimize = optimize, Probes = false });
        var simulation = new Simulation(program);
        var watch = Stopwatch.StartNew();
        var ticks = 0;
        while (watch.Elapsed.TotalSeconds < 1)
        {
            // Input 0 toggles every tick: the clock for the counters, changing data for the adders.
            simulation.SetInput(0, (ticks & 1) != 0);
            simulation.Step();
            ticks++;
        }
        Console.WriteLine($"{name}, optimize={optimize}: {program.Instructions.Count:N0} instructions " +
                          $"({program.FeedbackInstructionCount:N0} in loops), " +
                          $"{ticks / watch.Elapsed.TotalSeconds:N0} ticks/s");
    }
}
