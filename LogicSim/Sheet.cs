using System.Numerics;
using SkiaSharp;
using static LogicSim.Editor;

namespace LogicSim;

/// <summary>What the assembler and the language builder draw with.</summary>
internal abstract class Sheet : IDisposable
{
    protected static readonly SKColor Here = new(240, 247, 252); // the line with the caret
    protected static readonly SKColor Good = new(22, 130, 62);
    protected static readonly SKColor CommandColor = new(0, 98, 160); // the same in the program, the list and the bytes
    protected static readonly SKColor ValueColor = new(10, 120, 110);
    protected static readonly SKColor NameColor = new(125, 65, 190);
    protected static readonly SKColor IconColor = new(21, 118, 164);
    protected static readonly SKColor Pressed = new(5, 132, 189);

    /// <summary>One for each hole, wherever it is shown: in how a thing is written, in its bits and in what it becomes.</summary>
    protected static readonly SKColor[] HoleColors =
        [ValueColor, NameColor, new(178, 92, 0), new(190, 40, 110), new(70, 120, 20), new(120, 82, 60)];

    protected static SKColor HoleColor(int index) => HoleColors[index % HoleColors.Length];

    protected readonly SKPaint _fill = new() { IsAntialias = true };
    protected readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    private readonly Writing _writing = new();
    protected readonly SKFont _font = new(Sans, 13);
    protected readonly SKFont _small = new(Sans, 11);
    protected readonly SKFont _bold = new(SansBold, 11);
    protected readonly SKFont _mono = new(Mono, 12);
    protected readonly SKFont _code = new(Mono, 14);

    protected void Fill(SKCanvas canvas, SKRect rect, SKColor color, float round = 0)
    {
        _fill.Color = color;
        canvas.DrawRoundRect(rect, round, round, _fill);
    }

    protected void Frame(SKCanvas canvas, SKRect rect, SKColor color, float round = 0, float width = 1)
    {
        _stroke.Color = color;
        _stroke.StrokeWidth = width;
        canvas.DrawRoundRect(rect, round, round, _stroke);
    }

    protected void Rule(SKCanvas canvas, float x1, float y1, float x2, float y2)
    {
        _stroke.Color = Edge;
        _stroke.StrokeWidth = 1;
        canvas.DrawLine(x1, y1, x2, y2, _stroke);
    }

    protected void Say(SKCanvas canvas, string text, float x, float y, SKColor color, SKFont? font = null, SKTextAlign align = SKTextAlign.Left)
    {
        _fill.Color = color;
        _writing.Draw(canvas, text, new Vector2(x, y), align, font ?? _font, _fill);
    }

    protected static string Shortened(string text, float room, SKFont font)
    {
        if (font.MeasureText(text) <= room) return text;
        var length = text.Length;
        while (length > 0 && font.MeasureText(text[..length] + "…") > room) length--;
        return text[..length].TrimEnd() + "…";
    }

    /// <summary>How something is written, with each hole in its color. Returns where it ends.</summary>
    protected float Written(SKCanvas canvas, string write, float x, float y, float right, SKFont font, SKColor? color = null)
    {
        var hole = 0;
        for (var at = 0; at < write.Length;)
        {
            var open = write.IndexOf('{', at);
            if (open < 0) open = write.Length;
            if (open > at) Piece(write[at..open].Replace("}}", "}"), color ?? CommandColor);
            if (open >= write.Length) break;
            if (open + 1 < write.Length && write[open + 1] == '{')
            {
                Piece("{", color ?? CommandColor);
                at = open + 2;
                continue;
            }
            var close = write.IndexOf('}', open);
            if (close < 0) close = write.Length;
            Piece(write[(open + 1)..close].Split(':')[0].Trim(), HoleColor(hole++));
            at = Math.Min(close + 1, write.Length);
        }
        return x;

        void Piece(string text, SKColor ink)
        {
            if (x >= right) return;
            var shown = Shortened(text, right - x, font);
            Say(canvas, shown, x, y, ink, font);
            x = shown == text ? x + font.MeasureText(text) : right;
        }
    }

    public virtual void Dispose()
    {
        foreach (var thing in new IDisposable[] { _fill, _stroke, _font, _small, _bold, _mono, _code }) thing.Dispose();
    }
}
