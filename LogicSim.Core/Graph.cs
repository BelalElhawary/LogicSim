namespace LogicSim.Core;

internal static class Graph
{
    /// <summary>
    /// Strongly connected components of the gates (Tarjan, iterative so deep circuits do not
    /// overflow the stack). Components come out in evaluation order: dependencies first.
    /// </summary>
    public static List<int[]> Components(Netlist netlist, Gate[] gates, IEnumerable<int> roots)
    {
        var first = netlist.FirstGate;
        var index = new int[gates.Length]; // 0 = unvisited
        var low = new int[gates.Length];
        var onStack = new bool[gates.Length];
        var stack = new Stack<int>();
        var work = new Stack<(int Gate, int Next)>();
        var components = new List<int[]>();
        var counter = 0;

        void Visit(int gate)
        {
            index[gate] = low[gate] = ++counter;
            stack.Push(gate);
            onStack[gate] = true;
            work.Push((gate, 0));
        }

        foreach (var root in roots)
        {
            if (index[root] != 0) continue;
            Visit(root);

            while (work.Count > 0)
            {
                var (gate, next) = work.Pop();
                var memory = gates[gate].Op == OpCode.Memory ? netlist.Memories[gates[gate].A] : null;
                if (next < (memory?.Inputs.Length ?? 2))
                {
                    work.Push((gate, next + 1));
                    var net = memory is not null ? memory.Inputs[next] : next == 0 ? gates[gate].A : gates[gate].B;
                    if (net < first) continue;
                    var dependency = net - first;
                    if (index[dependency] == 0) Visit(dependency);
                    else if (onStack[dependency]) low[gate] = Math.Min(low[gate], index[dependency]);
                    continue;
                }

                if (work.Count > 0)
                {
                    var parent = work.Peek().Gate;
                    low[parent] = Math.Min(low[parent], low[gate]);
                }
                if (low[gate] != index[gate]) continue;

                var component = new List<int>();
                int member;
                do
                {
                    member = stack.Pop();
                    onStack[member] = false;
                    component.Add(member);
                } while (member != gate);
                component.Reverse();
                components.Add([.. component]);
            }
        }
        return components;
    }

    public static bool IsFeedback(Netlist netlist, Gate[] gates, int[] component)
    {
        if (component.Length > 1) return true;
        if (gates[component[0]].Op == OpCode.Memory) return false;
        var net = netlist.FirstGate + component[0];
        return gates[component[0]].A == net || gates[component[0]].B == net;
    }
}
