using System.Diagnostics;
using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

/// <summary>
/// Where a wire runs, from its output pin to its input pin. For each corner, <see cref="After"/> says how
/// many of the wire's own points come before the line that leads on from it.
/// </summary>
internal sealed record WireRoute(Vector2[] Points, int[] After);

/// <summary>
/// Works out where every wire runs. One with points of its own goes through those, turning in between
/// where it is clear of parts if it can. The rest take the
/// plain way, or a way around if there are parts on it, and step aside for the lines of other signals.
/// Everything is remembered, and only what a change can have affected is worked out again.
/// </summary>
internal sealed class WireRouter
{
    /// <summary>How far a wire runs level out of a pin before it may turn, where there is room.</summary>
    public const float Lead = 20;

    private const float Near = 0.5f;       // points closer than this are level with each other
    private const float Clearance = 4;     // kept free around a part by a wire going around it
    private const float Margin = 10;       // where such a wire runs
    private const float TurnCost = 30;     // a turn is worth going this much further to avoid
    private const float LaneStep = 5;
    private const int Lanes = 6;           // to either side
    private const float CellSize = 200;

    /// <summary>A wire and where its ends are. <see cref="Thickness"/> is how much room its line takes.</summary>
    public readonly record struct Request(Wire Wire, Vector2 Start, Vector2 End, float Thickness);

    private sealed class Entry
    {
        public Vector2 Start, End;
        public Bend[] Bends = [];
        public bool Settled;        // it has chosen its place among the other wires
        public bool Unfinished;     // there was no time to look for a way around
        public SKRect Region;       // a part moving in here may change the route
        public WireRoute Plain = null!; // before stepping aside
        public WireRoute Route = null!;
    }

    private readonly Dictionary<Wire, Entry> _entries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, SKRect> _parts = [];
    private readonly Dictionary<(int, int), List<int>> _cells = []; // which parts are where
    private readonly List<Vector2> _junctions = [];
    private bool _ortho = true;
    private int _settled; // how many wires there were the last time

    public WireRoute this[Wire wire] => _entries[wire].Route;

    /// <summary>Where lines of one signal part ways, as opposed to lines that only cross.</summary>
    public IReadOnlyList<Vector2> Junctions => _junctions;

    /// <summary>
    /// Brings every route up to date. After <paramref name="milliseconds"/> the wires still waiting for a
    /// way around keep the plain one until the next time.
    /// </summary>
    public void Update(IReadOnlyList<(int Id, SKRect Rect)> parts, IReadOnlyList<Request> wires, bool ortho,
        long milliseconds = long.MaxValue)
    {
        if (ortho != _ortho) _entries.Clear();
        _ortho = ortho;

        var moved = MoveParts(parts);
        var watch = Stopwatch.StartNew();
        var changed = false;
        foreach (var request in wires)
        {
            var bends = request.Wire.Bends;
            if (_entries.TryGetValue(request.Wire, out var entry) && !entry.Unfinished &&
                entry.Start == request.Start && entry.End == request.End &&
                (bends?.Count ?? 0) == entry.Bends.Length && (bends is null || bends.SequenceEqual(entry.Bends)) &&
                !moved.Exists(entry.Region.IntersectsWith)) continue;

            if (entry is null) _entries.Add(request.Wire, entry = new Entry());
            (entry.Start, entry.End, entry.Bends) = (request.Start, request.End, bends?.ToArray() ?? []);
            var late = watch.ElapsedMilliseconds >= milliseconds;
            entry.Plain = entry.Route = Find(entry.Start, entry.End, entry.Bends, late, out entry.Unfinished, out entry.Region);
            entry.Settled = false;
            changed = true;
        }

        if (_entries.Count > wires.Count)
        {
            var present = wires.Select(w => w.Wire).ToHashSet<Wire>(ReferenceEqualityComparer.Instance);
            foreach (var gone in _entries.Keys.Where(w => !present.Contains(w)).ToArray()) _entries.Remove(gone);
            changed = true;
        }
        // Moving parts leaves the other wires alone, but with wires added or gone all may find a better place.
        if (_entries.Count != _settled)
            foreach (var entry in _entries.Values) entry.Settled = false;

        if (!changed && moved.Count == 0) return;
        if (_ortho) StepAside(wires);
        FindJunctions(wires);
        _settled = _entries.Count;
    }

