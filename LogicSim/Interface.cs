using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

/// <summary>
/// The toolbar, part list, properties panel, menus and dialogs. <see cref="Arrange"/> works out
/// where everything is from the current state, and both drawing and clicking use its answer.
/// </summary>
public sealed partial class Editor
{
    internal const float ToolbarHeight = 58;
    private const float PaletteWidth = 180;
    private const float InspectorWidth = 230;
    internal const float StatusHeight = 28;
    private const float ItemHeight = 27;
    private const float MenuWidth = 216;

    private enum Style { Button, Primary, Danger, ListItem, Swatch }

    private sealed record Command(string Id, string Text, Action Run)
    {
        public Style Style { get; init; }
        public bool Active { get; init; }
        public bool Dimmed { get; init; }
        public SKColor Tint { get; init; }
        public string? Gate { get; init; } // drawn as this gate's symbol instead of in words
    }

    /// <summary>Commands shown side by side, under an optional heading.</summary>
    private sealed record Row(string? Heading, params Command[] Commands);

    private sealed record Widget(Command Command, SKRect Rect);
    private sealed record Label(string Text, Vector2 At, SKColor Color, bool Small = false, bool Centered = false,
        bool Mono = false, bool Bold = false);

    private sealed class Layout
    {
        public List<SKRect> Panels { get; } = [];
        public List<Widget> Widgets { get; } = [];
        public List<Label> Labels { get; } = [];
        public List<SKRect> Headers { get; } = [];
        public List<float> Separators { get; } = [];
        public List<(string Icon, Vector2 At)> Icons { get; } = [];
        public Scrollbar? Scrollbar { get; set; }
    }

    /// <summary>Of the part list, when it is too long to show whole. <see cref="Max"/> is how far it goes.</summary>
    private sealed record Scrollbar(SKRect Track, SKRect Thumb, float Max);

    private sealed record Menu(Vector2 At, string Title, IReadOnlyList<Row> Rows);

    private sealed class Dialog
    {
        public required string Title { get; init; }
        public required string ConfirmText { get; init; }
        public required Func<string, string?> Submit { get; init; } // returns what is wrong, or null
        public bool HasText { get; init; }
        public TextField Field { get; } = new();
        public int Limit { get => Field.Limit; init => Field.Limit = value; }
        public string Text { get => Field.Text; init => Field.Text = value; }
        public string Placeholder { get; init; } = "Type a name";
        public string Error { get; set; } = "";
    }

    private Menu? _menu;
    private Dialog? _dialog;
    private float _listScroll;
    private readonly HashSet<string> _openGroups = [];
    private Vector2 _viewport = new(1280, 800);

    public void Resize(float width, float height) => _viewport = new Vector2(width, height);

    /// <summary>Middle of a button or list entry, by id; used to drive the UI in tests.</summary>
    public Vector2 ButtonPosition(string id)
    {
        var rect = Arrange().Widgets.FirstOrDefault(w => w.Command.Id == id)?.Rect
                   ?? throw new InvalidOperationException($"No button '{id}' on screen.");
        return new Vector2(rect.MidX, rect.MidY);
    }

    public bool HasButton(string id) => Arrange().Widgets.Any(w => w.Command.Id == id);

    public Vector2 PalettePosition(string item) => ButtonPosition("list." + item);

    private bool IsOnCanvas(Vector2 screen) =>
        screen.X >= PaletteWidth && screen.X < _viewport.X - InspectorWidth &&
        screen.Y >= ToolbarHeight && screen.Y < _viewport.Y - StatusHeight && !IsOnPeek(screen);

    // ---- input ----------------------------------------------------------------------------

    /// <summary>Returns true if the click was for the interface and not for the canvas.</summary>
    private bool InterfaceMouseDown(Vector2 screen, PointerButton button)
    {
        var layout = Arrange();
        var hit = layout.Widgets.LastOrDefault(w => w.Rect.Contains(screen.X, screen.Y));

        if (_dialog is not null)
        {
            if (button == PointerButton.Left && hit?.Command.Id.StartsWith("dialog.") == true) hit.Command.Run();
            else if (button == PointerButton.Left && _dialog.HasText && FieldRect().Contains(screen.X, screen.Y))
                PressField(_dialog.Field, FieldRect(), screen.X);
            return true;
        }
        if (_menu is not null)
        {
            var inside = hit?.Command.Id.StartsWith("menu.") == true;
            var onMenu = layout.Panels[^1].Contains(screen.X, screen.Y);
            if (inside && button == PointerButton.Left)
            {
                _menu = null;
                hit!.Command.Run();
                return true;
            }
            if (onMenu) return true;
            _menu = null;
            if (button == PointerButton.Left) return true; // the click that closes a menu does nothing else
        }

        _searching = false; // whatever is pressed takes the keyboard from the search box
        if (button == PointerButton.Left && hit is null && SearchRect().Contains(screen.X, screen.Y))
        {
            Find();
            PressField(_search, SearchRect(), screen.X);
            return true;
        }
        if (button == PointerButton.Left && layout.Scrollbar is { } bar && bar.Track.Contains(screen.X, screen.Y))
        {
            // A click beside the thumb brings it there; either way it can then be dragged.
            if (!bar.Thumb.Contains(screen.X, screen.Y)) DragScrollbar(screen.Y - bar.Thumb.MidY);
            _drag = Drag.Scrollbar;
            return true;
        }
        if (hit is null && button == PointerButton.Left && PressPeek(screen)) return true;
        if (hit is null) return !IsOnCanvas(screen);

        var id = hit.Command.Id;
        if (id.StartsWith("list."))
        {
            var item = id["list.".Length..];
            if (button == PointerButton.Left) hit.Command.Run();
            else if (button == PointerButton.Right) OpenListMenu(screen, item);
        }
        else if (button == PointerButton.Left)
        {
            _placing = null;
            hit.Command.Run();
        }
        return true;
    }

