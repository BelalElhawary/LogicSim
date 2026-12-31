using System.Numerics;
using System.Runtime.InteropServices;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

// The whole circuit as one logic drawing: every chip dissolved into gates, packed tightly.
// Only the parts placed on the canvas keep an outline. Zoom in far enough and each gate shows
// the NANDs it is really made of. Nothing can be changed here.
public sealed partial class Editor
{
    private static readonly Vector2 GateSize = new(34, 22);
    private const float ColumnGap = 34;   // room for wires, and for the names of signals from elsewhere
    private const float RowGap = 9;
    private const float GroupPad = 40;
    private const float TitleRoom = 22;
    private const float NandZoom = 2.5f;  // from here on there is room inside a gate for its NANDs
    private const float ViewZoomLimit = 24;

    private enum Symbol { None, Nand, Not, And, Or, Nor, Xor, Xnor }

    /// <summary>A gate, or a group of blocks standing in for one chip.</summary>
    private sealed class Block
    {
        public Symbol Gate;
        public Block[] Children = [];
        public Vector2 At;          // within the parent
        public Vector2 Size;
        public int[] Inputs = [];   // gates only: the signal on each input
        public int Signal;          // gates only: the signal it drives
        public int Depth;
        public Inside? Nands;       // gates other than NAND only
    }

    /// <summary>The NANDs inside one gate, placed within the room the gate symbol takes.</summary>
    private sealed record Inside(List<(SKRect Rect, int Slot)> Gates, List<(int Slot, Vector2[] Path)> Wires);

    /// <summary>Where a signal comes from. <see cref="Group"/> is the canvas part it is in, or -1.</summary>
    private sealed record Driver(int Slot, int Group, string Name)
    {
        public Vector2 At;
    }

    private sealed record Drawing(
        Vector2 Size,
        List<(SKRect Rect, string Title)> Groups,
        List<(SKRect Rect, string Title)> Terminals,
        List<(Symbol Gate, Vector2 At, int Slot, int[] Inputs, Inside? Nands)> Gates,
        List<(int Slot, Vector2[] Path)> Wires,
        List<(int Slot, Vector2 At, string Name)> Names,   // stands in for a wire from another group
        List<(int[] Slots, Vector2[] Path)> Buses);        // which groups are connected to which

    private sealed record View(Drawing Drawing, Vector2 Pan, float Zoom); // where to return to

    private View? _view;

    public bool IsViewing => _view is not null;

    private void OpenView()
    {
        if (Canvas.Nodes.Count == 0)
        {
            _message = "There is nothing on the canvas to show yet.";
            return;
        }
        ClearSelection();
        _placing = null;
        DropWire();
        _menu = null;
        _drag = Drag.None;

        _view = new View(Compose(), _pan, _zoom);
        FitView();
    }

    private void CloseView()
    {
        if (_view is not { } view) return;
        (_pan, _zoom, _view, _drag) = (view.Pan, view.Zoom, null, Drag.None);
    }

    private void FitView()
    {
        var size = _view!.Drawing.Size;
        var room = new Vector2(_viewport.X - 40, _viewport.Y - ToolbarHeight - StatusHeight - 40);
        _zoom = Math.Clamp(Math.Min(room.X / size.X, room.Y / size.Y), 0.01f, 1.5f);
        _pan = new Vector2(_viewport.X / 2, (ToolbarHeight + _viewport.Y - StatusHeight) / 2) - size * _zoom / 2;
    }

    private void ViewKey(EditorKey key)
    {
        switch (key)
        {
            case EditorKey.Escape or EditorKey.View: CloseView(); break;
            case EditorKey.Space: _runner.Paused = !_runner.Paused; break;
            case EditorKey.Step: StepOnce(); break;
            case EditorKey.Faster: Faster(); break;
            case EditorKey.Slower: Slower(); break;
            case EditorKey.Home: FitView(); break;
        }
    }