    /// <summary>The route a wire would get between two points, for showing before it exists.</summary>
    public WireRoute Preview(Vector2 start, Vector2 end, IReadOnlyList<Bend> bends) =>
        Find(start, end, bends, false, out _, out _);

    // Notes where the parts are now, and returns the places that changed.
    private List<SKRect> MoveParts(IReadOnlyList<(int Id, SKRect Rect)> parts)
    {
        var moved = new List<SKRect>();
        foreach (var (id, rect) in parts)
        {
            if (_parts.TryGetValue(id, out var before))
            {
                if (before == rect) continue;
                moved.Add(before);
            }
            moved.Add(rect);
            _parts[id] = rect;
        }
        if (_parts.Count > parts.Count)
        {
            var present = parts.Select(p => p.Id).ToHashSet();
            foreach (var id in _parts.Keys.Where(id => !present.Contains(id)).ToArray())
            {
                moved.Add(_parts[id]);
                _parts.Remove(id);
            }
        }
        if (moved.Count == 0) return moved;

        _cells.Clear();
        foreach (var (id, rect) in _parts)
            foreach (var cell in CellsOf(rect))
            {
                if (!_cells.TryGetValue(cell, out var inside)) _cells.Add(cell, inside = []);
                inside.Add(id);
            }
        return moved;
    }

    private static IEnumerable<(int, int)> CellsOf(SKRect rect)
    {
        for (var x = (int)MathF.Floor(rect.Left / CellSize); x <= (int)MathF.Floor(rect.Right / CellSize); x++)
        for (var y = (int)MathF.Floor(rect.Top / CellSize); y <= (int)MathF.Floor(rect.Bottom / CellSize); y++)
            yield return (x, y);
    }

    // ---- one wire -------------------------------------------------------------------------

    private WireRoute Find(Vector2 start, Vector2 end, IReadOnlyList<Bend> bends, bool late, out bool unfinished, out SKRect region)
    {
        var route = Direct(start, end, bends);
        unfinished = false;
        region = Bounds(route.Points);
        if (!_ortho || bends.Count > 0) return route;

        var lead = LeadBetween(start, end);
        var (from, to) = (start + new Vector2(lead, 0), end - new Vector2(lead, 0));
        // What an end is inside of cannot be avoided.
        bool Avoidable(int part) => !Grown(_parts[part]).Contains(from.X, from.Y) && !Grown(_parts[part]).Contains(to.X, to.Y);

        var obstacles = new HashSet<int>();
        for (var i = 2; i < route.Points.Length - 1; i++)
            Collect(route.Points[i - 1], route.Points[i], -1, obstacles);
        obstacles.RemoveWhere(p => !Avoidable(p));
        if (obstacles.Count == 0) return route;
        if (late)
        {
            unfinished = true;
            return route;
        }

        // Around the parts known to be in the way; if that runs into others, around those as well.
        for (var attempt = 0; attempt < 12; attempt++)
        {
            if (Around(from, to, obstacles) is not { } way) return route;
            var known = obstacles.Count;
            for (var i = 1; i < way.Count; i++) Collect(way[i - 1], way[i], Clearance - 1, obstacles);
            obstacles.RemoveWhere(p => !Avoidable(p));
            if (obstacles.Count > known) continue;

            var points = Simplify([start, .. way, end]);
            region = SKRect.Union(region, Bounds(points));
            return new WireRoute(points, new int[points.Length]);
        }
        return route;
    }

    private static float LeadBetween(Vector2 start, Vector2 end) =>
        end.X - start.X is > 0 and < 2 * Lead and var gap ? gap / 2 : Lead;

