using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

// The drafting aids: grid, snap, right-angle wires, the crosshair and the status bar.
public sealed partial class Editor
{
    private const float GridStep = 10;
    private const int MajorEvery = 5;

    public bool ShowGrid { get; private set; } = true;
    public bool SnapToGrid { get; private set; } = true;

    /// <summary>Wires run only across and up or down.</summary>
    public bool Ortho { get; private set; } = true;

    private Vector2 Snap(Vector2 point) => !SnapToGrid ? point : new Vector2(
        MathF.Round(point.X / GridStep) * GridStep, MathF.Round(point.Y / GridStep) * GridStep);

    /// <summary>How far to move a part so that its pins, not its corner, land on the grid.</summary>
    private Vector2 SnapShift(Node node)
    {
        var pins = PinsOf(node);
        var pin = pins.Inputs.Count > 0 ? PinPosition(node, 0, false) : PinPosition(node, 0, true);
        return Snap(pin) - pin;
    }

    private void SnapNode(Node node)
    {
        var shift = SnapShift(node);
        node.X += shift.X;
        node.Y += shift.Y;
    }

    /// <summary>Brings the whole circuit into view in a window of this size.</summary>
    public void ShowAll(float width, float height)
    {
        Resize(width, height);
        if (_view is null) ZoomToFit();
    }

    /// <summary>Zooms so that everything on the canvas is in view.</summary>
    private void ZoomToFit()
    {
        if (Canvas.Nodes.Count == 0) ResetView();
        else ZoomTo(Canvas.Nodes, Canvas.Wires.SelectMany(w => w.Bends ?? []));
    }

    /// <summary>Brings the selected parts into view, or everything if there are none.</summary>
    private void ZoomToSelection()
    {
        if (_selected.Count == 0) ZoomToFit();
        else ZoomTo(SelectedNodes(), []);
    }

    private void ZoomTo(IEnumerable<Node> nodes, IEnumerable<Bend> bends)
    {
        var low = new Vector2(float.MaxValue);
        var high = new Vector2(float.MinValue);
        foreach (var node in nodes)
        {
            low = Vector2.Min(low, new Vector2(node.X, node.Y - 20));
            high = Vector2.Max(high, new Vector2(node.X, node.Y) + SizeOf(node));
        }
        foreach (var bend in bends)
            (low, high) = (Vector2.Min(low, At(bend)), Vector2.Max(high, At(bend)));

        var corner = new Vector2(PaletteWidth, ToolbarHeight);
        var room = new Vector2(_viewport.X - InspectorWidth, _viewport.Y - StatusHeight) - corner;
        var size = high - low + new Vector2(80);
        _zoom = Math.Clamp(Math.Min(room.X / size.X, room.Y / size.Y), 0.2f, 1.5f);
        _pan = corner + room / 2 - (low + high) / 2 * _zoom;
    }

    // ---- drawing --------------------------------------------------------------------------

    private void DrawGrid(SKCanvas canvas)
    {
        if (!ShowGrid) return;
        var from = ToWorld(Vector2.Zero);
        var to = ToWorld(_viewport);
        _stroke.StrokeWidth = 1 / _zoom;

        // Far out, only the major lines are far enough apart to be of use.
        var step = GridStep * _zoom >= 7 ? GridStep : GridStep * MajorEvery;
        void Lines(bool across)
        {
            var (start, end) = across ? (from.Y, to.Y) : (from.X, to.X);
            for (var at = MathF.Floor(start / step) * step; at < end; at += step)
            {
                var major = (int)MathF.Round(at / GridStep) % MajorEvery == 0;
                _stroke.Color = at == 0 ? GridAxis : major ? GridMajor : GridMinor;
                if (across) canvas.DrawLine(from.X, at, to.X, at, _stroke);
                else canvas.DrawLine(at, from.Y, at, to.Y, _stroke);
            }
        }
        Lines(false);
        Lines(true);
    }

    private void DrawCrosshair(SKCanvas canvas)
    {
        if (_view is not null || _menu is not null || _dialog is not null || !IsOnCanvas(_mouse)) return;
        var at = ToScreen(Snap(ToWorld(_mouse)));
        _stroke.Color = Crosshair;
        _stroke.StrokeWidth = 1;

        canvas.Save();
        canvas.ClipRect(new SKRect(PaletteWidth, ToolbarHeight, _viewport.X - InspectorWidth, _viewport.Y - StatusHeight));
        canvas.DrawLine(at.X, 0, at.X, _viewport.Y, _stroke);
        canvas.DrawLine(0, at.Y, _viewport.X, at.Y, _stroke);
        canvas.DrawRect(at.X - 4, at.Y - 4, 8, 8, _stroke); // the pick box
        canvas.Restore();
    }

