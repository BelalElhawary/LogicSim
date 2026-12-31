using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

// Help where it is needed: what the mouse and keys do right now, what a part does when it is pointed at,
// what a button is for, and a sheet with every shortcut.
public sealed partial class Editor
{
    private const float CardTextWidth = 226;

    /// <summary>How long the pointer has to rest on something before it is explained.</summary>
    internal long HintDelay { get; set; } = 450;

    /// <summary>Whether the strip along the bottom says what the mouse does.</summary>
    public bool ShowHints { get; private set; } = true;

    private bool _help;        // the sheet with the shortcuts is open
    private long _restedSince; // when the pointer last moved or pressed
    private string _toast = "";
    private long _toastSince;
    private long _settledAt = Environment.TickCount64;

    private bool Resting => _drag == Drag.None && Environment.TickCount64 - _restedSince >= HintDelay;

    // ---- keys and mouse, drawn -------------------------------------------------------------

    private static readonly string[] MouseActions = ["click", "double", "right", "drag", "right-drag", "wheel"];

    private float KeyWidth(string key) => key switch
    {
        "double" => 26,
        "drag" or "right-drag" or "wheel" => 24,
        _ when MouseActions.Contains(key) => 14,
        _ => Math.Max(18, _small.MeasureText(key) + 10),
    };

    private float KeysWidth(string keys) => keys.Split('+').Sum(k => KeyWidth(k) + 3) - 3;

    /// <summary>Keys as caps and mouse actions as a mouse, starting at the left. Several are joined with a plus.</summary>
    private void DrawKeys(SKCanvas canvas, string keys, Vector2 at)
    {
        foreach (var key in keys.Split('+'))
        {
            var width = KeyWidth(key);
            if (MouseActions.Contains(key)) DrawMouse(canvas, key, at + new Vector2(7, 0));
            else
            {
                var cap = SKRect.Create(at.X, at.Y - 8, width, 16);
                _fill.Color = Edge;
                canvas.DrawRoundRect(SKRect.Create(cap.Left, cap.Top + 1.5f, cap.Width, cap.Height), 3, 3, _fill);
                _fill.Color = Card;
                canvas.DrawRoundRect(cap, 3, 3, _fill);
                _stroke.Color = Rim;
                _stroke.StrokeWidth = 1;
                canvas.DrawRoundRect(cap, 3, 3, _stroke);
                DrawText(canvas, key, new Vector2(cap.MidX, at.Y + 4), Text, SKTextAlign.Center, _small);
            }
            at.X += width + 3;
        }
    }

    private void DrawMouse(SKCanvas canvas, string action, Vector2 at)
    {
        var body = SKRect.Create(at.X - 5.5f, at.Y - 8, 11, 16);
        _fill.Color = Card;
        canvas.DrawRoundRect(body, 5, 5, _fill);
        canvas.Save();
        using (var round = new SKRoundRect(body, 5, 5)) canvas.ClipRoundRect(round, antialias: true);
        _fill.Color = Accent;
        if (action is "click" or "double" or "drag") canvas.DrawRect(body.Left, body.Top, 5.5f, 7, _fill);
        if (action is "right" or "right-drag") canvas.DrawRect(at.X, body.Top, 5.5f, 7, _fill);
        canvas.Restore();
        _stroke.Color = Ink;
        _stroke.StrokeWidth = 1.2f;
        canvas.DrawRoundRect(body, 5, 5, _stroke);
        canvas.DrawLine(body.Left, at.Y - 1, body.Right, at.Y - 1, _stroke);
        canvas.DrawLine(at.X, body.Top, at.X, at.Y - 1, _stroke);
        if (action == "wheel")
        {
            _stroke.Color = Accent;
            _stroke.StrokeWidth = 2.5f;
            canvas.DrawLine(at.X, at.Y - 5.5f, at.X, at.Y - 3, _stroke);
        }

        var beside = at.X + 12;
        _fill.Color = Accent;
        if (action == "double") DrawText(canvas, "×2", new Vector2(at.X + 7, at.Y + 4), Accent, font: _bold);
        else if (action is "drag" or "right-drag") // left and right
        {
            using var left = Polygon((beside - 4, at.Y), (beside - 0.5f, at.Y - 3), (beside - 0.5f, at.Y + 3));
            using var right = Polygon((beside + 5, at.Y), (beside + 1.5f, at.Y - 3), (beside + 1.5f, at.Y + 3));
            canvas.DrawPath(left, _fill);
            canvas.DrawPath(right, _fill);
        }
        else if (action == "wheel") // up and down
        {
            using var up = Polygon((beside, at.Y - 5), (beside - 3, at.Y - 1.5f), (beside + 3, at.Y - 1.5f));
            using var down = Polygon((beside, at.Y + 5), (beside - 3, at.Y + 1.5f), (beside + 3, at.Y + 1.5f));
            canvas.DrawPath(up, _fill);
            canvas.DrawPath(down, _fill);
        }
    }

