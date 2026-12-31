using System.Numerics;
using SkiaSharp;

namespace LogicSim;

/// <summary>Small line icons, drawn here so that they are sharp at any scale and need no files.</summary>
internal static class LineIcons
{
    public const float Size = 16;

    /// <summary>Draws an icon in a square of <see cref="Size"/> centered on a point.</summary>
    public static void Draw(SKCanvas canvas, string icon, Vector2 center, SKColor color, SKFont font)
    {
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var fill = new SKPaint { IsAntialias = true };
        canvas.Save();
        canvas.Translate(center.X - Size / 2, center.Y - Size / 2);
        stroke.Color = color;
        stroke.StrokeWidth = 1.5f;
        fill.Color = color;

        void Line(float x1, float y1, float x2, float y2) => canvas.DrawLine(x1, y1, x2, y2, stroke);
        void Box(float x, float y, float w, float h) => canvas.DrawRect(x, y, w, h, stroke);
        void Solid(params ReadOnlySpan<(float X, float Y)> points)
        {
            using var builder = new SKPathBuilder();
            builder.MoveTo(points[0].X, points[0].Y);
            foreach (var (x, y) in points[1..]) builder.LineTo(x, y);
            builder.Close();
            using var path = builder.Detach();
            canvas.DrawPath(path, fill);
        }
        void Open(params ReadOnlySpan<(float X, float Y)> points)
        {
            for (var i = 1; i < points.Length; i++) Line(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y);
        }

        switch (icon)
        {
            case "folder":
                Open((1.5f, 13.5f), (1.5f, 3), (6, 3), (8, 5), (14.5f, 5), (14.5f, 13.5f), (1.5f, 13.5f));
                Line(1.5f, 7.5f, 14.5f, 7.5f);
                break;
            case "disk":
                Open((2, 2), (11, 2), (14, 5), (14, 14), (2, 14), (2, 2));
                Box(5, 9, 6, 5);
                Line(5, 4.5f, 10, 4.5f);
                break;
            case "undo" or "redo":
                if (icon == "redo") canvas.Scale(-1, 1, Size / 2, 0);
                canvas.DrawArc(new SKRect(3, 5, 13, 14), 180, 230, false, stroke);
                Open((1, 6), (3, 10), (7, 8.5f));
                break;
            case "fit": // four corners closing in
                Open((2, 6), (2, 2), (6, 2));
                Open((10, 2), (14, 2), (14, 6));
                Open((14, 10), (14, 14), (10, 14));
                Open((6, 14), (2, 14), (2, 10));
                Box(6, 6, 4, 4);
                break;
            case "before":
                Open((10, 4), (6, 8), (10, 12));
                break;
            case "after":
                Open((6, 4), (10, 8), (6, 12));
                break;
            case "back":
                Line(3, 8, 14, 8);
                Open((7, 4), (3, 8), (7, 12));
                break;
            case "earlier": Open((3, 10), (8, 5), (13, 10)); break;
            case "later": Open((3, 6), (8, 11), (13, 6)); break;
            case "play": Solid((4, 2), (14, 8), (4, 14)); break;
            case "pause":
                canvas.DrawRect(3.5f, 2.5f, 3, 11, fill);
                canvas.DrawRect(9.5f, 2.5f, 3, 11, fill);
                break;
            case "step":
                Solid((3, 3), (10, 8), (3, 13));
                canvas.DrawRect(11, 3, 2.5f, 10, fill);
                break;
            case "sound" or "muted":
                Solid((1, 6), (4, 6), (8, 2), (8, 14), (4, 10), (1, 10));
                if (icon == "sound")
                {
                    canvas.DrawArc(new SKRect(5, 4, 12, 12), -50, 100, false, stroke);
                    canvas.DrawArc(new SKRect(4, 1, 15, 15), -45, 90, false, stroke);
                }
                else
                {
                    Line(10, 6, 15, 11);
                    Line(15, 6, 10, 11);
                }
                break;
            case "chip":
                Box(4, 4, 8, 8);
                for (var at = 6f; at <= 10; at += 4)
                {
                    Line(at, 1, at, 4);
                    Line(at, 12, at, 15);
                    Line(1, at, 4, at);
                    Line(12, at, 15, at);
                }
                break;
            case "cross":
                Line(4, 4, 12, 12);
                Line(12, 4, 4, 12);
                break;
            case "check": Open((3, 8), (6.5f, 12), (13, 4)); break;
            case "trash":
                Line(2, 4, 14, 4);
                Open((6, 4), (6, 2), (10, 2), (10, 4));
                Open((3.5f, 4), (4.5f, 14), (11.5f, 14), (12.5f, 4));
                break;
            case "duplicate":
                Box(2, 2, 9, 9);
                Box(5, 5, 9, 9);
                break;
            case "copy":
                Box(5, 2, 9, 10);
                Open((5, 5), (2, 5), (2, 14), (10, 14), (10, 12));
                break;
            case "paste":
                Box(3, 3, 10, 11);
                canvas.DrawRect(5.5f, 1.5f, 5, 3, fill);
                break;
            case "pencil":
                Open((2, 14), (3, 10), (11, 2), (14, 5), (6, 13), (2, 14));
                Line(9.5f, 3.5f, 12.5f, 6.5f);
                break;
            case "line":
                Line(3, 13, 13, 3);
                canvas.DrawCircle(3, 13, 1.8f, fill);
                canvas.DrawCircle(13, 3, 1.8f, fill);
                break;
            case "grid":
                for (var at = 3f; at <= 13; at += 5)
                {
                    Line(at, 2, at, 14);
                    Line(2, at, 14, at);
                }
                break;
            case "snap": // a magnet
                canvas.DrawArc(new SKRect(3, 4, 13, 14), 0, 180, false, stroke);
                Open((3, 9), (3, 2), (6, 2), (6, 9));
                Open((13, 9), (13, 2), (10, 2), (10, 9));
                break;
            case "ortho": Open((3, 2), (3, 13), (14, 13)); break;
            case "search":
                canvas.DrawCircle(6.5f, 6.5f, 4.5f, stroke);
                Line(10, 10, 14, 14);
                break;
            case "note":
                Open((10, 14), (2, 14), (2, 2), (14, 2), (14, 10), (10, 14), (10, 10), (14, 10));
                Line(5, 6, 11, 6);
                break;
            case "help":
                canvas.DrawCircle(8, 8, 6.5f, stroke);
                canvas.DrawText("?", 8, 12, SKTextAlign.Center, font, fill);
                break;
            case "hint": // a light bulb
                canvas.DrawArc(new SKRect(3.5f, 1.5f, 12.5f, 10.5f), 125, 290, false, stroke);
                Open((5.5f, 9.7f), (6, 12), (10, 12), (10.5f, 9.7f));
                Line(6.5f, 14.5f, 9.5f, 14.5f);
                break;
            case "eye":
                canvas.DrawArc(new SKRect(0.5f, 4, 15.5f, 19), 210, 120, false, stroke);
                canvas.DrawArc(new SKRect(0.5f, -3, 15.5f, 12), 30, 120, false, stroke);
                canvas.DrawCircle(8, 8, 2.2f, fill);
                break;
            case "ring": // a pin without a wire
                canvas.DrawCircle(8, 8, 4, stroke);
                break;
            case "row":
                Line(1, 8, 15, 8);
                canvas.DrawRect(2.5f, 4, 4, 8, fill);
                canvas.DrawRect(9.5f, 5.5f, 4, 5, fill);
                break;
            case "column":
                Line(3, 1, 3, 15);
                canvas.DrawRect(3, 2.5f, 10, 4, fill);
                canvas.DrawRect(3, 9.5f, 6, 4, fill);
                break;
            case "across" or "down":
                if (icon == "down") canvas.RotateDegrees(90, 8, 8);
                Line(1.5f, 2, 1.5f, 14);
                Line(14.5f, 2, 14.5f, 14);
                canvas.DrawRect(6, 4, 4, 8, fill);
                break;
            case "mux": // several in, one out
                Open((4, 1), (12, 5), (12, 11), (4, 15), (4, 1));
                Line(1, 5, 4, 5);
                Line(1, 11, 4, 11);
                Line(12, 8, 15, 8);
                break;
            case "decoder": // one in, several out
                Line(1, 8, 6, 8);
                Open((14, 3), (10, 3), (6, 8), (10, 13), (14, 13));
                Line(6, 8, 14, 8);
                break;
            case "encoder": // several in, one out
                Open((2, 3), (6, 3), (10, 8), (6, 13), (2, 13));
                Line(2, 8, 15, 8);
                break;
            case "shift": // the bits move over by one
                Line(2, 5, 13, 5);
                Open((9.5f, 2), (13, 5), (9.5f, 8));
                for (var x = 2f; x <= 11; x += 4.5f) canvas.DrawRect(x, 11, 3, 3, fill);
                break;
            case "memory": // cells
                Box(2, 2, 12, 12);
                Line(2, 6, 14, 6);
                Line(2, 10, 14, 10);
                Line(6, 2, 6, 14);
                break;
            case "counter": Open((1, 14), (1, 11), (5, 11), (5, 7.5f), (9, 7.5f), (9, 4), (14, 4)); break; // a step at a time
            case "wave": Open((1, 12), (4, 12), (4, 4), (8, 4), (8, 12), (12, 12), (12, 4), (15, 4)); break;
            case "plus" or "minus" or "math":
                if (icon == "math") canvas.Translate(0, -2);
                Line(3, 8, 13, 8);
                if (icon != "minus") Line(8, 3, 8, 13);
                if (icon == "math") Line(3, 16, 13, 16);
                break;
            case "times":
                Line(4, 4, 12, 12);
                Line(12, 4, 4, 12);
                break;
            case "divide":
                Line(3, 8, 13, 8);
                canvas.DrawCircle(8, 4, 1.4f, fill);
                canvas.DrawCircle(8, 12, 1.4f, fill);
                break;
            case "equals":
                Line(3, 5.5f, 13, 5.5f);
                Line(3, 10.5f, 13, 10.5f);
                break;
            case "library":
                foreach (var (x, y) in new[] { (2, 2), (9, 2), (2, 9), (9, 9) }) Box(x, y, 5, 5);
                break;
            case "code": // </>
                Open((5, 4), (1, 8), (5, 12));
                Open((11, 4), (15, 8), (11, 12));
                Line(9.5f, 2.5f, 6.5f, 13.5f);
                break;
            case "page": // a new, empty one
                Open((9, 2), (3, 2), (3, 14), (13, 14), (13, 6), (9, 2), (9, 6), (13, 6));
                break;
            case "comment": // a line of text that is set aside
                Line(2, 4, 14, 4);
                Line(2, 12, 14, 12);
                Line(5, 8, 14, 8);
                canvas.DrawCircle(2.5f, 8, 1.3f, fill);
                break;
            case "export": // out of the box
                Open((5, 6), (2, 6), (2, 14), (14, 14), (14, 6), (11, 6));
                Line(8, 10, 8, 1.5f);
                Open((5, 4.5f), (8, 1.5f), (11, 4.5f));
                break;
            case "properties": // sliders
                for (var row = 0; row < 3; row++)
                {
                    var y = 3 + row * 5;
                    Line(2, y, 14, y);
                    canvas.DrawCircle(row == 1 ? 5 : 11, y, 2.2f, fill);
                }
                break;
        }
        canvas.Restore();
    }
}
