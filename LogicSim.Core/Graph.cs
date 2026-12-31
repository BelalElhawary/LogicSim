namespace LogicSim.Core;

/// <summary>
/// The strongly connected components of a netlist's gates: those in a loop together, and every other gate on its
/// own. They come in evaluation order: dependencies first.
/// </summary>
internal sealed class Graph
{
    private readonly Netlist _netlist;
    private readonly int[] _gates; // component after component
    private readonly int[] _ends;  // where each of them ends

    public int Count { get; }
    public int GateCount { get; }

    public ReadOnlySpan<int> this[int component]
    {
        get
        {
            var start = component == 0 ? 0 : _ends[component - 1];
            return _gates.AsSpan(start, _ends[component] - start);
        }
    }

    /// <summary>Finds what the roots depend on (Tarjan, iterative so deep circuits do not overflow the stack).</summary>
    public Graph(Netlist netlist, IEnumerable<int> roots)
    {
        const int Unvisited = 0, Done = int.MaxValue;
        _netlist = netlist;
        var (gates, first) = (netlist.Gates, netlist.FirstGate);
        (_gates, _ends) = (new int[gates.Length], new int[gates.Length]);
        var index = new int[gates.Length];
        var low = new int[gates.Length];
        var next = new int[gates.Length]; // which input of the gate to follow next
        var stack = new int[gates.Length];
        var path = new int[gates.Length]; // from the root to the gate being looked at
        var (counter, stacked, deep) = (Unvisited, 0, 0);

        foreach (var root in roots)
        {
            if (index[root] != Unvisited) continue;
            Visit(root);

            while (deep > 0)
            {
                var gate = path[deep - 1];
                var (op, a, b, _) = gates[gate];
                var inputs = op == OpCode.Memory ? netlist.Memories[a].Inputs : null;
                if (next[gate] < (inputs?.Length ?? 2))
                {
                    var input = next[gate]++;
                    var dependency = (inputs is not null ? inputs[input] : input == 0 ? a : b) - first;
                    if (dependency < 0) continue;
                    if (index[dependency] == Unvisited) Visit(dependency);
                    else low[gate] = Math.Min(low[gate], index[dependency]); // which changes nothing if that one is done
                    continue;
                }

                if (--deep > 0) low[path[deep - 1]] = Math.Min(low[path[deep - 1]], low[gate]);
                if (low[gate] != index[gate]) continue;

                var from = stacked;
                while (stack[--from] != gate) { }
                foreach (var member in stack.AsSpan(from, stacked - from))
                {
                    index[member] = Done;
                    _gates[GateCount++] = member;
                }
                stacked = from;
                _ends[Count++] = GateCount;
            }
        }

        void Visit(int gate)
        {
            index[gate] = low[gate] = ++counter;
            stack[stacked++] = gate;
            path[deep++] = gate;
        }
    }

    public bool IsFeedback(int component)
    {
        var members = this[component];
        if (members.Length > 1) return true;
        var gate = _netlist.Gates[members[0]];
        var net = _netlist.FirstGate + members[0];
        return gate.Op != OpCode.Memory && (gate.A == net || gate.B == net);
    }
}