    /// <summary>The plain way through the given points.</summary>
    private WireRoute Direct(Vector2 start, Vector2 end, IReadOnlyList<Bend> bends)
    {
        var lead = LeadBetween(start, end);
        var (first, last) = (start.X + lead, end.X - lead);
        if (_ortho && bends.Count > 0) // a point just outside a pin is where the wire turns
        {
            if (bends[0].X > start.X && bends[0].X < start.X + Lead) first = bends[0].X;
            if (bends[^1].X < end.X && bends[^1].X > end.X - Lead) last = bends[^1].X;
        }

        List<(Vector2 At, int After)> through = [(start, 0), (new(first, start.Y), 0)];
        for (var i = 0; i < bends.Count; i++) through.Add((new(bends[i].X, bends[i].Y), i + 1));
        through.Add((new(last, end.Y), bends.Count));
        through.Add((end, bends.Count));

        var points = new List<Vector2> { start };
        var after = new List<int> { 0 };
        for (var i = 1; i < through.Count; i++)
        {
            var ((a, count), (b, _)) = (through[i - 1], through[i]);
            if (_ortho && !Level(a.X, b.X) && !Level(a.Y, b.Y))
            {
                // Onwards it turns half way across; going back it crosses over half way down.
                var middle = (a + b) / 2;
                Vector2[] turns = b.X > a.X ? [new(middle.X, a.Y), new(middle.X, b.Y)] : [new(a.X, middle.Y), new(b.X, middle.Y)];
                if (bends.Count > 0 && !IsClear(a, turns, b)) // a wire without points goes around instead
                    turns = new Vector2[][] { [new(b.X, a.Y)], [new(a.X, b.Y)] }.FirstOrDefault(t => IsClear(a, t, b)) ?? turns;
                points.AddRange(turns);
                after.AddRange(turns.Select(_ => count));
            }
            points.Add(b);
            after.Add(through[i].After);
        }
        return new WireRoute([.. points], [.. after]);
    }

    private bool IsClear(Vector2 a, Vector2[] turns, Vector2 b)
    {
        foreach (var turn in turns)
        {
            if (IsBlocked(a, turn)) return false;
            a = turn;
        }
        return !IsBlocked(a, b);
    }

    public static bool Level(float a, float b) => Math.Abs(a - b) <= Near;

    /// <summary>Leaves out the points that are not corners.</summary>
    public static Vector2[] Simplify(IReadOnlyList<Vector2> points, Func<Vector2, bool>? keep = null)
    {
        var result = new List<Vector2>();
        foreach (var point in points)
        {
            if (result.Count > 0 && Vector2.Distance(result[^1], point) <= Near) continue;
            while (result.Count > 1 && OnLine(result[^2], result[^1], point) && keep?.Invoke(result[^1]) != true)
                result.RemoveAt(result.Count - 1);
            result.Add(point);
        }
        result[^1] = points[^1]; // the very end, not something just beside it
        return [.. result];
    }

    private static bool OnLine(Vector2 a, Vector2 b, Vector2 c)
    {
        var (along, across) = (c - a, b - a);
        var length = along.Length();
        return length <= Near || Math.Abs(along.X * across.Y - along.Y * across.X) / length <= Near;
    }

    private static SKRect Bounds(ReadOnlySpan<Vector2> points)
    {
        var (low, high) = (points[0], points[0]);
        foreach (var point in points) (low, high) = (Vector2.Min(low, point), Vector2.Max(high, point));
        return new SKRect(low.X - Margin, low.Y - Margin, high.X + Margin, high.Y + Margin);
    }

    private static SKRect Grown(SKRect rect, float by = Clearance) => new(rect.Left - by, rect.Top - by, rect.Right + by, rect.Bottom + by);

    // Whether a level or upright line goes through the inside of a rectangle.
    private static bool Crosses(Vector2 a, Vector2 b, SKRect rect) =>
        Math.Max(a.X, b.X) > rect.Left && Math.Min(a.X, b.X) < rect.Right &&
        Math.Max(a.Y, b.Y) > rect.Top && Math.Min(a.Y, b.Y) < rect.Bottom;

    /// <summary>Adds the parts that a line comes closer to than <paramref name="room"/>.</summary>
    private void Collect(Vector2 a, Vector2 b, float room, HashSet<int> found)
    {
        var line = new SKRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        foreach (var cell in CellsOf(Grown(line)))
            if (_cells.TryGetValue(cell, out var inside))
                foreach (var part in inside)
                    if (Crosses(a, b, Grown(_parts[part], room))) found.Add(part);
    }

    private bool IsBlocked(Vector2 a, Vector2 b)
    {
        var (left, right) = ((int)MathF.Floor(Math.Min(a.X, b.X) / CellSize), (int)MathF.Floor(Math.Max(a.X, b.X) / CellSize));
        var (top, bottom) = ((int)MathF.Floor(Math.Min(a.Y, b.Y) / CellSize), (int)MathF.Floor(Math.Max(a.Y, b.Y) / CellSize));
        for (var x = left; x <= right; x++)
        for (var y = top; y <= bottom; y++)
            if (_cells.TryGetValue((x, y), out var inside))
                foreach (var part in inside)
                    if (Crosses(a, b, Grown(_parts[part], 1))) return true;
        return false;
    }

