using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

/// <summary>What the pointer should look like, to show what pressing it would take hold of.</summary>
public enum PointerShape { Arrow, Hand, Cross, LeftRight, UpDown, Text }

// Everything about wires: drawing them from pin to pin, moving their runs and points, and putting
// an end on another pin. The router decides where a wire without points of its own goes.
public sealed partial class Editor
{
    private readonly WireRouter _router = new();

    private PinRef? _wireStart;                       // where the wire being drawn began
    private readonly List<Vector2> _waypoints = [];   // the points it has been given so far, from there on
    private Wire? _selectedWire;
    private int _point = -1;                          // the point of the selected wire last pressed
    private PinRef? _movingEnd;                       // the end of the selected wire being moved to another pin

    // How the selected wire was when it was pressed. A drag always starts over from this.
    private List<Bend> _bendsBefore = [];
    private Vector2[] _cornersBefore = [];
    private int _run;          // the line between two of those corners that is being dragged
    private int _grabbed;      // the point that is being dragged, counted among those
    private int _newBend = -1; // where a new point goes once the pointer moves

    private (Wire Wire, long At, Vector2 Where)? _wirePressed; // to notice a double click

    private static Vector2 At(Bend bend) => new(bend.X, bend.Y);
    private static Bend BendTo(Vector2 point) => new(point.X, point.Y);

    // ---- where wires run ------------------------------------------------------------------

    private bool _routed; // a frame is being drawn, and has seen to the routes already

    private void RouteWires(long milliseconds = long.MaxValue)
    {
        if (_routed) return;
        var parts = Canvas.Nodes.Where(n => n.Kind != NodeKind.Note).Select(n =>
        {
            var size = SizeOf(n);
            return (n.Id, SKRect.Create(n.X, n.Y, size.X, size.Y));
        }).ToArray();
        _router.Update(parts, Canvas.Wires.Select(w => new WireRouter.Request(w,
            PinPosition(NodeOf(w.From), w.FromPin, true), PinPosition(NodeOf(w.To), w.ToPin, false),
            ThicknessOf(WidthOf(w)))).ToArray(), Ortho, milliseconds);
    }

    /// <summary>The corners of a wire, from its output pin to its input pin.</summary>
    public IReadOnlyList<Vector2> WirePath(Wire wire)
    {
        using var _ = Indexed();
        RouteWires();
        return WireRouter.Simplify(_router[wire].Points);
    }

    private static float DistanceTo(Vector2 point, Vector2 a, Vector2 b)
    {
        var line = b - a;
        var along = Math.Clamp(Vector2.Dot(point - a, line) / Math.Max(1e-6f, line.LengthSquared()), 0, 1);
        return Vector2.Distance(point, a + line * along);
    }

    /// <summary>The wire nearest to a point, if one is in reach, and how many of its points come before there.</summary>
    private (Wire Wire, int After)? WireAt(Vector2 world)
    {
        using var _ = Indexed();
        RouteWires();
        (Wire, int)? found = null;
        var nearest = float.MaxValue;
        foreach (var wire in Canvas.Wires)
        {
            var (path, after) = _router[wire];
            var reach = Math.Max(6 / _zoom, ThicknessOf(WidthOf(wire)) / 2 + 2);
            for (var i = 1; i < path.Length; i++)
            {
                var distance = DistanceTo(world, path[i - 1], path[i]);
                if (distance > reach) continue;
                // Where wires share a line the selected one keeps hold, and otherwise the one on top.
                if (ReferenceEquals(wire, _selectedWire)) distance -= reach;
                if (distance > nearest || distance == nearest && found is var (same, _) && ReferenceEquals(same, wire)) continue;
                nearest = distance;
                found = (wire, after[i - 1]);
            }
        }
        return found;
    }

    private int BendAt(Wire wire, Vector2 world)
    {
        var reach = Math.Max(PinRadius + 4, 7 / _zoom);
        var best = -1;
        for (var i = 0; i < wire.Bends?.Count; i++)
        {
            var distance = Vector2.Distance(world, At(wire.Bends[i]));
            if (distance > reach) continue;
            (best, reach) = (i, distance);
        }
        return best;
    }

    // ---- points of a wire -----------------------------------------------------------------

    // Where wires run changes nothing about the circuit, so it is saved without compiling again.
    private void WireMoved()
    {
        Dirty = true;
        _chipChanged = true;
    }