    /// <summary>Which basic gate a chip behaves as, whatever it is called or however it is built.</summary>
    private static Symbol GateFor(Chip chip)
    {
        if (chip.IsPrimitive) return Symbol.Nand;
        if (chip.Inputs.Count is not (1 or 2) || chip.Outputs.Count != 1) return Symbol.None;
        var program = Compiler.Compile(chip, new CompileOptions { Probes = false });
        if (program.FeedbackInstructionCount > 0) return Symbol.None; // it remembers something

        // Each lane of the simulation is one row of the truth table.
        var simulation = new Simulation(program);
        simulation.SetInputLanes(0, 0b1010);
        if (chip.Inputs.Count == 2) simulation.SetInputLanes(1, 0b1100);
        simulation.Step();
        var table = simulation.GetOutputLanes(0);
        if (chip.Inputs.Count == 1) return (table & 0b11) == 0b01 ? Symbol.Not : Symbol.None;
        return (table & 0b1111) switch
        {
            0b0111 => Symbol.Nand,
            0b1000 => Symbol.And,
            0b1110 => Symbol.Or,
            0b0001 => Symbol.Nor,
            0b0110 => Symbol.Xor,
            0b1001 => Symbol.Xnor,
            _ => Symbol.None,
        };
    }

    // ---- composing ------------------------------------------------------------------------

