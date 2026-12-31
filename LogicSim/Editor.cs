using System.Numerics;
using LogicSim.Core;

namespace LogicSim;

public enum PointerButton { Left, Right, Middle }

public enum EditorKey { Delete, Escape, Enter, Backspace, Space, Step, Clock, Rename, SaveChip, Faster, Slower, Home, EditChip, Width, Undo, Redo, Copy, Cut, Paste, Duplicate, Memory, ZoomIn, ZoomOut, ToggleGrid, ToggleOrtho, ToggleSnap, Projects, Assembler,
    Find, Help, Focus, Up, Down,
    // for the text box; the arrows also nudge parts
    Left, Right, End, SelectLeft, SelectRight, SelectHome, SelectEnd,
    WordLeft, WordRight, SelectWordLeft, SelectWordRight, SelectAll, EraseWord }

internal readonly record struct PinRef(int Node, int Pin, bool IsOutput);

/// <summary>Editing state and input handling. Knows nothing about windows, so it can be tested.</summary>
public sealed partial class Editor : IDisposable
{
    private const float PinSpacing = 20;
    private const float PinRadius = 5;
    private const float DragThreshold = 4;
    private const float CellWidth = 16;
    private const float CellHeight = 24;
    private const int BitsInARow = 16;    // a wider input or output has several rows of bits
    private const float RowNumbers = 22;  // room for the number of the first bit of each row, if there are several
    private const float ChipHeader = 20;
    private const float DigitWidth = 28;
    private const float ScreenCell = 9;
    private const float CharWidth = 13;
    private const float CharHeight = 22;

    // The finer the LCD, the smaller its dots, so that even the largest stays a reasonable size.
    private static float DotSize(int across) => across switch { <= 8 => 16, <= 16 => 9, <= 32 => 6, <= 64 => 4, _ => 3 };

    private enum Drag { None, Pan, Nodes, Box, Wire, Bend, Run, End, Text, Control, Scrollbar, Peek, PeekScroll }

    private readonly Runner _runner = new();
    private readonly HashSet<int> _selected = [];
    private BuiltCircuit _built = null!;
    private Session _session = null!;
    private Dictionary<int, Device> _devices = [];

    private Vector2 _pan;
    private float _zoom = 1;
    private Vector2 _mouse;
    private Vector2 _pressedAt;
    private Vector2 _lastMouse;
    private Drag _drag;
    private bool _moved;
    private PointerButton _button;
    private bool _adding;     // Shift is held, so what is picked joins what was selected already
    private int _pressedNode;
    private Vector2 _carry;   // movement too small to have reached the next grid line
    private string? _inspectedChip; // picked in the list, so its properties are shown
    private string? _placing;       // a palette entry that follows the mouse
    private string _message = "";
    private bool _chipChanged;

    public Editor(Project project)
    {
        Project = project;
        ResetView();
        Rebuild();
        ResetHistory();
    }

    public Project Project { get; }
    private Circuit Canvas => Project.Canvas;

    /// <summary>Set when there is something new to save.</summary>
    public bool Dirty { get; set; }

    /// <summary>The Save button was pressed; whoever owns the file does the saving.</summary>
    public event Action? SaveRequested;

    /// <summary>Why the project could not be saved the last time; shown until it can.</summary>
    public string? SaveProblem { get; set; }

    /// <summary>Shows a message in the status bar.</summary>
    public void Notify(string message) => _message = message;

    /// <summary>Text is being typed, so that no key is a shortcut.</summary>
    public bool IsPrompting => _dialog is { HasText: true } || _searching || DigitNode is not null;
    public Session Session => _session;

    public void Dispose() => _runner.Dispose();

    /// <summary>Compiles the canvas again. Needed whenever nodes or wires change; resets memory.</summary>
    private void Rebuild()
    {
        _built = Project.Build(Canvas);
        _traced.Clear();
        Transistors = CountTransistors(_built.Chip, []);
        LookAtLabels();
        _openInputs = OpenInputs();
        _session = new Session(Compiler.Compile(_built.Chip));
        SyncInputs();

        _devices = [];
        foreach (var node in Canvas.Nodes)
        {
            Device? device = node.Kind switch
            {
                NodeKind.Screen => new PixelScreen(SourcesInto(node)),
                NodeKind.Lcd => new PixelLcd(SourcesInto(node), node.Size),
                NodeKind.TextLcd => new TextLcd(SourcesInto(node), node.Size),
                NodeKind.RgbLcd => new RgbLcd(SourcesInto(node), node.Size),
                NodeKind.Buzzer => new Buzzer(SourcesInto(node)),
                _ => null,
            };
            if (device is null) continue;
            _devices.Add(node.Id, device);
            _session.Attach(device);
        }
        _session.Advance(1, _runner.ClockHalfPeriod);
        _runner.Session = _session;
    }

    /// <summary>How many transistors the canvas would take in real hardware, at four to a NAND gate.</summary>
    public long Transistors { get; private set; }

    private static long CountTransistors(Chip chip, Dictionary<Chip, long> known)
    {
        if (chip.IsPrimitive) return 4;
        if (chip.Memory is { } memory) return memory.Transistors;
        if (!known.TryGetValue(chip, out var count))
            known.Add(chip, count = chip.Parts.Sum(p => CountTransistors(p.Type, known)));
        return count;
    }

    private void Changed()
    {
        Dirty = true;
        _chipChanged = true;
        Rebuild();
    }

    private void SyncInputs()
    {
        if (_built.ClockInput is { } clock) _session.SetClock(clock, true);
        foreach (var (id, bits) in _built.Inputs)
        {
            var node = Canvas.Find(id)!;
            var value = HeldOn(node);
            for (var i = 0; i < bits.Length; i++)
            {
                _session.SetInput(bits[i], (value >> i & 1) != 0);
                _session.SetClock(bits[i], node.IsClock && node.Width == 1);
            }
        }
    }

