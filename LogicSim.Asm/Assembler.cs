using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LogicSim.Asm;

/// <summary>One command: the number in the top bits of its byte, and whether a value goes with it.</summary>
public sealed record Command(int Code, bool Value = false);

/// <summary>What the CPU understands, as read from the configuration file.</summary>
public sealed class InstructionSet
{
    /// <summary>How many of a byte's low bits hold the value; the rest hold the command.</summary>
    public int ValueBits { get; set; } = 4;

    public int RomSize { get; set; } = 256;

    /// <summary>Commands put in front of every program.</summary>
    public List<string> Start { get; set; } = [];

    public Dictionary<string, Command> Commands { get; set; } = [];

    public static InstructionSet FromJson(string json)
    {
        var set = JsonSerializer.Deserialize<InstructionSet>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? throw new AssemblyException("The configuration is empty.");

        if (set.ValueBits is < 0 or > 7) throw new AssemblyException("valueBits must be from 0 to 7.");
        if (set.RomSize is < 1 or > 65536) throw new AssemblyException("romSize must be from 1 to 65536.");

        var highest = (1 << (8 - set.ValueBits)) - 1;
        var names = new Dictionary<string, Command>(StringComparer.OrdinalIgnoreCase);
        var codes = new Dictionary<int, string>();
        foreach (var (name, command) in set.Commands)
        {
            if (command.Code < 0 || command.Code > highest)
                throw new AssemblyException($"{name}: code must be from 0 to {highest}.");
            if (!names.TryAdd(name, command)) throw new AssemblyException($"{name} is listed twice.");
            if (!codes.TryAdd(command.Code, name))
                throw new AssemblyException($"{name} and {codes[command.Code]} have the same code.");
        }
        set.Commands = names;
        return set;
    }
}

public sealed class AssemblyException(string message) : Exception(message);

/// <summary>A byte of the program and the source it came from.</summary>
public sealed record Line(int Address, byte Byte, string Source);

/// <summary>
/// Turns text into bytes. A line holds a command and perhaps a value; "name:" marks a place,
/// "name = value" names a number, ".byte" puts in raw bytes and ";" starts a comment.
/// </summary>
public static partial class Assembler
{
    [GeneratedRegex(@"^[A-Za-z_]\w*$")]
    private static partial Regex Name();

    public static IReadOnlyList<Line> Assemble(string source, InstructionSet set)
    {
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<(int Number, string Text, string[] Words)>();
        var address = set.Start.Count;

        // First find where every label is, so that one can be used before it appears.
        var lines = source.ReplaceLineEndings("\n").Split('\n');
        for (var number = 1; number <= lines.Length; number++)
        {
            var text = lines[number - 1].Split(';')[0].Trim();
            var colon = text.IndexOf(':');
            if (colon >= 0)
            {
                Define(text[..colon].Trim(), address, number);
                text = text[(colon + 1)..].Trim();
            }
            if (text.Length == 0) continue;

            if (text.Split('=', 2) is [var name, var value])
            {
                Define(name.Trim(), Number(value.Trim(), number), number);
                continue;
            }

            var words = text.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
            pending.Add((number, text, words));
            address += words[0].Equals(".byte", StringComparison.OrdinalIgnoreCase) ? words.Length - 1 : 1;
        }

        var program = new List<Line>();
        foreach (var command in set.Start)
            program.Add(new Line(program.Count, Encode([command], 0), command));

        foreach (var (number, text, words) in pending)
            if (words[0].Equals(".byte", StringComparison.OrdinalIgnoreCase))
                foreach (var word in words[1..])
                    program.Add(new Line(program.Count, (byte)Fits(Number(word, number), 255, number), text));
            else
                program.Add(new Line(program.Count, Encode(words, number), text));

        if (program.Count > set.RomSize)
            throw new AssemblyException($"The program is {program.Count} bytes, and the ROM holds {set.RomSize}.");
        return program;

        void Define(string name, int value, int number)
        {
            if (!Name().IsMatch(name)) throw At(number, $"\"{name}\" is not a name.");
            if (!names.TryAdd(name, value)) throw At(number, $"{name} is defined twice.");
        }

        int Number(string word, int number)
        {
            if (names.TryGetValue(word, out var named)) return named;
            var (digits, style) = word.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? (word[2..], NumberStyles.HexNumber)
                : word.StartsWith("0b", StringComparison.OrdinalIgnoreCase) ? (word[2..], NumberStyles.BinaryNumber)
                : (word, NumberStyles.None);
            return int.TryParse(digits, style, CultureInfo.InvariantCulture, out var value) && value >= 0
                ? value
                : throw At(number, $"\"{word}\" is not a number or a known name.");
        }

        byte Encode(string[] words, int number)
        {
            if (!set.Commands.TryGetValue(words[0], out var command))
                throw At(number, $"There is no command called {words[0]}.");
            if (words.Length != (command.Value ? 2 : 1))
                throw At(number, $"{words[0]} {(command.Value ? "needs one value" : "takes no value")}.");

            var value = command.Value ? Fits(Number(words[1], number), (1 << set.ValueBits) - 1, number) : 0;
            return (byte)(command.Code << set.ValueBits | value);
        }
    }

    private static int Fits(int value, int max, int number) =>
        value >= 0 && value <= max ? value : throw At(number, $"{value} does not fit: the most here is {max}.");

    private static AssemblyException At(int number, string problem) =>
        new(number == 0 ? $"Configuration, start: {problem}" : $"Line {number}: {problem}");

    /// <summary>The bytes as text for the ROM's "Paste hex", eight to a row.</summary>
    public static string ToHex(IReadOnlyList<Line> program) =>
        string.Join('\n', program.Select(l => l.Byte.ToString("X2")).Chunk(8).Select(row => string.Join(' ', row)));
}