    /// <summary>A dashed frame with a square grip at each corner, around a selected part.</summary>
    private void DrawGrips(SKCanvas canvas, SKRect rect)
    {
        rect.Inflate(4, 4);
        using var dash = SKPathEffect.CreateDash([5 / _zoom, 3 / _zoom], 0);
        _stroke.Color = Accent;
        _stroke.StrokeWidth = 1 / _zoom;
        _stroke.PathEffect = dash;
        canvas.DrawRect(rect, _stroke);
        _stroke.PathEffect = null;

        _fill.Color = Accent;
        var half = 3.5f / _zoom;
        foreach (var (x, y) in new[] { (rect.Left, rect.Top), (rect.Right, rect.Top), (rect.Left, rect.Bottom), (rect.Right, rect.Bottom) })
            canvas.DrawRect(x - half, y - half, half * 2, half * 2, _fill);
    }

    // ---- inputs left open ------------------------------------------------------------------

    private List<int> _openInputs = []; // the chips and outputs with a pin that nothing reaches; found when compiling
    private int _shownOpen;

    // These are meant to be left alone when there is no use for them.
    private bool IsOptional(Node node, PinInfo pin) => node.Kind == NodeKind.Chip &&
        (pin.Name == "carry in" && Project.IsMath(node.Type) ||
         node.Type is Project.RegisterName or Project.CounterName && pin.Name is "reset" or "load" ||
         node.Type == Project.CounterName && pin.Name == "data" && WireInto(node.Id, 1) is null ||
         node.Type == Project.ShifterName && pin.Name == "right");

    private List<int> OpenInputs()
    {
        var wired = Canvas.Wires.Select(w => (w.To, w.ToPin)).ToHashSet();
        // So does something that takes its signal from a label no signal goes into.
        var silent = Labels.Where(n => !_labelDrivers.ContainsKey(n.Id) && Canvas.Wires.Exists(w => w.From == n.Id)).Select(n => n.Id);
        return [.. silent, .. Canvas.Nodes.Where(n => n.Kind is NodeKind.Chip or NodeKind.Output)
            .SelectMany(n => PinsOf(n).Inputs
                .Where((p, i) => p.Default is null && !p.Clock && !wired.Contains((n.Id, i)) && !IsOptional(n, p))
                .Select(_ => n.Id))];
    }

    private void ShowOpenInput()
    {
        ClearSelection();
        DropWire();
        _selected.Add(_openInputs[_shownOpen++ % _openInputs.Count]);
        ZoomToSelection();
    }

    // ---- status bar -----------------------------------------------------------------------

    private void ArrangeStatus(Layout layout)
    {
        var top = _viewport.Y - StatusHeight;
        layout.Panels.Add(new SKRect(0, top, _viewport.X, _viewport.Y));

        var x = _viewport.X - 8;
        void Toggle(string id, string text, bool on, Action flip)
        {
            x -= 80;
            layout.Widgets.Add(new Widget(new Command("status." + id, text, flip) { Active = on },
                SKRect.Create(x, top + 3, 76, StatusHeight - 6)));
        }
        if (_view is null)
        {
            Toggle("ortho", "Ortho", Ortho, () => Ortho = !Ortho);
            Toggle("snap", "Snap", SnapToGrid, () => SnapToGrid = !SnapToGrid);
            Toggle("grid", "Grid", ShowGrid, () => ShowGrid = !ShowGrid);
            Toggle("values", Values switch { ValueDisplay.Decimal => "Dec", ValueDisplay.Hex => "Hex", _ => "None" },
                Values != ValueDisplay.Off, NextValues);
            Toggle("hints", "Hints", ShowHints, () => ShowHints = !ShowHints);
        }

        layout.Labels.Add(new Label($"{_zoom * 100:0}%", new Vector2(x - 52, top + 18), Muted, Mono: true));
        if (_view is null && _openInputs.Count > 0)
            layout.Widgets.Add(new Widget(new Command("status.open", $"{_openInputs.Count} open input{(_openInputs.Count == 1 ? "" : "s")}", ShowOpenInput),
                SKRect.Create(x - 206 - 122, top + 3, 122, StatusHeight - 6)));
        if (_view is null && IsOnCanvas(_mouse))
        {
            var at = Snap(ToWorld(_mouse));
            layout.Labels.Add(new Label($"X {at.X:0}", new Vector2(x - 196, top + 18), Text, Mono: true));
            layout.Labels.Add(new Label($"Y {at.Y:0}", new Vector2(x - 124, top + 18), Text, Mono: true));
        }
    }
}