    private void OpenListMenu(Vector2 at, string item)
    {
        if (!IsChip(item) || Project.IsStock(item)) return;
        ClearSelection();
        _placing = null;
        _inspectedChip = item;
        _menu = new Menu(at, item, ChipRows(item));
    }

    private void OpenCanvasMenu(Vector2 at, Vector2 world)
    {
        if (_placing is not null || _wireStart is not null) // right-click gives up what is in hand
        {
            _placing = null;
            DropWire();
            return;
        }

        var bent = _selectedWire is { } shown && BendAt(shown, world) >= 0 ? shown
            : NodeAt(world) is null ? Canvas.Wires.Find(w => BendAt(w, world) >= 0)
            : null;

        // Pins first: they sit on the edge of their node, and a wired input pin means its wire.
        if (PinAt(world) is { IsOutput: false } pin && WireInto(pin.Node, pin.Pin) is { } into) SelectWire(into);
        else if (bent is not null) SelectWire(bent);
        else if (NodeAt(world) is { } node)
        {
            if (!_selected.Contains(node.Id))
            {
                ClearSelection();
                _selected.Add(node.Id);
            }
            _inspectedChip = null;
            _selectedWire = null;
        }
        else
        {
            ClearSelection();
            _selectedWire = WireAt(world)?.Wire;
        }

        var (title, rows) = Properties();
        if (rows.Count == 0)
        {
            title = "Canvas";
            rows =
            [
                new Row(null, new Command("find", "Find a part…", Find)),
                new Row(null, new Command("note", "Write a note", () => Place("@note", world))),
                new Row(null, new Command("view", "Zoom to fit", ZoomToFit)),
                Project.Editing is null
                    ? new Row(null, new Command("chip", "Save as new chip…", AskSaveAsChip))
                    : new Row(null, new Command("chip.save", "Save chip", SaveChip)),
            ];
            if (_clipboard is not null) rows = [new Row(null, new Command("paste", "Paste", () => Paste(world))), .. rows];
        }
        if (_selectedWire is { } wire)
            rows = BendAt(wire, world) is var bend and >= 0
                ? [new Row(null, new Command("unbend", "Remove point", () => RemoveBend(wire, bend))), .. rows]
                : [new Row(null, new Command("bend", "Add point", () => AddBend(wire, world))), .. rows];
        _menu = new Menu(at, title, rows);
    }

    private void ScrollList(float amount) => ScrollListTo(_listScroll - amount * ItemHeight);

    private void ScrollListTo(float position) =>
        _listScroll = Math.Clamp(position, 0, Arrange().Scrollbar?.Max ?? 0);

    // The thumb covers its track while the list covers all of its length.
    private void DragScrollbar(float distance)
    {
        if (Arrange().Scrollbar is not { } bar) return;
        var room = bar.Track.Height - bar.Thumb.Height;
        if (room > 0) ScrollListTo(_listScroll + distance * bar.Max / room);
    }

    public void TextInput(char character)
    {
        if (_dialog is { HasText: true } dialog && !char.IsControl(character))
        {
            dialog.Field.Insert(character.ToString());
            dialog.Error = "";
        }
        else if (_searching && !char.IsControl(character))
        {
            _search.Insert(character.ToString());
            _listScroll = 0;
        }
        else if (DigitNode is { } input) TypeDigit(input, character);
        else if (IsTyping && !char.IsControl(character)) Type(character);
    }

    private void DialogKey(EditorKey key)
    {
        var dialog = _dialog!;
        if (key == EditorKey.Escape) _dialog = null;
        else if (key is EditorKey.Enter or EditorKey.SaveChip) Accept();
        else if (dialog.HasText)
        {
            var before = dialog.Text;
            EditText(dialog.Field, key);
            if (dialog.Text != before) dialog.Error = "";
        }
    }

    private void Ask(string title, string text, string confirm, Func<string, string?> submit) =>
        _dialog = new Dialog { Title = title, Text = text, ConfirmText = confirm, Submit = submit, HasText = true };

    private void AskNumber(string title, string text, string confirm, Func<string, string?> submit) =>
        _dialog = new Dialog { Title = title, Limit = NumberLimit, Text = text, ConfirmText = confirm, Submit = submit, HasText = true };

    private void Confirm(string title, string confirm, Action run) =>
        _dialog = new Dialog { Title = title, ConfirmText = confirm, Submit = _ => { run(); return null; } };

    private void Accept()
    {
        var dialog = _dialog!;
        if (dialog.Submit(dialog.Text.Trim()) is { } problem) dialog.Error = problem;
        else _dialog = null;
    }

