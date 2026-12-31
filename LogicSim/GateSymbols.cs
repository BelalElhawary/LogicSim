using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

// The shapes that gates are drawn with everywhere.
public sealed partial class Editor
{
    private static readonly Vector2 GateSize = new(34, 22);

    private enum Symbol { Nand, Not, And, Or, Nor, Xor, Xnor }

    private static Symbol SymbolOf(string gate) => Enum.Parse<Symbol>(Project.TitleOf(gate), ignoreCase: true);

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
