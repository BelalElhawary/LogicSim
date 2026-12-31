namespace LogicSim.Core;

public sealed record CompileOptions
{
    public bool Optimize { get; init; } = true;

    /// <summary>Keep every wire of the top-level chip readable. Costs some optimization.</summary>
    public bool Probes { get; init; } = true;

    /// <summary>Keep the signals inside every chip readable too, through <see cref="VmProgram.Root"/>.</summary>
    public bool DeepProbes { get; init; }
}

/// <summary>Chip graph → NAND netlist → optimized gates → ordered VM code.</summary>
public static class Compiler
{
    public static VmProgram Compile(Chip chip, CompileOptions? options = null)
    {
        options ??= new CompileOptions();
        var netlist = Netlist.Flatten(chip, options.DeepProbes);
        if (options.Optimize) netlist = Optimizer.Run(netlist);
        return Emit(chip, netlist, options);
    }

    private static VmProgram Emit(Chip chip, Netlist netlist, CompileOptions options)
    {
        var gates = netlist.Gates;
        var first = netlist.FirstGate;
        var probes = options.Probes ? netlist.Probes : [];

        // Only what can be observed is compiled; starting the search there drops dead gates.
        var roots = netlist.Outputs.Concat(probes.Values).Concat(netlist.Deep).Where(n => n >= first).Select(n => n - first);
        var components = Graph.Components(netlist, gates,
            options.Optimize ? roots : Enumerable.Range(0, gates.Length));

        // Registers are numbered in execution order to keep neighbouring values close in memory.
        var register = new int[netlist.NetCount];
        for (var i = 0; i < first; i++) register[i] = i;
        var count = first;
        foreach (var component in components)
            foreach (var gate in component)
                register[first + gate] = count++;

        var code = new Instruction[count - first];
        var blocks = new List<Block>();
        var high = new List<int>();
        var position = 0;
        var straightStart = 0;

        void CloseStraightBlock()
        {
            if (position > straightStart)
                blocks.Add(new Block { Start = straightStart, Length = position - straightStart });
        }

        foreach (var component in components)
        {
            var feedback = Graph.IsFeedback(netlist, gates, component);
            if (feedback) CloseStraightBlock();

            var start = position;
            foreach (var gate in component)
            {
                var (op, a, b) = gates[gate];
                code[position++] = new Instruction(op, register[first + gate], register[a], register[b]);
                if (feedback && netlist.Traits[gate].HasFlag(Trait.StartsHigh)) high.Add(register[first + gate]);
            }

            if (!feedback) continue;
            blocks.Add(FeedbackBlock(code.AsSpan(start, component.Length), start,
                component.Select(gate => netlist.Traits[gate].HasFlag(Trait.Patient)).ToArray()));
            straightStart = position;
        }
        CloseStraightBlock();

        return new VmProgram(code, [.. blocks], count, [.. chip.Inputs], [.. chip.Outputs],
            netlist.Outputs.Select(n => register[n]).ToArray(),
            probes.ToDictionary(p => p.Key, p => register[p.Value]),
            netlist.Deep.Select(n => register[n]).ToArray(), netlist.Root, [.. high]);
    }

    private static Block FeedbackBlock(ReadOnlySpan<Instruction> code, int start, bool[] patient)
    {
        var local = new Dictionary<int, int>(code.Length);
        for (var i = 0; i < code.Length; i++) local.Add(code[i].Dst, i);

        var readers = new List<int>[code.Length];
        for (var i = 0; i < code.Length; i++) readers[i] = [];
        for (var i = 0; i < code.Length; i++)
        {
            if (local.TryGetValue(code[i].A, out var a)) readers[a].Add(i);
            if (code[i].B != code[i].A && local.TryGetValue(code[i].B, out var b)) readers[b].Add(i);
        }

        var fanoutStart = new int[code.Length + 1];
        for (var i = 0; i < code.Length; i++) fanoutStart[i + 1] = fanoutStart[i] + readers[i].Count;

        return new Block
        {
            Start = start,
            Length = code.Length,
            FanoutStart = fanoutStart,
            Fanout = readers.SelectMany(r => r).ToArray(),
            Patient = patient.Contains(true) ? patient : null,
        };
    }
}