    // ---- properties of what is selected ---------------------------------------------------

    private IReadOnlyList<Row> ChipRows(string chip)
    {
        var rows = new List<Row>
        {
            new(null, new Command("edit", "Edit chip", () => OpenChip(chip)) { Style = Style.Primary, Dimmed = Project.Editing is not null }),
            new(null, new Command("renamechip", "Rename…", () => AskRenameChip(chip))),
        };
        var current = (int)((uint)Project.ColorOf(chip) % ChipColors.Length);
        rows.AddRange(Enumerable.Range(0, ChipColors.Length).Chunk(4).Select((colors, line) =>
            new Row(line == 0 ? "Color" : null, colors.Select(i => new Command($"color.{i}", "", () =>
            {
                Project.SetColor(chip, i);
                Dirty = true;
            }) { Style = Style.Swatch, Tint = ChipColors[i], Active = i == current }).ToArray())));
        rows.Add(new Row(null, new Command("deletechip", "Delete chip…", () => AskDeleteChip(chip))
        {
            Style = Style.Danger,
            Dimmed = Project.CheckDelete(chip) is not null,
        }));
        return rows;
    }

    private (string Title, IReadOnlyList<Row> Rows) Properties()
    {
        if (_inspectedChip is { } picked) return (picked, ChipRows(picked));

        if (_selectedWire is { } wire)
        {
            var width = WidthOf(wire);
            var delete = new Row(null, new Command("delete", "Delete wire", DeleteSelection) { Style = Style.Danger });
            List<Row> wireRows =
            [
                new("Color", new Command("wirecolor.auto", "Auto", () => ColorSignal(wire, null)) { Active = wire.Color is null }),
                .. Enumerable.Range(0, ChipColors.Length).Chunk(4).Select(colors =>
                    new Row(null, colors.Select(i => new Command($"wirecolor.{i}", "", () => ColorSignal(wire, i))
                        { Style = Style.Swatch, Tint = ChipColors[i], Active = wire.Color == i }).ToArray())),
            ];
            if (wire.Bends is not null)
                wireRows.Add(new Row(null, new Command("straighten", "Route automatically", () => Straighten(wire))));
            wireRows.Add(delete);
            return (width == 1 ? "Wire" : $"{width}-bit bus", wireRows);
        }

        Row copying = new(null, new Command("duplicate", "Duplicate", Duplicate), new Command("copy", "Copy", Copy));
        if (_selected.Count > 1)
            return ($"{_selected.Count} parts",
                [
                    new Row("Line up", new Command("align.row", "", AlignRow), new Command("align.column", "", AlignColumn)),
                    new Row("Even gaps", new Command("spread.across", "", () => Spread(true)) { Dimmed = _selected.Count < 3 },
                        new Command("spread.down", "", () => Spread(false)) { Dimmed = _selected.Count < 3 }),
                    copying, new Row(null, new Command("delete", "Delete all", DeleteSelection) { Style = Style.Danger }),
                ]);

        if (_selected.Count == 0 || Canvas.Find(_selected.First()) is not { } node) return ("", []);

        var rows = new List<Row>();
        if (node.Kind is NodeKind.Input or NodeKind.Output)
            rows.Add(new Row(null, new Command("rename", "Rename…", () => AskRenamePin(node))));
        if (node.Kind == NodeKind.Note)
        {
            rows.Add(new Row(null, new Command("note.edit", "Write…", () => AskNote(node)) { Style = Style.Primary }));
            rows.Add(new Row("Color", Enumerable.Range(0, NoteColors.Length).Select(i => new Command($"note.{i}", "", () =>
            {
                node.Color = i;
                Dirty = true;
            }) { Style = Style.Swatch, Tint = NoteColors[i], Active = i == node.Color }).ToArray()));
        }
        if (node.Kind == NodeKind.Constant)
            rows.Add(node.Width == 1
                ? new Row("Always", new Command("always.0", "0", () => SetConstant(node, 0)) { Active = node.Value == 0 },
                    new Command("always.1", "1", () => SetConstant(node, 1)) { Active = node.Value == 1 })
                : new Row("Always", new Command("constant", (node.Width > 32 ? "" : $"{node.Value}  ") + $"0x{node.Value.ToString($"X{node.Width / 4}")}", () => AskConstant(node)) { Style = Style.Primary }));
        if (node.Kind == NodeKind.Label) rows.AddRange(LabelRows(node));
        if (node.Kind == NodeKind.Chip && Swappable.Contains(node.Type))
            rows.AddRange(Swappable.Chunk(3).Select((gates, line) => new Row(line == 0 ? "Which gate" : null, gates.Select(g =>
                new Command($"gate.{Project.TitleOf(g)}", "", () => SwapGate(node, g)) { Gate = g, Active = g == node.Type }).ToArray())));
        if (WidthsFor(node).Any())
        {
            var memory = Project.IsMemory(node.Type);
            var width = memory ? Project.SizeOfMemory(node).Width : node.Width;
            rows.Add(new Row(memory ? "Bits at each address" : "Bits", WidthsFor(node).Select(w =>
                new Command($"width.{w}", w.ToString(), () => SetWidth(node, w)) { Active = w == width }).ToArray()));
            if (memory)
                rows.Add(new Row("Addresses", Memory.AddressSizes.Select(a =>
                    new Command($"address.{a}", $"{1 << a:N0}", () => SetAddresses(node, a)) { Active = a == Project.SizeOfMemory(node).Address }).ToArray()));
        }
        if (node.Kind is NodeKind.Input or NodeKind.Output && node.Width > 1)
            rows.Add(new Row("Show as", new Command("hex", "Hex", () => SetHex(node, true)) { Active = node.ShowsHex },
                new Command("bits", "Bits", () => SetHex(node, false)) { Active = !node.ShowsHex }));
        if (node.Kind == NodeKind.Input && node.Width > 1)
            rows.Add(new Row(null, new Command("value", "Type a value…", () => AskValue(node))));
        if (MemoriesIn(node).Any())
            rows.Add(new Row(null, new Command("peek", "Look at memory", () => OpenPeek(node))));
        if (node.Kind is NodeKind.Split or NodeKind.Merge && node.Width > 4)
            rows.Add(new Row("Bits on each small pin", Node.Widths.Where(w => w < node.Width).Select(w =>
                new Command($"group.{w}", w.ToString(), () => SetGroup(node, w)) { Active = w == node.Leg }).ToArray()));
        if (node is { Kind: NodeKind.Input, Width: 1 })
            rows.Add(new Row("Driven by",
                new Command("manual", "Click", () => { if (node.IsClock) ToggleClock(node); }) { Active = !node.IsClock },
                new Command("clock", "Clock", () => { if (!node.IsClock) ToggleClock(node); }) { Active = node.IsClock }));
        if (node.Kind == NodeKind.Input)
        {
            var zero = new Command("unwired.zero", "0", () => SetDefault(node, null, false))
                { Active = node.Default is null && !node.DefaultClock };
            Command[] choices = node.Width == 1
                ?
                [
                    zero,
                    new Command("unwired.one", "1", () => SetDefault(node, 1, false)) { Active = node.Default == 1 },
                    new Command("unwired.clock", "Clock", () => SetDefault(node, null, true)) { Active = node.DefaultClock },
                ]
                :
                [
                    zero,
                    new Command("unwired.value", node.Default is { } set ? $"{set}" : "Other…", () => AskDefault(node))
                        { Active = node.Default is not null },
                ];
            rows.Add(new Row("In a chip, if unwired", choices));
        }
        if (node is { Kind: NodeKind.Chip, Type: Project.RomName })
        {
            rows.Add(new Row("Contents", new Command("rom.write", "Write a program", OpenAssembler) { Style = Style.Primary }));
            rows.Add(new Row(null,
                new Command("rom.paste", "Paste hex", () => PasteRom(node)),
                new Command("rom.copy", "Copy hex", () => CopyRom(node)) { Dimmed = node.Data is null }));
            rows.Add(new Row(null, new Command("rom.clear", "Clear", () => Fill(node, [])) { Dimmed = node.Data is null }));
        }
        if (node.Kind == NodeKind.Number)
            rows.Add(new Row("Show as",
                new Command("hex", "Hex", () => SetDecimal(node, false)) { Active = !node.ShowDecimal },
                new Command("decimal", "Decimal", () => SetDecimal(node, true)) { Active = node.ShowDecimal }));
        if (IsLcd(node.Kind))
        {
            var sizes = node.Kind != NodeKind.TextLcd
                ? PixelLcd.Sizes.Select(s => $"{s.Width}×{s.Height}")
                : TextLcd.Sizes.Select(s => $"{s.Columns}×{s.Rows}");
            rows.AddRange(sizes.Select((name, i) =>
                    new Command($"size.{i}", name, () => SetSize(node, i)) { Active = i == node.Size })
                .Chunk(3).Select((line, n) => new Row(n == 0 ? "Size" : null, line)));
            if (node.Kind != NodeKind.RgbLcd) rows.Add(new Row("Screen", Enumerable.Range(0, LcdColors.Length).Select(i => new Command($"lcd.{i}", "", () =>
            {
                node.Color = i;
                Dirty = true;
            }) { Style = Style.Swatch, Tint = LcdColors[i].Glass, Active = i == node.Color }).ToArray()));
        }
        if (node.Kind == NodeKind.Led)
            rows.AddRange(Enumerable.Range(0, LedColors.Length).Chunk(3).Select((colors, line) =>
                new Row(line == 0 ? "Color" : null, colors.Select(i => new Command($"led.{i}", "", () =>
                {
                    node.Color = i;
                    Dirty = true;
                }) { Style = Style.Swatch, Tint = LedColors[i], Active = i == node.Color }).ToArray())));
        if (IsCustomChip(node) && !Project.IsStock(node.Type))
            rows.AddRange(ChipRows(node.Type).Where(r => r.Commands[0].Id != "deletechip"));

        rows.Add(copying);
        rows.Add(new Row(null, new Command("delete", "Remove from canvas", DeleteSelection) { Style = Style.Danger }));
        return (node.Kind is NodeKind.Input or NodeKind.Output ? $"{TitleOf(node)} {node.Label}" : TitleOf(node), rows);
    }

