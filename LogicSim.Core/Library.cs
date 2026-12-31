namespace LogicSim.Core;

/// <summary>Stock chips built from NAND only. The decoders are offered in the editor.</summary>
public static class Library
{
    public static Chip Not { get; } = Build("NOT", ["in"], (c, i) =>
        c.AddOutput("out", c.Add(Chip.Nand, i[0], i[0]).Out));

    public static Chip And { get; } = Build("AND", ["a", "b"], (c, i) =>
        c.AddOutput("out", c.Add(Not, c.Add(Chip.Nand, i[0], i[1]).Out).Out));

    public static Chip Or { get; } = Build("OR", ["a", "b"], (c, i) =>
        c.AddOutput("out", c.Add(Chip.Nand, c.Add(Not, i[0]).Out, c.Add(Not, i[1]).Out).Out));

    public static Chip Xor { get; } = Build("XOR", ["a", "b"], (c, i) =>
    {
        var middle = c.Add(Chip.Nand, i[0], i[1]).Out;
        var left = c.Add(Chip.Nand, i[0], middle).Out;
        var right = c.Add(Chip.Nand, i[1], middle).Out;
        c.AddOutput("out", c.Add(Chip.Nand, left, right).Out);
    });

    public static Chip Nor { get; } = Build("NOR", ["a", "b"], (c, i) =>
        c.AddOutput("out", c.Add(Not, c.Add(Or, i[0], i[1]).Out).Out));

    public static Chip Xnor { get; } = Build("XNOR", ["a", "b"], (c, i) =>
        c.AddOutput("out", c.Add(Not, c.Add(Xor, i[0], i[1]).Out).Out));

    public static Chip FullAdder { get; } = Build("FULL ADDER", ["a", "b", "carry"], (c, i) =>
    {
        var half = c.Add(Xor, i[0], i[1]).Out;
        c.AddOutput("sum", c.Add(Xor, half, i[2]).Out);
        c.AddOutput("carry", c.Add(Or, c.Add(And, i[0], i[1]).Out, c.Add(And, half, i[2]).Out).Out);
    });

    /// <summary>Transparent while enable is high, holds while it is low. It wakes up high.</summary>
    public static Chip DLatch { get; } = Build("D LATCH", ["d", "enable"], (c, i) =>
    {
        var set = c.Add(Chip.Nand, i[0], i[1]);
        var reset = c.Add(Chip.Nand, set.Out, i[1]);
        var q = c.Add(Chip.Nand, set.Out);
        var notQ = c.Add(Chip.Nand, reset.Out, q.Out);
        c.Connect(notQ.Out, q.Input(1));
        foreach (var nand in new[] { set, reset, q }) c.Mark(nand, Trait.StartsHigh);
        c.AddOutput("q", q.Out);
    });

    /// <summary>Master-slave: takes d on the rising edge of the clock.</summary>
    public static Chip DFlipFlop { get; } = Build("D FLIP-FLOP", ["d", "clock"], (c, i) =>
    {
        var master = c.Add(DLatch, i[0], c.Add(Not, i[1]).Out);
        c.AddOutput("q", c.Add(DLatch, master.Out, i[1]).Out);
    });

    /// <summary>Inputs a0.., b0.., carry; outputs s0.., carry.</summary>
    public static Chip Adder(int bits)
    {
        string[] names = [.. Pins("a", bits), .. Pins("b", bits), "carry"];
        return Build($"ADDER {bits}", names, (c, i) =>
        {
            var carry = i[2 * bits];
            for (var bit = 0; bit < bits; bit++)
            {
                var adder = c.Add(FullAdder, i[bit], i[bits + bit], carry);
                c.AddOutput($"s{bit}", adder.Output(0));
                carry = adder.Output(1);
            }
            c.AddOutput("carry", carry);
        });
    }

    /// <summary>Synchronous counter; outputs q0...</summary>
    public static Chip Counter(int bits) => Build($"COUNTER {bits}", ["clock"], (c, i) =>
    {
        Source? carry = null; // no carry into bit 0: it always toggles
        for (var bit = 0; bit < bits; bit++)
        {
            var flipFlop = c.Add(DFlipFlop);
            c.Connect(i[0], flipFlop.Input(1));
            var next = carry is { } x ? c.Add(Xor, flipFlop.Out, x).Out : c.Add(Not, flipFlop.Out).Out;
            c.Connect(next, flipFlop.Input(0));
            carry = carry is { } y ? c.Add(And, flipFlop.Out, y).Out : flipFlop.Out;
            c.AddOutput($"q{bit}", flipFlop.Out);
        }
    });

    /// <summary>Inputs a0.., lowest bit first; only the output y that they number is high.</summary>
    public static Chip Decoder(int bits) => Build($"DECODER {bits}-{1 << bits}", [.. Pins("a", bits)], (c, i) =>
    {
        var lines = OneHot(c, i);
        for (var value = 0; value < lines.Length; value++) c.AddOutput($"y{value}", lines[value]);
    });

    /// <summary>Inputs d0.., a hex digit; outputs light the segments a to g that draw it.</summary>
    public static Chip SegmentDecoder() => Build("DECODER 7-SEG", [.. Pins("d", 4)], (c, i) =>
    {
        // For 0 to F, which segments are lit: bit 0 is a, bit 6 is g.
        int[] digits = [0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F, 0x77, 0x7C, 0x39, 0x5E, 0x79, 0x71];
        var lines = OneHot(c, i);
        for (var segment = 0; segment < 7; segment++)
        {
            var lit = lines.Where((_, digit) => (digits[digit] >> segment & 1) != 0)
                .Aggregate((a, b) => c.Add(Or, a, b).Out);
            c.AddOutput($"{(char)('a' + segment)}", lit);
        }
    });

    // One line for every value the inputs can hold.
    internal static Source[] OneHot(Chip chip, Source[] inputs)
    {
        var inverted = inputs.Select(input => chip.Add(Not, input).Out).ToArray();
        return Enumerable.Range(0, 1 << inputs.Length)
            .Select(value => inputs.Select((input, bit) => (value >> bit & 1) != 0 ? input : inverted[bit])
                .Aggregate((a, b) => chip.Add(And, a, b).Out))
            .ToArray();
    }

    private static IEnumerable<string> Pins(string prefix, int count) =>
        Enumerable.Range(0, count).Select(i => prefix + i);

    private static Chip Build(string name, string[] inputs, Action<Chip, Source[]> wire)
    {
        var chip = new Chip(name);
        var sources = inputs.Select(chip.AddInput).ToArray();
        wire(chip, sources);
        return chip;
    }
}