    // ---- what the mouse does now ----------------------------------------------------------

    /// <summary>What can be done from here, most likely first.</summary>
    internal IReadOnlyList<(string Keys, string Text)> Hints()
    {
        if (ShowingProjects || _dialog is not null || _menu is not null || _help) return [];
        if (DigitNode is not null) return [("0-F", "Type the digit"), ("←→", "Another digit"), ("↑↓", "Count"), ("Ctrl+V", "Paste in hex"), ("Esc", "Done")];
        if (_searching) return [("Enter", "Take the first one"), ("Esc", "Cancel")];
        if (_placing is not null)
            return [("click", "Place it"), ("Shift+click", "Place several"), ("Esc", "Cancel")];
        if (_drag == Drag.End && _moved) return [("drag", "To another pin"), ("Esc", "Leave it")];
        if (_drag == Drag.Wire && _moved) return [("drag", "To a ringed pin"), ("Esc", "Cancel")];
        if (_wireStart is { } start)
            return [("click", start.IsOutput ? "A ringed pin to join it" : "A ringed pin or a wire to join it"), ("click", "Empty space for a corner"),
                ("Backspace", "Undo a corner"), ("Esc", "Cancel")];
        if (_drag is not (Drag.None or Drag.Pan)) return _moved ? [("Esc", "Put it back")] : [];
        if (IsOnPeek(_mouse)) return [("wheel", "Scroll"), ("drag", "Move it by its title"), ("M", "Close")];
        if (!IsOnCanvas(_mouse)) return [];

        var world = ToWorld(_mouse);
        if (EndAt(world) is not null) return [("drag", "Move this end to another pin")];
        if (PinAt(world) is not null) return [("drag", "Draw a wire"), ("click", "Draw it corner by corner")];
        if (_selectedWire is { } shown && BendAt(shown, world) >= 0) return [("drag", "Move the point"), ("double", "Remove it")];
        if (NodeAt(world) is { } node)
        {
            if (FaceAt(node, world) is not null) return [("click", node.Kind == NodeKind.Switch ? "Flip it" : "Press it")];
            var hints = new List<(string, string)>();
            if (_selected.Count > 1 && _selected.Contains(node.Id))
                hints.AddRange([("drag", $"Move all {_selected.Count}"), ("↑↓←→", "Nudge"), ("Ctrl+D", "Duplicate"), ("Del", "Delete")]);
            else
            {
                if (node is { Kind: NodeKind.Input, IsClock: false }) hints.Add(("click", node.Width == 1 ? "Switch it on or off" : node.ShowsHex ? "Type a digit" : "Flip a bit"));
                hints.Add(("drag", "Move"));
                if (node.Kind == NodeKind.Chip && !Project.IsStock(node.Type)) hints.Add(("double", "Open the chip"));
                if (Project.IsMemory(node.Type)) hints.Add(("double", "Look at what is in it"));
                if (node.Kind == NodeKind.Note) hints.Add(("double", "Write"));
                if (node.Kind == NodeKind.Constant) hints.Add(("double", "Choose the value"));
                if (node.Kind == NodeKind.Label) hints.Add(("double", "Rename"));
                if (node.Kind is NodeKind.Input or NodeKind.Output) hints.Add(("F2", "Rename"));
            }
            hints.Add(("right", "More"));
            return hints;
        }
        if (_hovered is not null) return [("drag", "Move this line"), ("double", "Add a point"), ("right", "Color and more")];
        return Canvas.Nodes.Count == 0 ? [] :
            [("drag", "Select"), ("right-drag", "Move the view"), ("wheel", "Zoom"), ("Ctrl+F", "Find a part"), ("F1", "Help")];
    }

