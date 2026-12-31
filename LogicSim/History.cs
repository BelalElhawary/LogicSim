using System.Numerics;
using LogicSim.Core;

namespace LogicSim;

// Undo, redo and the clipboard.
public sealed partial class Editor
{
    private const int HistoryLimit = 200;
    private const long HistorySize = 40_000_000; // characters; a large ROM is in every step
    private const float CopyOffset = 25;

    private readonly List<string> _undo = [];
    private readonly List<string> _redo = [];
    private Circuit _tracked = null!; // whose history this is
    private string _present = "";
    private Circuit? _clipboard;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    // History belongs to one circuit, and is only good while the chips it mentions stay as they are.
    private void ResetHistory()
    {
        _undo.Clear();
        _redo.Clear();
        _tracked = Canvas;
        _present = Canvas.ToJson();
    }

    /// <summary>Called after every finished action, so that each one is a single step to undo.</summary>
    private void Commit()
    {
        if (_drag != Drag.None) return;
        if (Canvas != _tracked)
        {
            ResetHistory();
            return;
        }

        var now = Canvas.ToJson();
        if (now == _present) return;
        if (Essence(now) != Essence(_present))
        {
            _undo.Add(_present);
            while (_undo.Count > HistoryLimit || _undo.Count > 1 && _undo.Sum(u => (long)u.Length) > HistorySize) _undo.RemoveAt(0);
            _redo.Clear();
        }
        _present = now;
    }

    // Flipping an input is using the circuit, not editing it.
    private static string Essence(string json)
    {
        var circuit = Circuit.FromJson(json);
        foreach (var node in circuit.Nodes.Where(n => n.Kind != NodeKind.Constant)) node.Value = 0;
        circuit.NextId = 0;
        return circuit.ToJson();
    }

    // What the simulation depends on; anything else can change without losing what is in memory.
    private static string Logic(Circuit circuit) => string.Join(';',
        circuit.Nodes.Select(n => $"{n.Id},{n.Kind},{n.Type},{n.Width},{n.IsClock},{n.Data},{n.Address},{n.Size},{n.Leg}," +
            (n.Kind == NodeKind.Constant ? $"{n.Value}" : n.Kind == NodeKind.Label ? n.Label : "")).Order()
            .Concat(circuit.Wires.Select(w => $"{w.From},{w.FromPin},{w.To},{w.ToPin}").Order()));

    public void Undo() => Step(_undo, _redo);
    public void Redo() => Step(_redo, _undo);

    private void Step(List<string> from, List<string> to)
    {
        if (_drag != Drag.None || from.Count == 0) return;

        var restored = Circuit.FromJson(from[^1]);
        from.RemoveAt(from.Count - 1);
        to.Add(_present);

        foreach (var node in restored.Nodes) // inputs stay as they are set now
            if (Canvas.Find(node.Id) is { Kind: NodeKind.Input } current && current.Width == node.Width)
                node.Value = current.Value;

        var rebuild = Logic(restored) != Logic(Canvas);
        (Canvas.Nodes, Canvas.Wires, Canvas.NextId) = (restored.Nodes, restored.Wires, restored.NextId);
        _present = Canvas.ToJson();

        _selected.RemoveWhere(id => Canvas.Find(id) is null);
        _selectedWire = null;
        _point = -1;
        DropWire();
        Dirty = true;
        _chipChanged = true;
        if (rebuild) Rebuild();
    }

    /// <summary>Puts everything back to where it was before the drag that is going on.</summary>
    private void CancelDrag()
    {
        var wire = _selectedWire is null ? -1 : Canvas.Wires.FindIndex(w => ReferenceEquals(w, _selectedWire));
        if (_drag is Drag.Nodes or Drag.Bend or Drag.Run)
        {
            // Only places change during a drag, so there is nothing to compile again.
            var before = Circuit.FromJson(_present);
            (Canvas.Nodes, Canvas.Wires) = (before.Nodes, before.Wires);
            if (wire >= 0) _selectedWire = Canvas.Wires[wire];
            _point = -1;
        }
        _drag = Drag.None;
        DropWire();
    }

    // ---- clipboard ------------------------------------------------------------------------

    /// <summary>The selected parts and the wires among them.</summary>
    private Circuit? Selection()
    {
        if (_selected.Count == 0) return null;
        var copy = Circuit.FromJson(Canvas.ToJson());
        copy.Nodes.RemoveAll(n => !_selected.Contains(n.Id));
        copy.Wires.RemoveAll(w => !_selected.Contains(w.From) || !_selected.Contains(w.To));
        return copy;
    }

    private void Copy()
    {
        if (Selection() is not { } copy) return;
        _clipboard = copy;
        _message = copy.Nodes.Count == 1 ? "Copied 1 part." : $"Copied {copy.Nodes.Count} parts.";
    }

    private void Cut()
    {
        if (_selected.Count == 0) return;
        Copy();
        DeleteSelection();
    }

    /// <summary>Pastes with the top left part at a point, or else just beside where it was copied from.</summary>
    private void Paste(Vector2? at)
    {
        if (_clipboard is { } clipboard) Insert(clipboard, at);
    }

    private void Duplicate()
    {
        if (Selection() is { } copy) Insert(copy, null); // leaves the clipboard alone
    }

    private void Insert(Circuit fragment, Vector2? at)
    {
        var source = Circuit.FromJson(fragment.ToJson()); // every paste needs its own parts
        // A chip may be gone since it was copied, or be the one that is open now.
        var nodes = source.Nodes.Where(n => n.Kind != NodeKind.Chip ||
            ((Project.IsStock(n.Type) || Project.ChipNames.Contains(n.Type)) && Project.CanPlace(n.Type))).ToList();
        if (nodes.Count < source.Nodes.Count) _message = "Some chips cannot be placed here and were left out.";
        if (nodes.Count == 0) return;

        FreeCopiedLabels(source, nodes);
        var shift = at is { } point
            ? point - new Vector2(nodes.Min(n => n.X), nodes.Min(n => n.Y))
            : new Vector2(CopyOffset);
        shift = Snap(shift); // whole grid steps, so that pins which were on the grid stay on it
        var ids = new Dictionary<int, int>();
        ClearSelection();
        foreach (var node in nodes)
        {
            var old = node.Id;
            node.Id = Canvas.NextId++;
            node.X += shift.X;
            node.Y += shift.Y;
            if (node.Kind is NodeKind.Input or NodeKind.Output &&
                Canvas.Nodes.Any(n => n.Kind == node.Kind && n.Label == node.Label))
                node.Label = NextLabel(node.Kind == NodeKind.Input ? "in" : "out", node.Kind);
            ids.Add(old, node.Id);
            Canvas.Nodes.Add(node);
            _selected.Add(node.Id);
        }

        foreach (var wire in source.Wires)
        {
            if (!ids.TryGetValue(wire.From, out var from) || !ids.TryGetValue(wire.To, out var to)) continue;
            var bends = wire.Bends?.Select(b => new Bend(b.X + shift.X, b.Y + shift.Y)).ToList();
            Canvas.Wires.Add(wire with { From = from, To = to, Bends = bends });
        }
        Project.Prune(Canvas); // a chip's pins may have changed since
        DropWire();
        _placing = null;
        Changed();
    }
}
