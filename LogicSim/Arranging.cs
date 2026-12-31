using System.Numerics;
using LogicSim.Core;

namespace LogicSim;

// Tidying up: lining parts up, spacing them out, nudging them, and turning one gate into another.
public sealed partial class Editor
{
    private Node[] SelectedNodes() => Canvas.Nodes.Where(n => _selected.Contains(n.Id)).ToArray();

    /// <summary>Moves single parts, each by its own amount, and has their wires follow.</summary>
    private void MoveEach(IReadOnlyList<Node> nodes, Func<Node, Vector2> move)
    {
        var moves = nodes.Select(n => (Node: n, By: move(n))).Where(m => m.By != Vector2.Zero).ToArray();
        var chosen = _selected.ToArray();
        foreach (var (node, by) in moves)
        {
            _selected.Clear(); // the wires follow whatever is selected
            _selected.Add(node.Id);
            MoveWires(by);
            node.X += by.X;
            node.Y += by.Y;
        }
        _selected.Clear();
        _selected.UnionWith(chosen);
        if (moves.Length > 0) WireMoved();
    }

    // The height at which a part is joined to others: that of its first pin.
    private float LevelOf(Node node) => PinPosition(node, 0, PinsOf(node).Inputs.Count == 0).Y;

    private void AlignRow()
    {
        var nodes = SelectedNodes();
        var level = LevelOf(nodes.MinBy(n => n.X)!);
        MoveEach(nodes, n => new Vector2(0, level - LevelOf(n)));
    }

    private void AlignColumn()
    {
        var nodes = SelectedNodes();
        var left = nodes.MinBy(n => n.Y)!.X;
        MoveEach(nodes, n => new Vector2(left - n.X, 0));
    }

    /// <summary>Makes the gaps between the selected parts equal. The first and the last stay where they are.</summary>
    private void Spread(bool across)
    {
        float Start(Node n) => across ? n.X : n.Y;
        float Length(Node n) => across ? SizeOf(n).X : SizeOf(n).Y;
        var nodes = SelectedNodes().OrderBy(Start).ToArray();
        if (nodes.Length < 3) return;
        var gap = (Start(nodes[^1]) - Start(nodes[0]) - nodes.SkipLast(1).Sum(Length)) / (nodes.Length - 1);
        if (gap < GridStep)
        {
            _message = "There is no room between the first and the last. Move them apart first.";
            return;
        }
        var places = new Dictionary<int, float>();
        var at = Start(nodes[0]);
        foreach (var node in nodes)
        {
            places[node.Id] = at;
            at += Length(node) + gap;
        }
        MoveEach(nodes[1..^1], node =>
        {
            var by = places[node.Id] - Start(node);
            // By whole grid steps, so that pins on the grid stay on it.
            if (SnapToGrid) by = MathF.Round(by / GridStep) * GridStep;
            return across ? new Vector2(by, 0) : new Vector2(0, by);
        });
    }

    /// <summary>Moves what is selected by one grid step.</summary>
    private void Nudge(Vector2 way)
    {
        if (_selected.Count == 0) return;
        var move = way * GridStep;
        MoveWires(move);
        foreach (var node in SelectedNodes()) (node.X, node.Y) = (node.X + move.X, node.Y + move.Y);
        WireMoved();
    }

    // Gates with two inputs can take each other's place without touching a wire.
    private static readonly string[] Swappable =
        [Chip.Nand.Name, .. Project.GateNames.Where(g => Project.TitleOf(g) != "NOT")];

    private void SwapGate(Node node, string gate)
    {
        if (node.Type == gate) return;
        node.Type = gate;
        Changed();
    }
}