    private void DrawHintStrip(SKCanvas canvas, float bottom)
    {
        if (!ShowHints) return;
        var hints = Hints().ToList();
        var room = CanvasRight - CanvasLeft - 40;
        float Width() => hints.Sum(h => KeysWidth(h.Keys) + 6 + _small.MeasureText(h.Text) + 16) + 4;
        while (hints.Count > 1 && Width() > room) hints.RemoveAt(hints.Count - 1);
        if (hints.Count == 0) return;

        var width = Width();
        var strip = SKRect.Create((CanvasLeft + CanvasRight - width) / 2, bottom - 26, width, 26);
        DrawFloat(canvas, strip, 13);
        var x = strip.Left + 10;
        foreach (var (keys, text) in hints)
        {
            DrawKeys(canvas, keys, new Vector2(x, strip.MidY));
            x += KeysWidth(keys) + 6;
            DrawText(canvas, text, new Vector2(x, strip.MidY + 4), Text, font: _small);
            x += _small.MeasureText(text) + 16;
        }
    }

    private float CanvasLeft => PaletteWidth;
    private float CanvasRight => _viewport.X - InspectorWidth;

    // Something that lies over the canvas: white, with a shadow.
    private void DrawFloat(SKCanvas canvas, SKRect rect, float corner, SKColor? edge = null)
    {
        _fill.Color = Shade;
        canvas.DrawRoundRect(SKRect.Create(rect.Left, rect.Top + 2, rect.Width, rect.Height), corner, corner, _fill);
        _fill.Color = Panel;
        canvas.DrawRoundRect(rect, corner, corner, _fill);
        _stroke.Color = edge ?? Edge;
        _stroke.StrokeWidth = 1;
        canvas.DrawRoundRect(rect, corner, corner, _stroke);
    }

    /// <summary>What just happened, or went wrong, over the canvas where it is seen.</summary>
    private void DrawToast(SKCanvas canvas, float bottom)
    {
        var now = Environment.TickCount64;
        if (_session.IsStable || _runner.Paused) _settledAt = now; // a loop may take a moment to make up its mind
        if (_message != _toast) (_toast, _toastSince) = (_message, now);
        var (text, color) = SaveProblem is { } problem ? (problem, Danger)
            : now - _settledAt > 700 ? ("A loop keeps flipping and never settles. If it is a latch, set or reset it once.", Warning)
            : _toast.Length > 0 && now - _toastSince < 7000 ? (_toast, Accent) : ("", Accent);
        if (text.Length == 0) return;

        text = Shortened(text, CanvasRight - CanvasLeft - 80);
        var width = _font.MeasureText(text) + 34;
        var rect = SKRect.Create((CanvasLeft + CanvasRight - width) / 2, bottom - 30, width, 30);
        DrawFloat(canvas, rect, 4, Mix(color, Panel, 0.4f));
        _fill.Color = color;
        canvas.DrawRoundRect(SKRect.Create(rect.Left + 7, rect.Top + 7, 4, 16), 2, 2, _fill);
        DrawText(canvas, text, new Vector2(rect.Left + 20, rect.MidY + 5), Text);
    }

    /// <summary>Where you are and whether time runs, in the corner of the canvas.</summary>
    private void DrawBadges(SKCanvas canvas)
    {
        var (x, y) = (CanvasLeft + 12, ToolbarHeight + 12);
        if (Project.Editing is { } chip)
        {
            var color = ChipColor(chip);
            _fill.Color = color; // the sheet of a chip has its color along the top
            canvas.DrawRect(CanvasLeft, ToolbarHeight, CanvasRight - CanvasLeft, 3, _fill);
            const string outer = "Main canvas  ›";
            var name = Shortened(chip, 240);
            var width = _font.MeasureText(outer) + _bold.MeasureText(name) + 56;
            DrawFloat(canvas, SKRect.Create(x, y, width, 26), 4);
            DrawText(canvas, outer, new Vector2(x + 10, y + 18), Muted);
            var at = x + 20 + _font.MeasureText(outer);
            _fill.Color = color;
            canvas.DrawRoundRect(SKRect.Create(at, y + 7, 12, 12), 3, 3, _fill);
            DrawText(canvas, name, new Vector2(at + 18, y + 17), Text, font: _bold);
            x += width + 8;
        }
        if (!_runner.Paused) return;
        _stroke.Color = Mix(PausedColor, Background, 0.3f);
        _stroke.StrokeWidth = 2;
        canvas.DrawRect(new SKRect(CanvasLeft + 1, ToolbarHeight + 1, CanvasRight - 1, _viewport.Y - StatusHeight - 1), _stroke);
        const string note = "Paused";
        const string runs = "runs it";
        var badge = SKRect.Create(x, y, 34 + _bold.MeasureText(note) + 12 + KeyWidth("Space") + 6 + _small.MeasureText(runs) + 10, 26);
        DrawFloat(canvas, badge, 4, PausedColor);
        DrawGlyph(canvas, "pause", new Vector2(x + 17, badge.MidY), PausedColor);
        DrawText(canvas, note, new Vector2(x + 32, badge.MidY + 4), Text, font: _bold);
        var key = x + 32 + _bold.MeasureText(note) + 12;
        DrawKeys(canvas, "Space", new Vector2(key, badge.MidY));
        DrawText(canvas, runs, new Vector2(key + KeyWidth("Space") + 6, badge.MidY + 4), Muted, font: _small);
    }

