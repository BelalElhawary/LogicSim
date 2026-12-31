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
        var graph = new Graph(netlist, options.Optimize ? roots : Enumerable.Range(0, gates.Length));

        // Registers are numbered in execution order to keep neighbouring values close in memory.
        var register = new int[netlist.NetCount];
        for (var i = 0; i < first; i++) register[i] = i;
        var count = first;
        for (var i = 0; i < graph.Count; i++)
            foreach (var gate in graph[i])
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

        for (var i = 0; i < graph.Count; i++)
        {
            var component = graph[i];
            var feedback = graph.IsFeedback(i);
            var memory = !feedback && gates[component[0]].Op == OpCode.Memory;
            if (feedback || memory) CloseStraightBlock();

            var start = position;
            var patient = feedback ? new bool[component.Length] : [];
            foreach (var gate in component)
            {
                var (op, a, b, index) = gates[gate];
                if (feedback) patient[position - start] = netlist.Traits[gate].HasFlag(Trait.Patient);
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
            blocks.Add(FeedbackBlock(code, start, memories, patient));
            straightStart = position;
        }
        CloseStraightBlock();

        return new VmProgram(code, [.. blocks], count, [.. chip.Inputs], [.. chip.Outputs],
            netlist.Outputs.Select(n => register[n]).ToArray(),
            probes.ToDictionary(p => p.Key, p => register[p.Value]),
            [.. high], [.. memories]);
    }

    private static Block FeedbackBlock(Instruction[] code, int start, List<MemoryPort> memories, bool[] patient)
    {
        // The readers of each instruction are counted first, so that all of them fit in one array, one after the other.
        var length = patient.Length;
        var fanoutStart = new int[length + 1];
        foreach (var (from, _) in Readings(code, start, length, memories)) fanoutStart[from + 1]++;
        for (var i = 0; i < length; i++) fanoutStart[i + 1] += fanoutStart[i];
        var fanout = new int[fanoutStart[^1]];
        var next = fanoutStart.ToArray();
        foreach (var (from, to) in Readings(code, start, length, memories)) fanout[next[from]++] = to;

        return new Block
        {
            Start = start,
            Length = length,
            FanoutStart = fanoutStart,
            Fanout = fanout,
            Patient = patient.Contains(true) ? patient : null,
        };
    }

    // Which instruction of a block reads the result of which, counted from the start of the block. Registers are
    // numbered in the order of the code, so they tell which instruction they are from.
    private static IEnumerable<(int From, int To)> Readings(Instruction[] code, int start, int length, List<MemoryPort> memories)
    {
        var first = code[start].Dst;
        bool IsInside(int register) => register >= first && register < first + length;
        for (var i = 0; i < length; i++)
        {
            var instruction = code[start + i];
            if (instruction.Op == OpCode.Memory)
            {
                foreach (var input in memories[instruction.A].Inputs.Distinct().Where(IsInside)) yield return (input - first, i);
                continue;
            }
            if (IsInside(instruction.A)) yield return (instruction.A - first, i);
            if (instruction.B != instruction.A && IsInside(instruction.B)) yield return (instruction.B - first, i);
        }
    }
}
