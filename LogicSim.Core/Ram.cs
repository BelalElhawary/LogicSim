namespace LogicSim.Core;

/// <summary>
/// Memory that can be written: 256 bytes of latches, built from NAND like everything else. While
/// write is high the byte at the address follows data; out always shows the byte at the address.
/// </summary>
public static class Ram
{
    /// <summary>Inputs a0 to a7, d0 to d7, write; outputs q0 to q7, lowest bit first.</summary>
    public static Chip Chip { get; } = Build();

    private static Chip Build()
    {
        var chip = new Chip("RAM");
        var address = Enumerable.Range(0, 8).Select(i => chip.AddInput($"a{i}")).ToArray();
        var data = Enumerable.Range(0, 8).Select(i => chip.AddInput($"d{i}")).ToArray();
        var write = chip.AddInput("write");

        Source Not(Source x) => chip.Add(Library.Not, x).Out;
        Source And(Source x, Source y) => chip.Add(Library.And, x, y).Out;
        Source Nand(Source x, Source y) => chip.Add(Chip.Nand, x, y).Out;
        var inverted = address.Select(Not).ToArray();
        var flipped = data.Select(Not).ToArray();

        // One line for every value of four address bits.
        Source[] Lines(int from) => Enumerable.Range(0, 16)
            .Select(value => Enumerable.Range(from, 4)
                .Select(i => (value >> (i - from) & 1) != 0 ? address[i] : inverted[i])
                .Aggregate(And))
            .ToArray();
        var (low, high) = (Lines(0), Lines(4));

        var stored = new Source[256][];
        for (var cell = 0; cell < 256; cell++)
        {
            var closed = chip.Add(Chip.Nand, And(low[cell & 15], high[cell >> 4]), write);
            chip.Mark(closed, Trait.StartsHigh); // or every latch would be open for the first instant
            var enable = Not(closed.Out);
            // A latch wakes up high, so each holds its bit upside down for the memory to start at zero.
            stored[cell] = flipped.Select(bit => Not(chip.Add(Library.DLatch, bit, enable).Out)).ToArray();
        }

        for (var bit = 0; bit < 8; bit++)
        {
            // Halved by one address bit at a time until the byte asked for is left.
            var left = stored.Select(cell => cell[bit]).ToArray();
            for (var line = 0; line < 8; line++)
                left = left.Chunk(2)
                    .Select(pair => Nand(Nand(pair[0], inverted[line]), Nand(pair[1], address[line])))
                    .ToArray();
            chip.AddOutput($"q{bit}", left[0]);
        }
        return chip;
    }
}
