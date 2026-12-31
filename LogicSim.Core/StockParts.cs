using System.Collections.Concurrent;

namespace LogicSim.Core;

/// <summary>
/// The built-in parts of a computer that are neither arithmetic nor single gates: what remembers, what
/// selects, what shifts, and gates for whole buses. All of them are built from NAND only.
/// </summary>
internal static class StockParts
{
    // Like the gates', these names cannot clash with that of a chip the user made.
    private const string Prefix = "part:";

    public const string Register = Prefix + "REGISTER";
    public const string Counter = Prefix + "COUNTER";
    public const string Shifter = Prefix + "SHIFTER";
    public const string Mux4 = Prefix + "MUX 4-1";
    public const string Mux8 = Prefix + "MUX 8-1";
    public const string Decoder4 = Prefix + "DECODER 2-4 EN";
    public const string Decoder8 = Prefix + "DECODER 3-8 EN";
    public const string Decoder16 = Prefix + "DECODER 4-16";
    public const string Encoder4 = Prefix + "ENCODER 4-2";
    public const string Encoder8 = Prefix + "ENCODER 8-3";

    private static readonly IReadOnlyList<int> Single = [];

    /// <summary>The widths each part comes in; none for a part that is always the same.</summary>
    private static readonly Dictionary<string, IReadOnlyList<int>> Widths = new()
    {
        [Register] = Node.Widths, [Counter] = Node.Widths, [Shifter] = [.. Node.Widths.Skip(1)], [Mux4] = Node.Widths, [Mux8] = Node.Widths,
        [Decoder4] = Single, [Decoder8] = Single, [Decoder16] = Single, [Encoder4] = Single, [Encoder8] = Single,
    };

    private static readonly ConcurrentDictionary<(string, int), StockChip> Built = new();

    public static bool Has(string name) => Widths.ContainsKey(name);

    public static IReadOnlyList<int> WidthsOf(string name) => Widths[name];

    /// <summary>A width the part does not come in, as a damaged file may ask for, gives the nearest it does.</summary>
    public static StockChip Get(string name, int width)
    {
        var widths = Widths[name];
        width = widths.Count == 0 ? 1 : widths.MinBy(w => Math.Abs(w - width));
        return Built.GetOrAdd((name, width), key => Build(key.Item1, key.Item2));
    }

    /// <summary>One gate for every bit of a bus.</summary>
    public static StockChip Gates(Chip gate, int width) => Built.GetOrAdd((gate.Name, width), _ =>
    {
        var make = new Maker($"{gate.Name} {width}");
        var inputs = gate.Inputs.Select(pin => make.In(pin, width)).ToArray();
        make.Out("out", Enumerable.Range(0, width)
            .Select(bit => make.Chip.Add(gate, inputs.Select(bus => bus[bit]).ToArray()).Out).ToArray());
        return make.Done();
    });

    private static StockChip Build(string name, int width)
    {
        var title = name[Prefix.Length..];
        var make = new Maker(Widths[name].Count > 0 ? $"{title} {width}" : title);

        switch (name)
        {
            case Register:
            {
                var data = make.In("data", width);
                var write = make.In("write", 1, high: true)[0];
                var (reset, clock) = (make.In("reset", 1)[0], make.Clock());
                var stored = make.Store(width, reset, clock);
                make.Out("out", stored.Select(s => s.Out).ToArray());
                for (var i = 0; i < width; i++) make.Chip.Connect(make.Choose(write, data[i], stored[i].Out), stored[i].Input(0));
                break;
            }
            case Counter:
            {
                var data = make.In("data", width);
                var load = make.In("load", 1)[0];
                var enable = make.In("enable", 1, high: true)[0];
                var (reset, clock) = (make.In("reset", 1)[0], make.Clock());
                var stored = make.Store(width, reset, clock);
                make.Out("out", stored.Select(s => s.Out).ToArray());
                var carry = enable; // a bit flips when all those below it are high
                for (var i = 0; i < width; i++)
                {
                    var counted = make.Xor(stored[i].Out, carry);
                    make.Chip.Connect(make.Choose(load, data[i], counted), stored[i].Input(0));
                    carry = make.And(stored[i].Out, carry);
                }
                make.Out("carry", carry);
                break;
            }
            case Mux4 or Mux8:
            {
                var lines = name == Mux4 ? 2 : 3;
                var left = Enumerable.Range(0, 1 << lines).Select(i => make.In($"I{i}", width)).ToArray();
                var select = make.Bits("S", lines);
                foreach (var line in select) // halved by one line at a time until one is left
                    left = left.Chunk(2).Select(pair => pair[0].Zip(pair[1], (low, high) => make.Choose(line, high, low)).ToArray()).ToArray();
                make.Out("out", left[0]);
                break;
            }
            case Decoder4 or Decoder8 or Decoder16:
            {
                var address = make.Bits("a", name == Decoder4 ? 2 : name == Decoder8 ? 3 : 4);
                var enable = make.In("enable", 1, high: true)[0];
                var lines = Library.OneHot(make.Chip, address);
                for (var i = 0; i < lines.Length; i++) make.Out($"y{i}", make.And(lines[i], enable));
                break;
            }
            case Encoder4 or Encoder8:
            {
                var lines = name == Encoder4 ? 2 : 3;
                var asked = make.Bits("d", 1 << lines);
                // Only the highest one that is high counts: each is let through if none above it is.
                var chosen = new Source[asked.Length];
                var above = chosen[^1] = asked[^1];
                for (var i = asked.Length - 2; i >= 0; i--)
                {
                    chosen[i] = make.And(asked[i], make.Not(above));
                    above = make.Or(asked[i], above);
                }
                for (var line = 0; line < lines; line++)
                    make.Out($"a{line}", chosen.Where((_, i) => (i >> line & 1) != 0).Aggregate(make.Or));
                make.Out("valid", above);
                break;
            }
            case Shifter:
            {
                var data = make.In("data", width);
                var amount = make.In("amount", width <= 16 ? 4 : 8, value: 1); // enough to shift everything out
                var right = make.In("right", 1)[0];
                // To shift right is to shift left what is written backwards.
                Source[] Turned(Source[] bits) => bits.Select((bit, i) => make.Choose(right, bits[width - 1 - i], bit)).ToArray();
                var shifted = Turned(data);
                for (var stage = 0; stage < amount.Length; stage++)
                {
                    var (by, from, on, off) = (1 << stage, shifted, amount[stage], make.Not(amount[stage]));
                    shifted = from.Select((bit, i) => i < by ? make.And(bit, off) : make.Choose(on, from[i - by], bit)).ToArray();
                }
                make.Out("out", Turned(shifted));
                break;
            }
            default:
                throw new InvalidOperationException($"There is no part called {name}.");
        }
        return make.Done();
    }

