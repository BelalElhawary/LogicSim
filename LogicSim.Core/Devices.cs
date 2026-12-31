namespace LogicSim.Core;

/// <summary>
/// Hardware that has to be watched on every tick, not just whenever the screen is redrawn:
/// it remembers things, or would miss short pulses.
/// </summary>
public abstract class Device
{
    private protected Device(IReadOnlyList<Source?> pins) => Pins = pins;

    /// <summary>What drives each input bit, lowest first; null reads as low.</summary>
    internal IReadOnlyList<Source?> Pins { get; }

    internal abstract void Sample(long bits);
}

/// <summary>A 16 by 16 display that keeps its pixels. Set x, y and pixel, then raise write.</summary>
public sealed class PixelScreen : Device
{
    public const int Size = 16;

    private readonly ushort[] _rows = new ushort[Size];
    private long _previous;

    /// <param name="pins">x (4 bits), y (4 bits), pixel, write, clear.</param>
    public PixelScreen(IReadOnlyList<Source?> pins) : base(pins) { }

    public bool this[int x, int y] => (Volatile.Read(ref _rows[y]) >> x & 1) != 0;

    internal override void Sample(long bits)
    {
        if ((bits & 1 << 10) != 0) Array.Clear(_rows);
        else if ((bits & 1 << 9) != 0 && (_previous & 1 << 9) == 0)
        {
            // Like a flip-flop, take what was there just before the edge, so a counter stepped by
            // the same clock that writes does not move the address first.
            var x = (int)(_previous & 15);
            var y = (int)(_previous >> 4 & 15);
            if ((_previous & 1 << 8) != 0) _rows[y] |= (ushort)(1 << x);
            else _rows[y] &= (ushort)~(1 << x);
        }
        _previous = bits;
    }
}

/// <summary>
/// A <see cref="PixelScreen"/> of any of several sizes. x and y are a byte each whatever the size, so
/// changing it keeps the wires; a dot outside the screen is not drawn.
/// </summary>
public sealed class PixelLcd : Device
{
    private const int Pixel = 1 << 16, Write = 1 << 17, Clear = 1 << 18;

    public static IReadOnlyList<(int Width, int Height)> Sizes { get; } =
        [(8, 8), (16, 16), (32, 16), (32, 32), (64, 32), (64, 64), (128, 64)];

    private readonly bool[] _dots;
    private long _previous;

    /// <param name="pins">x (8 bits), y (8 bits), pixel, write, clear.</param>
    public PixelLcd(IReadOnlyList<Source?> pins, int size) : base(pins)
    {
        (Width, Height) = SizeAt(size);
        _dots = new bool[Width * Height];
    }

    public static (int Width, int Height) SizeAt(int size) => Sizes[Math.Clamp(size, 0, Sizes.Count - 1)];

    public int Width { get; }
    public int Height { get; }

    public bool this[int x, int y] => Volatile.Read(ref _dots[y * Width + x]);

    internal override void Sample(long bits)
    {
        if ((bits & Clear) != 0) Array.Clear(_dots);
        else if ((bits & Write) != 0 && (_previous & Write) == 0)
        {
            // What was there just before the edge, as for the small screen.
            var x = (int)(_previous & 255);
            var y = (int)(_previous >> 8 & 255);
            if (x < Width && y < Height) _dots[y * Width + x] = (_previous & Pixel) != 0;
        }
        _previous = bits;
    }
}

/// <summary>
/// Like <see cref="PixelLcd"/> in full color: each dot takes a byte each of red, green and blue.
/// </summary>
public sealed class RgbLcd : Device
{
    private const long Write = 1L << 40, Clear = 1L << 41;

    private readonly int[] _dots; // 0xRRGGBB
    private long _previous;

    /// <param name="pins">x, y, r, g, b (8 bits each), write, clear.</param>
    public RgbLcd(IReadOnlyList<Source?> pins, int size) : base(pins)
    {
        (Width, Height) = PixelLcd.SizeAt(size);
        _dots = new int[Width * Height];
    }

    public int Width { get; }
    public int Height { get; }

    public int this[int x, int y] => Volatile.Read(ref _dots[y * Width + x]);

    internal override void Sample(long bits)
    {
        if ((bits & Clear) != 0) Array.Clear(_dots);
        else if ((bits & Write) != 0 && (_previous & Write) == 0)
        {
            var x = (int)(_previous & 255);
            var y = (int)(_previous >> 8 & 255);
            int Byte(int at) => (int)(_previous >> at & 255);
            if (x < Width && y < Height) _dots[y * Width + x] = Byte(16) << 16 | Byte(24) << 8 | Byte(32);
        }
        _previous = bits;
    }
}

/// <summary>
/// Rows of characters, written one at a time: put an ASCII code on data and raise write. A new line
/// and a backspace do what they say, and the text moves up when the last line is full.
/// </summary>
public sealed class TextLcd : Device
{
    private const int Write = 1 << 8, Clear = 1 << 9;

    public static IReadOnlyList<(int Columns, int Rows)> Sizes { get; } = [(16, 2), (16, 4), (20, 4)];

    private readonly char[] _cells;
    private int _cursor; // one past the last cell until the next character needs the room
    private long _previous;

    /// <param name="pins">data (8 bits), write, clear.</param>
    public TextLcd(IReadOnlyList<Source?> pins, int size) : base(pins)
    {
        (Columns, Rows) = SizeAt(size);
        _cells = new char[Columns * Rows];
        Array.Fill(_cells, ' ');
    }

    public static (int Columns, int Rows) SizeAt(int size) => Sizes[Math.Clamp(size, 0, Sizes.Count - 1)];

    public int Columns { get; }
    public int Rows { get; }

    public string Line(int row) => new(_cells, row * Columns, Columns);

    internal override void Sample(long bits)
    {
        if ((bits & Clear) != 0)
        {
            Array.Fill(_cells, ' ');
            _cursor = 0;
        }
        else if ((bits & Write) != 0 && (_previous & Write) == 0) Put((int)(_previous & 255));
        _previous = bits;
    }

    private void Put(int code)
    {
        if (code == '\b')
        {
            if (_cursor > 0) _cells[--_cursor] = ' ';
        }
        else if (code is '\r' or '\n')
        {
            if (_cursor == _cells.Length) Scroll();
            _cursor = (_cursor / Columns + 1) * Columns;
        }
        else if (code is >= ' ' and <= '~')
        {
            if (_cursor == _cells.Length) Scroll();
            _cells[_cursor++] = (char)code;
        }
    }

    private void Scroll()
    {
        Array.Copy(_cells, Columns, _cells, 0, _cells.Length - Columns);
        Array.Fill(_cells, ' ', _cells.Length - Columns, Columns);
        _cursor -= Columns;
    }
}

/// <summary>Beeps while "on" is high, at one of sixteen semitones.</summary>
public sealed class Buzzer : Device
{
    private int _level = -1;
    private int _pulse = -1;

    /// <param name="pins">on, note (4 bits).</param>
    public Buzzer(IReadOnlyList<Source?> pins) : base(pins) { }

    internal override void Sample(long bits)
    {
        var note = (bits & 1) != 0 ? (int)(bits >> 1 & 15) : -1;
        Volatile.Write(ref _level, note);
        if (note >= 0) Volatile.Write(ref _pulse, note);
    }

    /// <summary>The note to sound now, or -1. A pulse too short to be seen still counts once.</summary>
    public int TakeNote()
    {
        var pulse = Interlocked.Exchange(ref _pulse, -1);
        return pulse >= 0 ? pulse : Volatile.Read(ref _level);
    }
}