    private static readonly SKColor PausedColor = new(222, 140, 20);

    // ---- pointing at things ---------------------------------------------------------------

    // By id, without the part saying where the button is: what it does, and its shortcut.
    private (string Text, string Keys) TipFor(string id) => id switch
    {
        "tool.projects" => ("Your other projects", "Ctrl+O"),
        "tool.save" => ("Save now. It also saves by itself", "Ctrl+S"),
        "tool.undo" => ("Take back the last change", "Ctrl+Z"),
        "tool.redo" => ("Do it again after all", "Ctrl+Y"),
        "tool.view" => ("Bring everything into view", "Home"),
        "tool.memory" => (_session.Program.Memories.Count == 0 ? "Watch what is in a RAM or ROM. There is none here yet" : "Watch what is in RAM and ROM", "M"),
        "side.peek" or "menu.peek" => ("Watch what is in it while the circuit runs", "M"),
        "peek.follow" => ("Stay where the circuit is reading or writing", ""),
        "peek.goto" => ("Show an address", ""),
        "peek.before" => ("The memory before this one", ""),
        "peek.after" => ("The next memory in the circuit", ""),
        "peek.close" => ("Close", "M"),
        "side.value" or "menu.value" => ("Type a whole number: decimal, 0x… or 0b…", ""),
        "tool.assembler" => ("Write a program for a ROM", "F4"),
        "tool.pause" => (_runner.Paused ? "Let time run" : "Stop time, to look at one moment", "Space"),
        "tool.step" => ("Go on by a single tick", "S"),
        "tool.slower" => ("Slow the clock down", "−"),
        "tool.faster" => ("Speed the clock up", "="),
        "tool.mute" => (SoundOff ? "Let buzzers be heard" : "Silence the buzzers", ""),
        "tool.chip" => ("Pack this circuit into a part you can use again", "Enter"),
        "tool.chip.save" => ("Update the chip everywhere it is used", "Enter"),
        "tool.chip.cancel" => ("Leave the chip as it was", "Esc"),
        "side.rom.write" => ("Opens the assembler, and puts the program in this ROM", "F4"),
        "tool.help" => ("Every shortcut", "F1"),
        "side.renameall" or "menu.renameall" => ("They keep their name in common, and so stay joined", ""),
        "status.grid" => ("Show the grid", "F7"),
        "status.snap" => ("Parts and points land on the grid", "F9"),
        "status.ortho" => ("Wires run only straight across, up and down", "F8"),
        "status.values" => ("How values on buses are written: decimal, hex or not at all", ""),
        "status.hints" => ("Say what the mouse does, at the bottom", ""),
        "status.open" => ("Inputs of chips that nothing is wired to read 0. Click to go through them", ""),
        "side.align.row" or "menu.align.row" => ("Line up in a row, so that wires run straight", ""),
        "side.align.column" or "menu.align.column" => ("Line up in a column", ""),
        "side.spread.across" or "menu.spread.across" => ("Even gaps from left to right", ""),
        "side.spread.down" or "menu.spread.down" => ("Even gaps from top to bottom", ""),
        _ => ("", ""),
    };

