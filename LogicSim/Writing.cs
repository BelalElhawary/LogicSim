using System.Numerics;
using SkiaSharp;

namespace LogicSim;

/// <summary>
/// Draws text, and keeps how its letters are laid out. That takes longer than drawing them, and most of what is
/// written stays the same from one frame to the next.
/// </summary>
internal sealed class Writing
{
    private const int Most = 4000;

    private readonly Dictionary<(string Text, nint Typeface, float Size), (SKTextBlob? Letters, float Width)> _known = [];

    public void Draw(SKCanvas canvas, string text, Vector2 at, SKTextAlign align, SKFont font, SKPaint paint)
    {
        var key = (text, font.Typeface.Handle, font.Size);
        if (!_known.TryGetValue(key, out var known))
        {
            if (_known.Count >= Most)
            {
                foreach (var (letters, _) in _known.Values) letters?.Dispose();
                _known.Clear();
            }
            _known.Add(key, known = (SKTextBlob.Create(text, font), font.MeasureText(text)));
        }
        if (known.Letters is null) return; // nothing but spaces, or nothing at all
        var left = align switch { SKTextAlign.Center => known.Width / 2, SKTextAlign.Right => known.Width, _ => 0 };
        canvas.DrawText(known.Letters, at.X - left, at.Y, paint);
    }
}