    private Drawing Compose()
    {
        var chip = _built.Chip;
        var root = _session.Program.Root!;
        var drivers = new List<Driver>();
        var alias = new List<int>(); // a pin of a chip is only another name for what drives it
        var symbols = new Dictionary<Chip, Symbol>();

        int Signal(Driver? driver)
        {
            drivers.Add(driver!);
            alias.Add(-1);
            return drivers.Count - 1;
        }
        int Resolve(int signal)
        {
            for (var steps = 0; signal >= 0 && alias[signal] >= 0; steps++)
                signal = steps > alias.Count ? -1 : alias[signal];
            return signal;
        }

        // Turns the parts of a chip into blocks; returns them with what each output of the chip carries.
        (Block[] Blocks, int[] Outputs) Open(Chip type, Scope scope, int[] inputs, int group, string name)
        {
            var parts = type.Parts.ToArray();
            var outputs = parts.ToDictionary(p => p.Id,
                p => Enumerable.Range(0, p.Type.Outputs.Count).Select(_ => Signal(null)).ToArray());
            int From(Sink sink) => !type.Wires.TryGetValue(sink, out var source) ? -1
                : source.Part == Chip.Self ? inputs[source.Pin] : outputs[source.Part][source.Pin];

            var blocks = new Block[parts.Length];
            for (var index = 0; index < parts.Length; index++)
            {
                var part = parts[index];
                var arguments = Enumerable.Range(0, part.Type.Inputs.Count).Select(i => From(part.Input(i))).ToArray();
                if (!symbols.TryGetValue(part.Type, out var symbol)) symbols.Add(part.Type, symbol = GateFor(part.Type));

                // Each part placed on the canvas becomes a group of its own, unless it is a single gate.
                var own = group < 0 && type == chip && symbol == Symbol.None ? index : group;
                var label = type == chip ? $"U{index + 1}" : name;
                if (symbol != Symbol.None)
                {
                    drivers[outputs[part.Id][0]] = new Driver(scope.SlotOf(part.Out), own, label);
                    blocks[index] = new Block
                    {
                        Gate = symbol, Size = GateSize, Inputs = arguments, Signal = outputs[part.Id][0],
                        Nands = part.Type.IsPrimitive ? null : LookInside(part.Type, scope.Child(part.Id), scope.SlotOf(part.Out)),
                    };
                    continue;
                }

                var (inner, results) = Open(part.Type, scope.Child(part.Id), arguments, own, label);
                for (var i = 0; i < results.Length; i++)
                {
                    var signal = outputs[part.Id][i];
                    alias[signal] = results[i] < 0 ? signal : results[i];
                    if (results[i] < 0) (alias[signal], drivers[signal]) = (-1, new Driver(scope.SlotOf(part.Output(i)), own, label));
                    // Outputs of a canvas part are named, so that other groups can refer to them.
                    else if (type == chip && drivers[Resolve(signal)] is { Group: >= 0 } driver)
                        drivers[Resolve(signal)] = driver with { Name = $"{label}.{part.Type.Outputs[i]}" };
                }
                blocks[index] = new Block { Children = inner };
            }

            // Arrange them by how many parts a signal passes through to reach each.
            var position = parts.Select((p, i) => (p.Id, i)).ToDictionary(p => p.Id, p => p.i);
            var feeding = parts.Select(part => Enumerable.Range(0, part.Type.Inputs.Count)
                .Select(i => type.Wires.TryGetValue(part.Input(i), out var s) && s.Part != Chip.Self ? position[s.Part] : -1)
                .Where(i => i >= 0).ToArray()).ToArray();
            var depth = new int?[parts.Length];
            int Depth(int i)
            {
                if (depth[i] is { } known) return known;
                depth[i] = -1; // being worked out: a wire back to here closes a loop, and is not counted
                return (depth[i] = feeding[i].Select(f => Depth(f) + 1).DefaultIfEmpty(0).Max()).Value;
            }
            for (var i = 0; i < parts.Length; i++) blocks[i].Depth = Depth(i);

            // What nothing here feeds goes right beside what it feeds, not in one long column at the start.
            for (var i = 0; i < parts.Length; i++)
                if (feeding[i].Length == 0 &&
                    Enumerable.Range(0, parts.Length).Where(j => feeding[j].Contains(i) && blocks[j].Depth > 0)
                        .Select(j => blocks[j].Depth).DefaultIfEmpty(0).Min() is > 0 and var first)
                    blocks[i].Depth = first - 1;

            return (blocks, Enumerable.Range(0, type.Outputs.Count).Select(i => From(new Sink(Chip.Self, i))).ToArray());
        }

        // The pins of the canvas, one terminal for each bus.
        static string Bus(string name) => name.Split('[')[0];
        var inputs = chip.Inputs.Select((name, i) => Signal(new Driver(root.SlotOf(new Source(Chip.Self, i)), -1, name))).ToArray();
        var (top, results) = Open(chip, root, inputs, -1, "");

        var sinks = chip.Outputs.Select((name, i) => (Terminal: Bus(name), Signal: results[i])).ToList();
        var indexOf = chip.Parts.Select((p, i) => (p.Id, i)).ToDictionary(p => p.Id, p => p.i);
        foreach (var node in Canvas.Nodes)
        {
            var device = DeviceItems.FirstOrDefault(d => d.Kind == node.Kind).Name;
            if (device is null || node.Kind == NodeKind.Label) continue; // a label is only wiring
            foreach (var source in SourcesInto(node))
            {
                if (source is not { } from) continue;
                sinks.Add(($"{device} {node.Id}", from.Part == Chip.Self ? inputs[from.Pin]
                    : DriverOfPart(from)));
            }
        }

        // What a canvas part puts out, found the same way the wires inside it were.
        int DriverOfPart(Source from)
        {
            var scope = root;
            var type = chip;
            var part = type.Parts.First(p => p.Id == from.Part);
            var pin = from.Pin;
            var group = indexOf[part.Id];
            while (symbols[part.Type] == Symbol.None)
            {
                scope = scope.Child(part.Id);
                type = part.Type;
                if (!type.Wires.TryGetValue(new Sink(Chip.Self, pin), out var inner) || inner.Part == Chip.Self) break;
                part = type.Parts.First(p => p.Id == inner.Part);
                pin = inner.Pin;
            }
            var slot = scope.SlotOf(symbols[part.Type] == Symbol.None ? new Source(Chip.Self, 0) : part.Output(pin));
            var found = drivers.FindIndex(d => d is not null && d.Slot == slot);
            return found >= 0 ? found : Signal(new Driver(slot, group, $"U{group + 1}"));
        }

        foreach (var block in top) Arrange(block);
        return Place(chip, top, inputs, sinks, drivers, Resolve);
    }