    /// <summary>What drives each bit of a node's input pins, lowest pin first.</summary>
    private Source?[] SourcesInto(Node node)
    {
        var sources = new List<Source?>();
        var pins = PinsOf(node).Inputs;
        for (var pin = 0; pin < pins.Count; pin++)
        {
            var wire = WireInto(node.Id, pin);
            for (var bit = 0; bit < pins[pin].Width; bit++)
                sources.Add(wire is null ? null : _built.SourceOf(wire.From, wire.FromPin, bit));
        }
        return [.. sources];
    }

    // ---- sound ----------------------------------------------------------------------------

    public bool SoundOff { get; private set; }

    /// <summary>One bit for each of the sixteen notes some buzzer is sounding right now.</summary>
    public int SoundingNotes()
    {
        var notes = 0;
        foreach (var buzzer in _devices.Values.OfType<Buzzer>())
            if (buzzer.TakeNote() is var note and >= 0)
                notes |= 1 << note;
        return SoundOff || _runner.Paused || ShowingProjects ? 0 : notes;
    }

    // ---- values ---------------------------------------------------------------------------

    private readonly Dictionary<(int Node, int Pin), Source?[]> _traced = []; // what drives each output pin

    private ulong ReadSource(int node, int pin, int width)
    {
        if (!_traced.TryGetValue((node, pin), out var sources) || sources.Length != width)
        {
            sources = new Source?[width];
            for (var i = 0; i < width; i++) sources[i] = _built.SourceOf(node, pin, i);
            _traced[(node, pin)] = sources;
        }
        return _session.Read(sources);
    }

    private int WidthOf(Wire wire) => PinsOf(NodeOf(wire.From)).Outputs[wire.FromPin].Width;

    private ulong ReadWire(Wire wire) => ReadSource(wire.From, wire.FromPin, WidthOf(wire));

    private ulong ReadInputPin(int node, int pin) =>
        WireInto(node, pin) is { } wire ? ReadWire(wire) : 0;

    /// <summary>What an input or output node is showing.</summary>
    public ulong ValueOf(Node node) =>
        node.Kind == NodeKind.Input ? ReadSource(node.Id, 0, node.Width) : ReadInputPin(node.Id, 0);

    // ---- looking things up ----------------------------------------------------------------

    // Only there while a frame is drawn or a click is placed, during which the circuit stays as it is.
    private Dictionary<int, Node>? _nodeById;
    private Dictionary<(int Node, int Pin), Wire>? _wireInto;

    private readonly ref struct Index(Editor? owner)
    {
        public void Dispose()
        {
            if (owner is not null) (owner._nodeById, owner._wireInto) = (null, null);
        }
    }

    /// <summary>Makes looking up parts and wires quick until it is disposed of.</summary>
    private Index Indexed()
    {
        if (_nodeById is not null) return new Index(null); // someone further out has done it
        _nodeById = Canvas.Nodes.ToDictionary(n => n.Id);
        _wireInto = Canvas.Wires.ToDictionary(w => (w.To, w.ToPin));
        return new Index(this);
    }

    private Node NodeOf(int id) => _nodeById is { } known ? known[id] : Canvas.Find(id)!;

    private Wire? WireInto(int node, int pin) =>
        _wireInto is { } known ? known.GetValueOrDefault((node, pin)) : Canvas.Wires.Find(w => w.To == node && w.ToPin == pin);

    /// <summary>A part's size and pins, with everything they were worked out from.</summary>
    private sealed record Measured(NodeKind Kind, string Type, string Label, int Width, int Leg, int Size, bool ShowDecimal, bool ShowsHex, int Address, int Revision)
    {
        public NodePins Pins { get; init; } = null!;
        public Vector2 Extent { get; init; }
    }

    private readonly Dictionary<Node, Measured> _measured = new(ReferenceEqualityComparer.Instance);

    private Measured Measure(Node node)
    {
        if (_measured.TryGetValue(node, out var known) && known.Kind == node.Kind && known.Type == node.Type &&
            known.Label == node.Label && known.Width == node.Width && known.Leg == node.Leg && known.Size == node.Size &&
            known.ShowDecimal == node.ShowDecimal && known.ShowsHex == node.ShowsHex && known.Address == node.Address && known.Revision == Project.Revision) return known;

        if (_measured.Count > 2 * Canvas.Nodes.Count + 100) _measured.Clear(); // mostly parts that are gone
        var pins = Project.PinsOf(node);
        return _measured[node] = new Measured(node.Kind, node.Type, node.Label, node.Width, node.Leg, node.Size, node.ShowDecimal, node.ShowsHex, node.Address, Project.Revision)
        {
            Pins = pins,
            Extent = MeasureSize(node, pins),
        };
    }

    private NodePins PinsOf(Node node) => Measure(node).Pins;
    private Vector2 SizeOf(Node node) => Measure(node).Extent;

    // ---- geometry -------------------------------------------------------------------------

    public Vector2 ToScreen(Vector2 world) => world * _zoom + _pan;
    public Vector2 ToWorld(Vector2 screen) => (screen - _pan) / _zoom;

    private void ResetView()
    {
        _pan = new Vector2(PaletteWidth + 40, ToolbarHeight + 40);
        _zoom = 1;
    }

    private static bool IsCustomChip(Node node) =>
        node.Kind == NodeKind.Chip && node.Type != Chip.Nand.Name && !Project.IsGate(node.Type);

