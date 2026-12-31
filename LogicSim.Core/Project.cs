using System.Text.Json;
using System.Text.Json.Serialization;

namespace LogicSim.Core;

/// <summary>
/// Split and Merge are only wiring: a bus taken apart into bits, or put together from them.
/// The kinds after them are hardware: displays and a buzzer that show what reaches them, then the
/// controls a person drives. Inside a saved chip none of it does anything. A Note is only writing.
/// A Constant always gives the same value. Labels with the same name are joined, as if by a wire.
/// </summary>
public enum NodeKind { Input, Output, Chip, Split, Merge, Led, Segments, Number, Matrix, Screen, Lcd, TextLcd, RgbLcd, Buzzer, Pad, Keyboard, Switch, Button, NumberPad, Note, Constant, Label }

/// <summary>Something placed on the canvas.</summary>
public sealed class Node
{
    public static IReadOnlyList<int> Widths { get; } = [1, 4, 8, 16, 32, 64];

    /// <summary>The largest number so many bits can hold.</summary>
    public static ulong Highest(int width) => width >= 64 ? ulong.MaxValue : (1UL << width) - 1;

    public int Id { get; set; }
    public NodeKind Kind { get; set; }

    /// <summary>Chip name, for <see cref="NodeKind.Chip"/>.</summary>
    public string Type { get; set; } = "";

    /// <summary>Pin name, for inputs and outputs, the name of a label, or what a note says.</summary>
    public string Label { get; set; } = "";

    public float X { get; set; }
    public float Y { get; set; }

    /// <summary>Bits carried by an input, output, splitter or merger, or by the pins of a chip that comes in several widths.</summary>
    public int Width { get; set; } = 1;

    /// <summary>How many bits each of the small pins of a splitter or merger carries; 0 for a single one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Group { get; set; }

    /// <summary><see cref="Group"/> as it counts: a group cannot be as wide as the bus itself.</summary>
    [JsonIgnore]
    public int Leg => Group > 0 && Group < Width ? Group : 1;

    /// <summary>How many bits the address of a ROM or RAM has; 0 for the usual eight.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Address { get; set; }

    /// <summary>
    /// Whether an input or output shows its value in hex instead of bit by bit. Null leaves it to how many bits there are.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Hex { get; set; }

    [JsonIgnore]
    public bool ShowsHex => Kind is NodeKind.Input or NodeKind.Output && Width > 1 && (Hex ?? Width > 16);

    /// <summary>What an input is set to, or what a constant gives.</summary>
    [JsonConverter(typeof(BitsConverter))]
    public ulong Value { get; set; }

    public bool IsClock { get; set; }

    /// <summary>
    /// For an input of a chip: what the pin reads where the chip is placed and the pin is left unwired.
    /// Null for low.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ulong? Default { get; set; }

    /// <summary>Like <see cref="Default"/>, but the pin follows the clock. Only for a single bit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DefaultClock { get; set; }

    /// <summary>What a ROM holds, two hex digits to a byte; null when it is empty.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Data { get; set; }

    /// <summary>Which of its sizes an LCD is: a place in <see cref="PixelLcd.Sizes"/> or <see cref="TextLcd.Sizes"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Size { get; set; }

    /// <summary>Which color an LED or an LCD lights up in.</summary>
    public int Color { get; set; }

    /// <summary>A number display counts in tens instead of sixteens.</summary>
    public bool ShowDecimal { get; set; }

    // Projects saved before there were buses hold true or false here.
    private sealed class BitsConverter : JsonConverter<ulong>
    {
        public override ulong Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType switch
            {
                JsonTokenType.True => 1,
                JsonTokenType.False => 0,
                _ => reader.GetUInt64(),
            };

        public override void Write(Utf8JsonWriter writer, ulong value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value);
    }
}

/// <summary>A point a wire is made to pass through.</summary>
public sealed record Bend(float X, float Y);

public sealed record Wire(int From, int FromPin, int To, int ToPin)
{
    /// <summary>In order from the output pin to the input pin; null for a wire left to find its own way.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Bend>? Bends { get; set; }

    /// <summary>A color of the user's choosing; null to be colored by how many bits it carries.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Color { get; set; }
}

/// <summary>The editable picture of a circuit.</summary>
public sealed class Circuit
{
    public List<Node> Nodes { get; set; } = [];
    public List<Wire> Wires { get; set; } = [];
    public int NextId { get; set; } = 1;

    public Node Add(NodeKind kind, float x, float y, string type = "", string label = "", int width = 1)
    {
        var node = new Node { Id = NextId++, Kind = kind, X = x, Y = y, Type = type, Label = label, Width = width };
        Nodes.Add(node);
        return node;
    }