    private static string TitleOf(Node node) => node.Kind switch
    {
        NodeKind.Input => "Input",
        NodeKind.Output => "Output",
        NodeKind.Split => "Split bus",
        NodeKind.Merge => "Merge bus",
        NodeKind.Chip => Project.TitleOf(node.Type),
        _ => DeviceItems.First(d => d.Kind == node.Kind).Name,
    };

    // Every wire from the same pin carries the same signal, and they overlap, so they change together.
    private void ColorSignal(Wire wire, int? color)
    {
        foreach (var other in Canvas.Wires.Where(w => w.From == wire.From && w.FromPin == wire.FromPin))
            other.Color = color;
        WireMoved();
    }

    private void SetDecimal(Node node, bool decimalDigits)
    {
        node.ShowDecimal = decimalDigits;
        Dirty = true;
    }

    private static bool IsLcd(NodeKind kind) => kind is NodeKind.Lcd or NodeKind.TextLcd or NodeKind.RgbLcd;

    private static bool HasDots(NodeKind kind) => IsLcd(kind) || kind is NodeKind.Matrix or NodeKind.Screen;

    private static bool IsControl(NodeKind kind) => kind is >= NodeKind.Pad and <= NodeKind.NumberPad;

    /// <summary>How to use the selected device.</summary>
    private string[] Notes() =>
        _selectedWire is not null ?
            ["Drag a line to move it.", "Double-click to add a point", "or remove one.", "Drag a square end to another", "pin to reconnect it."] :
        _selected.Count == 1 && Canvas.Find(_selected.First()) is { } node ? NotesFor(node) : [];