    /// <summary>Sizes a block and places what is inside it, using as little room as it reasonably can.</summary>
    private static void Arrange(Block block)
    {
        if (block.Gate != Symbol.None) return;
        foreach (var child in block.Children) Arrange(child);
        block.Size = Pack(block.Children, ColumnGap, RowGap);
    }

    private static Vector2 Pack(Block[] blocks, float columnGap, float rowGap)
    {
        if (blocks.Length == 0) return GateSize;

        // As a logic drawing is usually made: columns, with signals running left to right.
        var size = Vector2.Zero;
        var x = 0f;
        var columns = blocks.GroupBy(b => b.Depth).OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
        var tallest = columns.Max(c => c.Sum(b => b.Size.Y + rowGap) - rowGap);
        foreach (var column in columns)
        {
            var width = column.Max(b => b.Size.X);
            var y = (tallest - column.Sum(b => b.Size.Y + rowGap) + rowGap) / 2;
            foreach (var block in column)
            {
                block.At = new Vector2(x, y);
                y += block.Size.Y + rowGap;
            }
            x += width + columnGap;
        }
        size = new Vector2(x - columnGap, tallest);
        if (size.X <= size.Y * 2.4f && size.Y <= size.X * 1.6f) return size;

        // A long chain or a tall stack wastes the screen, so it is folded into rows instead, in order.
        var area = blocks.Sum(b => (b.Size.X + columnGap) * (b.Size.Y + rowGap));
        var limit = Math.Max(blocks.Max(b => b.Size.X), MathF.Sqrt(area * 1.6f));
        var (left, top, height, right) = (0f, 0f, 0f, 0f);
        foreach (var block in blocks.OrderBy(b => b.Depth))
        {
            if (left > 0 && left + block.Size.X > limit)
            {
                (left, top, height) = (0, top + height + rowGap, 0);
            }
            block.At = new Vector2(left, top);
            left += block.Size.X + columnGap;
            height = Math.Max(height, block.Size.Y);
            right = Math.Max(right, left - columnGap);
        }
        return new Vector2(right, top + height);
    }