    public Node? Find(int id) => Nodes.Find(n => n.Id == id);

    public string ToJson() => JsonSerializer.Serialize(this, Project.Json);
    public static Circuit FromJson(string json) => JsonSerializer.Deserialize<Circuit>(json, Project.Json)!;

    public void Remove(int id)
    {
        Nodes.RemoveAll(n => n.Id == id);
        Wires.RemoveAll(w => w.From == id || w.To == id);
    }

    /// <summary>An input pin has one driver, so this replaces any wire already on it.</summary>
    public void Connect(int from, int fromPin, int to, int toPin)
    {
        Wires.RemoveAll(w => w.To == to && w.ToPin == toPin);
        var color = Wires.Find(w => w.From == from && w.FromPin == fromPin)?.Color; // the same signal looks the same
        Wires.Add(new Wire(from, fromPin, to, toPin) { Color = color });
    }
}

public sealed class ChipEntry
{
    public string Name { get; set; } = "";

    /// <summary>Which of the editor's chip colors this chip is drawn in.</summary>
    public int? Color { get; set; }

    public Circuit Circuit { get; set; } = new();
}

/// <summary>A pin as the user sees it. <see cref="Id"/> survives edits that move or add pins.</summary>
public sealed record PinInfo(int Id, string Name, int Width)
{
    /// <summary>What an input reads when nothing is wired to it; null for low.</summary>
    public ulong? Default { get; init; }

    /// <summary>An input that follows the clock when nothing is wired to it.</summary>
    public bool Clock { get; init; }
}

public sealed record NodePins(IReadOnlyList<PinInfo> Inputs, IReadOnlyList<PinInfo> Outputs);

/// <summary>A circuit turned into a <see cref="Core.Chip"/>, with the way back to its nodes.</summary>
public sealed class BuiltCircuit
{
    private readonly Func<int, int, int, Source?> _trace;

    internal BuiltCircuit(Chip chip, IReadOnlyDictionary<int, int[]> inputs, Func<int, int, int, Source?> trace, int? clock)
    {
        ClockInput = clock;
        Chip = chip;
        Inputs = inputs;
        _trace = trace;
    }

    public Chip Chip { get; }

    /// <summary>
    /// The chip input to be driven by the clock, for pins left to follow it; null if there are none.
    /// It is always the last one, so the pins before it keep their places.
    /// </summary>
    public int? ClockInput { get; }

    /// <summary>For each input node and control, the chip input behind each of its output bits, first pin first.</summary>
    public IReadOnlyDictionary<int, int[]> Inputs { get; }

    /// <summary>What drives one bit of an output pin of a node; null if that is nothing.</summary>
    public Source? SourceOf(int node, int pin, int bit = 0) => _trace(node, pin, bit);
}

