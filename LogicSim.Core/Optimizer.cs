namespace LogicSim.Core;

/// <summary>
/// Turns NAND soup back into the operations the CPU has natively. Only loop-free gates are
/// rewritten: inside a feedback loop the gate delays are part of the circuit's behaviour.
/// </summary>
internal sealed class Optimizer
{
    private readonly Netlist _netlist;
    private readonly Gate[] _gates;
    private readonly int[] _replacement;
    private readonly bool[] _rewritable;
    private readonly Dictionary<Gate, int> _existing = [];

    private Optimizer(Netlist netlist)
    {
        _netlist = netlist;
        _gates = [.. netlist.Gates];
        _replacement = new int[netlist.NetCount];
        for (var i = 0; i < _replacement.Length; i++) _replacement[i] = i;
        _rewritable = new bool[netlist.NetCount];
    }

    public static Netlist Run(Netlist netlist) => new Optimizer(netlist).Run();

    private Netlist Run()
    {
        var all = Enumerable.Range(0, _gates.Length);
        foreach (var component in Graph.Components(_netlist, _gates, all))
        {
            var feedback = Graph.IsFeedback(_netlist, _gates, component);
            foreach (var gate in component)
            {
                if (_gates[gate].Op == OpCode.Memory) continue;
                var a = _replacement[_gates[gate].A];
                var b = _replacement[_gates[gate].B];
                if (feedback || _gates[gate].Op == OpCode.Bit) _gates[gate] = _gates[gate] with { A = a, B = b };
                else SimplifyNand(_netlist.FirstGate + gate, a, b);
            }
        }

        return new Netlist
        {
            InputCount = _netlist.InputCount,
            Gates = _gates,
            Traits = _netlist.Traits,
            Outputs = _netlist.Outputs.Select(n => _replacement[n]).ToArray(),
            Probes = _netlist.Probes.ToDictionary(p => p.Key, p => _replacement[p.Value]),
            Memories = _netlist.Memories.Select(m => m with { Inputs = m.Inputs.Select(n => _replacement[n]).ToArray() }).ToArray(),
        };
    }

    private void SimplifyNand(int net, int a, int b)
    {
        if (a == Netlist.Zero || b == Netlist.Zero) Alias(net, Netlist.One);
        else if (a == Netlist.One) SimplifyNot(net, b);
        else if (b == Netlist.One || a == b) SimplifyNot(net, a);
        else if (IsNotOf(a, b) || IsNotOf(b, a)) Alias(net, Netlist.One);
        else if (TryDefinition(a, out var x) && x.Op == OpCode.Not &&
                 TryDefinition(b, out var y) && y.Op == OpCode.Not) Emit(net, OpCode.Or, x.A, y.A);
        else if (TryMatchXor(a, b, out var p, out var q)) Emit(net, OpCode.Xor, p, q);
        else Emit(net, OpCode.Nand, a, b);
    }

    private void SimplifyNot(int net, int a)
    {
        if (a == Netlist.Zero) Alias(net, Netlist.One);
        else if (a == Netlist.One) Alias(net, Netlist.Zero);
        else if (!TryDefinition(a, out var gate)) Emit(net, OpCode.Not, a, a);
        else if (gate.Op == OpCode.Not) Alias(net, gate.A);
        else Emit(net, Invert(gate.Op), gate.A, gate.B);
    }

    private static OpCode Invert(OpCode op) => op switch
    {
        OpCode.Nand => OpCode.And,
        OpCode.And => OpCode.Nand,
        OpCode.Or => OpCode.Nor,
        OpCode.Nor => OpCode.Or,
        OpCode.Xor => OpCode.Xnor,
        OpCode.Xnor => OpCode.Xor,
        _ => throw new InvalidOperationException($"No inverse for {op}."),
    };

    // The classic four-NAND XOR: m = !(x&y), out = !(!(x&m) & !(y&m)).
    private bool TryMatchXor(int a, int b, out int x, out int y)
    {
        x = y = 0;
        if (!TryDefinition(a, out var left) || left.Op != OpCode.Nand) return false;
        if (!TryDefinition(b, out var right) || right.Op != OpCode.Nand) return false;

        foreach (var (m, p) in new[] { (left.A, left.B), (left.B, left.A) })
        {
            var q = right.A == m ? right.B : right.B == m ? right.A : -1;
            if (q < 0 || !TryDefinition(m, out var middle) || middle.Op != OpCode.Nand) continue;
            if ((middle.A == p && middle.B == q) || (middle.A == q && middle.B == p))
            {
                x = p;
                y = q;
                return true;
            }
        }
        return false;
    }

    private bool IsNotOf(int net, int of) =>
        TryDefinition(net, out var gate) && gate.Op == OpCode.Not && gate.A == of;

    private bool TryDefinition(int net, out Gate gate)
    {
        gate = _rewritable[net] ? _gates[net - _netlist.FirstGate] : default;
        return _rewritable[net];
    }

    private void Alias(int net, int target) => _replacement[net] = target;

    private void Emit(int net, OpCode op, int a, int b)
    {
        var gate = new Gate(op, Math.Min(a, b), Math.Max(a, b)); // every op here is commutative
        if (_existing.TryGetValue(gate, out var same))
        {
            Alias(net, same);
            return;
        }
        _existing.Add(gate, net);
        _gates[net - _netlist.FirstGate] = gate;
        _rewritable[net] = true;
    }
}