    private Drawing Place(Chip chip, Block[] top, int[] inputs, List<(string Terminal, int Signal)> sinks,
        List<Driver> drivers, Func<int, int> resolve)
    {
        var drawing = new Drawing(default, [], [], [], [], [], []);
        var pins = new List<(Vector2 At, int Signal, int Group)>();
        var boxes = new Dictionary<int, SKRect>(); // of the groups

        // Groups get an outline, with room for their name; then everything is packed like gates are.
        var framed = top.Select(b => b.Gate != Symbol.None ? b : new Block
        {
            Depth = b.Depth,
            Size = b.Size + new Vector2(2 * GroupPad, TitleRoom + 24),
            Children = [b],
        }).ToArray();
        var titles = chip.Parts.Select((p, i) => $"U{i + 1}  {p.Type.Name}").ToArray();
        var middle = Pack(framed, 56, 28);

        const float terminalWidth = 90;
        var names = chip.Inputs.Select(n => n.Split('[')[0]).Distinct().ToArray();
        var ends = sinks.Select(s => s.Terminal).Distinct().ToArray();
        var origin = new Vector2(terminalWidth + 60, 0);
        var height = Math.Max(middle.Y, 40 * Math.Max(names.Length, ends.Length));

        void Put(Block block, Vector2 at, int group)
        {
            if (block.Gate == Symbol.None)
            {
                foreach (var child in block.Children) Put(child, at + child.At, group);
                return;
            }
            var feeds = block.Inputs.Select(i => resolve(i) is >= 0 and var r ? drivers[r].Slot : -1).ToArray();
            drawing.Gates.Add((block.Gate, at, drivers[block.Signal].Slot, feeds, block.Nands));
            drivers[block.Signal].At = at + new Vector2(GateSize.X, GateSize.Y / 2);
            var count = block.Inputs.Length;
            var inset = block.Gate is Symbol.Or or Symbol.Nor or Symbol.Xor or Symbol.Xnor ? 3 : 0;
            for (var i = 0; i < count; i++)
                pins.Add((at + new Vector2(inset, GateSize.Y * (i + 0.5f) / count), block.Inputs[i], group));
        }

        var down = new Vector2(0, (height - middle.Y) / 2);
        for (var i = 0; i < framed.Length; i++)
        {
            var at = origin + down + framed[i].At;
            if (top[i].Gate != Symbol.None)
            {
                // The gate that makes a constant 1 is fed by nothing. Alone in its column it would sit on the
                // line from an input to the chips, as if that went into it.
                if (top[i].Inputs.All(input => input < 0) && top.Count(b => b.Depth == top[i].Depth) == 1) at.Y += 2 * GateSize.Y;
                Put(top[i], at, -1);
                continue;
            }
            boxes[i] = SKRect.Create(at.X, at.Y, framed[i].Size.X, framed[i].Size.Y);
            drawing.Groups.Add((boxes[i], titles[i]));
            Put(top[i], at + new Vector2(GroupPad, TitleRoom + 12), i);
        }

        SKRect Terminal(string title, float x, int index, int count)
        {
            var rect = SKRect.Create(x, height * (index + 0.5f) / count - 13, terminalWidth, 26);
            drawing.Terminals.Add((rect, title));
            return rect;
        }
        var from = names.Select((n, i) => Terminal(n, 0, i, names.Length)).ToArray();
        for (var i = 0; i < inputs.Length; i++)
        {
            var rect = from[Array.IndexOf(names, chip.Inputs[i].Split('[')[0])];
            drivers[inputs[i]].At = new Vector2(rect.Right, rect.MidY);
        }
        var right = origin.X + middle.X + 60;
        var to = ends.Select((n, i) => Terminal(n, right, i, ends.Length)).ToArray();

        // Which outline connects to which, one line for each pair however many signals it carries.
        var buses = new Dictionary<(SKRect, SKRect), List<int>>();
        void Join(SKRect a, SKRect b, int slot)
        {
            if (!buses.TryGetValue((a, b), out var slots)) buses.Add((a, b), slots = []);
            if (!slots.Contains(slot)) slots.Add(slot);
        }
        SKRect BoxOf(Driver driver) => driver.Group >= 0 ? boxes[driver.Group]
            : from.FirstOrDefault(r => r.Right == driver.At.X && r.MidY == driver.At.Y);

        static Vector2[] Route(Vector2 a, Vector2 b)
        {
            if (b.X - a.X >= 8)
            {
                var turn = Math.Max(a.X + 4, b.X - 7 - Math.Abs((int)a.Y) % 4 * 5);
                return [a, new(turn, a.Y), new(turn, b.Y), b];
            }
            var between = (a.Y + b.Y) / 2 + (Math.Abs(a.Y - b.Y) < 2 ? 15 : 0); // back to the left
            return [a, new(a.X + 5, a.Y), new(a.X + 5, between), new(b.X - 5, between), new(b.X - 5, b.Y), b];
        }

        foreach (var (at, signal, group) in pins)
        {
            var resolved = resolve(signal);
            if (resolved < 0) continue;
            var driver = drivers[resolved];
            if (driver.Group == group) drawing.Wires.Add((driver.Slot, Route(driver.At, at)));
            else
            {
                drawing.Names.Add((driver.Slot, at, driver.Name));
                if (group >= 0 && BoxOf(driver) is { IsEmpty: false } source) Join(source, boxes[group], driver.Slot);
                else drawing.Wires.Add((driver.Slot, Route(driver.At, at)));
            }
        }
        foreach (var (terminal, signal) in sinks)
        {
            var resolved = resolve(signal);
            if (resolved < 0) continue;
            var driver = drivers[resolved];
            if (BoxOf(driver) is { IsEmpty: false } source) Join(source, to[Array.IndexOf(ends, terminal)], driver.Slot);
            else Join(SKRect.Create(driver.At.X - 1, driver.At.Y - 1, 1, 2), to[Array.IndexOf(ends, terminal)], driver.Slot);
        }

        var lane = 0;
        foreach (var ((a, b), slots) in buses)
        {
            var start = new Vector2(a.Right, a.MidY);
            var end = new Vector2(b.Left, b.MidY);
            var turn = end.X - 10 - lane++ % 5 * 8;
            var under = Math.Max(a.Bottom, b.Bottom) + 8 + lane % 4 * 6;
            drawing.Buses.Add((slots.ToArray(), end.X - start.X >= 56
                ? [start, new(turn, start.Y), new(turn, end.Y), end]
                : [start, new(start.X + 10, start.Y), new(start.X + 10, under), new(end.X - 10, under), new(end.X - 10, end.Y), end]));
        }

        return drawing with { Size = new Vector2(right + terminalWidth, height + 30) };
    }