    private static int Digits(Node node) =>
        node.ShowDecimal ? Node.Highest(node.Width).ToString().Length : node.Width / 4;

    private Vector2 MeasureSize(Node node, NodePins pins)
    {
        switch (node.Kind)
        {
            case NodeKind.Input or NodeKind.Output when node.ShowsHex:
                return new Vector2(Math.Max(70, DigitsWidth(node) + 12) + PointLength, 34);
            case NodeKind.Input or NodeKind.Output:
                return new Vector2(Math.Max(70, Math.Min(node.Width, BitsInARow) * CellWidth + 10 + Gutter(node)) + PointLength,
                    34 + (BitRows(node) - 1) * CellHeight);
            case NodeKind.Split or NodeKind.Merge:
                return new Vector2(node.Leg == 1 ? 36 : node.Width > 16 ? 74 : 60, node.Width / node.Leg * PinSpacing);
            case NodeKind.Led: return new Vector2(44, 44);
            case NodeKind.Segments: return new Vector2(104, 8 * PinSpacing + 4);
            case NodeKind.Number: return new Vector2(Digits(node) * DigitWidth + 24, 56);
            case NodeKind.Matrix: return new Vector2(168, 8 * PinSpacing + 4);
            case NodeKind.Screen: return new Vector2(44 + PixelScreen.Size * ScreenCell + 8, PixelScreen.Size * ScreenCell + 16);
            case NodeKind.Lcd:
                var (across, down) = PixelLcd.SizeAt(node.Size);
                var cell = DotSize(across);
                // Never shorter than its pins need.
                return new Vector2(44 + across * cell + 8, Math.Max(down * cell + 16, 5 * PinSpacing + 8));
            case NodeKind.RgbLcd:
                var (wide, high) = PixelLcd.SizeAt(node.Size);
                return new Vector2(44 + wide * DotSize(wide) + 8, Math.Max(high * DotSize(wide) + 16, 7 * PinSpacing + 8));
            case NodeKind.TextLcd:
                var (columns, lines) = TextLcd.SizeAt(node.Size);
                return new Vector2(52 + columns * CharWidth + 16, Math.Max(lines * CharHeight + 28, 3 * PinSpacing + 8));
            case NodeKind.Buzzer: return new Vector2(88, 48);
            case NodeKind.Pad: return new Vector2(168, 128);
            case NodeKind.Keyboard: return new Vector2(132, 52);
            case NodeKind.Switch: return new Vector2(72, 48);
            case NodeKind.Button: return new Vector2(60, 48);
            case NodeKind.NumberPad: return new Vector2(148, 128);
            case NodeKind.Note: return new Vector2(NoteWidth, NoteLines(node.Label).Count * 17 + 16);
            case NodeKind.Constant: return ConstantSize(node);
            case NodeKind.Label: return LabelSize(node);
        }
        if (node.Type == Chip.Nand.Name || Project.IsGate(node.Type)) return new Vector2(70, 44);

        float Widest(IReadOnlyList<PinInfo> side) => side.Select(p => _small.MeasureText(p.Name + Fallback(p))).DefaultIfEmpty().Max();
        var width = Math.Max(_font.MeasureText(ChipTitle(node)) + 24, Widest(pins.Inputs) + Widest(pins.Outputs) + 36);
        var rows = Math.Max(1, Math.Max(pins.Inputs.Count, pins.Outputs.Count));
        if (DescribeStock(node.Type) is not null) width += 22; // for the sign of what it does
        return new Vector2(Math.Max(80, width), ChipHeader + rows * PinSpacing + 4);
    }

    private static int BitRows(Node node) => Math.Max(1, node.Width / BitsInARow);
    private static float Gutter(Node node) => BitRows(node) > 1 ? RowNumbers : 0;

    /// <summary>Middle of the toggle for one bit of a bus node, read like text: most significant first.</summary>
    public Vector2 BitPosition(Node node, int bit)
    {
        var size = SizeOf(node);
        var across = Math.Min(node.Width, BitsInARow);
        var body = (node.Kind == NodeKind.Output ? node.X + PointLength : node.X) + Gutter(node);
        var left = body + (size.X - PointLength - Gutter(node) - across * CellWidth) / 2;
        var above = (BitRows(node) - 1) / 2f - bit / BitsInARow; // rows from the middle, down
        return new Vector2(left + (across - 1 - bit % BitsInARow + 0.5f) * CellWidth, node.Y + size.Y / 2 + above * CellHeight);
    }

    public Vector2 PinPosition(Node node, int pin, bool isOutput)
    {
        var size = SizeOf(node);
        var pins = PinsOf(node);
        var count = isOutput ? pins.Outputs.Count : pins.Inputs.Count;
        var top = IsCustomChip(node) ? ChipHeader : 0;
        var y = node.Y + top + (size.Y - top) / 2 + (pin - (count - 1) / 2f) * PinSpacing;
        return new Vector2(node.X + (isOutput ? size.X : 0), y);
    }

    private Node? NodeAt(Vector2 world)
    {
        Node? note = null;
        for (var i = Canvas.Nodes.Count - 1; i >= 0; i--) // topmost first
        {
            var node = Canvas.Nodes[i];
            if (node.Kind == NodeKind.Note && note is not null) continue;
            var size = SizeOf(node);
            if (world.X >= node.X && world.X <= node.X + size.X && world.Y >= node.Y && world.Y <= node.Y + size.Y)
            {
                if (node.Kind != NodeKind.Note) return node;
                note = node; // notes lie underneath everything else
            }
        }
        return note;
    }

    private PinRef? PinAt(Vector2 world) => NearestPin(world, PinRadius + 4, _ => true);