    private string[] Lines(string text) => [.. Wrapped(text, InspectorWidth - 30, _small)];

    /// <summary>What the parts of a computer do, and what their less obvious pins are for.</summary>
    private static string? DescribeStock(string chip) => Project.TitleOf(chip) == chip ? null : chip switch
    {
        Project.RegisterName => "Remembers a value. When the clock rises while write is 1, it takes what is on data. " +
                                "reset empties it at once. Left unwired, write is 1 and clk is the main clock.",
        Project.CounterName => "Counts up by one each time the clock rises. load takes data instead, as a jump does; while enable is 0 it stands still. " +
                               "reset starts over at once. carry is 1 at the highest number.",
        Project.ShifterName => "Moves the bits of data by amount places: to the left, which doubles each time, or to the right while right is 1. " +
                               "Zeros move in. Left unwired, amount is 1.",
        _ when Project.WideMuxNames.Contains(chip) => "out is the input whose number is on the S pins. S0 is the lowest bit.",
        _ when Project.EnabledDecoderNames.Contains(chip) => "Raises the one output numbered by the inputs, a0 being the lowest bit. " +
            "While enable is 0 all are off. A signal on enable comes out at the chosen output.",
        _ when Project.EncoderNames.Contains(chip) => "The number of the input that is on, a0 being the lowest bit. If several are, the highest counts. " +
            "valid is 0 while none is.",
        _ => null,
    };

    private string[] NotesFor(Node node) => node.Kind switch
    {
        NodeKind.Led => ["Lights up while its input is on."],
        NodeKind.Number => ["Shows what is on a bus as", "a number, hex or decimal."],
        NodeKind.Note => ["Only writing. It does nothing", "to the circuit."],
        NodeKind.Constant => Lines("Always gives the same value. Double-click it to choose which."),
        NodeKind.Label when Canvas.Find(node.Id) is null =>
            Lines("Joins without a wire: labels with the same name carry the same signal. Wire it into one, and take it out of any other."),
        NodeKind.Label => Lines(AboutLabel(node)),
        NodeKind.Split or NodeKind.Merge when node.Id >= 0 => Lines("The lowest bits are at the top."),
        NodeKind.Chip when node.Type == Chip.Nand.Name || Project.IsGate(node.Type) =>
            Lines(DescribeGate(Project.TitleOf(node.Type)) + (node.Width == 1 ? "" : $" Each of the {node.Width} bits is worked out by itself.")),
        NodeKind.Chip when DescribeStock(node.Type) is { } text => Lines(text),
        NodeKind.Segments => ["One pin per segment:", "a is the top, then clockwise,", "g is the middle bar."],
        NodeKind.Matrix => ["Each pin lights one row.", "Bit 0 is the leftmost dot."],
        NodeKind.Screen => ["Set x, y and pixel, then", "raise write. The dot stays.", "Raise clear to wipe it."],
        NodeKind.Lcd => ["Set x, y and pixel, then", "raise write. The dot stays.", "Raise clear to wipe it.", "x 0 is left, y 0 is top."],
        NodeKind.RgbLcd => ["Set x, y and a color (r, g,", "b from 0 to 255), then raise", "write. Raise clear to wipe.", "x 0 is left, y 0 is top."],
        NodeKind.TextLcd => ["Put an ASCII code on data,", "then raise write. Raise", "clear to wipe. A Keyboard's", "key and down fit data", "and write."],
        NodeKind.Chip when node.Type == Project.RomName => RomNotes(node),
        NodeKind.Chip when node.Type == Project.RamName =>
            Lines("While write is 1, data is stored at address. out shows what is there. Editing the circuit empties it."),
        NodeKind.Chip when Project.IsMath(node.Type) => node.Type switch
        {
            "MUX" => ["out is I0 while S is 0,", "and I1 while S is 1."],
            "ADD" => ["carry goes high when the sum", "does not fit."],
            "SUBTRACT" => ["borrow goes high when b is", "bigger, and diff wraps."],
            "MULTIPLY" => ["low and high are the two", "halves of the product."],
            "DIVIDE" => ["Whole numbers only. When b", "is 0, every quotient bit", "is high."],
            _ => ["Compares unsigned numbers."],
        },
        NodeKind.Chip when Project.IsStock(node.Type) && node.Type != Chip.Nand.Name && !Project.IsGate(node.Type) =>
            node.Type.EndsWith("7-SEG")
                ? ["Shows a hex digit on a", "7-segment display.", "d0 is the lowest bit."]
                : ["Raises the one output", "numbered by the inputs.", "a0 is the lowest bit."],
        NodeKind.Pad => ["Arrow keys steer, Z is A,", "X is B. A controller works", "too, or click the buttons."],
        NodeKind.Keyboard => ["Type while it is selected;", "Esc to stop. key holds the", "ASCII code of the last one,", "down is high while held."],
        NodeKind.Switch => ["Click the lever to flip it.", "It stays where you leave it."],
        NodeKind.Button => ["High while you hold the", "red button down."],
        NodeKind.NumberPad => ["Click, or use the number", "keys. digit holds the last", "one, down is high while", "it is held."],
        NodeKind.Buzzer => ["Beeps while on is high.", "note picks the pitch,", "in semitones above middle C."],
        _ => [],
    };

