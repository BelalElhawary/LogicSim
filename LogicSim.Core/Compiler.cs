namespace LogicSim.Core;

public sealed record CompileOptions
{
    public bool Optimize { get; init; } = true;

    /// <summary>Keep every wire of the top-level chip readable. Costs some optimization.</summary>
    public bool Probes { get; init; } = true;
}

/// <summary>Chip graph → NAND netlist → optimized gates → ordered VM code.</summary>
public static class Compiler
{
    public static VmProgram Compile(Chip chip, CompileOptions? options = null)
    {
        options ??= new CompileOptions();
        var netlist = Netlist.Flatten(chip);
        if (options.Optimize) netlist = Optimizer.Run(netlist);
        return Emit(chip, netlist, options);
    }

    private static VmProgram Emit(Chip chip, Netlist netlist, CompileOptions options)
    {
        var gates = netlist.Gates;
        var first = netlist.FirstGate;
        var probes = options.Probes ? netlist.Probes : [];

        // Only what can be observed is compiled; starting the search there drops dead gates. Memory can be looked into.
        var roots = netlist.Outputs.Concat(probes.Values).Where(n => n >= first).Select(n => n - first)
            .Concat(Enumerable.Range(0, gates.Length).Where(g => gates[g].Op == OpCode.Memory));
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
        var memories = new List<MemoryPort>();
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
            var memory = !feedback && gates[component[0]].Op == OpCode.Memory;
            if (feedback || memory) CloseStraightBlock();

            var start = position;
            foreach (var gate in component)
            {
                var (op, a, b, index) = gates[gate];
                if (op == OpCode.Memory)
                {
                    code[position++] = new Instruction(op, register[first + gate], memories.Count, memories.Count);
                    var use = netlist.Memories[a];
                    memories.Add(new MemoryPort(use.Memory, use.Path, use.Names) { Inputs = use.Inputs.Select(n => register[n]).ToArray() });
                    continue;
                }
                code[position++] = new Instruction(op, register[first + gate], register[a], register[b], index);
                if (feedback && netlist.Traits[gate].HasFlag(Trait.StartsHigh)) high.Add(register[first + gate]);
            }

            if (memory) blocks.Add(new Block { Start = start, Length = 1, IsMemory = true });
            if (memory) straightStart = position;
            if (!feedback) continue;
            blocks.Add(FeedbackBlock(code.AsSpan(start, component.Length), start, memories,
                component.Select(gate => netlist.Traits[gate].HasFlag(Trait.Patient)).ToArray()));
            straightStart = position;
        }
        CloseStraightBlock();

        return new VmProgram(code, [.. blocks], count, [.. chip.Inputs], [.. chip.Outputs],
            netlist.Outputs.Select(n => register[n]).ToArray(),
            probes.ToDictionary(p => p.Key, p => register[p.Value]),
            [.. high], [.. memories]);
    }

    private static Block FeedbackBlock(ReadOnlySpan<Instruction> code, int start, List<MemoryPort> memories, bool[] patient)
    {
        var local = new Dictionary<int, int>(code.Length);
        for (var i = 0; i < code.Length; i++) local.Add(code[i].Dst, i);

        var readers = new List<int>[code.Length];
        for (var i = 0; i < code.Length; i++) readers[i] = [];
        for (var i = 0; i < code.Length; i++)
        {
            if (code[i].Op == OpCode.Memory)
            {
                foreach (var input in memories[code[i].A].Inputs.Distinct())
                    if (local.TryGetValue(input, out var from)) readers[from].Add(i);
                continue;
            }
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