    private readonly record struct Nand(int A, int B, int Slot); // inputs: a NAND, or -1 - pin of the gate

    /// <summary>Opens a gate's chip right down, and lays its NANDs out within the gate's own footprint.</summary>
    private static Inside LookInside(Chip chip, Scope scope, int outputSlot)
    {
        var nands = new List<Nand>();
        // Never anything with a loop in it, so every part can be worked out from the ones before it.
        int[] Open(Chip type, Scope inside, int[] inputs)
        {
            var results = new Dictionary<int, int[]>();
            int From(Source source) => source.Part == Chip.Self ? inputs[source.Pin] : Part(source.Part)[source.Pin];
            int[] Part(int id)
            {
                if (results.TryGetValue(id, out var known)) return known;
                var part = type.Parts.First(p => p.Id == id);
                var arguments = Enumerable.Range(0, part.Type.Inputs.Count)
                    .Select(i => type.Wires.TryGetValue(part.Input(i), out var s) ? From(s) : int.MinValue).ToArray();
                if (!part.Type.IsPrimitive) return results[id] = Open(part.Type, inside.Child(id), arguments);
                nands.Add(new Nand(arguments[0], arguments[1], inside.SlotOf(part.Out)));
                return results[id] = [nands.Count - 1];
            }
            foreach (var part in type.Parts) Part(part.Id);
            return Enumerable.Range(0, type.Outputs.Count)
                .Select(i => type.Wires.TryGetValue(new Sink(Chip.Self, i), out var s) ? From(s) : int.MinValue).ToArray();
        }
        var result = Open(chip, scope, Enumerable.Range(0, chip.Inputs.Count).Select(i => -1 - i).ToArray())[0];

        var depths = new int[nands.Count];
        for (var i = 0; i < nands.Count; i++) // a NAND is always added after the ones feeding it
            depths[i] = new[] { nands[i].A, nands[i].B }.Where(n => n >= 0).Select(n => depths[n] + 1).DefaultIfEmpty(0).Max();
        var columns = depths.DefaultIfEmpty().Max() + 1;
        var width = GateSize.X / columns;

        var rects = new SKRect[nands.Count];
        foreach (var column in Enumerable.Range(0, nands.Count).GroupBy(i => depths[i]))
        {
            var row = GateSize.Y / column.Count();
            var size = Math.Min(width * 0.6f, row * 1.1f);
            var y = 0f;
            foreach (var i in column)
            {
                rects[i] = SKRect.Create(column.Key * width + (width - size) / 2,
                    y + (row - size * 0.66f) / 2, size, size * 0.66f);
                y += row;
            }
        }

        var wires = new List<(int, Vector2[])>();
        void Wire(int from, Vector2 to, int slot)
        {
            if (from == int.MinValue) return;
            var start = from >= 0 ? new Vector2(rects[from].Right, rects[from].MidY)
                : new Vector2(0, GateSize.Y * (-1 - from + 0.5f) / chip.Inputs.Count);
            var turn = (start.X + to.X) / 2 - (from < 0 ? (-1 - from) * 0.5f : 0);
            wires.Add((slot, [start, new(turn, start.Y), new(turn, to.Y), to]));
        }
        // Slot -1 - pin stands for whatever drives that input of the gate.
        int SlotOfSignal(int from) => from >= 0 ? nands[from].Slot : from;
        for (var i = 0; i < nands.Count; i++)
        {
            Wire(nands[i].A, new Vector2(rects[i].Left, rects[i].Top + rects[i].Height * 0.25f), SlotOfSignal(nands[i].A));
            Wire(nands[i].B, new Vector2(rects[i].Left, rects[i].Top + rects[i].Height * 0.75f), SlotOfSignal(nands[i].B));
        }
        Wire(result, new Vector2(GateSize.X, GateSize.Y / 2), outputSlot);

        return new Inside(rects.Select((r, i) => (r, nands[i].Slot)).ToList(), wires);
    }