    // Ids say where a command is shown, so the panel and an open menu can be told apart.
    private static Command At(string area, Command command) => command with { Id = $"{area}.{command.Id}" };

    // ---- layout ---------------------------------------------------------------------------

    private Layout Arrange()
    {
        var layout = new Layout();
        if (ShowingProjects)
        {
            ArrangeProjects(layout);
            if (_menu is not null) ArrangeMenu(layout, _menu);
            if (_dialog is not null) ArrangeDialog(layout, _dialog);
            return layout;
        }
        ArrangeList(layout);
        ArrangeInspector(layout);
        if (ShowsStarter) ArrangeStarter(layout);
        ArrangePeek(layout);
        ArrangeToolbar(layout);
        ArrangeStatus(layout);
        if (_menu is not null) ArrangeMenu(layout, _menu);
        if (_dialog is not null) ArrangeDialog(layout, _dialog);
        return layout;
    }

    private void ArrangeToolbar(Layout layout)
    {
        layout.Panels.Add(new SKRect(0, 0, _viewport.X, ToolbarHeight));
        var x = 8f;
        var groupStart = x;
        void Button(string id, string text, float width, Action run, Style style = Style.Button, bool active = false, bool dimmed = false)
        {
            layout.Widgets.Add(new Widget(new Command("tool." + id, text, run) { Style = style, Active = active, Dimmed = dimmed },
                SKRect.Create(x, 6, width, 28)));
            x += width + 3;
        }
        // Tools sit in named groups, divided by a rule.
        void Group(string name)
        {
            layout.Labels.Add(new Label(name, new Vector2((groupStart + x - 3) / 2, ToolbarHeight - 7), Muted, Centered: true, Bold: true));
            layout.Separators.Add(x + 5);
            x += 14;
            groupStart = x;
        }

        var narrow = _viewport.X < 1230; // no room for every word; the icons and tips still tell
        if (Shelf is not null) Button("projects", "Projects", 98, ShowProjects);
        Button("save", Dirty ? "Save •" : "Save", 80, () => SaveRequested?.Invoke());
        Group("FILE");
        Button("undo", narrow ? "" : "Undo", narrow ? 32 : 72, Undo, dimmed: !CanUndo);
        Button("redo", narrow ? "" : "Redo", narrow ? 32 : 72, Redo, dimmed: !CanRedo);
        Group("EDIT");
        Button("view", narrow ? "" : "Zoom fit", narrow ? 32 : 94, ZoomToFit);
        Button("memory", "Memory", 92, () => TogglePeek(), active: Peeked is not null, dimmed: _session.Program.Memories.Count == 0);
        Group("VIEW");

        Button("pause", _runner.Paused ? "Run" : "Pause", 76, () => _runner.Paused = !_runner.Paused, active: _runner.Paused);
        Button("step", "Step", 68, StepOnce);
        x += 8;
        Button("slower", "−", 28, Slower);
        var hertz = _runner.TicksPerSecond / (2.0 * _runner.ClockHalfPeriod);
        layout.Labels.Add(new Label($"{hertz:0.###} Hz", new Vector2(x + 31, 25), Text, Centered: true));
        x += 65;
        Button("faster", "+", 28, Faster);
        x += 8;
        Button("mute", "", 32, () => SoundOff = !SoundOff, active: SoundOff);
        Group("SIMULATE");
        Button("assembler", "Assembler", 100, OpenAssembler);
        Group("PROGRAM");

        if (Project.Editing is not null)
        {
            x = _viewport.X - 8 - 110 - 3 - 90;
            Button("chip.save", "Save chip", 110, SaveChip, Style.Primary);
            Button("chip.cancel", "Cancel", 90, CancelChip);
        }
        else
        {
            x = _viewport.X - 8 - 176;
            Button("chip", "Save as new chip…", 176, AskSaveAsChip, Style.Primary);
        }
    }

