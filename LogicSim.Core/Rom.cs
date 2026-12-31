using System.Globalization;

namespace LogicSim.Core;

/// <summary>Read-only memory: 256 bytes, built from NAND for whatever it holds.</summary>
public static class Rom
{
    public const int Size = 256;

    /// <summary>Inputs a0 to a7, outputs d0 to d7, lowest bit first. Bytes not given are zero.</summary>
    public static Chip Build(ReadOnlySpan<byte> contents)
    {
        var bytes = new byte[Size];
        contents.CopyTo(bytes);

        var chip = new Chip("ROM");
        var address = Enumerable.Range(0, 8).Select(i => chip.AddInput($"a{i}")).ToArray();
        var inverted = new Source?[8];
        Source? high = null;
        Source Not(Source x) => chip.Add(Library.Not, x).Out;
        Source Nand(Source x, Source y) => chip.Add(Chip.Nand, x, y).Out;

        for (var bit = 0; bit < 8; bit++)
            if (Select(bit, 0, Size, 7) is { } data) chip.AddOutput($"d{bit}", data);
            else chip.AddOutput($"d{bit}"); // nothing drives it, so it reads low
        return chip;

        // One bit of a run of bytes, chosen by the address; null where it is zero all through.
        Source? Select(int bit, int from, int count, int line)
        {
            var ones = 0;
            for (var i = from; i < from + count; i++) ones += bytes[i] >> bit & 1;
            if (ones == 0) return null;
            if (ones == count) return high ??= chip.Add(Library.Not).Out; // the inverse of nothing

            var half = count / 2;
            var first = Select(bit, from, half, line - 1);
            var second = Select(bit, from + half, half, line - 1);
            if (first == second) return first;

            var other = inverted[line] ??= Not(address[line]);
            if (first is not { } low) return Not(Nand(second!.Value, address[line]));
            if (second is not { } upper) return Not(Nand(low, other));
            return Nand(Nand(low, other), Nand(upper, address[line]));
        }
    }

    /// <summary>
    /// Reads bytes written in hex, such as "01 0A, 0xFF" or run together as "010AFF". Anything after ; or # on a line is a comment.
    /// Returns null and says what is wrong if it cannot.
    /// </summary>
    public static byte[]? Parse(string text, out string problem)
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
        else if (bytes.Count > Size) problem = $"That is {bytes.Count} bytes, and a ROM holds {Size}.";
        return problem.Length == 0 ? [.. bytes] : null;
    }
}
