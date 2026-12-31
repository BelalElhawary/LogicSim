using System.Collections.Concurrent;
using System.Globalization;

namespace LogicSim.Core;

/// <summary>
/// That a chip is memory, and how much. It is the one thing not made of NAND: with millions of gates it
/// could not be run, so the simulator does by itself what memory does.
/// </summary>
public sealed class Memory
{
    /// <summary>The numbers of address bits, and of bits at each address, that memory comes in.</summary>
    public static IReadOnlyList<int> AddressSizes { get; } = [4, 8, 16];
    public static IReadOnlyList<int> Widths { get; } = [8, 16, 32, 64];

    internal Memory(int addressBits, int width, ulong[]? contents) => (AddressBits, Width, Contents) = (addressBits, width, contents);

    public int AddressBits { get; }
    public int Width { get; }
    public int Count => 1 << AddressBits;

    /// <summary>What a ROM holds at every address; null for memory that can be written.</summary>
    internal ulong[]? Contents { get; }
    public bool Writable => Contents is null;

    /// <summary>What it usually takes in a real chip: six to a bit that can be written, one to a bit that cannot.</summary>
    public long Transistors => (long)Count * Width * (Writable ? 6 : 1);

    public static int BytesIn(int addressBits, int width) => (1 << addressBits) * (width / 8);
}

/// <summary>
/// Memory that can be written. While write is high what is at the address follows data; out always shows
/// what is there.
/// </summary>
public static class Ram
{
    private static readonly ConcurrentDictionary<(int, int), Chip> Built = new();

    /// <summary>Inputs for the address, the data and write; outputs for what is there. Lowest bit first.</summary>
    public static Chip Of(int addressBits = 8, int width = 8) => Built.GetOrAdd((addressBits, width), _ =>
    {
        var chip = new Chip("RAM") { Memory = new Memory(addressBits, width, null) };
        for (var i = 0; i < addressBits; i++) chip.AddInput($"a{i}");
        for (var i = 0; i < width; i++) chip.AddInput($"d{i}");
        chip.AddInput("write");
        for (var i = 0; i < width; i++) chip.AddOutput($"q{i}");
        return chip;
    });
}

/// <summary>Read-only memory.</summary>
public static class Rom
{
    /// <summary>
    /// Inputs for the address, outputs for what is there, lowest bit first. Bytes not given are zero. Where
    /// there is more than a byte at an address the first is the highest, so that a program written out in
    /// hex reads the same as what the ROM gives.
    /// </summary>
    public static Chip Build(ReadOnlySpan<byte> contents, int addressBits = 8, int width = 8)
    {
        var words = new ulong[1 << addressBits];
        var each = width / 8;
        for (var i = 0; i < contents.Length; i++) words[i / each] |= (ulong)contents[i] << (each - 1 - i % each) * 8;
        var chip = new Chip("ROM") { Memory = new Memory(addressBits, width, words) };
        for (var i = 0; i < addressBits; i++) chip.AddInput($"a{i}");
        for (var i = 0; i < width; i++) chip.AddOutput($"d{i}");
        return chip;
    }

    /// <summary>
    /// Reads bytes written in hex, such as "01 0A, 0xFF" or run together as "010AFF". Anything after ; or # on a line is a comment.
    /// Returns null and says what is wrong if it cannot.
    /// </summary>
    public static byte[]? Parse(string text, out string problem, int size = 256)
    {
        var bytes = new List<byte>();
        problem = "";
        foreach (var line in text.Split('\n'))
        foreach (var word in line.Split(';', '#')[0].Split([' ', '\t', '\r', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            var digits = word.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? word[2..] : word;
            // One digit is a byte on its own; more than that must pair up.
            if (digits.Length == 0 || !digits.All(char.IsAsciiHexDigit) || (digits.Length > 1 && digits.Length % 2 != 0))
            {
                problem = $"\"{(word.Length > 12 ? word[..12] : word)}\" is not bytes in hex.";
                return null;
            }
            foreach (var pair in digits.Chunk(2))
                bytes.Add(byte.Parse(pair, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }
        if (bytes.Count == 0) problem = "There are no bytes there.";
        else if (bytes.Count > size) problem = $"That is {bytes.Count} bytes, and the ROM holds {size}.";
        return problem.Length == 0 ? [.. bytes] : null;
    }
}