    // ---- drawing --------------------------------------------------------------------------

    private void DrawView(SKCanvas canvas)
    {
        var drawing = _view!.Drawing;
        var thin = Math.Min(1.2f, 2.2f / _zoom); // wires stay slim however close the view is
        var from = ToWorld(Vector2.Zero);
        var to = ToWorld(_viewport);
        var visible = new SKRect(from.X, from.Y, to.X, to.Y);
        var live = WireColor(true);
        var quiet = Mix(Low, Background, 0.45f);
        bool High(int slot) => _session.ReadSlot(slot);
        bool Seen(ReadOnlySpan<Vector2> path)
        {
            var (low, high) = (path[0], path[0]);
            foreach (var point in path) (low, high) = (Vector2.Min(low, point), Vector2.Max(high, point));
            return low.X <= visible.Right && high.X >= visible.Left && low.Y <= visible.Bottom && high.Y >= visible.Top;
        }

        foreach (var (rect, _) in drawing.Groups)
        {
            _fill.Color = Panel;
            canvas.DrawRoundRect(rect, 6, 6, _fill);
            _stroke.Color = Edge;
            _stroke.StrokeWidth = 1;
            canvas.DrawRoundRect(rect, 6, 6, _stroke);
        }

        foreach (var (slots, path) in drawing.Buses)
        {
            var on = slots.Any(High);
            DrawLines(canvas, path, slots.Length > 1
                ? WireColor(on) : on ? live : quiet, Math.Min(slots.Length > 1 ? 4 : 1.5f, (slots.Length > 1 ? 7 : 3) / _zoom));
        }

        foreach (var lit in new[] { false, true }) // live ones on top
            foreach (var (slot, path) in drawing.Wires)
                if (High(slot) == lit && Seen(path)) DrawLines(canvas, path, lit ? live : quiet, thin);

        foreach (var (slot, at, name) in drawing.Names)
        {
            if (!visible.Contains(at.X, at.Y)) continue;
            var color = High(slot) ? live : quiet;
            DrawLines(canvas, [at - new Vector2(6, 0), at], color, thin);
            if (_zoom >= 0.7f) DrawText(canvas, name, at + new Vector2(-8, 3), High(slot) ? live : Muted, SKTextAlign.Right, _small);
        }

        foreach (var (gate, at, slot, feeds, nands) in drawing.Gates)
        {
            var rect = SKRect.Create(at.X, at.Y, GateSize.X, GateSize.Y);
            if (!visible.IntersectsWith(rect)) continue;
            if (_zoom < NandZoom || nands is null) DrawGate(canvas, rect, gate, High(slot) ? live : quiet);
            else DrawNands(canvas, rect, nands, feeds, High, live, quiet);
        }

        // Names of groups and pins stay readable however far out the view is.
        var scale = Math.Clamp(1 / _zoom, 1, 4);
        void Title(string text, Vector2 at, float room)
        {
            var fit = Math.Max(1, Math.Min(scale, room / _font.MeasureText(text)));
            canvas.Save();
            canvas.Translate(at.X, at.Y);
            canvas.Scale(fit);
            DrawText(canvas, text, Vector2.Zero, Text, SKTextAlign.Center);
            canvas.Restore();
        }
        foreach (var (rect, title) in drawing.Groups) Title(title, new Vector2(rect.MidX, rect.Top + 16), rect.Width + 40);
        foreach (var (rect, title) in drawing.Terminals)
        {
            _fill.Color = Body;
            canvas.DrawRoundRect(rect, 5, 5, _fill);
            Title(title, new Vector2(rect.MidX, rect.MidY + 5), rect.Width);
        }
    }