    private void ArrangeList(Layout layout)
    {
        var bottom = _viewport.Y - StatusHeight;
        layout.Panels.Add(new SKRect(0, ToolbarHeight, PaletteWidth, bottom));
        const float header = 24;
        layout.Headers.Add(new SKRect(0, ToolbarHeight, PaletteWidth, ToolbarHeight + header));
        layout.Icons.Add(("library", new Vector2(18, ToolbarHeight + 12)));
        layout.Labels.Add(new Label("PARTS LIBRARY", new Vector2(32, ToolbarHeight + 16), Text, Bold: true));
        var top = ToolbarHeight + header + SearchHeight;
        var y = top + 2 - _listScroll;

        void Heading(string text)
        {
            if (y + 6 > top && y + 16 < bottom)
                layout.Labels.Add(new Label(text, new Vector2(12, y + 16), Muted, Small: true));
            y += 21;
        }

        void Item(string item, string text)
        {
            var rect = SKRect.Create(8, y, PaletteWidth - 16, ItemHeight - 2);
            if (rect.Top >= top && rect.Bottom <= bottom)
                layout.Widgets.Add(new Widget(new Command("list." + item, text, () => PickFromList(item))
                {
                    Style = Style.ListItem,
                    Active = item == _placing || item == _inspectedChip || item == Project.Editing,
                    Dimmed = !CanPlace(item),
                }, rect));
            y += ItemHeight;
        }

        // Folded away until asked for, so that the list still fits and your own chips stay in view.
        void Group(string id, string text, IEnumerable<(string Item, string Name)> items)
        {
            var open = _openGroups.Contains(id);
            var rect = SKRect.Create(8, y, PaletteWidth - 16, ItemHeight - 2);
            if (rect.Top >= top && rect.Bottom <= bottom)
                layout.Widgets.Add(new Widget(new Command("list." + id, text + (open ? "  −" : "  +"), () =>
                {
                    if (!_openGroups.Remove(id)) _openGroups.Add(id);
                }) { Style = Style.ListItem }, rect));
            y += ItemHeight;
            if (open)
                foreach (var (item, name) in items) Item(item, name);
        }

        void Library()
        {
            Heading("PINS");
            Item("IN", "Input");
            Item("OUT", "Output");
            Item("@constant", "Constant");
            Group("@controls", "Controls", DeviceItems.Where(d => IsControl(d.Kind)).Select(d => (d.Item, d.Name)));
            Heading("WIRING");
            Item("SPLIT", "Split");
            Item("MERGE", "Merge");
            Item("@label", "Label");
            Heading("GATES");
            Item(Chip.Nand.Name, Chip.Nand.Name);
            Group("@gates", "More gates", Project.GateNames.Select(g => (g, Project.TitleOf(g))));
            IEnumerable<(string, string)> Titled(IEnumerable<string> chips) => chips.Select(n => (n, Project.TitleOf(n)));
            Group("@decoders", "Decoders and mux", Titled(DecodingParts));
            Group("@memory", "Memory", Titled(MemoryParts));
            Group("@math", "Math", Titled(MathParts));
            Heading("DISPLAY, SOUND AND NOTES");
            // Everything made of dots is folded under one heading, to leave room for your own chips.
            foreach (var device in DeviceItems.Where(d => !IsControl(d.Kind) && d.Kind is not (NodeKind.Constant or NodeKind.Label)))
                if (device.Kind == NodeKind.Lcd)
                    Group("@lcds", "Screens", DeviceItems.Where(d => HasDots(d.Kind)).Select(d => (d.Item, d.Name)));
                else if (!HasDots(device.Kind)) Item(device.Item, device.Name);
            Heading("MY CHIPS");
            if (Project.Chips.Count == 0)
            {
                layout.Labels.Add(new Label("None yet. Build something", new Vector2(12, y + 14), Muted, Small: true));
                layout.Labels.Add(new Label("and save it as a chip.", new Vector2(12, y + 30), Muted, Small: true));
            }
            foreach (var chip in Project.Chips) Item(chip.Name, chip.Name);
            if (Project.Chips.Count == 0) y += 40; // the two lines saying there are none
        }

        if (_search.Text.Trim().Length == 0) Library();
        else
        {
            var found = Found();
            Heading(found.Length switch { 0 => "NOTHING BY THAT NAME", 1 => "1 PART", var n => $"{n} PARTS" });
            foreach (var item in found) Item(item, NameOf(item));
        }
        if (_search.Text.Length > 0 && !layout.Widgets.Exists(w => w.Command.Id == "find.clear"))
            layout.Widgets.Add(new Widget(new Command("find.clear", "", EndSearch) { Style = Style.Button },
                SKRect.Create(SearchRect().Right - 24, SearchRect().Top + 2, 22, 22)));

        var visible = bottom - top;
        var length = y + _listScroll + 4 - top;
        var max = Math.Max(0, length - visible);
        if (_listScroll > max) // a group was folded or the window grew: lay it out again from further up
        {
            _listScroll = max;
            layout.Panels.Clear();
            layout.Widgets.Clear();
            layout.Labels.Clear();
            layout.Headers.Clear();
            layout.Icons.Clear();
            ArrangeList(layout);
            return;
        }
        if (max == 0) return;

        var track = new SKRect(PaletteWidth - 8, top + 2, PaletteWidth - 1, bottom - 2);
        var size = Math.Max(30, track.Height * visible / length);
        var thumb = SKRect.Create(track.Left, track.Top + (track.Height - size) * _listScroll / max, track.Width, size);
        layout.Scrollbar = new Scrollbar(track, thumb, max);
    }