    /// <summary>Explains what the pointer rests on: a button, a pin, a wire or a part.</summary>
    private void DrawTips(SKCanvas canvas, Layout layout)
    {
        if (_menu is not null || _dialog is not null || _help || _drag != Drag.None) return;
        var under = layout.Widgets.LastOrDefault(w => w.Rect.Contains(_mouse.X, _mouse.Y));
        if (under is not null)
        {
            if (!Resting) return;
            if (under.Command.Id.StartsWith("list.")) DrawListCard(canvas, under);
            else if (under.Command.Gate is { } gate) DrawPartCard(canvas, gate, null, new Vector2(under.Rect.Left - 8, under.Rect.Top), true);
            else if (TipFor(under.Command.Id) is { Text.Length: > 0 } tip) DrawTip(canvas, tip.Text, tip.Keys, under.Rect);
            return;
        }
        if (IsOnPeek(_mouse)) DrawPeekTip(canvas);
        if (!IsOnCanvas(_mouse) || _placing is not null) return;

        var world = ToWorld(_mouse);
        if (PinAt(world) is { } pin) DrawPinTooltip(canvas, pin);
        else if (_wireStart is not null || Environment.TickCount64 - _restedSince < HintDelay * 3 / 2) return;
        else if (NodeAt(world) is { } node)
        {
            if (node.Kind == NodeKind.Label)
            {
                DrawBubble(canvas, $"{node.Label} = {InFull(ReadSource(node.Id, 0, node.Width), node.Width)}" +
                    (_labelDrivers.ContainsKey(node.Id) && !_labelProblems.ContainsKey(node.Id) ? "" : $".  {AboutLabel(node)}"));
                return;
            }
            if (FaceAt(node, world) is not null || node.Kind != NodeKind.Chip || _selected.Count > 1) return;
            var corner = ToScreen(new Vector2(node.X + SizeOf(node).X, node.Y));
            DrawPartCard(canvas, node.Type, node, corner + new Vector2(14, 0), false);
        }
        else if (_hovered is { } wire) DrawWireTooltip(canvas, wire);
    }

    private void DrawTip(SKCanvas canvas, string text, string keys, SKRect over)
    {
        var width = _small.MeasureText(text) + 16 + (keys.Length > 0 ? KeysWidth(keys) + 8 : 0);
        var x = Math.Clamp(over.MidX - width / 2, 4, Math.Max(4, _viewport.X - width - 4));
        var y = over.Bottom + 34 < _viewport.Y ? over.Bottom + 6 : over.Top - 30;
        DrawFloat(canvas, SKRect.Create(x, y, width, 24), 4, Outline);
        DrawText(canvas, text, new Vector2(x + 8, y + 16), Text, font: _small);
        if (keys.Length > 0) DrawKeys(canvas, keys, new Vector2(x + width - 8 - KeysWidth(keys), y + 12));
    }

    private void DrawBubble(SKCanvas canvas, string text)
    {
        var width = _font.MeasureText(text) + 12;
        var at = _mouse + new Vector2(12, -30);
        at.X = Math.Min(at.X, _viewport.X - width - 4);
        DrawFloat(canvas, SKRect.Create(at.X, at.Y, width, 23), 4);
        DrawText(canvas, text, at + new Vector2(6, 16), Text);
    }

    private static string InFull(ulong value, int width) =>
        width == 1 ? value == 0 ? "0, off" : "1, on" : $"{value}  (0x{value.ToString($"X{width / 4}")}, {width} bits)";

    private void DrawPinTooltip(SKCanvas canvas, PinRef pin)
    {
        var node = NodeOf(pin.Node);
        if (node.Kind is NodeKind.Input or NodeKind.Output) return; // already labelled
        var info = (pin.IsOutput ? PinsOf(node).Outputs : PinsOf(node).Inputs)[pin.Pin];
        if (node.Kind == NodeKind.Label) // both of its pins, and those of its namesakes, are one signal
        {
            DrawBubble(canvas, $"{info.Name} = {InFull(ReadSource(node.Id, 0, info.Width), info.Width)}");
            return;
        }
        var fallback = !pin.IsOutput && WireInto(pin.Node, pin.Pin) is null;
        var value = pin.IsOutput ? ReadSource(pin.Node, pin.Pin, info.Width) : ReadInputPin(pin.Node, pin.Pin);
        DrawBubble(canvas, !fallback ? $"{info.Name} = {InFull(value, info.Width)}"
            : info.Clock ? $"{info.Name}: nothing wired, follows the clock"
            : $"{info.Name}: nothing wired, reads {info.Default ?? 0}{(info.Width == 1 ? "" : $"  ({info.Width} bits)")}");
    }

