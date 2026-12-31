using System.Globalization;
using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

// Constants, and labels, which join by name what no wire needs to be drawn between.
public sealed partial class Editor
{
    private const int LabelLimit = 24;
    private const int NumberLimit = 100;  // 64 bits written out, with room for a _ here and there

    // Both found when compiling.
    private Dictionary<int, Wire> _labelDrivers = []; // for each label that carries a signal, the wire it comes from
    private Dictionary<int, string> _labelProblems = [];

    private IEnumerable<Node> Labels => Canvas.Nodes.Where(n => n.Kind == NodeKind.Label);

    private IEnumerable<Node> Namesakes(Node label) => Labels.Where(n => n.Id != label.Id && n.Label == label.Label);

    private void LookAtLabels()
    {
        _labelDrivers = Project.LabelDrivers(Canvas);
        var before = _labelProblems;
        _labelProblems = [];
        foreach (var group in Labels.GroupBy(n => n.Label))
        {
            var problem = group.Select(n => n.Width).Distinct().Count() > 1
                    ? $"Labels called {group.Key} have different widths. Only equal ones are joined."
                : group.Count(n => Canvas.Wires.Exists(w => w.To == n.Id)) > 1
                    ? $"Several signals go into {group.Key}. Only the oldest label counts."
                : null;
            if (problem is null) continue;
            if (!group.Any(n => before.ContainsKey(n.Id))) _message = problem; // it is new
            foreach (var node in group) _labelProblems[node.Id] = problem;
        }
    }

    /// <summary>
    /// A copy of parts that send a signal through labels to each other is meant to work by itself, so there
    /// the labels get a name of their own. One that only takes a signal goes on taking it from where it did.
    /// </summary>
    private void FreeCopiedLabels(Circuit copy, IReadOnlyCollection<Node> nodes)
    {
        foreach (var group in nodes.Where(n => n.Kind == NodeKind.Label).GroupBy(n => n.Label).ToArray())
        {
            if (!group.Any(n => copy.Wires.Exists(w => w.To == n.Id)) ||
                !Labels.Any(n => n.Label == group.Key && WireInto(n.Id, 0) is not null)) continue;
            var used = Labels.Concat(nodes.Where(n => n.Kind == NodeKind.Label)).Select(n => n.Label).ToHashSet();
            var (stem, number) = (group.Key.TrimEnd("0123456789".ToCharArray()), 2);
            stem = stem[..Math.Min(stem.Length, LabelLimit - 4)];
            while (used.Contains(stem + number)) number++;
            foreach (var node in group.ToArray()) node.Label = stem + number;
        }
    }

    // ---- values and names -----------------------------------------------------------------

