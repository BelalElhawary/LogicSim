namespace LogicSim.Core;

/// <summary>What a chip answers to every combination of its inputs.</summary>
public sealed class TruthTable
{
    private const int MostGates = 5000;

    private readonly ulong[] _columns; // for each output, bit r is its value in row r

    private TruthTable(IReadOnlyList<string> inputs, IReadOnlyList<string> outputs, ulong[] columns) =>
        (Inputs, Outputs, _columns) = (inputs, outputs, columns);

    public IReadOnlyList<string> Inputs { get; }
    public IReadOnlyList<string> Outputs { get; }
    public int Rows => 1 << Inputs.Count;

    /// <summary>The rows count up in binary, with the first input as the highest digit.</summary>
    public bool Input(int row, int input) => (row >> (Inputs.Count - 1 - input) & 1) != 0;
    public bool Output(int row, int output) => (_columns[output] >> row & 1) != 0;

    /// <summary>
    /// Null for a chip with more than <paramref name="mostInputs"/> (at most six), a very large one, and one
    /// with a loop in it: what that answers may depend on what came before.
    /// </summary>
    public static TruthTable? Of(Chip chip, int mostInputs = 4)
    {
        var count = chip.Inputs.Count;
        if (count == 0 || count > Math.Min(mostInputs, 6) || chip.Outputs.Count == 0 || !IsSmall(chip)) return null;

        var netlist = Netlist.Flatten(chip);
        var nets = new ulong[netlist.NetCount]; // every row at once, one to a bit
        nets[Netlist.One] = ulong.MaxValue;
        for (var input = 0; input < count; input++)
            for (var row = 0; row < 1 << count; row++)
                if ((row >> (count - 1 - input) & 1) != 0) nets[2 + input] |= 1UL << row;

        // A gate is worked out once both of its inputs are. In a loop that never comes about.
        var known = new bool[nets.Length];
        Array.Fill(known, true, 0, netlist.FirstGate);
        var waiting = Enumerable.Range(0, netlist.Gates.Length).ToList();
        while (waiting.Count > 0)
        {
            var left = new List<int>();
            foreach (var i in waiting)
            {
                var gate = netlist.Gates[i];
                if (!known[gate.A] || !known[gate.B])
                {
                    left.Add(i);
                    continue;
                }
                nets[netlist.FirstGate + i] = ~(nets[gate.A] & nets[gate.B]);
                known[netlist.FirstGate + i] = true;
            }
            if (left.Count == waiting.Count) return null;
            waiting = left;
        }
        return new TruthTable([.. chip.Inputs], [.. chip.Outputs], [.. netlist.Outputs.Select(o => nets[o])]);
    }

    // Without counting all the way: some chips have millions of gates.
    private static bool IsSmall(Chip chip)
    {
        var left = MostGates;
        bool Count(Chip inside) => inside.IsPrimitive ? --left >= 0 : inside.Memory is null && inside.Parts.All(p => Count(p.Type));
        return Count(chip);
    }
}