    private void DrawWireTooltip(SKCanvas canvas, Wire wire)
    {
        var node = NodeOf(wire.From);
        var pin = PinsOf(node).Outputs[wire.FromPin];
        var name = node.Kind == NodeKind.Input ? pin.Name : $"{TitleOf(node)} · {pin.Name}";
        var ends = Canvas.Wires.Count(w => w.From == wire.From && w.FromPin == wire.FromPin);
        DrawBubble(canvas, $"{name} = {InFull(ReadWire(wire), pin.Width)}{(ends > 1 ? $"   to {ends} pins" : "")}");
    }

    // ---- cards ----------------------------------------------------------------------------

    private static string DescribeGate(string title) => title switch
    {
        "NAND" => "Off only when both inputs are on. Every other chip is built from these.",
        "NOT" => "Turns on into off, and off into on.",
        "AND" => "On only when both inputs are on.",
        "OR" => "On when at least one input is on.",
        "NOR" => "On only when both inputs are off.",
        "XOR" => "On when the inputs differ.",
        "XNOR" => "On when the inputs are the same.",
        _ => "",
    };

    private string Describe(string item)
    {
        if (item == Chip.Nand.Name || Project.IsGate(item)) return DescribeGate(Project.TitleOf(item));
        if (IsChip(item) && !Project.IsStock(item))
            return $"One of your chips. It takes {CountTransistors(Project.ChipNamed(item), []):N0} transistors.";
        return item switch
        {
            "IN" => "A signal you set by clicking it. In a chip it becomes a pin on the left.",
            "OUT" => "Shows a signal. In a chip it becomes a pin on the right.",
            "SPLIT" => "Takes a bus apart into single bits, or groups such as bytes. The lowest are at the top.",
            "MERGE" => "Puts single bits, or groups such as bytes, together into a bus. The lowest are at the top.",
            Project.RomName => "Memory that is filled beforehand, with a program for example. data gives what is at address.",
            _ => string.Join(' ', NotesFor(MakePart(item))),
        };
    }

    private void DrawListCard(SKCanvas canvas, Widget widget)
    {
        var item = widget.Command.Id["list.".Length..];
        if (IsGroup(item)) return;
        DrawPartCard(canvas, item, null, new Vector2(PaletteWidth + 8, widget.Rect.Top - 6), false);
    }

    private readonly Dictionary<(string, int), (int Revision, TruthTable? Table)> _tables = [];

    private TruthTable? TableOf(string chip, int width)
    {
        if (Project.IsMemory(chip)) return null;
        if (_tables.TryGetValue((chip, width), out var known) && known.Revision == Project.Revision) return known.Table;
        var table = TruthTable.Of(Project.ChipNamed(chip, width));
        // Too many columns would not be read by anyone.
        if (table is not null && table.Inputs.Count + table.Outputs.Count > 12) table = null;
        _tables[(chip, width)] = (Project.Revision, table);
        return table;
    }

    /// <summary>Which line of its truth table a placed chip is on; -1 if that cannot be told.</summary>
    private int RowOf(Node node)
    {
        var row = 0;
        var pins = PinsOf(node).Inputs;
        for (var pin = 0; pin < pins.Count; pin++)
        {
            var open = WireInto(node.Id, pin) is null;
            if (open && pins[pin].Clock) return -1;
            var value = open ? pins[pin].Default ?? 0 : ReadInputPin(node.Id, pin);
            for (var bit = 0; bit < pins[pin].Width; bit++) row = row << 1 | (int)(value >> bit & 1);
        }
        return row;
    }