    private void DrawNands(SKCanvas canvas, SKRect rect, Inside inside, int[] feeds,
        Func<int, bool> high, SKColor live, SKColor quiet)
    {
        var at = new Vector2(rect.Left, rect.Top);
        _stroke.Color = Outline; // shows which gate these NANDs make up
        _stroke.StrokeWidth = 0.25f;
        canvas.DrawRoundRect(rect, 1.5f, 1.5f, _stroke);

        Span<Vector2> points = stackalloc Vector2[4];
        foreach (var (slot, path) in inside.Wires)
        {
            var real = slot >= 0 ? slot : feeds[-1 - slot];
            for (var i = 0; i < path.Length; i++) points[i] = at + path[i];
            DrawLines(canvas, points, real >= 0 && high(real) ? live : quiet, 0.35f);
        }
        foreach (var (gate, slot) in inside.Gates)
        {
            var box = SKRect.Create(at.X + gate.Left, at.Y + gate.Top, gate.Width, gate.Height);
            DrawGate(canvas, box, Symbol.Nand, high(slot) ? live : quiet);
        }
    }

    private static Symbol SymbolOf(string gate) => Enum.Parse<Symbol>(Project.TitleOf(gate), ignoreCase: true);

    private void DrawGate(SKCanvas canvas, SKRect rect, Symbol gate, SKColor signal) =>
        DrawGate(canvas, rect, gate, signal, Card, Ink);

    private void DrawGate(SKCanvas canvas, SKRect rect, Symbol gate, SKColor signal, SKColor fill, SKColor edge,
        float line = 1.3f)
    {
        // Everything is drawn in proportion, so that a gate can be any size.
        var unit = rect.Width / GateSize.X;
        var (left, top, bottom, middle) = (rect.Left, rect.Top, rect.Bottom, rect.MidY);
        var tip = rect.Right - 7 * unit; // room for the bubble
        var half = rect.Width * 0.35f;
        using var builder = new SKPathBuilder();
        builder.MoveTo(left, top);
        switch (gate)
        {
            case Symbol.Not:
                builder.LineTo(tip, middle);
                builder.LineTo(left, bottom);
                break;
            case Symbol.And or Symbol.Nand:
                builder.LineTo(left + half, top);
                builder.CubicTo(tip + 3 * unit, top, tip + 3 * unit, bottom, left + half, bottom);
                builder.LineTo(left, bottom);
                break;
            default: // the pointed shape of OR and XOR
                builder.QuadTo(left + 18 * unit, top, tip, middle);
                builder.QuadTo(left + 18 * unit, bottom, left, bottom);
                builder.QuadTo(left + 7 * unit, middle, left, top);
                break;
        }
        builder.Close();
        using var path = builder.Detach();
        _fill.Color = fill;
        canvas.DrawPath(path, _fill);
        _stroke.Color = edge;
        _stroke.StrokeWidth = line * unit;
        canvas.DrawPath(path, _stroke);

        if (gate is Symbol.Xor or Symbol.Xnor)
        {
            using var back = new SKPathBuilder();
            back.MoveTo(left - 4 * unit, top);
            back.QuadTo(left + 3 * unit, middle, left - 4 * unit, bottom);
            using var curve = back.Detach();
            canvas.DrawPath(curve, _stroke);
        }
        if (gate is Symbol.Not or Symbol.Nand or Symbol.Nor or Symbol.Xnor)
        {
            _fill.Color = signal;
            canvas.DrawCircle(tip + 3 * unit, middle, 3 * unit, _fill);
            DrawLines(canvas, [new(tip + 6 * unit, middle), new(rect.Right, middle)], signal, 1.2f * unit);
        }
        else DrawLines(canvas, [new(tip, middle), new(rect.Right, middle)], signal, 1.2f * unit);
    }
}
