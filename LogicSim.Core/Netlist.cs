namespace LogicSim.Core;

internal record struct Gate(OpCode Op, int A, int B);

/// <summary>
/// A flat gate graph. Nets 0 and 1 are the constants, then the chip inputs, then one net per gate.
/// </summary>
internal sealed class Netlist
{
    public const int Zero = 0;
    public const int One = 1;

    public required int InputCount { get; init; }
    public required Gate[] Gates { get; init; }
    public required int[] Outputs { get; init; }

    public required Trait[] Traits { get; init; }

    /// <summary>Nets behind every pin of the top-level chip, so an editor can colour its wires.</summary>
    public required Dictionary<Source, int> Probes { get; init; }

    /// <summary>Nets of the signals inside every chip, as listed by <see cref="Root"/>.</summary>
    public required int[] Deep { get; init; }
    public required Scope? Root { get; init; }

    public int FirstGate => 2 + InputCount;
    public int NetCount => FirstGate + Gates.Length;

    /// <summary>Expands the chip hierarchy down to NAND gates.</summary>
    public static Netlist Flatten(Chip chip, bool deep = false) => new Flattener().Run(chip, deep);

    private sealed class Flattener
    {
        private const int Real = -1;

        // A node is either real (constant, input, gate output) or an alias of another node.
        private readonly List<int> _alias = [];
        private readonly List<(int Out, int A, int B, Trait Trait)> _gates = [];
        private readonly Dictionary<Source, int> _probes = [];
        private readonly List<int> _deep = [];

        public Netlist Run(Chip chip, bool deep)
        {
            NewNode(); // Zero
            NewNode(); // One
            var inputs = new int[chip.Inputs.Count];
            for (var i = 0; i < inputs.Length; i++)
            {
                inputs[i] = NewNode();
                _probes[new Source(Chip.Self, i)] = inputs[i];
            }

            var root = deep ? new Scope(chip) : null;
            var outputs = Expand(chip, inputs, isTop: true, root);

            var net = new int[_alias.Count];
            for (var i = 0; i < 2 + inputs.Length; i++) net[i] = i;
            var firstGate = 2 + inputs.Length;
            for (var i = 0; i < _gates.Count; i++) net[_gates[i].Out] = firstGate + i;

            int NetOf(int node) => net[Resolve(node)];

            return new Netlist
            {
                InputCount = inputs.Length,
                Gates = _gates.Select(g => new Gate(OpCode.Nand, NetOf(g.A), NetOf(g.B))).ToArray(),
                Outputs = outputs.Select(NetOf).ToArray(),
                Traits = _gates.Select(g => g.Trait).ToArray(),
                Probes = _probes.ToDictionary(p => p.Key, p => NetOf(p.Value)),
                Deep = _deep.Select(NetOf).ToArray(),
                Root = root,
            };
        }

        private int[] Expand(Chip chip, int[] inputs, bool isTop, Scope? scope, Trait trait = Trait.None)
        {
            if (chip.IsPrimitive)
            {
                var result = NewNode();
                _gates.Add((result, inputs[0], inputs[1], trait));
                return [result];
            }

            void Watch(Source source, int node)
            {
                if (scope is null) return;
                scope.Slots[source] = _deep.Count;
                _deep.Add(node);
            }
            for (var i = 0; i < inputs.Length; i++) Watch(new Source(Chip.Self, i), inputs[i]);

            // Placeholders first: wires may run backwards to parts that are not expanded yet.
            var partOutputs = new Dictionary<int, int[]>(chip.Parts.Count);
            foreach (var part in chip.Parts)
            {
                var nodes = new int[part.Type.Outputs.Count];
                for (var i = 0; i < nodes.Length; i++)
                {
                    nodes[i] = NewNode();
                    if (isTop) _probes[part.Output(i)] = nodes[i];
                    Watch(part.Output(i), nodes[i]);
                }
                partOutputs.Add(part.Id, nodes);
            }

            int Driver(Sink sink) =>
                !chip.Wires.TryGetValue(sink, out var source) ? Netlist.Zero // unconnected reads low
                : source.Part == Chip.Self ? inputs[source.Pin]
                : partOutputs[source.Part][source.Pin];

            foreach (var part in chip.Parts)
            {
                var arguments = new int[part.Type.Inputs.Count];
                for (var i = 0; i < arguments.Length; i++) arguments[i] = Driver(part.Input(i));

                Scope? inside = null;
                if (scope is not null && !part.Type.IsPrimitive) scope.Parts.Add(part.Id, inside = new Scope(part.Type));
                var results = Expand(part.Type, arguments, isTop: false, inside, chip.TraitOf(part));
                for (var i = 0; i < results.Length; i++) _alias[partOutputs[part.Id][i]] = results[i];
            }

            var outputs = new int[chip.Outputs.Count];
            for (var i = 0; i < outputs.Length; i++) outputs[i] = Driver(new Sink(Chip.Self, i));
            return outputs;
        }

        private int NewNode()
        {
            _alias.Add(Real);
            return _alias.Count - 1;
        }

        private int Resolve(int node)
        {
            var current = node;
            for (var steps = 0; _alias[current] != Real; steps++)
            {
                // A loop made only of wires has no gate to drive it.
                if (steps > _alias.Count) return Netlist.Zero;
                current = _alias[current];
            }
            if (current != node) _alias[node] = current;
            return current;
        }
    }
}