    private void ArrangeInspector(Layout layout)
    {
        var left = _viewport.X - InspectorWidth;
        layout.Panels.Add(new SKRect(left, ToolbarHeight, _viewport.X, _viewport.Y - StatusHeight));
        var (title, rows) = Properties();
        layout.Headers.Add(new SKRect(left, ToolbarHeight, _viewport.X, ToolbarHeight + 24));
        layout.Icons.Add(("properties", new Vector2(left + 18, ToolbarHeight + 12)));
        layout.Labels.Add(new Label("PROPERTIES", new Vector2(left + 32, ToolbarHeight + 16), Text, Bold: true));

        layout.Widgets.Add(new Widget(new Command("tool.help", "", () => _help = true),
            SKRect.Create(_viewport.X - 28, ToolbarHeight + 1, 24, 22)));
        if (rows.Count == 0) return; // the guide is drawn there


        layout.Labels.Add(new Label(title, new Vector2(left + 12, ToolbarHeight + 46), Text));
        var y = ArrangeRows(layout, rows, "side", left + 12, ToolbarHeight + 60, InspectorWidth - 24);
        foreach (var note in Notes())
        {
            y += 18;
            layout.Labels.Add(new Label(note, new Vector2(left + 12, y), Muted, Small: true));
        }
    }

    private static float ArrangeRows(Layout layout, IReadOnlyList<Row> rows, string area, float left, float y, float width)
    {
        foreach (var row in rows)
        {
            if (row.Heading is not null)
            {
                layout.Labels.Add(new Label(row.Heading, new Vector2(left, y + 13), Muted, Small: true));
                y += 18;
            }
            var each = (width - (row.Commands.Length - 1) * 4) / row.Commands.Length;
            for (var i = 0; i < row.Commands.Length; i++)
                layout.Widgets.Add(new Widget(At(area, row.Commands[i]), SKRect.Create(left + i * (each + 4), y, each, 28)));
            y += 34;
        }
        return y;
    }

    private void ArrangeMenu(Layout layout, Menu menu)
    {
        var height = 30 + menu.Rows.Sum(r => 34 + (r.Heading is null ? 0 : 18)) + 4;
        var x = Math.Clamp(menu.At.X, 0, Math.Max(0, _viewport.X - MenuWidth));
        var y = Math.Clamp(menu.At.Y, 0, Math.Max(0, _viewport.Y - height));
        layout.Panels.Add(SKRect.Create(x, y, MenuWidth, height));
        layout.Labels.Add(new Label(menu.Title, new Vector2(x + 10, y + 20), Muted));

        ArrangeRows(layout, menu.Rows, "menu", x + 8, y + 30, MenuWidth - 16);
    }

    private SKRect DialogRect()
    {
        var width = Math.Max(420, _font.MeasureText(_dialog!.Title) + 48);
        var height = _dialog.HasText ? 186 : 120;
        return SKRect.Create((_viewport.X - width) / 2, (_viewport.Y - height) / 2, width, height);
    }

    private SKRect FieldRect()
    {
        var box = DialogRect();
        return SKRect.Create(box.Left + 20, box.Top + 52, box.Width - 40, 38);
    }

    private void ArrangeDialog(Layout layout, Dialog dialog)
    {
        var box = DialogRect();
        layout.Panels.Add(box);
        layout.Labels.Add(new Label(dialog.Title, new Vector2(box.Left + 20, box.Top + 32), Text));
        if (dialog.HasText)
        {
            var field = FieldRect();
            if (dialog.Text.Length > 0)
                layout.Widgets.Add(new Widget(new Command("dialog.clear", "", () => dialog.Field.Text = "" ),
                    SKRect.Create(field.Right - 30, field.Top + 7, 24, 24)));
            var under = field.Bottom + 18;
            layout.Labels.Add(dialog.Error.Length > 0
                ? new Label(dialog.Error, new Vector2(box.Left + 20, under), Danger, Small: true)
                : new Label("Enter to confirm, Esc to cancel", new Vector2(box.Left + 20, under), Muted, Small: true));
            layout.Labels.Add(new Label($"{dialog.Text.Length}/{dialog.Limit}",
                new Vector2(box.Right - 20 - _mono.MeasureText($"{dialog.Text.Length}/{dialog.Limit}"), under), Muted, Mono: true));
        }

        var y = box.Bottom - 46;
        layout.Widgets.Add(new Widget(new Command("dialog.cancel", "Cancel", () => _dialog = null),
            SKRect.Create(box.Right - 262, y, 96, 30)));
        layout.Widgets.Add(new Widget(new Command("dialog.ok", dialog.ConfirmText, Accept)
        {
            Style = dialog.HasText ? Style.Primary : Style.Danger,
        }, SKRect.Create(box.Right - 158, y, 138, 30)));
    }
}