    /// <summary>
    /// The shortest way with few turns between two points, leaving the first and reaching the second
    /// without doubling back. It runs only along the edges of the obstacles, so there are few places to try.
    /// </summary>
    private List<Vector2>? Around(Vector2 from, Vector2 to, HashSet<int> obstacles)
    {
        var rects = obstacles.Select(o => Grown(_parts[o])).ToArray();
        float[] Lines(float a, float b, Func<SKRect, float> low, Func<SKRect, float> high) =>
            [.. rects.SelectMany(r => new[] { low(r) - Margin + Clearance, high(r) + Margin - Clearance })
                .Concat([a, b, (a + b) / 2]).Distinct().Order()];
        var xs = Lines(from.X, to.X, r => r.Left, r => r.Right);
        var ys = Lines(from.Y, to.Y, r => r.Top, r => r.Bottom);

        // A state is a crossing and the direction it was reached in: right, down, left or up.
        int State(int x, int y, int direction) => (y * xs.Length + x) * 4 + direction;
        var cost = new float[xs.Length * ys.Length * 4];
        Array.Fill(cost, float.MaxValue);
        var previous = new int[cost.Length];
        var (goalX, goalY) = (Array.IndexOf(xs, to.X), Array.IndexOf(ys, to.Y));
        var start = State(Array.IndexOf(xs, from.X), Array.IndexOf(ys, from.Y), 0);
        cost[start] = 0;
        previous[start] = -1;
        var queue = new PriorityQueue<int, float>();
        queue.Enqueue(start, 0);
        var done = new bool[cost.Length];

        while (queue.TryDequeue(out var state, out _))
        {
            if (done[state]) continue;
            done[state] = true;
            var (cell, direction) = (state / 4, state % 4);
            var (x, y) = (cell % xs.Length, cell / xs.Length);
            if (x == goalX && y == goalY)
            {
                if (direction == 2) continue; // it would have to turn right round
                var way = new List<Vector2>();
                for (var at = state; at >= 0; at = previous[at])
                    way.Add(new Vector2(xs[at / 4 % xs.Length], ys[at / 4 / xs.Length]));
                way.Reverse();
                return way;
            }

            for (var next = 0; next < 4; next++)
            {
                if (next == (direction + 2) % 4) continue;
                var (nx, ny) = next switch { 0 => (x + 1, y), 1 => (x, y + 1), 2 => (x - 1, y), _ => (x, y - 1) };
                if (nx < 0 || ny < 0 || nx >= xs.Length || ny >= ys.Length) continue;
                var (a, b) = (new Vector2(xs[x], ys[y]), new Vector2(xs[nx], ys[ny]));
                if (Array.Exists(rects, r => Crosses(a, b, r))) continue;

                var total = cost[state] + Vector2.Distance(a, b) + (next == direction ? 0 : TurnCost);
                var reached = State(nx, ny, next);
                if (total >= cost[reached]) continue;
                cost[reached] = total;
                previous[reached] = state;
                queue.Enqueue(reached, total + Math.Abs(b.X - to.X) + Math.Abs(b.Y - to.Y));
            }
        }
        return null;
    }

    // ---- wires among each other -----------------------------------------------------------

    // The level or upright lines already drawn, found by where they lie across their direction.
    private sealed class Lines
    {
        private const float Bucket = 12; // no two lines keep further apart than this

        private readonly record struct Line(float At, float From, float To, (int, int) Signal, float Thickness);

        private readonly Dictionary<(bool, int), List<Line>> _lines = [];

        private static (bool Upright, float At, float From, float To) Measure(Vector2 a, Vector2 b) =>
            Math.Abs(a.X - b.X) <= Math.Abs(a.Y - b.Y)
                ? (true, a.X, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y))
                : (false, a.Y, Math.Min(a.X, b.X), Math.Max(a.X, b.X));

        public void Add(Vector2 a, Vector2 b, (int, int) signal, float thickness)
        {
            var (upright, at, from, to) = Measure(a, b);
            var key = (upright, (int)MathF.Floor(at / Bucket));
            if (!_lines.TryGetValue(key, out var list)) _lines.Add(key, list = []);
            list.Add(new Line(at, from, to, signal, thickness));
        }