/// <summary>Everything the user has made: their chips and the canvas they are working on.</summary>
public sealed class Project
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true, // a damaged file is refused here, not where the null is used
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly string[] ReservedNames = ["IN", "OUT", "SPLIT", "MERGE"];

    // A gate is placed under a name with a prefix, so that it can sit beside a chip the user made
    // and called AND or NOT, without either taking the other's place.
    private const string GatePrefix = "gate:";

    private static readonly Dictionary<string, Chip> Gates =
        new[] { Library.Not, Library.And, Library.Or, Library.Nor, Library.Xor, Library.Xnor }
            .ToDictionary(c => GatePrefix + c.Name);

    /// <summary>The built-in gates besides NAND, by the names they are placed under.</summary>
    public static IReadOnlyList<string> GateNames { get; } = [.. Gates.Keys];

    public static bool IsGate(string name) => Gates.ContainsKey(name);

    public static bool IsMemory(string name) => name is RomName or RamName;

    /// <summary>The numbers of address and data bits of a ROM or RAM. Those from before there was a choice have eight of both.</summary>
    public static (int Address, int Width) SizeOfMemory(Node node) =>
        (Memory.AddressSizes.Contains(node.Address) ? node.Address : 8, Memory.Widths.Contains(node.Width) ? node.Width : 8);

    /// <summary>How many bytes a ROM or RAM holds.</summary>
    public static int BytesIn(Node node) => SizeOfMemory(node) is var (address, width) ? Memory.BytesIn(address, width) : 0;

    /// <summary>The name a ROM is placed under; like the gates', it cannot clash with a chip's.</summary>
    public const string RomName = "rom:ROM";

    public const string RamName = "ram:RAM";

    public const string RegisterName = StockParts.Register;
    public const string CounterName = StockParts.Counter;
    public const string ShifterName = StockParts.Shifter;

    /// <summary>What a chip is called on screen.</summary>
    public static string TitleOf(string name) =>
        IsGate(name) || StockParts.Has(name) || name is RomName or RamName ? name[(name.IndexOf(':') + 1)..] : name;

    private static readonly Chip[] Stock = [Library.Decoder(2), Library.Decoder(3), Library.SegmentDecoder()];

    /// <summary>Ready-made chips, besides NAND, that every project has.</summary>
    public static IReadOnlyList<string> DecoderNames { get; } = Stock.Select(c => c.Name).ToArray();
    public static IReadOnlyList<string> MathNames => MathChips.Names;
    public static string MuxName => MathChips.Mux;

    /// <summary>Multiplexers that choose between more than two.</summary>
    public static IReadOnlyList<string> WideMuxNames { get; } = [StockParts.Mux4, StockParts.Mux8];

    /// <summary>Decoders that can be switched off.</summary>
    public static IReadOnlyList<string> EnabledDecoderNames { get; } = [StockParts.Decoder4, StockParts.Decoder8, StockParts.Decoder16];
    public static IReadOnlyList<string> EncoderNames { get; } = [StockParts.Encoder4, StockParts.Encoder8];

    /// <summary>All the names that new chips cannot have. The other built-in parts have a prefix no chip can.</summary>
    public static IEnumerable<string> StockNames => DecoderNames.Concat(MathChips.All);

    private readonly Dictionary<string, Chip> _built = [];
    private readonly Dictionary<(string, int, int), Chip> _roms = []; // by what they hold
    private readonly HashSet<string> _building = [];
    private readonly Dictionary<string, NodePins> _interfaces = []; // of the chips the user made

    public List<ChipEntry> Chips { get; set; } = [];

    /// <summary>The circuit on screen.</summary>
    public Circuit Canvas { get; set; } = new();

    /// <summary>Name of the chip open on the canvas, if one is.</summary>
    public string? Editing { get; set; }

    /// <summary>The main canvas, set aside while a chip is being edited.</summary>
    public Circuit? Stash { get; set; }

    /// <summary>Goes up whenever a chip may have come out different, so that whatever was worked out from one is stale.</summary>
    [JsonIgnore]
    public int Revision { get; private set; }

    private void ChipsChanged()
    {
        _built.Clear();
        _interfaces.Clear();
        Revision++;
    }

    [JsonIgnore]
    public IEnumerable<string> ChipNames => Chips.Select(c => c.Name).Prepend(Chip.Nand.Name);

    // ---- chips ----------------------------------------------------------------------------

    /// <summary>Whether a chip is built in, so it cannot be opened or changed.</summary>
    public bool IsStock(string name) => name == Chip.Nand.Name || name is RomName or RamName || StockParts.Has(name) || StockNamed(name) is not null || IsMath(name);

    /// <summary>Whether a chip is built-in arithmetic, or the plain multiplexer.</summary>
    public bool IsMath(string name) => MathChips.All.Contains(name) && !Chips.Any(c => c.Name == name);

    /// <summary>The bus widths a built-in chip can be placed in; none for one that is always the same.</summary>
    public IReadOnlyList<int> WidthsOf(string name) =>
        IsMath(name) || IsGate(name) || name == Chip.Nand.Name ? Node.Widths : IsMemory(name) ? Memory.Widths : StockParts.Has(name) ? StockParts.WidthsOf(name) : [];

    // The built-in chips that come with their pins already grouped into buses.
    private StockChip? Ready(string name, int width) =>
        IsMath(name) ? MathChips.Get(name, width)
        : StockParts.Has(name) ? StockParts.Get(name, width)
        : width == 1 ? null
        : Gates.TryGetValue(name, out var gate) ? StockParts.Gates(gate, width)
        : name == Chip.Nand.Name ? StockParts.Gates(Chip.Nand, width) : null;

    // A chip the user made keeps its name, even if a built-in one has since taken it too.
    private Chip? StockNamed(string name) =>
        Gates.TryGetValue(name, out var gate) ? gate :
        Chips.Any(c => c.Name == name) ? null : Array.Find(Stock, c => c.Name == name);

    public Chip ChipNamed(string name, int width = 1)
    {
        if (Ready(name, width) is { } ready) return ready.Chip;
        if (IsMemory(name)) return MemoryFor(new Node { Kind = NodeKind.Chip, Type = name, Width = width });
        if (name == Chip.Nand.Name) return Chip.Nand;
        if (StockNamed(name) is { } stock) return stock;
        if (_built.TryGetValue(name, out var chip)) return chip;
        if (!_building.Add(name)) throw new InvalidOperationException($"Chip {name} contains itself.");
        try
        {
            chip = Build(Entry(name).Circuit, name, controls: false).Chip;
            _built.Add(name, chip);
            return chip;
        }
        finally
        {
            _building.Remove(name);
        }
    }

    private Chip MemoryFor(Node node)
    {
        var (address, width) = SizeOfMemory(node);
        if (node.Type == RamName) return Ram.Of(address, width);
        var key = (node.Data ?? "", address, width);
        if (_roms.TryGetValue(key, out var rom)) return rom;
        if (_roms.Count > 50) _roms.Clear(); // mostly earlier versions of one that is being worked on
        _roms.Add(key, rom = Rom.Build(Convert.FromHexString(key.Item1), address, width));
        return rom;
    }

    public NodePins PinsOf(Node node)
    {
        PinInfo Own(string name, int width) => new(0, name, width);
        IReadOnlyList<PinInfo> Bits() => Enumerable.Range(0, node.Width / node.Leg).Select(i => new PinInfo(i,
            node.Leg == 1 ? $"bit {i}" : $"bits {(i + 1) * node.Leg - 1} to {i * node.Leg}", node.Leg)).ToArray();

        return node.Kind switch
        {
            NodeKind.Input => new([], [Own(node.Label, node.Width)]),
            NodeKind.Output => new([Own(node.Label, node.Width)], []),
            NodeKind.Split => new([Own("bus", node.Width)], Bits()),
            NodeKind.Merge => new(Bits(), [Own("bus", node.Width)]),
            NodeKind.Led => Sinks(("in", 1)),
            NodeKind.Segments => Sinks(("a", 1), ("b", 1), ("c", 1), ("d", 1), ("e", 1), ("f", 1), ("g", 1), ("dot", 1)),
            NodeKind.Number => Sinks(("value", node.Width)),
            NodeKind.Matrix => Sinks(Enumerable.Range(0, 8).Select(i => ($"row {i}", 8)).ToArray()),
            NodeKind.Screen => Sinks(("x", 4), ("y", 4), ("pixel", 1), ("write", 1), ("clear", 1)),
            NodeKind.Lcd => Sinks(("x", 8), ("y", 8), ("pixel", 1), ("write", 1), ("clear", 1)),
            NodeKind.TextLcd => Sinks(("data", 8), ("write", 1), ("clear", 1)),
            NodeKind.RgbLcd => Sinks(("x", 8), ("y", 8), ("r", 8), ("g", 8), ("b", 8), ("write", 1), ("clear", 1)),
            NodeKind.Buzzer => Sinks(("on", 1), ("note", 4)),
            NodeKind.Pad => Sources(("up", 1), ("down", 1), ("left", 1), ("right", 1), ("a", 1), ("b", 1)),
            NodeKind.Keyboard => Sources(("key", 8), ("down", 1)),
            NodeKind.Switch => Sources(("on", 1)),
            NodeKind.Button => Sources(("out", 1)),
            NodeKind.NumberPad => Sources(("digit", 4), ("down", 1)),
            NodeKind.Note => new([], []),
            NodeKind.Constant => new([], [Own("value", node.Width)]),
            NodeKind.Label => new([Own(node.Label, node.Width)], [Own(node.Label, node.Width)]),
            _ => IsMemory(node.Type) ? PinsOfMemory(node) : PinsOfChip(node.Type, node.Width),
        };
    }

    private static NodePins Sinks(params (string Name, int Width)[] pins) =>
        new(pins.Select((p, i) => new PinInfo(i, p.Name, p.Width)).ToArray(), []);

    private static NodePins Sources(params (string Name, int Width)[] pins) =>
        new([], pins.Select((p, i) => new PinInfo(i, p.Name, p.Width)).ToArray());

    private static NodePins PinsOfMemory(Node node)
    {
        var (address, width) = SizeOfMemory(node);
        return node.Type == RamName
            ? new([new(0, "address", address), new(1, "data", width), new(2, "write", 1)], [new(0, "out", width)])
            : new([new(0, "address", address)], [new(0, "data", width)]);
    }

    public NodePins PinsOfChip(string name, int width = 1)
    {
        if (Ready(name, width) is { } ready) return new(ready.Inputs, ready.Outputs);
        if (IsMemory(name)) return PinsOfMemory(new Node { Kind = NodeKind.Chip, Type = name, Width = width });
        if (name == Chip.Nand.Name)
            return new([new(0, "a", 1), new(1, "b", 1)], [new(0, "out", 1)]);
        if (StockNamed(name) is { } stock)
        {
            static PinInfo[] Bits(IReadOnlyList<string> names) => names.Select((n, i) => new PinInfo(i, n, 1)).ToArray();
            return new(Bits(stock.Inputs), Bits(stock.Outputs));
        }
        if (!_interfaces.TryGetValue(name, out var pins)) _interfaces.Add(name, pins = Interface(Entry(name).Circuit));
        return pins;
    }

    // The IN and OUT nodes of a definition are its pins, ordered top to bottom.
    private static NodePins Interface(Circuit circuit)
    {
        PinInfo[] Pins(NodeKind kind) => circuit.Nodes.Where(n => n.Kind == kind)
            .OrderBy(n => n.Y).ThenBy(n => n.X)
            .Select(n => new PinInfo(n.Id, n.Label, n.Width) { Default = n.Default, Clock = n.DefaultClock && n.Width == 1 })
            .ToArray();

        return new NodePins(Pins(NodeKind.Input), Pins(NodeKind.Output));
    }

    public int ColorOf(string chip) =>
        IsMath(chip) || WideMuxNames.Contains(chip) || chip == ShifterName ? 1 : chip == RomName ? 7
        : chip is RamName or RegisterName or CounterName ? 5 : StockParts.Has(chip) || StockNamed(chip) is not null ? 0 : Entry(chip).Color ?? Chips.FindIndex(c => c.Name == chip);

    public void SetColor(string chip, int color) => Entry(chip).Color = color;

    private ChipEntry Entry(string name) =>
        Chips.Find(c => c.Name == name) ?? throw new InvalidOperationException($"There is no chip called {name}.");

    /// <summary>Whether <paramref name="chip"/> is, or has somewhere inside it, <paramref name="other"/>.</summary>
    public bool Uses(string chip, string other)
    {
        var visited = new HashSet<string>();
        bool Search(string name) =>
            name == other || (visited.Add(name) && Chips.Find(c => c.Name == name) is { } entry &&
                              entry.Circuit.Nodes.Any(n => n.Kind == NodeKind.Chip && Search(n.Type)));
        return Search(chip);
    }

    /// <summary>False for a chip that would end up inside itself.</summary>
    public bool CanPlace(string chip) => Editing is null || !Uses(chip, Editing);

    private IEnumerable<Circuit> AllCircuits()
    {
        var circuits = Chips.Select(c => c.Circuit).Append(Canvas);
        return Stash is null ? circuits : circuits.Append(Stash);
    }

    private string? CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "A chip needs a name.";
        if (ChipNames.Concat(StockNames).Concat(ReservedNames).Contains(name, StringComparer.OrdinalIgnoreCase))
            return $"There is already a chip called {name}.";
        // These mark the parts that are not chips, and the built-in ones.
        if (name.StartsWith('@') || name.Contains(':')) return "A name cannot start with @ or contain a colon.";
        return null;
    }

    /// <summary>Why the canvas cannot be saved as a chip with this name, or null if it can.</summary>
    public string? CheckNewChip(string name) =>
        Editing is not null ? "Finish editing the open chip first."
        : CheckName(name) ?? (Canvas.Nodes.Any(n => n.Kind == NodeKind.Output) ? null : "Add at least one OUT first.");

    /// <summary>Packages the canvas as a new chip and starts an empty canvas.</summary>
    public void SaveCanvasAsChip(string name)
    {
        if (CheckNewChip(name) is { } problem) throw new InvalidOperationException(problem);
        Chips.Add(new ChipEntry { Name = name, Color = Chips.Count, Circuit = Canvas });
        Canvas = new Circuit();
        ChipsChanged();
    }

    /// <summary>Puts a copy of a chip's circuit on the canvas.</summary>
    public void OpenChip(string name)
    {
        if (Editing is not null) throw new InvalidOperationException("Finish editing the open chip first.");
        var copy = Circuit.FromJson(Entry(name).Circuit.ToJson());
        Stash = Canvas;
        Canvas = copy;
        Editing = name;
    }

    /// <summary>
    /// Stores the edited circuit. Wires to the chip's pins follow them to their new places;
    /// wires to pins that are gone, or have a different width, are removed.
    /// </summary>
    public void FinishEditing()
    {
        var entry = Entry(Editing ?? throw new InvalidOperationException("No chip is open."));
        if (!Canvas.Nodes.Any(n => n.Kind == NodeKind.Output))
            throw new InvalidOperationException("A chip needs at least one OUT.");

        var before = Interface(entry.Circuit);
        entry.Circuit = Canvas;
        var after = Interface(entry.Circuit);
        CloseEditor();

        foreach (var circuit in AllCircuits())
            Rewire(circuit, entry.Name, before, after);
    }

    public void CancelEditing()
    {
        if (Editing is not null) CloseEditor();
    }

    private void CloseEditor()
    {
        Canvas = Stash ?? new Circuit();
        Stash = null;
        Editing = null;
        ChipsChanged();
    }

    private static void Rewire(Circuit circuit, string chip, NodePins before, NodePins after)
    {
        var instances = circuit.Nodes.Where(n => n.Kind == NodeKind.Chip && n.Type == chip).Select(n => n.Id).ToHashSet();
        if (instances.Count == 0) return;

        static int Moved(IReadOnlyList<PinInfo> before, IReadOnlyList<PinInfo> after, int pin)
        {
            if ((uint)pin >= (uint)before.Count) return -1;
            var old = before[pin];
            for (var i = 0; i < after.Count; i++)
                if (after[i].Id == old.Id && after[i].Width == old.Width) return i;
            return -1;
        }

        circuit.Wires = circuit.Wires.Select(w =>
            {
                var from = instances.Contains(w.From) ? Moved(before.Outputs, after.Outputs, w.FromPin) : w.FromPin;
                var to = instances.Contains(w.To) ? Moved(before.Inputs, after.Inputs, w.ToPin) : w.ToPin;
                return w with { FromPin = from, ToPin = to };
            })
            .Where(w => w.FromPin >= 0 && w.ToPin >= 0)
            .ToList();
    }

    /// <summary>Why the chip cannot be deleted, or null if it can.</summary>
    public string? CheckDelete(string name)
    {
        if (name == Chip.Nand.Name) return "NAND cannot be deleted.";
        if (name == Editing) return $"{name} is open. Close it first.";
        if (Chips.Find(c => c.Name != name && Uses(c.Name, name)) is { } user) return $"{name} is used by {user.Name}.";
        if (AllCircuits().Any(c => c.Nodes.Any(n => n.Kind == NodeKind.Chip && n.Type == name && c != Entry(name).Circuit)))
            return $"{name} is still on the canvas.";
        return null;
    }

    public void DeleteChip(string name)
    {
        if (CheckDelete(name) is { } problem) throw new InvalidOperationException(problem);
        Chips.Remove(Entry(name));
        ChipsChanged();
    }

    public string? CheckRename(string name, string newName) =>
        name == Chip.Nand.Name ? "NAND cannot be renamed."
        : string.Equals(name, newName, StringComparison.OrdinalIgnoreCase) ? null
        : CheckName(newName);

    public void RenameChip(string name, string newName)
    {
        if (CheckRename(name, newName) is { } problem) throw new InvalidOperationException(problem);
        Entry(name).Name = newName;
        foreach (var node in AllCircuits().SelectMany(c => c.Nodes))
            if (node.Kind == NodeKind.Chip && node.Type == name) node.Type = newName;
        if (Editing == name) Editing = newName;
        ChipsChanged();
    }

    /// <summary>Removes wires whose pins do not exist or do not match in width, and all but the last into one pin.</summary>
    public void Prune(Circuit circuit)
    {
        var last = new Dictionary<(int, int), Wire>();
        foreach (var wire in circuit.Wires) last[(wire.To, wire.ToPin)] = wire;
        circuit.Wires.RemoveAll(w => !ReferenceEquals(last[(w.To, w.ToPin)], w));

        var pins = circuit.Nodes.ToDictionary(n => n.Id, PinsOf);
        circuit.Wires.RemoveAll(w =>
            !pins.TryGetValue(w.From, out var from) || !pins.TryGetValue(w.To, out var to) ||
            (uint)w.FromPin >= (uint)from.Outputs.Count || (uint)w.ToPin >= (uint)to.Inputs.Count ||
            from.Outputs[w.FromPin].Width != to.Inputs[w.ToPin].Width);
    }

    /// <summary>
    /// For each label that carries a signal, the wire it comes from. That is the wire into any label with
    /// the same name and width; if there are several, the one into the oldest of them.
    /// </summary>
    public static Dictionary<int, Wire> LabelDrivers(Circuit circuit)
    {
        var found = new Dictionary<int, Wire>();
        if (circuit.Nodes.All(n => n.Kind != NodeKind.Label)) return found;

        var drivers = circuit.Wires.ToDictionary(w => (w.To, w.ToPin));
        // One without a name is on its own.
        foreach (var group in circuit.Nodes.Where(n => n.Kind == NodeKind.Label)
                     .GroupBy(n => (n.Label, n.Width, Alone: n.Label == "" ? n.Id : 0)))
            if (group.OrderBy(n => n.Id).Where(n => drivers.ContainsKey((n.Id, 0))).Select(n => drivers[(n.Id, 0)]).FirstOrDefault() is { } wire)
                foreach (var node in group) found.Add(node.Id, wire);
        return found;
    }

    // ---- building -------------------------------------------------------------------------

    /// <summary>Expands buses into single wires and makes the chip the compiler works on.</summary>
    public BuiltCircuit Build(Circuit circuit, string name = "canvas") => Build(circuit, name, controls: true);

    // Without controls, as inside a saved chip, they drive nothing.
    private BuiltCircuit Build(Circuit circuit, string name, bool controls)
    {
        var chip = new Chip(name);
        var nodes = circuit.Nodes.ToDictionary(n => n.Id);
        var drivers = circuit.Wires.ToDictionary(w => (w.To, w.ToPin));
        var inputs = new Dictionary<int, int[]>();
        var sources = new Dictionary<(int Node, int Pin), Source?[]>();
        var labels = LabelDrivers(circuit);
        var sinks = new List<(int Node, int Pin, Sink[] Bits)>();
        var clocked = new List<Sink>();             // to be fed by the clock
        var held = new List<Sink>();                // unwired, and high by default

        static string BitName(Node node, int bit) => node.Width == 1 ? node.Label : $"{node.Label}[{bit}]";

        foreach (var node in circuit.Nodes.OrderBy(n => n.Y).ThenBy(n => n.X))
        {
            if (node.Kind == NodeKind.Input)
            {
                var bits = Enumerable.Range(0, node.Width).Select(i => chip.AddInput(BitName(node, i))).ToArray();
                sources.Add((node.Id, 0), [.. bits]);
                inputs.Add(node.Id, bits.Select(s => s.Pin).ToArray());
            }
            else if (node.Kind == NodeKind.Output)
            {
                sinks.Add((node.Id, 0, Enumerable.Range(0, node.Width).Select(i => chip.AddOutput(BitName(node, i))).ToArray()));
            }
            else if (controls && node.Kind is >= NodeKind.Pad and <= NodeKind.NumberPad)
            {
                var pins = PinsOf(node).Outputs;
                var all = new List<int>();
                for (var pin = 0; pin < pins.Count; pin++)
                {
                    var bits = new Source?[pins[pin].Width];
                    for (var i = 0; i < bits.Length; i++)
                    {
                        var source = chip.AddInput($"{node.Kind} {node.Id}[{all.Count}]");
                        bits[i] = source;
                        all.Add(source.Pin);
                    }
                    sources.Add((node.Id, pin), bits);
                }
                inputs.Add(node.Id, [.. all]);
            }
            else if (node.Kind == NodeKind.Chip)
            {
                var part = chip.Add(IsMemory(node.Type) ? MemoryFor(node) : ChipNamed(node.Type, node.Width));
                var pins = PinsOf(node);
                var next = 0;
                for (var pin = 0; pin < pins.Outputs.Count; pin++)
                {
                    var bits = new Source?[pins.Outputs[pin].Width];
                    for (var i = 0; i < bits.Length; i++) bits[i] = part.Output(next++);
                    sources.Add((node.Id, pin), bits);
                }
                next = 0;
                for (var pin = 0; pin < pins.Inputs.Count; pin++)
                {
                    var bits = new Sink[pins.Inputs[pin].Width];
                    for (var i = 0; i < bits.Length; i++) bits[i] = part.Input(next++);
                    sinks.Add((node.Id, pin, bits));

                    if (drivers.ContainsKey((node.Id, pin))) continue;
                    if (pins.Inputs[pin].Clock) clocked.Add(bits[0]);
                    else if (pins.Inputs[pin].Default is { } value)
                        for (var i = 0; i < bits.Length; i++)
                            if ((value >> i & 1) != 0) held.Add(bits[i]);
                }
                // A chip with clocked pins somewhere inside has one input more, for the clock.
                if (next < part.Type.Inputs.Count) clocked.Add(part.Input(next));
            }
        }

        Source? high = null; // the inverse of nothing
        Source High() => high ??= chip.Add(Library.Not).Out;
        foreach (var node in circuit.Nodes.Where(n => n.Kind == NodeKind.Constant)) // a low bit is one that nothing drives
            sources.Add((node.Id, 0), Enumerable.Range(0, node.Width).Select(Source? (i) => (node.Value >> i & 1) != 0 ? High() : null).ToArray());

        // Follows one bit back through splitters, mergers and labels to whatever really drives it.
        Source? Trace(int node, int pin, int bit)
        {
            var visited = new HashSet<(int, int, int)>();
            while (visited.Add((node, pin, bit)))
            {
                if (sources.TryGetValue((node, pin), out var bits)) return bits[bit];
                if (!nodes.TryGetValue(node, out var wiring)) return null;

                if (wiring.Kind == NodeKind.Split)
                {
                    if (!drivers.TryGetValue((node, 0), out var bus)) return null;
                    (node, pin, bit) = (bus.From, bus.FromPin, pin * wiring.Leg + bit);
                }
                else if (wiring.Kind == NodeKind.Merge)
                {
                    if (!drivers.TryGetValue((node, bit / wiring.Leg), out var part)) return null;
                    (node, pin, bit) = (part.From, part.FromPin, bit % wiring.Leg);
                }
                else if (wiring.Kind == NodeKind.Label)
                {
                    if (!labels.TryGetValue(node, out var named)) return null;
                    (node, pin) = (named.From, named.FromPin);
                }
                else return null;
            }
            return null; // wires going round in a circle with nothing driving them
        }

        foreach (var (node, pin, bits) in sinks)
        {
            if (!drivers.TryGetValue((node, pin), out var wire)) continue;
            for (var i = 0; i < bits.Length; i++)
                if (Trace(wire.From, wire.FromPin, i) is { } source)
                    chip.Connect(source, bits[i]);
        }
        if (held.Count > 0)
        {
            var source = High();
            foreach (var bit in held) chip.Connect(source, bit);
        }

        int? clock = null;
        if (clocked.Count > 0)
        {
            var source = chip.AddInput("clock");
            foreach (var sink in clocked) chip.Connect(source, sink);
            clock = source.Pin;
        }
        return new BuiltCircuit(chip, inputs, Trace, clock);
    }

    // ---- files ----------------------------------------------------------------------------

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    public static Project Deserialize(string json)
    {
        var project = JsonSerializer.Deserialize<Project>(json, Json)
                      ?? throw new JsonException("Empty project.");
        if (project.AllCircuits().SelectMany(c => c.Nodes).Any(n => !Node.Widths.Contains(n.Width)))
            throw new JsonException("Unsupported bus width.");
        if (project.AllCircuits().SelectMany(c => c.Nodes).Any(n => n.Group != 0 && !Node.Widths.Contains(n.Group)))
            throw new JsonException("Unsupported group of bits.");
        if (project.AllCircuits().SelectMany(c => c.Nodes).Any(n => n.Data is { } data &&
                (data.Length > 2 * BytesIn(n) || data.Length % 2 != 0 || !data.All(char.IsAsciiHexDigit))))
            throw new JsonException("Unreadable ROM contents.");
        if (project.AllCircuits().SelectMany(c => c.Nodes).Any(n => n.Address != 0 && !Memory.AddressSizes.Contains(n.Address)))
            throw new JsonException("Unsupported size of memory.");
        if (project.Chips.GroupBy(c => c.Name).Any(g => g.Count() > 1)) throw new JsonException("Two chips have the same name.");
        if (project.Editing is { } editing && project.Chips.All(c => c.Name != editing))
            throw new JsonException($"The open chip {editing} is missing.");
        foreach (var circuit in project.AllCircuits())
        {
            if (circuit.Nodes.GroupBy(n => n.Id).Any(g => g.Count() > 1)) throw new JsonException("Two parts have the same id.");
            circuit.NextId = Math.Max(circuit.NextId, circuit.Nodes.Select(n => n.Id).DefaultIfEmpty().Max() + 1);
        }

        foreach (var circuit in project.AllCircuits()) project.Prune(circuit);
        foreach (var entry in project.Chips) project.ChipNamed(entry.Name); // fail on load rather than on first use
        return project;
    }

    public static Project Load(string path) =>
        File.Exists(path) ? Deserialize(File.ReadAllText(path)) : new Project();

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // Written beside the target first, so a crash cannot leave half a project behind.
        // It has to be on the disk before the old one goes, or a power cut could take both.
        using (var file = File.Create(path + ".tmp"))
        {
            file.Write(System.Text.Encoding.UTF8.GetBytes(Serialize()));
            file.Flush(flushToDisk: true);
        }
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