    private PinRef? NearestPin(Vector2 world, float reach, Func<PinRef, bool> suits)
    {
        PinRef? found = null;
        for (var i = Canvas.Nodes.Count - 1; i >= 0; i--)
        {
            var node = Canvas.Nodes[i];
            var size = SizeOf(node);
            if (world.X < node.X - reach || world.X > node.X + size.X + reach ||
                world.Y < node.Y - reach || world.Y > node.Y + size.Y + reach) continue;

            var pins = PinsOf(node);
            for (var pin = 0; pin < pins.Inputs.Count + pins.Outputs.Count; pin++)
            {
                var isOutput = pin >= pins.Inputs.Count;
                var candidate = new PinRef(node.Id, isOutput ? pin - pins.Inputs.Count : pin, isOutput);
                var distance = Vector2.Distance(world, PinPosition(node, candidate.Pin, isOutput));
                if (distance > reach || distance == reach && found is not null || !suits(candidate)) continue;
                (found, reach) = (candidate, distance);
            }
        }
        return found;
    }

    // ---- placing --------------------------------------------------------------------------

    // Devices are marked with @ so that they can never clash with a chip's name.
    private static readonly (string Item, NodeKind Kind, string Name)[] DeviceItems =
    [
        ("@constant", NodeKind.Constant, "Constant"),
        ("@label", NodeKind.Label, "Label"),
        ("@led", NodeKind.Led, "LED"),
        ("@segments", NodeKind.Segments, "7-segment"),
        ("@number", NodeKind.Number, "Number"),
        ("@matrix", NodeKind.Matrix, "Matrix 8×8"),
        ("@screen", NodeKind.Screen, "Screen 16×16"),
        ("@lcd", NodeKind.Lcd, "Pixel LCD"),
        ("@textlcd", NodeKind.TextLcd, "Text LCD"),
        ("@rgblcd", NodeKind.RgbLcd, "RGB LCD"),
        ("@buzzer", NodeKind.Buzzer, "Buzzer"),
        ("@pad", NodeKind.Pad, "Game pad"),
        ("@keyboard", NodeKind.Keyboard, "Keyboard"),
        ("@switch", NodeKind.Switch, "Switch"),
        ("@button", NodeKind.Button, "Push button"),
        ("@numberpad", NodeKind.NumberPad, "Number pad"),
        ("@note", NodeKind.Note, "Note"),
    ];

    private static bool IsChip(string item) => !item.StartsWith('@') && item is not ("IN" or "OUT" or "SPLIT" or "MERGE");

    private bool CanPlace(string item) => !IsChip(item) || Project.CanPlace(item);

    private void PickFromList(string item)
    {
        ClearSelection();
        DropWire();
        if (_search.Text.Length > 0) EndSearch();
        _inspectedChip = IsChip(item) && !Project.IsStock(item) ? item : null;
        _placing = CanPlace(item) ? item : null;
        if (_placing is null) _message = $"{item} would end up inside itself.";
    }

    /// <summary>A new part as it comes out of the list, not on the canvas yet.</summary>
    private Node MakePart(string item)
    {
        var node = new Node
        {
            Id = -1,
            Kind = item switch
            {
                "IN" => NodeKind.Input,
                "OUT" => NodeKind.Output,
                "SPLIT" => NodeKind.Split,
                "MERGE" => NodeKind.Merge,
                _ when item.StartsWith('@') => DeviceItems.First(d => d.Item == item).Kind,
                _ => NodeKind.Chip,
            },
            Type = IsChip(item) ? item : "",
            Width = item switch
            {
                "SPLIT" or "MERGE" or "@constant" => 8,
                "@number" => 4,
                _ => IsChip(item) ? UsualWidth(item) : 1,
            },
        };
        if (node.Kind is NodeKind.Lcd or NodeKind.RgbLcd) node.Size = 4; // 64 by 32
        return node;
    }

    // Gates mostly work on single bits; everything else that comes in several widths is meant for buses.
    private int UsualWidth(string chip) =>
        chip != Chip.Nand.Name && !Project.IsGate(chip) && Project.WidthsOf(chip).Contains(8) ? 8 : 1;

    private void PutAt(Node node, Vector2 world)
    {
        (node.X, node.Y) = (world.X - 35, world.Y - 17);
        SnapNode(node);
    }

    /// <param name="another">Keep one in hand, to place it again.</param>
    private void Place(string item, Vector2 world, bool another = false)
    {
        var node = MakePart(item);
        node.Id = Canvas.NextId++;
        if (node.Kind == NodeKind.Input) node.Label = NextLabel("in", node.Kind);
        if (node.Kind == NodeKind.Output) node.Label = NextLabel("out", node.Kind);
        if (node.Kind == NodeKind.Label) node.Label = NextLabel("net", node.Kind);
        PutAt(node, world);
        Canvas.Nodes.Add(node);
        ClearSelection();
        _selected.Add(node.Id);
        _placing = another ? item : null;
        Changed();
        if (!another) AskWhatItSays(node);
    }

    private string NextLabel(string prefix, NodeKind kind)
    {
        var used = Canvas.Nodes.Where(n => n.Kind == kind).Select(n => n.Label).ToHashSet();
        for (var i = 1; ; i++)
            if (!used.Contains(prefix + i)) return prefix + i;
    }

    private void ClearSelection()
    {
        _selected.Clear();
        _selectedWire = null;
        _point = -1;
        _inspectedChip = null;
    }

    // ---- actions --------------------------------------------------------------------------

    private void DeleteSelection()
    {
        if (_selectedWire is { } wire) Canvas.Wires.RemoveAll(w => ReferenceEquals(w, wire));
        else if (_selected.Count > 0)
            foreach (var id in _selected) Canvas.Remove(id);
        else return;

        ClearSelection();
        DropWire();
        _drag = Drag.None;
        Changed();
    }

