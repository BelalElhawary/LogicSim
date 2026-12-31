namespace LogicSim.Core;

/// <summary>Something that drives a wire: a chip input pin, or an output pin of a part.</summary>
public readonly record struct Source(int Part, int Pin);

/// <summary>Something a wire drives: a chip output pin, or an input pin of a part.</summary>
public readonly record struct Sink(int Part, int Pin);

/// <summary>One placed instance of a chip inside another chip.</summary>
public sealed class Part
{
    internal Part(int id, Chip type)
    {
        Id = id;
        Type = type;
    }

    public int Id { get; }
    public Chip Type { get; }

    public Source Out => Output(0);
    public Source Output(int pin) => new(Id, Checked(pin, Type.Outputs.Count));
    public Sink Input(int pin) => new(Id, Checked(pin, Type.Inputs.Count));

    private static int Checked(int pin, int count) =>
        (uint)pin < (uint)count ? pin : throw new ArgumentOutOfRangeException(nameof(pin));
}

/// <summary>What sets a NAND apart from others. Both only matter inside a loop.</summary>
[Flags]
internal enum Trait : byte
{
    None = 0,

    /// <summary>Begins high instead of low, which decides the state a latch wakes up in.</summary>
    StartsHigh = 1,

    /// <summary>
    /// Waits until everything else in the loop has come to rest before it reacts, so that it never sees
    /// the moment in which some of the signals it depends on have changed and others not yet.
    /// </summary>
    Patient = 2,
}

/// <summary>
/// The node graph the user edits. NAND is the only primitive; every other chip but memory is parts and wires.
/// </summary>
public sealed class Chip
{
    /// <summary>Part id that refers to the pins of the chip itself.</summary>
    public const int Self = -1;

    public static Chip Nand { get; } = CreateNand();

    private readonly List<string> _inputs = [];
    private readonly List<string> _outputs = [];
    private readonly SortedDictionary<int, Part> _parts = [];
    private readonly Dictionary<Sink, Source> _wires = [];
    private readonly Dictionary<int, Trait> _traits = [];
    private int _nextPartId;

    public Chip(string name) => Name = name;

    public string Name { get; set; }
    public bool IsPrimitive { get; private init; }

    /// <summary>Set if this is memory, which has no parts: the simulator does what it does.</summary>
    public Memory? Memory { get; internal init; }
    public IReadOnlyList<string> Inputs => _inputs;
    public IReadOnlyList<string> Outputs => _outputs;
    public IReadOnlyCollection<Part> Parts => _parts.Values;
    public IReadOnlyDictionary<Sink, Source> Wires => _wires;

    public Source AddInput(string name)
    {
        ThrowIfPrimitive();
        _inputs.Add(name);
        return new Source(Self, _inputs.Count - 1);
    }

    public Sink AddOutput(string name)
    {
        ThrowIfPrimitive();
        _outputs.Add(name);
        return new Sink(Self, _outputs.Count - 1);
    }

    public Sink AddOutput(string name, Source from)
    {
        var sink = AddOutput(name);
        Connect(from, sink);
        return sink;
    }

    /// <summary>Places a chip and connects its first <c>inputs.Length</c> input pins.</summary>
    public Part Add(Chip type, params ReadOnlySpan<Source> inputs)
    {
        ThrowIfPrimitive();
        if (type == this || type.Uses(this))
            throw new InvalidOperationException($"Chip '{type.Name}' would contain itself.");

        var part = new Part(_nextPartId++, type);
        _parts.Add(part.Id, part);
        for (var i = 0; i < inputs.Length; i++)
            Connect(inputs[i], part.Input(i));
        return part;
    }

    internal void Mark(Part nand, Trait trait)
    {
        if (!nand.Type.IsPrimitive) throw new ArgumentException("Only a NAND can be marked.");
        _traits[nand.Id] = TraitOf(nand) | trait;
    }

    internal Trait TraitOf(Part part) => _traits.GetValueOrDefault(part.Id);

    public void Remove(Part part)
    {
        if (!_parts.Remove(part.Id)) return;
        foreach (var (sink, source) in _wires.ToArray())
            if (sink.Part == part.Id || source.Part == part.Id)
                _wires.Remove(sink);
    }

    /// <summary>A sink has one driver; connecting it again replaces the old wire.</summary>
    public void Connect(Source from, Sink to)
    {
        Validate(from.Part, from.Pin, _inputs.Count, static t => t.Outputs.Count);
        Validate(to.Part, to.Pin, _outputs.Count, static t => t.Inputs.Count);
        _wires[to] = from;
    }

    public void Disconnect(Sink to) => _wires.Remove(to);

    private bool Uses(Chip other) => Uses(other, []);

    private bool Uses(Chip other, HashSet<Chip> visited)
    {
        foreach (var part in _parts.Values)
            if (part.Type == other || (visited.Add(part.Type) && part.Type.Uses(other, visited)))
                return true;
        return false;
    }

    private void Validate(int partId, int pin, int ownPins, Func<Chip, int> partPins)
    {
        var count = partId == Self ? ownPins
            : _parts.TryGetValue(partId, out var part) ? partPins(part.Type)
            : throw new ArgumentException($"No part {partId} in chip '{Name}'.");
        if ((uint)pin >= (uint)count)
            throw new ArgumentException($"Pin {pin} does not exist.");
    }

    private void ThrowIfPrimitive()
    {
        if (IsPrimitive) throw new InvalidOperationException("The NAND primitive cannot be edited.");
    }

    private static Chip CreateNand()
    {
        var chip = new Chip("NAND") { IsPrimitive = true };
        chip._inputs.AddRange(["a", "b"]);
        chip._outputs.Add("out");
        return chip;
    }
}