    /// <summary>
    /// What a part is and does. A small chip shows its truth table, with the line it is on now if it is on the
    /// canvas; another chip of the user's own shows a picture of its inside.
    /// </summary>
    private void DrawPartCard(SKCanvas canvas, string item, Node? placed, Vector2 at, bool leftwards)
    {
        const float line = 15;
        const float pictureHeight = 110;
        var isChip = IsChip(item);
        var title = placed is not null ? ChipTitle(placed) : isChip ? Project.TitleOf(item) : NameOf(item);
        var about = Wrapped(Describe(item), CardTextWidth, _small);
        // A gate is best explained by a single bit, even if it works on many.
        var isGate = item == Chip.Nand.Name || Project.IsGate(item);
        var table = isChip ? TableOf(item, isGate ? 1 : placed?.Width ?? UsualWidth(item)) : null;
        var inside = isChip && table is null && !Project.IsStock(item) ? Project.Chips.Find(c => c.Name == item)?.Circuit : null;
        var pins = isChip && table is null ? Project.PinsOf(placed ?? MakePart(item)) : null;

        var cells = table is null ? [] : table.Inputs.Concat(table.Outputs).Select(n => Math.Max(20, _small.MeasureText(n) + 10)).ToArray();
        var width = Math.Max(CardTextWidth, cells.Sum() + 8) + 24;
        var pinLines = pins is null ? 0 : Math.Max(pins.Inputs.Count, pins.Outputs.Count);
        var height = 38 + about.Count * line + (table is null ? 0 : (table.Rows + 1) * line + 12) +
                     (inside is null ? 0 : pictureHeight + 8) + (placed is not null && Project.IsMemory(item) ? CardLines * line + 8 : 0) + (pins is null ? 0 : 24 + pinLines * line);
        var x = Math.Clamp(leftwards ? at.X - width : at.X, 4, Math.Max(4, _viewport.X - width - 4));
        // On the other side of a part that has no room on its right.
        if (placed is not null && at.X + width > CanvasRight && ToScreen(new Vector2(placed.X, 0)).X - 14 - width is var other and > 0) x = other;
        var y = Math.Clamp(at.Y, ToolbarHeight + 4, Math.Max(ToolbarHeight + 4, _viewport.Y - StatusHeight - height - 4));

        DrawFloat(canvas, SKRect.Create(x, y, width, height), 5, Rim);
        DrawIcon(canvas, item, new Vector2(x + 22, y + 18));
        DrawText(canvas, title, new Vector2(x + 40, y + 23), Text);
        y += 32;
        foreach (var text in about) DrawText(canvas, text, new Vector2(x + 12, (y += line) - 3), Muted, font: _small);
        y += 6;

        if (table is not null) DrawTable(canvas, table, cells, new Vector2(x + 12, y), line, placed is null || isGate && placed.Width > 1 ? -1 : RowOf(placed));
        if (inside is not null)
        {
            var area = SKRect.Create(x + 12, y + 2, width - 24, pictureHeight);
            _fill.Color = Background;
            canvas.DrawRoundRect(area, 4, 4, _fill);
            DrawMiniature(canvas, inside, area);
            y += pictureHeight + 8;
        }
        if (placed is not null && Project.IsMemory(item)) y += DrawPeekLines(canvas, placed, new Vector2(x + 12, y), width - 24, line);
        if (pins is null) return;
        DrawText(canvas, "IN", new Vector2(x + 12, y + 11), InputColor, font: _bold);
        DrawText(canvas, "OUT", new Vector2(x + width - 12, y + 11), OutputColor, SKTextAlign.Right, _bold);
        static string Named(PinInfo pin) => pin.Width == 1 ? pin.Name : $"{pin.Name}, {pin.Width} bits";
        for (var i = 0; i < pinLines; i++)
        {
            var baseline = y + 26 + i * line;
            if (i < pins.Inputs.Count) DrawText(canvas, Named(pins.Inputs[i]), new Vector2(x + 12, baseline), Text, font: _small);
            if (i < pins.Outputs.Count)
                DrawText(canvas, Named(pins.Outputs[i]), new Vector2(x + width - 12, baseline), Text, SKTextAlign.Right, _small);
        }
    }

    private void DrawTable(SKCanvas canvas, TruthTable table, float[] cells, Vector2 at, float line, int now)
    {
        var inputs = table.Inputs.Count;
        var left = at.X;
        for (var column = 0; column < cells.Length; column++)
        {
            var name = column < inputs ? table.Inputs[column] : table.Outputs[column - inputs];
            if (column == inputs) left += 8;
            DrawText(canvas, name, new Vector2(left + cells[column] / 2, at.Y + 11), column < inputs ? InputColor : OutputColor,
                SKTextAlign.Center, _bold);
            left += cells[column];
        }
        var right = left;
        var rule = at.X + cells.Take(inputs).Sum() + 4;
        _stroke.Color = Edge;
        _stroke.StrokeWidth = 1;
        canvas.DrawLine(rule, at.Y, rule, at.Y + (table.Rows + 1) * line + 2, _stroke);

        for (var row = 0; row < table.Rows; row++)
        {
            var top = at.Y + (row + 1) * line + 2;
            if (row == now)
            {
                _fill.Color = AccentSoft;
                canvas.DrawRoundRect(new SKRect(at.X, top, right, top + line), 3, 3, _fill);
            }
            left = at.X;
            for (var column = 0; column < cells.Length; column++)
            {
                if (column == inputs) left += 8;
                var on = column < inputs ? table.Input(row, column) : table.Output(row, column - inputs);
                // Lights for the answers, so that the pattern shows without reading it.
                if (column >= inputs && on)
                {
                    _fill.Color = Mix(WireColor(true), Card, 0.75f);
                    canvas.DrawRoundRect(SKRect.Create(left + 3, top + 1.5f, cells[column] - 6, line - 3), 3, 3, _fill);
                }
                DrawText(canvas, on ? "1" : "0", new Vector2(left + cells[column] / 2, top + 11.5f),
                    on ? Mix(WireColor(true), SKColors.Black, 0.25f) : Low, SKTextAlign.Center, _mono);
                left += cells[column];
            }
        }
    }