    private void SetWidth(Node node, int width)
    {
        if (node.Kind is NodeKind.Input or NodeKind.Output) InPlace(node, () => ChangeWidth(node, width));
        else ChangeWidth(node, width);
        FitContents(node);
        Changed();
    }

    private void ChangeWidth(Node node, int width)
    {
        // Labels that are joined stay joined.
        if (node.Kind == NodeKind.Label)
            foreach (var other in Namesakes(node).Where(n => n.Width == node.Width).ToArray()) other.Width = width;
        node.Width = width;
        if (node.Group >= width) node.Group = 0;
        // A pin for each of so many bits would be taller than the window, so it starts with one for each byte.
        if (node.Kind is NodeKind.Split or NodeKind.Merge && width > 16 && node.Group == 0 &&
            !Canvas.Wires.Exists(w => (node.Kind == NodeKind.Split ? w.From : w.To) == node.Id)) node.Group = 8;
        node.Value &= Node.Highest(width);
        node.Default &= Node.Highest(width);
        if (width > 1) node.DefaultClock = false;
        if (width > 1) node.IsClock = false;
        DropWire();
        _selectedWire = null;
        Project.Prune(Canvas);
    }

    /// <summary>How many bits each small pin of a splitter or merger carries.</summary>
    private void SetGroup(Node node, int bits)
    {
        if (node.Leg == bits) return;
        node.Group = bits == 1 ? 0 : bits;
        DropWire();
        _selectedWire = null;
        Project.Prune(Canvas);
        Changed();
    }

    private void SetSize(Node node, int size)
    {
        node.Size = size;
        Changed();
    }

    // Only pins can be a single bit: a one-bit splitter, merger or number would be pointless.
    private IEnumerable<int> WidthsFor(Node node) => node.Kind switch
    {
        NodeKind.Chip => Project.WidthsOf(node.Type),
        NodeKind.Input or NodeKind.Output or NodeKind.Constant or NodeKind.Label => Node.Widths,
        NodeKind.Split or NodeKind.Merge or NodeKind.Number => Node.Widths.Skip(1),
        _ => [],
    };

    // Shown after a pin's name: what it reads while it is left unwired.
    private static string Fallback(PinInfo pin) => pin.Clock ? " = clock" : pin.Default is { } value ? $" = {value}" : "";

    private void SetDefault(Node node, ulong? value, bool clock)
    {
        (node.Default, node.DefaultClock) = (value, clock);
        Dirty = true;
        _chipChanged = true; // it matters where the chip is placed, not on this canvas
    }

    private void AskDefault(Node node) => AskNumber($"Default value of {node.Label}", $"{node.Default ?? 0}", "Set", text =>
    {
        var max = Node.Highest(node.Width);
        if (!TryNumber(text, out var value) || value > max) return $"Type a number from 0 to {max}.";
        SetDefault(node, value == 0 ? null : value, false);
        return null;
    });

    private void ToggleClock(Node node)
    {
        node.IsClock = !node.IsClock;
        Dirty = true;
        _chipChanged = true;
        SyncInputs();
    }

    private void AskRenamePin(Node node) => Ask("Rename pin", node.Label, "Rename", name =>
    {
        if (name.Length > 0)
        {
            node.Label = name;
            Changed();
        }
        return null;
    });

    private void AskRenameChip(string chip) => Ask($"Rename the chip {chip}", chip, "Rename", name =>
    {
        if (Project.CheckRename(chip, name) is { } problem) return problem;
        if (name.Length == 0 || name == chip) return null;
        Project.RenameChip(chip, name);
        ResetHistory();
        if (_inspectedChip == chip) _inspectedChip = name;
        _placing = null;
        Dirty = true;
        Rebuild();
        return null;
    });

    private void AskDeleteChip(string chip)
    {
        if (Project.CheckDelete(chip) is { } problem)
        {
            _message = problem;
            return;
        }
        Confirm($"Delete the chip {chip}? This cannot be undone.", "Delete chip", () =>
        {
            Project.DeleteChip(chip);
            ResetHistory();
            ClearSelection();
            _placing = null;
            Dirty = true;
        });
    }

    private void AskSaveAsChip()
    {
        _drag = Drag.None;
        Ask("Save the canvas as a new chip", "", "Create chip", name =>
        {
            if (Project.CheckNewChip(name) is { } problem) return problem;
            var hasDevices = Canvas.Nodes.Any(n => n.Kind is >= NodeKind.Led and <= NodeKind.NumberPad);
            Project.SaveCanvasAsChip(name);
            ClearSelection();
            DropWire();
            _message = hasDevices
                ? $"Created {name}. Displays, sound and controls do not work inside a chip."
                : $"Created {name}. It is now in the list on the left.";
            Changed();
            return null;
        });
    }

    private void OpenChip(string name)
    {
        if (name == Chip.Nand.Name) _message = "NAND is the built-in building block.";
        else if (Project.IsStock(name)) _message = $"{Project.TitleOf(name)} is built in.";
        else if (Project.Editing is not null) _message = "Save or cancel the open chip first.";
        else
        {
            Project.OpenChip(name);
            _viewBefore = (_pan, _zoom);
            ShowOtherCircuit();
            ZoomToFit();
            _chipChanged = false;
        }
    }

    private void SaveChip()
    {
        if (!Canvas.Nodes.Any(n => n.Kind == NodeKind.Output))
        {
            _message = "A chip needs at least one Output.";
            return;
        }
        var name = Project.Editing;
        Project.FinishEditing();
        ShowOtherCircuit();
        _message = $"Updated {name}.";
    }