    // Master-slave like Library.DFlipFlop, with two differences: while reset is high both latches are
    // held low, whatever the clock does, and it is low when the power comes on instead of either.
    private static readonly Chip Cell = BuildCell();

    private static Chip BuildCell()
    {
        var chip = new Chip("REGISTER BIT");
        var (data, notReset, clock, notClock) =
            (chip.AddInput("d"), chip.AddInput("keep"), chip.AddInput("clock"), chip.AddInput("not clock"));

        Source Latch(Source d, Source enable)
        {
            Part Nand(Source a, Source b) => chip.Add(Chip.Nand, a, b);
            var set = Nand(d, enable);
            var clear = Nand(set.Out, enable);
            var held = Nand(clear.Out, notReset);
            var low = Nand(held.Out, held.Out); // clear, or reset
            var q = chip.Add(Chip.Nand, set.Out);
            var notQ = Nand(low.Out, q.Out);
            chip.Connect(notQ.Out, q.Input(1));
            // At rest and holding a zero; without this it could come up as either.
            foreach (var part in new[] { set, clear, low, notQ }) chip.Mark(part, Trait.StartsHigh);
            return q.Out;
        }

        var master = Latch(chip.Add(Library.And, data, notReset).Out, notClock);
        chip.AddOutput("q", Latch(master, clock));
        return chip;
    }

    /// <summary>Puts a chip together, grouping its single bits into the pins the user sees.</summary>
    private sealed class Maker(string name)
    {
        private readonly List<PinInfo> _inputs = [];
        private readonly List<PinInfo> _outputs = [];

        public Chip Chip { get; } = new(name);

        /// <param name="high">Read as high when nothing is wired to it.</param>
        /// <param name="value">Read as this when nothing is wired to it.</param>
        public Source[] In(string pin, int bits, bool high = false, ulong? value = null)
        {
            _inputs.Add(new PinInfo(_inputs.Count, pin, bits) { Default = high ? 1 : value });
            return Enumerable.Range(0, bits).Select(i => Chip.AddInput(bits == 1 ? pin : $"{pin}{i}")).ToArray();
        }

        /// <summary>A pin that follows the main clock when nothing is wired to it.</summary>
        public Source Clock()
        {
            _inputs.Add(new PinInfo(_inputs.Count, "clk", 1) { Clock = true });
            return Chip.AddInput("clk");
        }

        /// <summary>A pin of its own for every bit.</summary>
        public Source[] Bits(string pin, int count) => Enumerable.Range(0, count).Select(i => In($"{pin}{i}", 1)[0]).ToArray();

        public void Out(string pin, params Source[] bits)
        {
            _outputs.Add(new PinInfo(_outputs.Count, pin, bits.Length));
            for (var i = 0; i < bits.Length; i++) Chip.AddOutput(bits.Length == 1 ? pin : $"{pin}{i}", bits[i]);
        }

        public Source Not(Source x) => Chip.Add(Library.Not, x).Out;
        public Source And(Source x, Source y) => Chip.Add(Library.And, x, y).Out;
        public Source Or(Source x, Source y) => Chip.Add(Library.Or, x, y).Out;
        public Source Xor(Source x, Source y) => Chip.Add(Library.Xor, x, y).Out;

        private readonly Dictionary<Source, Source> _inverse = [];

        public Source Choose(Source select, Source high, Source low)
        {
            if (!_inverse.TryGetValue(select, out var other)) _inverse.Add(select, other = Not(select));
            return Chip.Add(Chip.Nand, Chip.Add(Chip.Nand, high, select).Out, Chip.Add(Chip.Nand, low, other).Out).Out;
        }

        /// <summary>Bits that take what is wired to their first pin when the clock rises.</summary>
        public Part[] Store(int bits, Source reset, Source clock)
        {
            // A counter that is reset by its own value must not be by one that only shows up while its bits
            // are still changing over, some before others.
            var keep = Chip.Add(LogicSim.Core.Chip.Nand, reset, reset);
            Chip.Mark(keep, Trait.Patient);
            var notClock = Not(clock);
            var cells = Enumerable.Range(0, bits).Select(_ => Chip.Add(Cell)).ToArray();
            foreach (var cell in cells)
            {
                Chip.Connect(keep.Out, cell.Input(1));
                Chip.Connect(clock, cell.Input(2));
                Chip.Connect(notClock, cell.Input(3));
            }
            return cells;
        }

        public StockChip Done() => new(Chip, [.. _inputs], [.. _outputs]);
    }
}