    // ---- every shortcut -------------------------------------------------------------------

    private static readonly (string Title, (string Keys, string Text)[] Lines)[][] Shortcuts =
    [
        [
            ("PARTS", [("Ctrl+F", "Find a part by name"), ("click", "Pick in the list, then place"), ("Shift+click", "Place several, or select more"),
                ("drag", "Move parts, or select an area"), ("↑↓←→", "Nudge what is selected"), ("double", "Open a chip, edit a note or label"),
                ("E", "Open the selected chip"), ("F2", "Rename a pin, note or chip"), ("W", "Next bus width"), ("C", "Turn an input into a clock")]),
            ("EDITING", [("Ctrl+Z", "Undo"), ("Ctrl+Y", "Redo"), ("Ctrl+C", "Copy"), ("Ctrl+X", "Cut"), ("Ctrl+V", "Paste at the pointer"),
                ("Ctrl+D", "Duplicate"), ("Ctrl+A", "Select everything"), ("Del", "Delete")]),
        ],
        [
            ("WIRES", [("drag", "From pin to pin"), ("click", "A pin, then corners, then a pin"), ("Backspace", "Take back a corner"),
                ("drag", "A line, to move it"), ("double", "Add or remove a point"), ("right", "Color, and routing by itself")]),
            ("VIEW", [("wheel", "Zoom"), ("right-drag", "Move the view"), ("Home", "Everything in view"), ("F", "Selection in view"),
                ("M", "What is in RAM and ROM"), ("F7", "Grid"), ("F8", "Straight wires"), ("F9", "Snap")]),
            ("RUNNING", [("Space", "Pause and run"), ("S", "One tick"), ("=", "Faster clock"), ("−", "Slower clock"), ("F4", "Write a program for a ROM")]),
        ],
    ];

    private void DrawHelp(SKCanvas canvas)
    {
        if (!_help) return;
        const float line = 21;
        const float column = 330;
        var height = Shortcuts.Max(c => c.Sum(s => 32 + s.Lines.Length * line)) + 66;
        // A small window shows all of it, smaller.
        var fit = Math.Min(1, Math.Min((_viewport.Y - 16) / height, (_viewport.X - 16) / (2 * column + 40)));
        _fill.Color = new SKColor(40, 45, 55, 90);
        canvas.DrawRect(0, 0, _viewport.X, _viewport.Y, _fill);
        canvas.Save();
        canvas.Translate(_viewport.X / 2, _viewport.Y / 2);
        canvas.Scale(fit);
        var sheet = SKRect.Create(-column - 20, -height / 2, 2 * column + 40, height);
        DrawFloat(canvas, sheet, 6, Outline);
        DrawText(canvas, "Mouse and keys", new Vector2(sheet.Left + 24, sheet.Top + 32), Text);
        DrawText(canvas, "Click or press any key to close", new Vector2(sheet.Right - 24, sheet.Top + 32), Muted, SKTextAlign.Right, _small);
        for (var i = 0; i < Shortcuts.Length; i++)
        {
            var x = sheet.Left + 24 + i * column;
            var y = sheet.Top + 46;
            foreach (var (title, lines) in Shortcuts[i])
            {
                DrawText(canvas, title, new Vector2(x, y + 16), Muted, font: _bold);
                y += 24;
                foreach (var (keys, text) in lines)
                {
                    DrawKeys(canvas, keys, new Vector2(x, y + line / 2));
                    DrawText(canvas, text, new Vector2(x + 96, y + line / 2 + 5), Text);
                    y += line;
                }
                y += 8;
            }
        }
        canvas.Restore();
    }
}
