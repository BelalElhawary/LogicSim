namespace LogicSim.Core;

internal record struct Gate(OpCode Op, int A, int B, byte Index = 0);

/// <summary>Memory, and the nets its pins are on. Its gate has the number of this in place of A.</summary>
internal sealed record MemoryUse(Memory Memory, int[] Inputs, int[] Path, string[] Names);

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

    public required MemoryUse[] Memories { get; init; }

    public int FirstGate => 2 + InputCount;
    public int NetCount => FirstGate + Gates.Length;

    /// <summary>Expands the chip hierarchy down to NAND gates.</summary>
    public static Netlist Flatten(Chip chip) => new Flattener().Run(chip);

    /// <summary>How the pins inside a chip are wired, worked out once however many of it there are.</summary>
    private sealed class Plan
    {
        private const int Unconnected = int.MinValue;

        public Chip Chip { get; }
        public (Part Part, Plan Plan, Trait Trait, int FirstInput, int FirstOutput)[] Parts { get; }

        /// <summary>Nodes that the outputs of its parts take, and those of everything inside with them.</summary>
        public int OwnNodes { get; }
        public int AllNodes { get; }
        public int AllGates { get; }

        // What drives each input of the parts, and each output of the chip: a node of its own, or ~ one of its input pins.
        private readonly int[] _inputs;
        private readonly int[] _outputs;

        public Plan(Chip chip, Func<Chip, Plan> planOf)
        {
            Chip = chip;
            (Parts, _inputs, _outputs) = ([], [], []);
            if (chip.IsPrimitive) AllGates = 1;
            if (chip.Memory is not null) (AllNodes, AllGates) = (1, 1 + chip.Outputs.Count);
            if (chip.IsPrimitive || chip.Memory is not null) return;

            Parts = new (Part, Plan, Trait, int, int)[chip.Parts.Count];
            var firstOutput = new Dictionary<int, int>(Parts.Length);
            var (next, inputs) = (0, 0);
            foreach (var part in chip.Parts)
            {
                var plan = planOf(part.Type);
                firstOutput.Add(part.Id, OwnNodes);
                Parts[next++] = (part, plan, chip.TraitOf(part), inputs, OwnNodes);
                inputs += part.Type.Inputs.Count;
                OwnNodes += part.Type.Outputs.Count;
                AllNodes += plan.AllNodes;
                AllGates += plan.AllGates;
            }
            AllNodes += OwnNodes;

            _inputs = new int[inputs];
            _outputs = new int[chip.Outputs.Count];
            Array.Fill(_inputs, Unconnected);
            Array.Fill(_outputs, Unconnected);
            var firstInput = Parts.ToDictionary(p => p.Part.Id, p => p.FirstInput);
            foreach (var (sink, source) in chip.Wires)
            {
                var driver = source.Part == Chip.Self ? ~source.Pin : firstOutput[source.Part] + source.Pin;
                if (sink.Part == Chip.Self) _outputs[sink.Pin] = driver;
                else _inputs[firstInput[sink.Part] + sink.Pin] = driver;
            }
        }

        public int Input(int pin, int firstNode, ReadOnlySpan<int> pins) => Node(_inputs[pin], firstNode, pins);
        public int Output(int pin, int firstNode, ReadOnlySpan<int> pins) => Node(_outputs[pin], firstNode, pins);

        private static int Node(int driver, int firstNode, ReadOnlySpan<int> pins) =>
            driver >= 0 ? firstNode + driver : driver == Unconnected ? Zero : pins[~driver]; // unconnected reads low
    }

    private sealed class Flattener
    {
        private readonly Dictionary<Chip, Plan> _plans = [];
        private readonly List<MemoryUse> _memories = [];
        private readonly Dictionary<Source, int> _probes = [];
        private readonly Stack<Part> _path = []; // the parts we are inside of

        // A node is a net, kept as ~net, or the number of the node it is wired to.
        private int[] _nodes = [];
        private int _nodeCount;

        // Gates are between nodes until all of them are known. Then nets take their place.
        private Gate[] _gates = [];
        private Trait[] _traits = [];
        private int _gateCount;
        private int _firstGate;

        public Netlist Run(Chip chip)
        {
            var plan = PlanOf(chip);
            _firstGate = 2 + chip.Inputs.Count;
            _nodes = new int[_firstGate + chip.Outputs.Count + plan.AllNodes];
            _gates = new Gate[plan.AllGates];
            _traits = new Trait[plan.AllGates];

            // The first nodes have the numbers of the nets they are: the constants and the inputs.
            for (var i = 0; i < _firstGate; i++) _nodes[i] = ~i;
            var inputs = Enumerable.Range(2, chip.Inputs.Count).ToArray();
            for (var i = 0; i < inputs.Length; i++) _probes[new Source(Chip.Self, i)] = inputs[i];
            var outputs = _firstGate;
            _nodeCount = _firstGate + chip.Outputs.Count;
            foreach (var part in plan.Parts)
                for (var i = 0; i < part.Part.Type.Outputs.Count; i++) _probes[part.Part.Output(i)] = _nodeCount + part.FirstOutput + i;

            Expand(plan, inputs, outputs, Trait.None);

            for (var i = 0; i < _gates.Length; i++)
                if (_gates[i] is { Op: not OpCode.Memory } gate) _gates[i] = gate with { A = NetOf(gate.A), B = NetOf(gate.B) };
            return new Netlist
            {
                InputCount = inputs.Length,
                Gates = _gates,
                Outputs = Enumerable.Range(outputs, chip.Outputs.Count).Select(NetOf).ToArray(),
                Traits = _traits,
                Probes = _probes.ToDictionary(p => p.Key, p => NetOf(p.Value)),
                Memories = _memories.Select(m => m with { Inputs = m.Inputs.Select(NetOf).ToArray() }).ToArray(),
            };
        }

        private Plan PlanOf(Chip chip)
        {
            if (!_plans.TryGetValue(chip, out var plan)) _plans.Add(chip, plan = new Plan(chip, PlanOf));
            return plan;
        }

        /// <param name="pins">The nodes at the inputs of the chip.</param>
        /// <param name="outputs">The first of the nodes that its outputs are to have.</param>
        private void Expand(Plan plan, ReadOnlySpan<int> pins, int outputs, Trait trait)
        {
            if (plan.Chip.IsPrimitive)
            {
                Add(outputs, new Gate(OpCode.Nand, pins[0], pins[1]), trait);
                return;
            }

            if (plan.Chip.Memory is { } memory)
            {
                var word = _nodeCount++;
                // It waits for the rest to come to rest, so that it never writes at an address that is still changing.
                Add(word, new Gate(OpCode.Memory, _memories.Count, 0), memory.Writable ? Trait.Patient : Trait.None);
                _memories.Add(new MemoryUse(memory, pins.ToArray(), _path.Select(p => p.Id).Reverse().ToArray(), _path.Select(p => p.Type.Name).Reverse().ToArray()));
                for (var i = 0; i < plan.Chip.Outputs.Count; i++) Add(outputs + i, new Gate(OpCode.Bit, word, word, (byte)i), Trait.None);
                return;
            }

            // All of its nodes come first: wires may run backwards to parts that are not expanded yet.
            var first = _nodeCount;
            _nodeCount += plan.OwnNodes;
            foreach (var (part, inside, mark, firstInput, firstOutput) in plan.Parts)
                ExpandPart(plan, pins, first, part, inside, mark, firstInput, first + firstOutput);
            for (var i = 0; i < plan.Chip.Outputs.Count; i++) _nodes[outputs + i] = plan.Output(i, first, pins);
        }

        // On its own, since what stackalloc takes is only given back at the end of a method.
        private void ExpandPart(Plan plan, ReadOnlySpan<int> pins, int first, Part part, Plan inside, Trait mark, int firstInput, int outputs)
        {
            var count = part.Type.Inputs.Count;
            var given = count <= 64 ? stackalloc int[count] : new int[count];
            for (var i = 0; i < count; i++) given[i] = plan.Input(firstInput + i, first, pins);
            _path.Push(part);
            Expand(inside, given, outputs, mark);
            _path.Pop();
        }

        private void Add(int node, Gate gate, Trait trait)
        {
            _nodes[node] = ~(_firstGate + _gateCount);
            _gates[_gateCount] = gate;
            _traits[_gateCount++] = trait;
        }

        private int NetOf(int node)
        {
            var current = node;
            for (var steps = 0; _nodes[current] >= 0; steps++)
            {
                // A loop made only of wires has no gate to drive it.
                if (steps > _nodeCount) return Zero;
                current = _nodes[current];
            }
            _nodes[node] = _nodes[current];
            return ~_nodes[current];
        }
    }
}