    private static void SetBends(Wire wire, IEnumerable<Vector2> points)
    {
        var bends = points.Select(BendTo).ToList();
        wire.Bends = bends.Count > 0 ? bends : null;
    }

    /// <summary>Gives a wire a point of its own at a place on it, without changing how it runs.</summary>
    private void AddBend(Wire wire, Vector2 world)
    {
        RouteWires();
        // The corners it has now become its own, or it would find another way through the new point.
        var own = (wire.Bends ?? []).Select(At).ToHashSet();
        var corners = Ortho ? WireRouter.Simplify(_router[wire].Points, own.Contains).ToList() : [.. _router[wire].Points];
        if (!Ortho) corners = [corners[0], .. (wire.Bends ?? []).Select(At), corners[^1]];

        var at = Enumerable.Range(1, corners.Count - 1).MinBy(i => DistanceTo(world, corners[i - 1], corners[i]));
        var (a, b) = (corners[at - 1], corners[at]);
        var place = Snap(world);
        if (Ortho) // on the line, whichever way that runs
            place = WireRouter.Level(a.Y, b.Y)
                ? new Vector2(Math.Clamp(place.X, Math.Min(a.X, b.X), Math.Max(a.X, b.X)), a.Y)
                : new Vector2(a.X, Math.Clamp(place.Y, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y)));
        corners.Insert(at, place);
        SetBends(wire, corners.Skip(1).SkipLast(1));
        _point = at - 1;
        WireMoved();
    }

    private void RemoveBend(Wire wire, int bend)
    {
        wire.Bends!.RemoveAt(bend);
        if (wire.Bends.Count == 0) wire.Bends = null;
        _point = -1;
        WireMoved();
    }

    /// <summary>Forgets a wire's points, so that it finds its own way again.</summary>
    private void Straighten(Wire wire)
    {
        wire.Bends = null;
        _point = -1;
        WireMoved();
    }

    // ---- pressing and dragging ------------------------------------------------------------

    private void SelectWire(Wire wire)
    {
        ClearSelection();
        _selectedWire = wire;
    }

    private void PressWire(Wire wire, int after, Vector2 world)
    {
        SelectWire(wire);
        var existing = BendAt(wire, world);
        if (_wirePressed is var (last, at, where) && ReferenceEquals(last, wire) &&
            Environment.TickCount64 - at < DoubleClickTime && Vector2.Distance(where, _pressedAt) <= DragThreshold)
        {
            _wirePressed = null;
            if (existing >= 0) RemoveBend(wire, existing);
            else AddBend(wire, world);
            return;
        }
        _wirePressed = (wire, Environment.TickCount64, _pressedAt);

        _point = _grabbed = existing;
        _bendsBefore = [.. wire.Bends ?? []];
        _cornersBefore = WireRouter.Simplify(_router[wire].Points);
        _newBend = existing < 0 ? after : -1;
        _drag = existing < 0 && Ortho ? Drag.Run : Drag.Bend;
        if (_drag == Drag.Run)
            _run = Enumerable.Range(0, _cornersBefore.Length - 1)
                .MinBy(i => DistanceTo(world, _cornersBefore[i], _cornersBefore[i + 1]));
    }

    private void DragBend(Wire wire, Vector2 to)
    {
        if (_newBend >= 0)
        {
            _bendsBefore.Insert(_newBend, BendTo(to));
            (_grabbed, _newBend) = (_newBend, -1);
        }
        var bends = _bendsBefore.Select(At).ToArray();
        var old = bends[_grabbed];
        bends[_grabbed] = to;
        _point = _grabbed;

        if (Ortho)
        {
            // At a corner the lines on both sides come along, so that no new corners appear.
            var (start, end) = (_cornersBefore[0], _cornersBefore[^1]);
            var before = _grabbed > 0 ? bends[_grabbed - 1] : new Vector2(start.X + WireRouter.Lead, start.Y);
            var after = _grabbed < bends.Length - 1 ? bends[_grabbed + 1] : new Vector2(end.X - WireRouter.Lead, end.Y);
            var upThenAcross = WireRouter.Level(before.X, old.X) && WireRouter.Level(after.Y, old.Y);
            var acrossThenUp = WireRouter.Level(before.Y, old.Y) && WireRouter.Level(after.X, old.X);
            if (upThenAcross != acrossThenUp)
            {
                if (_grabbed > 0) bends[_grabbed - 1] = upThenAcross ? before with { X = to.X } : before with { Y = to.Y };
                if (_grabbed < bends.Length - 1) bends[_grabbed + 1] = upThenAcross ? after with { Y = to.Y } : after with { X = to.X };
            }
            else if (!upThenAcross) PullOut(ref bends, before, old, after, to);
        }
        SetBends(wire, bends);
        WireMoved();
    }

    // A point in the middle of a line, pulled aside, takes the stretch around it along: half way to either end.
    private void PullOut(ref Vector2[] bends, Vector2 before, Vector2 old, Vector2 after, Vector2 to)
    {
        var upright = WireRouter.Level(before.X, old.X) && WireRouter.Level(after.X, old.X) && !WireRouter.Level(to.X, old.X);
        var level = WireRouter.Level(before.Y, old.Y) && WireRouter.Level(after.Y, old.Y) && !WireRouter.Level(to.Y, old.Y);
        if (!upright && !level) return;

        var (near, far) = ((before + to) / 2, (to + after) / 2);
        Vector2[] stretch = upright
            ? [new(old.X, near.Y), new(to.X, near.Y), to, new(to.X, far.Y), new(old.X, far.Y)]
            : [new(near.X, old.Y), new(near.X, to.Y), to, new(far.X, to.Y), new(far.X, old.Y)];
        bends = [.. bends[.._grabbed], .. stretch, .. bends[(_grabbed + 1)..]];
        _point = _grabbed + 2;
    }

    // Moves one line of a wire sideways. What it joins to gets longer or shorter, and all stays square.
    private void DragRun(Wire wire, Vector2 to)
    {
        var corners = _cornersBefore;
        var (a, b) = (corners[_run], corners[_run + 1]);
        var (start, end) = (corners[0], corners[^1]);
        var (first, last) = (_run == 0, _run == corners.Length - 2);
        var level = WireRouter.Level(a.Y, b.Y);

        if (level ? WireRouter.Level(to.Y, a.Y) : WireRouter.Level(to.X, a.X)) // back where it was
        {
            wire.Bends = _bendsBefore.Count > 0 ? [.. _bendsBefore] : null;
            return;
        }
        if (level)
        {
            (a.Y, b.Y) = (to.Y, to.Y);
            // The pins stay where they are, so a line that ends in one leaves a short piece behind.
            var gap = end.X - start.X;
            var lead = first && last && gap is > 0 and < 3 * WireRouter.Lead ? gap / 3 : WireRouter.Lead;
            if (first) a.X = b.X - a.X is > 0 and < WireRouter.Lead and var room ? a.X + room / 2 : a.X + lead;
            if (last) b.X = !first && end.X - corners[_run].X is > 0 and < WireRouter.Lead and var left ? b.X - left / 2 : b.X - lead;
        }
        else
        {
            if (_run == 1) to.X = Math.Max(to.X, start.X + GridStep);
            if (_run == corners.Length - 3) to.X = Math.Min(to.X, end.X - GridStep);
            (a.X, b.X) = (to.X, to.X);
        }

        Vector2[] moved = [.. corners[..Math.Max(1, _run)], a, b, .. corners[Math.Min(corners.Length - 1, _run + 2)..]];
        SetBends(wire, moved.Skip(1).SkipLast(1));
        WireMoved();
    }

    // After a drag: points that no longer make a difference are dropped.
    private void TidyWire(Wire wire, bool run)
    {
        if (wire.Bends is not { } bends) return;
        var (start, end) = (PinPosition(NodeOf(wire.From), wire.FromPin, true), PinPosition(NodeOf(wire.To), wire.ToPin, false));
        if (run)
        {
            SetBends(wire, WireRouter.Simplify([start, .. bends.Select(At), end]).Skip(1).SkipLast(1));
            return;
        }
        if (_point < 0 || _point >= bends.Count) return;
        Vector2[] Shape(IReadOnlyList<Bend> through) => WireRouter.Simplify(_router.Preview(start, end, through).Points);
        var without = bends.Where((_, i) => i != _point).ToArray();
        if (Shape(bends).SequenceEqual(Shape(without))) RemoveBend(wire, _point);
    }

    /// <summary>Moves along the points of a wire that are level with a pin that moves, so that it stays square.</summary>
    private void Stretch(Wire wire, Vector2 pin, Vector2 move, bool outputEnd)
    {
        if (!Ortho || move.Y == 0 || wire.Bends is not { } bends) return;
        for (var n = 0; n < bends.Count; n++)
        {
            var i = outputEnd ? n : bends.Count - 1 - n;
            if (!WireRouter.Level(bends[i].Y, pin.Y)) return;
            bends[i] = bends[i] with { Y = bends[i].Y + move.Y };
        }
    }

    /// <summary>Lets the wires follow when the selected parts move.</summary>
    private void MoveWires(Vector2 move)
    {
        foreach (var wire in Canvas.Wires)
        {
            if (wire.Bends is null) continue;
            var (from, to) = (_selected.Contains(wire.From), _selected.Contains(wire.To));
            if (from && to) // between two parts that move together it keeps its shape
                for (var i = 0; i < wire.Bends.Count; i++) wire.Bends[i] = BendTo(At(wire.Bends[i]) + move);
            else if (from) Stretch(wire, PinPosition(NodeOf(wire.From), wire.FromPin, true), move, true);
            else if (to) Stretch(wire, PinPosition(NodeOf(wire.To), wire.ToPin, false), move, false);
        }
    }

    // ---- joining pins ---------------------------------------------------------------------

    private void StartWire(PinRef pin)
    {
        ClearSelection();
        _waypoints.Clear();
        _wireStart = pin;
        _drag = Drag.Wire;
    }

    private void DropWire()
    {
        _wireStart = null;
        _movingEnd = null;
        _waypoints.Clear();
    }

    /// <summary>The nearest pin that will do, from further away than when starting a wire.</summary>
    private PinRef? PinNear(Vector2 world, Func<PinRef, bool> suits) =>
        NearestPin(world, Math.Clamp(12 / _zoom, 12, 40), suits);

    // What the wire being drawn, or the end being moved, would go to if it were let go of here.
    private PinRef? Target(Vector2 world)
    {
        if (_movingEnd is { } end) return PinNear(world, p => p != end && p != FarEnd(end));
        if (_wireStart is not { } start) return null;
        return PinNear(world, p => CanJoin(start, p));
    }

    // The end of the selected wire that is not being moved.
    private PinRef? FarEnd(PinRef end) => _selectedWire is not { } wire ? null
        : end.IsOutput ? new PinRef(wire.To, wire.ToPin, false) : new PinRef(wire.From, wire.FromPin, true);

    // Something that needs a signal can also be dropped on another wire, and takes it from there.
    private PinRef? SignalAt(Vector2 world) =>
        (_movingEnd is not null || _wireStart is { IsOutput: false }) && NodeAt(world) is null &&
        WireAt(world) is var (wire, _) && !(_movingEnd.HasValue && ReferenceEquals(wire, _selectedWire))
            ? new PinRef(wire.From, wire.FromPin, true) : null;

    private int WidthOf(PinRef pin)
    {
        var pins = PinsOf(NodeOf(pin.Node));
        return (pin.IsOutput ? pins.Outputs : pins.Inputs)[pin.Pin].Width;
    }

    // Any two pins but two outputs, which would be two things driving one wire.
    private static bool CanJoin(PinRef a, PinRef b) => a != b && !(a.IsOutput && b.IsOutput);

    /// <summary>A click while a wire is being drawn by clicking, anywhere but on a pin.</summary>
    private void PlaceWaypoint(Vector2 world)
    {
        if (SignalAt(world) is { } signal) Connect(_wireStart!.Value, signal);
        else if (NodeAt(world) is not null) _message = "Click a pin to finish the wire, or press Esc to drop it.";
        else
        {
            _waypoints.Add(Snap(world));
            _message = "Click a pin to finish. Backspace takes back a point, Esc drops the wire.";
        }
    }

    private bool WidthsMatch(PinRef from, PinRef to)
    {
        if (Adapt(from, to)) return true;
        var (fromWidth, toWidth) = (WidthOf(from), WidthOf(to));
        // The small pins of these can be made to fit.
        static string Regroup(string part, int bits) => $"Select the {part} and give each of its small pins {bits} bit{(bits == 1 ? "" : "s")}.";
        _message = NodeOf(from.Node) is { Kind: NodeKind.Split } split && toWidth < split.Width ? Regroup("Split", toWidth)
            : NodeOf(to.Node) is { Kind: NodeKind.Merge } merge && fromWidth < merge.Width ? Regroup("Merge", fromWidth)
            : $"A {fromWidth}-bit pin cannot connect to a {toWidth}-bit pin. Use Split or Merge.";
        return false;
    }

    private void Connect(PinRef a, PinRef b)
    {
        if (!a.IsOutput && !b.IsOutput) // two inputs: whatever feeds one is wired to the other as well
        {
            var (fed, other) = WireInto(a.Node, a.Pin) is { } first ? (first, b) : (WireInto(b.Node, b.Pin), a);
            DropWire();
            if (fed is null) _message = "Both of those are inputs. Wire a signal to one first, such as an Input.";
            else Connect(new PinRef(fed.From, fed.FromPin, true), other);
            return;
        }

        var (from, to) = a.IsOutput ? (a, b) : (b, a);
        var bends = _waypoints.Select(BendTo).ToList();
        if (_wireStart is { IsOutput: false }) bends.Reverse(); // it was drawn from the other end
        DropWire();
        if (!WidthsMatch(from, to)) return;

        var present = WireInto(to.Node, to.Pin);
        if (present is not null && (present.From, present.FromPin) == (from.Node, from.Pin))
        {
            // Nothing new for the circuit, so what is in memory is kept; at most the wire runs elsewhere.
            if (bends.Count == 0) return;
            present.Bends = bends;
            WireMoved();
            return;
        }
        Canvas.Connect(from.Node, from.Pin, to.Node, to.Pin);
        if (bends.Count > 0) Canvas.Wires[^1].Bends = bends;
        Changed();
    }

    /// <summary>Puts one end of a wire on another pin, and keeps the rest of it as it is.</summary>
    private void Reconnect(Wire wire, PinRef end, PinRef to)
    {
        if (to == end) return;
        var other = FarEnd(end)!.Value;
        if (!WidthsMatch(end.IsOutput ? to : other, end.IsOutput ? other : to)) return;

        var place = PinPosition(NodeOf(end.Node), end.Pin, end.IsOutput);
        var moved = end.IsOutput ? wire with { From = to.Node, FromPin = to.Pin } : wire with { To = to.Node, ToPin = to.Pin };
        moved.Bends = wire.Bends?.ToList();
        Stretch(moved, place, PinPosition(NodeOf(to.Node), to.Pin, to.IsOutput) - place, end.IsOutput);
        if (end.IsOutput) // the same signal looks the same
            moved.Color = Canvas.Wires.Find(w => w.From == to.Node && w.FromPin == to.Pin) is { } same ? same.Color : wire.Color;

        Canvas.Wires.RemoveAll(w => ReferenceEquals(w, wire) || w.To == moved.To && w.ToPin == moved.ToPin);
        Canvas.Wires.Add(moved);
        SelectWire(moved);
        Changed();
    }

    private void ReleaseWire(Vector2 world)
    {
        if (_wireStart is { } start && (Target(world) ?? SignalAt(world)) is { } pin) Connect(start, pin);
        DropWire();
    }

    private void ReleaseEnd(Vector2 world)
    {
        var to = Target(world) ?? SignalAt(world);
        if (_movingEnd is { } end && _selectedWire is { } wire)
        {
            // On the same kind of pin this end moves over. On the other kind it makes a wire between the two,
            // as from any other pin, so that a signal can be branched while one of its wires is selected.
            if (to is not { } pin) _message = "There is no pin there, so the wire stays as it was. Delete removes it.";
            else if (pin.IsOutput == end.IsOutput) Reconnect(wire, end, pin);
            else Connect(end, pin);
        }
        DropWire();
    }

    /// <summary>Which end of the selected wire is at a point.</summary>
    private PinRef? EndAt(Vector2 world)
    {
        if (_selectedWire is not { } wire || _wireStart is not null) return null;
        var reach = Math.Max(PinRadius + 4, 7 / _zoom);
        PinRef[] ends = [new(wire.From, wire.FromPin, true), new(wire.To, wire.ToPin, false)];
        foreach (var end in ends)
            if (Vector2.Distance(world, PinPosition(NodeOf(end.Node), end.Pin, end.IsOutput)) <= reach) return end;
        return null;
    }

    // ---- drawing --------------------------------------------------------------------------

    private Wire? _hovered; // the wire that pressing here would take hold of

    /// <summary>What the pointer should look like where it is now.</summary>
    public PointerShape Pointer { get; private set; }

    private void LookUnderPointer()
    {
        _hovered = null;
        Pointer = PointerShape.Arrow;
        if (_dialog is not null || _menu is not null || ShowingProjects || !IsOnCanvas(_mouse))
        {
            var over = Arrange().Widgets.LastOrDefault(w => w.Rect.Contains(_mouse.X, _mouse.Y));
            if (_dialog is { HasText: true } && over is null && FieldRect().Contains(_mouse.X, _mouse.Y)) Pointer = PointerShape.Text;
            else if (over is { Command.Dimmed: false }) Pointer = PointerShape.Hand;
            else if (_dialog is null && _menu is null && !ShowingProjects && _view is null && SearchRect().Contains(_mouse.X, _mouse.Y)) Pointer = PointerShape.Text;
            return;
        }
        if (_view is not null) return;
        if (Arrange().Widgets.Exists(w => w.Rect.Contains(_mouse.X, _mouse.Y))) // of the empty canvas
        {
            Pointer = PointerShape.Hand;
            return;
        }

        var world = ToWorld(_mouse);
        PointerShape Across(Vector2 a, Vector2 b) =>
            !Ortho ? PointerShape.Hand : WireRouter.Level(a.Y, b.Y) ? PointerShape.UpDown : PointerShape.LeftRight;

        if (_drag == Drag.Run) Pointer = Across(_cornersBefore[_run], _cornersBefore[_run + 1]);
        else if (_drag == Drag.Bend) Pointer = PointerShape.Hand;
        else if (_placing is not null || _wireStart is not null || _movingEnd is not null) Pointer = PointerShape.Cross;
        else if (_drag != Drag.None) return;
        else if (EndAt(world) is not null) Pointer = PointerShape.Hand;
        else if (PinAt(world) is not null) Pointer = PointerShape.Cross;
        else if (_selectedWire is { } shown && BendAt(shown, world) >= 0) Pointer = PointerShape.Hand;
        else if (NodeAt(world) is { } node) Pointer = FaceAt(node, world) is null ? PointerShape.Arrow : PointerShape.Hand;
        else if (WireAt(world) is var (wire, _))
        {
            _hovered = wire;
            var corners = WireRouter.Simplify(_router[wire].Points);
            var run = Enumerable.Range(1, corners.Length - 1).MinBy(i => DistanceTo(world, corners[i - 1], corners[i]));
            Pointer = Across(corners[run - 1], corners[run]);
        }
    }

    private void DrawWires(SKCanvas canvas, SKRect visible)
    {
        _used = Canvas.Wires.Select(w => (w.From, w.FromPin)).ToHashSet();
        _followed = _drag is Drag.None or Drag.Wire && _dialog is null && _menu is null
            ? SignalToFollow(IsOnCanvas(_mouse) && _placing is null ? PinAt(ToWorld(_mouse)) : null) : null;
        foreach (var wire in Canvas.Wires)
        {
            var path = _router[wire].Points;
            var (low, high) = (path[0], path[0]);
            foreach (var point in path) (low, high) = (Vector2.Min(low, point), Vector2.Max(high, point));
            if (low.X > visible.Right || high.X < visible.Left || low.Y > visible.Bottom || high.Y < visible.Top) continue;

            var width = WidthOf(wire);
            var on = ReadWire(wire) != 0;
            var color = ColorOf(wire, on);
            var followed = _followed == (wire.From, wire.FromPin);
            if (ReferenceEquals(wire, _selectedWire)) DrawLines(canvas, path, Accent, ThicknessOf(width) + 5);
            else if (followed) DrawLines(canvas, path, AccentSoft, ThicknessOf(width) + 5);
            DrawWire(canvas, path, width, color, on);
            if (followed) DrawFlow(canvas, path, width, color);
            if (_zoom >= 0.4f) DrawArrow(canvas, path, width, color);
            if (width > 1 && Values == ValueDisplay.Off) DrawBusMark(canvas, path, width, color);
        }

        foreach (var junction in _router.Junctions)
        {
            if (!visible.Contains(junction.X, junction.Y)) continue;
            _fill.Color = Ink;
            canvas.DrawCircle(junction.X, junction.Y, 3.5f, _fill);
        }
    }

    /// <summary>The points and ends of the selected wire, over the parts so that none is out of reach.</summary>
    private void DrawWireGrips(SKCanvas canvas)
    {
        if (_selectedWire is not { } wire) return;
        var size = Math.Max(PinRadius, 4.5f / _zoom);
        _stroke.StrokeWidth = size * 0.4f;
        for (var i = 0; i < wire.Bends?.Count; i++)
        {
            var bend = wire.Bends[i];
            _fill.Color = i == _point ? Accent : Card;
            canvas.DrawCircle(bend.X, bend.Y, size, _fill);
            _stroke.Color = i == _point ? Accent : Text;
            canvas.DrawCircle(bend.X, bend.Y, size, _stroke);
        }

        var path = _router[wire].Points;
        foreach (var (end, isOutput) in new[] { (path[0], true), (path[^1], false) })
        {
            if (_drag == Drag.End && _moved && _movingEnd?.IsOutput == isOutput) continue;
            var square = SKRect.Create(end.X - size, end.Y - size, 2 * size, 2 * size);
            _fill.Color = Card;
            canvas.DrawRect(square, _fill);
            _stroke.Color = Accent;
            canvas.DrawRect(square, _stroke);
        }
    }

    /// <summary>The wire being drawn, or the one whose end is being moved, as it would come out.</summary>
    private void DrawLooseWire(SKCanvas canvas)
    {
        var world = ToWorld(_mouse);
        var target = Target(world) ?? SignalAt(world);
        PinRef anchor;
        IReadOnlyList<Bend> bends;
        if (_drag == Drag.End && _moved && _movingEnd is { } end && _selectedWire is { } wire)
        {
            var branching = target is { } other && other.IsOutput != end.IsOutput;
            anchor = branching ? end : FarEnd(end)!.Value;
            bends = branching ? [] : wire.Bends ?? [];
        }
        else if (_wireStart is { } start)
        {
            anchor = start;
            bends = (start.IsOutput ? _waypoints : _waypoints.AsEnumerable().Reverse()).Select(BendTo).ToArray();
        }
        else return;

        var from = PinPosition(NodeOf(anchor.Node), anchor.Pin, anchor.IsOutput);
        var to = target is { } pin ? PinPosition(NodeOf(pin.Node), pin.Pin, pin.IsOutput) : Snap(world);
        var fits = target is not { } wanted || Fits(wanted, anchor);
        var color = fits ? Accent : Danger;

        // Loose in the air it ends at the pointer, without the short level piece that goes into a pin.
        Vector2[] path;
        if (target is not { IsOutput: var output } || output == anchor.IsOutput)
        {
            var lead = new Vector2(anchor.IsOutput ? WireRouter.Lead : -WireRouter.Lead, 0);
            var middle = anchor.IsOutput ? bends : bends.Reverse();
            path = [from, from + lead, .. middle.Select(At), to];
            if (Ortho) path = Square(path);
        }
        else path = anchor.IsOutput ? _router.Preview(from, to, bends).Points : _router.Preview(to, from, bends).Points;
        DrawLines(canvas, path, color, Math.Max(2, 1.5f / _zoom));

        foreach (var bend in _drag == Drag.End ? [] : bends)
        {
            _fill.Color = Accent;
            canvas.DrawCircle(bend.X, bend.Y, Math.Max(4, 3 / _zoom), _fill);
        }
        if (target is null) return;
        _stroke.Color = color;
        _stroke.StrokeWidth = Math.Max(2, 1.5f / _zoom);
        canvas.DrawCircle(to.X, to.Y, Math.Max(10, 8 / _zoom), _stroke);
    }

    // Right angles for a wire that has no other end yet: across first, then up or down.
    private static Vector2[] Square(IReadOnlyList<Vector2> through)
    {
        var points = new List<Vector2> { through[0] };
        foreach (var point in through.Skip(1))
        {
            var last = points[^1];
            if (!WireRouter.Level(last.X, point.X) && !WireRouter.Level(last.Y, point.Y))
            {
                var middle = (last + point) / 2;
                points.Add(point.X > last.X ? new(middle.X, last.Y) : new(last.X, middle.Y));
                points.Add(point.X > last.X ? new(middle.X, point.Y) : new(point.X, middle.Y));
            }
            points.Add(point);
        }
        return [.. points];
    }
}