    /// <summary>Reads a number as people write them: 200, 0xC8, xC8 or 0b11001000.</summary>
    internal static bool TryNumber(string text, out ulong value)
    {
        text = text.Trim().Replace("_", "").ToLowerInvariant();
        return text.StartsWith("0x") ? ulong.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value)
            : text.StartsWith('x') ? ulong.TryParse(text[1..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value)
            : text.StartsWith("0b") ? ulong.TryParse(text[2..], NumberStyles.AllowBinarySpecifier, CultureInfo.InvariantCulture, out value)
            : ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private bool IsWired(Node node) => Canvas.Wires.Exists(w => w.From == node.Id || w.To == node.Id);

    private void AskConstant(Node node) => _dialog = new Dialog
    {
        Title = "Which value should it always give?", ConfirmText = "Set", HasText = true, Text = $"{node.Value}",
        Placeholder = "200, 0xC8 or 0b11001000", Limit = NumberLimit,
        Submit = text =>
        {
            if (Canvas.Find(node.Id) is not { } constant) return null;
            if (!TryNumber(text, out var value)) return "Type a number such as 200, 0xC8 or 0b11001000.";
            if (value > Node.Highest(constant.Width))
            {
                // Nothing depends on how wide it is yet, so it can grow to hold the number.
                var wider = Node.Widths.FirstOrDefault(w => value <= Node.Highest(w));
                if (wider == 0 || IsWired(constant)) return $"With {constant.Width} bit{(constant.Width == 1 ? "" : "s")} it can be 0 to {Node.Highest(constant.Width)}.";
                constant.Width = wider;
            }
            SetConstant(constant, value);
            return null;
        },
    };

    private void SetConstant(Node node, ulong value)
    {
        if (node.Value == value) return;
        node.Value = value;
        Changed();
    }

    /// <param name="everywhere">Give all labels with this one's name the new one, so that they stay joined.</param>
    private void AskLabel(Node node, bool everywhere = false) => _dialog = new Dialog
    {
        Title = everywhere ? $"New name for every label called {node.Label}" : "Name of the label. Equal names are joined",
        ConfirmText = "Name it", HasText = true, Limit = LabelLimit, Text = node.Label,
        Submit = text => Canvas.Find(node.Id) is { } label ? NameLabel(label, text, everywhere) : null,
    };

    /// <summary>Returns why the label cannot have that name, or null once it has it.</summary>
    private string? NameLabel(Node label, string name, bool everywhere = false)
    {
        if (name.Length == 0) return "A label needs a name.";
        if (name == label.Label) return null;
        Node[] renamed = everywhere ? [label, .. Namesakes(label)] : [label];
        if (Labels.FirstOrDefault(n => n.Label == name) is { } other && other.Width != label.Width)
        {
            if (renamed.Any(IsWired)) return $"{name} carries {other.Width} bit{(other.Width == 1 ? "" : "s")}, this one {label.Width}. Make them equal first.";
            foreach (var node in renamed) node.Width = other.Width;
        }
        foreach (var node in renamed) node.Label = name;
        Changed();
        return null;
    }

    // ---- taking on a width ----------------------------------------------------------------

    /// <summary>Whether a constant or label that nothing is wired to yet can become as wide as what it is wired to.</summary>
    private bool CanBecome(Node node, int width) => node.Kind switch
    {
        NodeKind.Constant => !IsWired(node) && node.Value <= Node.Highest(width),
        NodeKind.Label => !IsWired(node) && !Namesakes(node).Any(IsWired),
        _ => false,
    };

    private bool Fits(PinRef a, PinRef b) =>
        WidthOf(a) == WidthOf(b) || CanBecome(NodeOf(a.Node), WidthOf(b)) || CanBecome(NodeOf(b.Node), WidthOf(a));

    /// <summary>Makes two pins equally wide if one of them can be.</summary>
    private bool Adapt(PinRef a, PinRef b)
    {
        var (first, second) = (WidthOf(a), WidthOf(b));
        if (first == second) return true;
        var (node, width) = CanBecome(NodeOf(a.Node), second) ? (NodeOf(a.Node), second) : (NodeOf(b.Node), first);
        if (!CanBecome(node, width)) return false;
        if (node.Kind == NodeKind.Label)
            foreach (var other in Namesakes(node).ToArray()) other.Width = width;
        node.Width = width;
        return true;
    }

    // ---- drawing --------------------------------------------------------------------------

    // Labels with the same name are the same color, wherever they are.
    private static SKColor LabelColor(string name) =>
        ChipColors[name.Aggregate(7u, (sum, letter) => sum * 31 + letter) % (uint)ChipColors.Length];

    private Vector2 LabelSize(Node node) => new(Math.Max(40, _font.MeasureText(node.Label)) + 30, 26);

    private static Vector2 ConstantSize(Node node) => new(Node.Highest(node.Width).ToString().Length * 8 + 34, 28);

    private void DrawConstant(SKCanvas canvas, Node node, SKRect rect, bool selected)
    {
        using var path = Polygon((rect.Left, rect.Top), (rect.Right, rect.Top), (rect.Right, rect.Bottom), (rect.Left, rect.Bottom));
        DrawShape(canvas, path, Card, Ink, selected);
        _fill.Color = Mix(Ink, Card, 0.82f);
        canvas.DrawRect(rect.Left + 1, rect.Top + 1, 16, rect.Height - 2, _fill);
        DrawText(canvas, "=", new Vector2(rect.Left + 9, rect.MidY + 4), Text, SKTextAlign.Center, _mono);
        DrawText(canvas, Written(node.Value, node.Width), new Vector2((rect.Left + 13 + rect.Right) / 2, rect.MidY + 5), Text, SKTextAlign.Center, _mono);
    }

    /// <summary>A flag that points away from the wire it has: into the distance where a signal goes off, out of it where one arrives.</summary>
    private void DrawLabelNode(SKCanvas canvas, Node node, SKRect rect, bool selected)
    {
        var color = LabelColor(node.Label);
        var on = ReadSource(node.Id, 0, node.Width) != 0;
        var problem = _labelProblems.ContainsKey(node.Id);
        const float point = 9;
        using var path = WireInto(node.Id, 0) is not null
            ? Polygon((rect.Left, rect.Top), (rect.Right - point, rect.Top), (rect.Right, rect.MidY), (rect.Right - point, rect.Bottom), (rect.Left, rect.Bottom))
            : Polygon((rect.Left, rect.Top), (rect.Right, rect.Top), (rect.Right, rect.Bottom), (rect.Left, rect.Bottom), (rect.Left + point, rect.MidY));
        DrawShape(canvas, path, Mix(color, Card, on ? 0.6f : 0.88f), problem ? Danger : color, selected);
        DrawText(canvas, node.Label, new Vector2(rect.MidX, rect.MidY + 4.5f), Text, SKTextAlign.Center);
        if (problem) DrawText(canvas, "!", new Vector2(rect.Right - 5, rect.Top - 3), Danger, SKTextAlign.Center, _bold);
    }

    // A signal goes into one label and comes out of the others; the pins on the far sides are of little use.
    private bool ShowsPin(Node node, bool isOutput) =>
        node.Kind != NodeKind.Label || _wireStart is not null || _drag == Drag.End || _selected.Contains(node.Id) ||
        (isOutput ? _used.Contains((node.Id, 0)) || WireInto(node.Id, 0) is null
            : WireInto(node.Id, 0) is not null || !_labelDrivers.ContainsKey(node.Id));

    /// <summary>Dashes from the label pointed at or selected to the others with its name.</summary>
    private void DrawLabelLinks(SKCanvas canvas)
    {
        var shown = _selected.Count is > 0 and <= 8 ? SelectedNodes().Where(n => n.Kind == NodeKind.Label).ToList() : [];
        if (_drag == Drag.None && _placing is null && IsOnCanvas(_mouse) && NodeAt(ToWorld(_mouse)) is { Kind: NodeKind.Label } under) shown.Add(under);
        foreach (var label in shown.DistinctBy(n => n.Label))
        {
            var group = Namesakes(label).Where(n => n.Width == label.Width).Append(label).ToList();
            if (group.Count < 2) continue;
            var source = _labelDrivers.TryGetValue(label.Id, out var wire) ? group.Find(n => n.Id == wire.To) ?? label : label;
            using var dash = SKPathEffect.CreateDash([6 / _zoom, 5 / _zoom], 0);
            _stroke.PathEffect = dash;
            _stroke.Color = LabelColor(label.Label);
            _stroke.StrokeWidth = 1.5f / _zoom;
            var from = new Vector2(source.X, source.Y) + SizeOf(source) / 2;
            foreach (var other in group.Where(n => n.Id != source.Id))
            {
                var to = new Vector2(other.X, other.Y) + SizeOf(other) / 2;
                canvas.DrawLine(from.X, from.Y, to.X, to.Y, _stroke);
            }
            _stroke.PathEffect = null;
        }
    }

    /// <summary>What a label is joined to, in a few words.</summary>
    private string AboutLabel(Node node)
    {
        var others = Namesakes(node).Count(n => n.Width == node.Width);
        return _labelProblems.TryGetValue(node.Id, out var problem) ? problem
            : others == 0 ? "No other label has this name yet."
            : !_labelDrivers.TryGetValue(node.Id, out var wire) ? $"Joined to {others} more, but no signal goes into any of them."
            : wire.To == node.Id ? $"Its signal also comes out of {others} more."
            : "Its signal comes from the label at the other end of the dashes.";
    }

    private List<Row> LabelRows(Node node)
    {
        var rows = new List<Row> { new(null, new Command("rename", "Rename…", () => AskLabel(node)) { Style = Style.Primary }) };
        if (Namesakes(node).Any())
            rows.Add(new Row(null, new Command("renameall", $"Rename all {Namesakes(node).Count() + 1}…", () => AskLabel(node, everywhere: true))));
        var names = Labels.Select(n => n.Label).Where(n => n != node.Label).Distinct().Order(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();
        rows.AddRange(names.Chunk(2).Select((pair, line) => new Row(line == 0 ? "Join to" : null, pair.Select(name =>
            new Command($"join.{name}", Shortened(name, 70), () => _message = NameLabel(node, name) ?? _message)).ToArray())));
        return rows;
    }
}
