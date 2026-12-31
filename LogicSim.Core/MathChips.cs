using System.Collections.Concurrent;

namespace LogicSim.Core;

/// <summary>A built-in chip and how its single bits are grouped into the pins the user sees.</summary>
internal sealed record StockChip(Chip Chip, PinInfo[] Inputs, PinInfo[] Outputs);

/// <summary>Arithmetic on unsigned buses, and the multiplexer, built from NAND only, one chip for each width.</summary>
internal static class MathChips
{
    public static IReadOnlyList<string> Names { get; } = ["ADD", "SUBTRACT", "MULTIPLY", "DIVIDE", "COMPARE"];

    public const string Mux = "MUX";

    /// <summary>Everything here: the arithmetic, and the multiplexer.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Names, Mux];

    private static readonly ConcurrentDictionary<(string, int), StockChip> Built = new();

    public static StockChip Get(string name, int width) => Built.GetOrAdd((name, width), key => Build(key.Item1, key.Item2));

    private static StockChip Build(string name, int width)
    {
        var chip = new Chip($"{name} {width}");
        var inputs = new List<PinInfo>();
        var outputs = new List<PinInfo>();

        Source[] In(string pin, int bits)
        {
            inputs.Add(new PinInfo(inputs.Count, pin, bits));
            return Enumerable.Range(0, bits).Select(i => chip.AddInput($"{pin}{i}")).ToArray();
        }

        void Out(string pin, params Source[] bits)
        {
            outputs.Add(new PinInfo(outputs.Count, pin, bits.Length));
            for (var i = 0; i < bits.Length; i++) chip.AddOutput($"{pin}{i}", bits[i]);
        }

        Source Not(Source x) => chip.Add(Library.Not, x).Out;

        if (name == Mux) // I0 while S is low, I1 while it is high
        {
            var low = In("I0", width);
            var high = In("I1", width);
            var select = In("S", 1)[0];
            var other = Not(select);
            Out("out", Enumerable.Range(0, width).Select(i => chip.Add(Chip.Nand,
                chip.Add(Chip.Nand, low[i], other).Out, chip.Add(Chip.Nand, high[i], select).Out).Out).ToArray());
            return new StockChip(chip, [.. inputs], [.. outputs]);
        }

        var a = In("a", width);
        var b = In("b", width);
        var zero = chip.Add(Library.And, a[0], Not(a[0])).Out;
        var one = Not(zero);

        (Source[] Sum, Source Carry) Add(Source[] x, Source[] y, Source carry)
        {
            var sum = new Source[x.Length];
            for (var i = 0; i < x.Length; i++)
            {
                var adder = chip.Add(Library.FullAdder, x[i], y[i], carry);
                (sum[i], carry) = (adder.Output(0), adder.Output(1));
            }
            return (sum, carry);
        }

        // x - y is x + not y + 1; no carry out of that means y was the bigger one.
        (Source[] Difference, Source NoBorrow) Subtract(Source[] x, Source[] y) => Add(x, y.Select(Not).ToArray(), one);

        switch (name)
        {
            case "ADD":
                var (sum, carry) = Add(a, b, In("carry in", 1)[0]);
                Out("sum", sum);
                Out("carry", carry);
                break;

            case "SUBTRACT":
                var (difference, noBorrow) = Subtract(a, b);
                Out("diff", difference);
                Out("borrow", Not(noBorrow));
                break;

            case "MULTIPLY": // long multiplication: add a shifted a for every bit of b that is set
                var product = Enumerable.Repeat(zero, 2 * width).ToArray();
                for (var row = 0; row < width; row++)
                {
                    var partial = a.Select(bit => chip.Add(Library.And, bit, b[row]).Out).ToArray();
                    var (part, over) = Add(product[row..(row + width)], partial, zero);
                    part.CopyTo(product, row);
                    product[row + width] = over;
                }
                Out("low", product[..width]);
                Out("high", product[width..]);
                break;

            case "DIVIDE": // long division, from the top bit of a down
                var quotient = new Source[width];
                var remainder = Enumerable.Repeat(zero, width).ToArray();
                Source[] divisor = [.. b, zero];
                for (var bit = width - 1; bit >= 0; bit--)
                {
                    Source[] shifted = [a[bit], .. remainder];
                    var (less, fits) = Subtract(shifted, divisor);
                    var keep = Not(fits);
                    remainder = Enumerable.Range(0, width).Select(i => chip.Add(Chip.Nand,
                        chip.Add(Chip.Nand, fits, less[i]).Out, chip.Add(Chip.Nand, keep, shifted[i]).Out).Out).ToArray();
                    quotient[bit] = fits;
                }
                Out("quotient", quotient);
                Out("remainder", remainder);
                break;

            case "COMPARE":
                var (gap, atLeast) = Subtract(a, b);
                var smaller = Not(atLeast);
                var equal = Not(gap.Aggregate((x, y) => chip.Add(Library.Or, x, y).Out));
                Out("a<b", smaller);
                Out("a=b", equal);
                Out("a>b", Not(chip.Add(Library.Or, smaller, equal).Out));
                break;

            default:
                throw new InvalidOperationException($"There is no chip called {name}.");
        }
        return new StockChip(chip, [.. inputs], [.. outputs]);
    }
}