    private void CancelChip()
    {
        void Discard()
        {
            Project.CancelEditing();
            ShowOtherCircuit();
        }

        if (_chipChanged) Confirm($"Throw away your changes to {Project.Editing}?", "Discard changes", Discard);
        else Discard();
    }

    private (Vector2 Pan, float Zoom)? _viewBefore; // of the main canvas, while a chip is open

    private void ShowOtherCircuit()
    {
        if (Project.Editing is null)
        {
            if (_viewBefore is var (pan, zoom)) (_pan, _zoom) = (pan, zoom);
            else ZoomToFit(); // the project was opened with the chip already open
            _viewBefore = null;
        }
        ClearSelection();
        DropWire();
        _placing = null;
        _drag = Drag.None;
        Dirty = true;
        Rebuild();
    }

    // ---- mouse ----------------------------------------------------------------------------

    /// <param name="adding">Shift is held: parts are added to the selection, or taken out of it.</param>
    public void MouseDown(Vector2 screen, PointerButton button, bool adding = false)
    {
        _adding = adding;
        _restedSince = Environment.TickCount64;
        Press(screen, button);
        Commit();
    }

    private void Press(Vector2 screen, PointerButton button)
    {
        if (_drag != Drag.None) return;
        _mouse = _pressedAt = _lastMouse = screen;
        _button = button;
        _moved = false;
        _message = "";
        _digit = null;
        if (_help)
        {
            _help = false;
            return;
        }

        if (ShowingProjects)
        {
            ProjectsMouseDown(screen, button);
            return;
        }
        if (InterfaceMouseDown(screen, button)) return;

        var world = ToWorld(screen);
        if (button != PointerButton.Left)
        {
            _drag = Drag.Pan;
        }
        else if (_placing is not null)
        {
            Place(_placing, world, another: _adding);
        }
        else if (EndAt(world) is { } end) // of the selected wire, to be put somewhere else
        {
            _movingEnd = end;
            _drag = Drag.End;
        }
        // While a wire is being drawn by clicking, pins are easier to hit, and a click elsewhere gives it a point.
        else if (_wireStart is { } start && Target(world) is { } finish) Connect(start, finish);
        else if (PinAt(world) is { } pin) StartWire(pin);
        else if (_wireStart is not null) PlaceWaypoint(world);
        else if (_selectedWire is { } shown && BendAt(shown, world) >= 0)
        {
            WireAt(world); // brings the routes up to date
            PressWire(shown, 0, world);
        }
        else if (NodeAt(world) is { } pushed && FaceAt(pushed, world) is { } face)
        {
            _drag = Drag.Control;
            PushFace(pushed, face);
        }
        else if (NodeAt(world) is { } node)
        {
            _selectedWire = null;
            _point = -1;
            _inspectedChip = null;
            if (_adding && _selected.Remove(node.Id)) return;
            if (!_adding && IsSecondPress(node))
            {
                if (node.Kind is NodeKind.Note or NodeKind.Constant or NodeKind.Label)
                {
                    _selected.Clear();
                    _selected.Add(node.Id);
                    AskWhatItSays(node);
                    return;
                }
                if (Project.IsMemory(node.Type))
                {
                    _selected.Clear();
                    _selected.Add(node.Id);
                    OpenPeek(node);
                    return;
                }
                if (node.Kind == NodeKind.Chip && !Project.IsStock(node.Type))
                {
                    OpenChip(node.Type);
                    return;
                }
            }
            if (!_selected.Contains(node.Id))
            {
                if (!_adding) _selected.Clear();
                _selected.Add(node.Id);
            }
            _pressedNode = node.Id;
            _carry = Vector2.Zero;
            _drag = Drag.Nodes;
        }
        else if (WireAt(world) is var (wire, after)) PressWire(wire, after, world);
        else
        {
            if (!_adding) ClearSelection();
            _drag = Drag.Box;
        }
    }

    private void AskWhatItSays(Node node)
    {
        if (node.Kind == NodeKind.Note) AskNote(node);
        else if (node.Kind == NodeKind.Constant) AskConstant(node);
        else if (node.Kind == NodeKind.Label) AskLabel(node);
    }

    private (int Node, long At, Vector2 Where) _nodePressed; // to notice a double click

    private bool IsSecondPress(Node node)
    {
        var now = Environment.TickCount64;
        var second = _nodePressed.Node == node.Id && now - _nodePressed.At < DoubleClickTime &&
                     Vector2.Distance(_nodePressed.Where, _pressedAt) <= DragThreshold;
        _nodePressed = second ? default : (node.Id, now, _pressedAt);
        return second;
    }

    public void MouseMove(Vector2 screen)
    {
        if (screen != _mouse) _restedSince = Environment.TickCount64;
        _mouse = screen;
        _moved |= Vector2.Distance(screen, _pressedAt) > DragThreshold;
        if (_drag == Drag.None || !_moved) return;
        if (_drag == Drag.Text)
        {
            if (_dialog is { } typing) typing.Field.MoveTo(CharacterAt(typing.Field, FieldRect(), screen.X), true);
            else if (_searching) _search.MoveTo(CharacterAt(_search, SearchRect(), screen.X), true);
            return;
        }

        var delta = screen - _lastMouse;
        _lastMouse = screen;
        if (_drag == Drag.Scrollbar) DragScrollbar(delta.Y);
        else if (_drag is Drag.Peek or Drag.PeekScroll) DragPeek(delta);
        else if (_drag == Drag.Pan) _pan += delta;
        else if (_drag == Drag.Bend && _selectedWire is { } wire)
        {
            DragBend(wire, Snap(ToWorld(screen)));
        }
        else if (_drag == Drag.Run && _selectedWire is { } moving) DragRun(moving, Snap(ToWorld(screen)));
        else if (_drag == Drag.Nodes && Canvas.Find(_pressedNode) is { } held)
        {
            // The part under the pointer steps from grid line to grid line, and the rest go with it.
            _carry += delta / _zoom;
            var move = _carry;
            if (SnapToGrid)
            {
                var pins = PinsOf(held);
                var pin = PinPosition(held, 0, pins.Inputs.Count == 0);
                move = Snap(pin + _carry) - pin;
            }
            if (move == Vector2.Zero) return;
            _carry -= move;

            MoveWires(move);
            foreach (var node in Canvas.Nodes.Where(n => _selected.Contains(n.Id)))
            {
                node.X += move.X;
                node.Y += move.Y;
            }
            Dirty = true;
            _chipChanged = true; // where the pins sit decides their order
        }
    }