        /// <summary>For how long a line would run on top of lines of other signals.</summary>
        public float Overlap(Vector2 a, Vector2 b, (int, int) signal, float thickness)
        {
            var (upright, at, from, to) = Measure(a, b);
            var total = 0f;
            var bucket = (int)MathF.Floor(at / Bucket);
            for (var near = bucket - 1; near <= bucket + 1; near++)
                if (_lines.TryGetValue((upright, near), out var list))
                    foreach (var line in list)
                        if (line.Signal != signal && Math.Abs(line.At - at) < (line.Thickness + thickness) / 2 + 2)
                            total += Math.Max(0, Math.Min(to, line.To) - Math.Max(from, line.From));
            return total;
        }
    }

    // Two signals on one line look like a single one, so the later wire moves its stretch over a little.
    private void StepAside(IReadOnlyList<Request> wires)
    {
        var lines = new Lines();
        void Note(Request request)
        {
            var points = _entries[request.Wire].Route.Points;
            for (var i = 1; i < points.Length; i++)
                lines.Add(points[i - 1], points[i], (request.Wire.From, request.Wire.FromPin), request.Thickness);
        }

        // The ones that were laid by hand stay where they were put.
        foreach (var request in wires)
            if (_entries[request.Wire] is { Settled: true } or { Bends.Length: > 0 }) Note(request);
        foreach (var request in wires)
        {
            var entry = _entries[request.Wire];
            if (entry.Settled || entry.Bends.Length > 0) continue;
            entry.Settled = true;
            var signal = (request.Wire.From, request.Wire.FromPin);
            var points = Simplify(entry.Plain.Points);

            for (var run = 1; run + 2 < points.Length; run++) // the first and last hold on to their pins
            {
                var upright = Level(points[run].X, points[run + 1].X);
                var (a, b) = (points[run], points[run + 1]);
                float Cost(Vector2 by) =>
                    lines.Overlap(a + by, b + by, signal, request.Thickness) +
                    lines.Overlap(points[run - 1], a + by, signal, request.Thickness) +
                    lines.Overlap(b + by, points[run + 2], signal, request.Thickness);

                var best = Vector2.Zero;
                var least = Cost(best);
                for (var lane = 1; lane <= 2 * Lanes && least > 0; lane++)
                {
                    var distance = (lane + 1) / 2 * LaneStep * (lane % 2 == 0 ? -1 : 1);
                    var by = upright ? new Vector2(distance, 0) : new Vector2(0, distance);
                    // The lines out of the pins must not shrink to nothing or turn around.
                    if (upright && (run == 1 && a.X + distance < entry.Start.X + LaneStep ||
                                    run + 3 == points.Length && b.X + distance > entry.End.X - LaneStep)) continue;
                    var cost = Cost(by);
                    if (cost >= least || IsBlocked(a + by, b + by) || run > 1 && IsBlocked(points[run - 1], a + by) ||
                        run + 3 < points.Length && IsBlocked(b + by, points[run + 2])) continue;
                    (best, least) = (by, cost);
                }
                points[run] += best;
                points[run + 1] += best;
            }
            entry.Route = new WireRoute(points, new int[points.Length]);
            Note(request);
        }
    }

    private void FindJunctions(IReadOnlyList<Request> wires)
    {
        _junctions.Clear();
        if (!_ortho) return;
        foreach (var signal in wires.GroupBy(w => (w.Wire.From, w.Wire.FromPin)))
        {
            var paths = signal.Select(w => Simplify(_entries[w.Wire].Route.Points)).ToArray();
            if (paths.Length is 1 or > 200) continue;

            // Lines part only where at least one of them turns.
            foreach (var corner in paths.SelectMany(p => p[1..^1]).Distinct())
            {
                var ways = 0;
                foreach (var path in paths)
                    for (var i = 1; i < path.Length; i++)
                    {
                        var (a, b) = (path[i - 1], path[i]);
                        if (corner.X < Math.Min(a.X, b.X) - Near || corner.X > Math.Max(a.X, b.X) + Near ||
                            corner.Y < Math.Min(a.Y, b.Y) - Near || corner.Y > Math.Max(a.Y, b.Y) + Near) continue;
                        if (Math.Max(a.X, b.X) > corner.X + Near) ways |= 1;
                        if (Math.Min(a.X, b.X) < corner.X - Near) ways |= 2;
                        if (Math.Max(a.Y, b.Y) > corner.Y + Near) ways |= 4;
                        if (Math.Min(a.Y, b.Y) < corner.Y - Near) ways |= 8;
                    }
                if (BitOperations.PopCount((uint)ways) > 2) _junctions.Add(corner);
            }
        }
    }
}