    public void MouseUp(Vector2 screen, PointerButton button)
    {
        Release(screen, button);
        Commit();
    }

    private void Release(Vector2 screen, PointerButton button)
    {
        // Dragging an item out of the list places it where the button is released.
        if (button == PointerButton.Left && _drag == Drag.None && _placing is not null && _moved &&
            _dialog is null && IsOnCanvas(screen))
        {
            Place(_placing, ToWorld(screen), another: _adding);
            return;
        }
        if (button != _button || _drag == Drag.None) return;

        MouseMove(screen);
        var world = ToWorld(screen);
        var drag = _drag;
        _drag = Drag.None;

        switch (drag)
        {
            case Drag.Control:
                LetGo();
                break;
            case Drag.Pan when !_moved && button == PointerButton.Right:
                OpenCanvasMenu(screen, world);
                break;
            case Drag.Wire when _moved:
                ReleaseWire(world);
                break;
            case Drag.End when _moved:
                ReleaseEnd(world);
                break;
            case Drag.End: // only clicked: start a wire there, as on any other pin
                var clicked = _movingEnd!.Value;
                StartWire(clicked);
                _drag = Drag.None;
                _movingEnd = null;
                break;
            case Drag.Run or Drag.Bend when _moved && _selectedWire is { } wire:
                TidyWire(wire, drag == Drag.Run);
                break;
            case Drag.Nodes when !_moved && !_adding:
                if (_selected.Count > 1) // a click on one of several picks just that one
                {
                    _selected.Clear();
                    _selected.Add(_pressedNode);
                }
                if (Canvas.Find(_pressedNode) is { Kind: NodeKind.Input } input) Toggle(input, world);
                break;
            case Drag.Box:
                var from = Vector2.Min(ToWorld(_pressedAt), world);
                var to = Vector2.Max(ToWorld(_pressedAt), world);
                foreach (var node in Canvas.Nodes)
                {
                    var size = SizeOf(node);
                    var crossing = screen.X < _pressedAt.X;
                    var taken = crossing
                        ? node.X < to.X && node.X + size.X > from.X && node.Y < to.Y && node.Y + size.Y > from.Y
                        : node.X >= from.X && node.X + size.X <= to.X && node.Y >= from.Y && node.Y + size.Y <= to.Y;
                    if (_moved && taken)
                        _selected.Add(node.Id);
                }
                break;
        }
    }

    private void Toggle(Node input, Vector2 world)
    {
        if (input.ShowsHex)
        {
            PickDigit(input, world);
            return;
        }
        if (input.Width == 1)
        {
            if (input.IsClock) return;
            input.Value ^= 1;
        }
        else
        {
            var bit = Enumerable.Range(0, input.Width)
                .Where(i => BitPosition(input, i) is var at && Math.Abs(world.X - at.X) <= CellWidth / 2 &&
                    (BitRows(input) == 1 || Math.Abs(world.Y - at.Y) <= CellHeight / 2))
                .DefaultIfEmpty(-1).First();
            if (bit < 0) return;
            input.Value ^= 1UL << bit;
        }
        Dirty = true;
        SyncInputs();
    }

    public void Scroll(float amount)
    {
        if (_dialog is not null) return;
        _restedSince = Environment.TickCount64;
        _help = false;
        _menu = null;
        if (ShowingProjects)
        {
            _shelfScroll -= amount * 60; // kept in range by the layout
            return;
        }
        if (IsOnPeek(_mouse))
        {
            ScrollPeek(-(int)MathF.Round(amount * 3));
            return;
        }
        if (_mouse.X < PaletteWidth)
        {
            ScrollList(amount);
            return;
        }
        if (!IsOnCanvas(_mouse)) return;

        Zoom(_mouse, amount);
    }

    private void Zoom(Vector2 about, float steps)
    {
        var anchor = ToWorld(about);
        _zoom = Math.Clamp(_zoom * MathF.Pow(1.15f, steps), 0.2f, 4);
        _pan = about - anchor * _zoom;
    }

    // From the keyboard: about the pointer if it is over the circuit, otherwise about the middle.
    private void KeyZoom(int steps) => Zoom(IsOnCanvas(_mouse) ? _mouse : _viewport / 2, steps);

    // ---- keyboard: optional shortcuts for what the buttons do -----------------------------

    public void KeyDown(EditorKey key)
    {
        Handle(key);
        Commit();
    }

    private void Handle(EditorKey key)
    {
        if (_dialog is not null)
        {
            DialogKey(key);
            return;
        }
        if (_help)
        {
            _help = false;
            return;
        }
        if (_searching)
        {
            _message = "";
            SearchKey(key);
            return;
        }
        if (DigitNode is { } input)
        {
            DigitKey(input, key);
            return;
        }

        _message = "";
        _menu = null;
        if (ShowingProjects)
        {
            if (key == EditorKey.Escape) CloseProjects();
            return;
        }
        if (_drag is Drag.Nodes or Drag.Bend or Drag.Run or Drag.End or Drag.Wire or Drag.Box)
        {
            // The only thing to do half way through a drag is to call it off.
            if (key == EditorKey.Escape) CancelDrag();
            return;
        }
        if (key == EditorKey.Projects)
        {
            ShowProjects();
            return;
        }
        if (key == EditorKey.Assembler)
        {
            if (!ShowingProjects && _dialog is null) OpenAssembler();
            return;
        }
        if (key == EditorKey.Help)
        {
            _help = true;
            return;
        }
        if (key is EditorKey.ZoomIn or EditorKey.ZoomOut)
        {
            KeyZoom(key == EditorKey.ZoomIn ? 1 : -1);
            return;
        }
        var single = _selected.Count == 1 ? Canvas.Find(_selected.First()) : null;
        switch (key)
        {
            case EditorKey.Escape when _placing is not null || _wireStart is not null ||
                                       _selected.Count > 0 || _selectedWire is not null || _inspectedChip is not null:
                // One thing at a time: what is in hand first, then what is selected.
                if (_placing is null && _wireStart is null) ClearSelection();
                _placing = null;
                DropWire();
                break;
            case EditorKey.Escape when Peeked is not null:
                _peeking = false;
                break;
            case EditorKey.Escape when Project.Editing is not null:
                CancelChip();
                break;
            case EditorKey.Backspace when _wireStart is not null:
                if (_waypoints.Count > 0) _waypoints.RemoveAt(_waypoints.Count - 1);
                else DropWire();
                break;
            case EditorKey.Delete or EditorKey.Backspace when _selectedWire?.Bends is { } bends && _point >= 0 && _point < bends.Count:
                RemoveBend(_selectedWire, _point);
                break;
            case EditorKey.Find:
                Find();
                break;
            case EditorKey.Focus:
                ZoomToSelection();
                break;
            // The arrows steer a game pad if there is one.
            case EditorKey.Left or EditorKey.Right or EditorKey.Up or EditorKey.Down when Canvas.Nodes.All(n => n.Kind != NodeKind.Pad):
                Nudge(key switch
                {
                    EditorKey.Left => new Vector2(-1, 0),
                    EditorKey.Right => new Vector2(1, 0),
                    EditorKey.Up => new Vector2(0, -1),
                    _ => new Vector2(0, 1),
                });
                break;
            case EditorKey.SelectAll:
                ClearSelection();
                DropWire();
                _selected.UnionWith(Canvas.Nodes.Select(n => n.Id));
                break;
            case EditorKey.Delete or EditorKey.Backspace when _inspectedChip is not null:
                AskDeleteChip(_inspectedChip);
                break;
            case EditorKey.Delete or EditorKey.Backspace:
                DeleteSelection();
                break;
            case EditorKey.Space:
                _runner.Paused = !_runner.Paused;
                break;
            case EditorKey.Step:
                StepOnce();
                break;
            case EditorKey.Clock when single is { Kind: NodeKind.Input, Width: 1 }:
                ToggleClock(single);
                break;
            case EditorKey.Width when single is not null && WidthsFor(single).Any():
                var widths = WidthsFor(single).ToArray();
                var bits = Project.IsMemory(single.Type) ? Project.SizeOfMemory(single).Width : single.Width;
                SetWidth(single, widths.SkipWhile(w => w != bits).Skip(1).DefaultIfEmpty(widths[0]).First());
                break;
            case EditorKey.Rename when _inspectedChip is not null:
                AskRenameChip(_inspectedChip);
                break;
            case EditorKey.Rename when single is { Kind: NodeKind.Input or NodeKind.Output }:
                AskRenamePin(single);
                break;
            case EditorKey.Rename when single is { Kind: NodeKind.Note or NodeKind.Constant or NodeKind.Label }:
                AskWhatItSays(single);
                break;
            case EditorKey.EditChip when _inspectedChip is not null:
                OpenChip(_inspectedChip);
                break;
            case EditorKey.EditChip when single is { Kind: NodeKind.Chip }:
                OpenChip(single.Type);
                break;
            case EditorKey.SaveChip when Project.Editing is not null:
                SaveChip();
                break;
            case EditorKey.SaveChip:
                AskSaveAsChip();
                break;
            case EditorKey.Faster:
                Faster();
                break;
            case EditorKey.Slower:
                Slower();
                break;
            case EditorKey.Memory:
                TogglePeek(single);
                break;
            case EditorKey.ToggleGrid:
                ShowGrid = !ShowGrid;
                break;
            case EditorKey.ToggleOrtho:
                Ortho = !Ortho;
                break;
            case EditorKey.ToggleSnap:
                SnapToGrid = !SnapToGrid;
                break;
            case EditorKey.Home:
                ZoomToFit();
                break;
            case EditorKey.Undo:
                Undo();
                break;
            case EditorKey.Redo:
                Redo();
                break;
            case EditorKey.Copy:
                Copy();
                break;
            case EditorKey.Cut:
                Cut();
                break;
            case EditorKey.Paste:
                Paste(IsOnCanvas(_mouse) ? ToWorld(_mouse) : null);
                break;
            case EditorKey.Duplicate:
                Duplicate();
                break;
        }
    }

    private void StepOnce()
    {
        _runner.Paused = true;
        _runner.StepOnce();
    }

    private void Faster() => _runner.ClockHalfPeriod = Math.Max(1, _runner.ClockHalfPeriod / 2);
    private void Slower() => _runner.ClockHalfPeriod = Math.Min(4000, _runner.ClockHalfPeriod * 2);
}
