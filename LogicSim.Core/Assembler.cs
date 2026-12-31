namespace LogicSim.Asm;

/// <summary>A byte of the program and the source it came from. Number is the line, or 0 for what the language adds.</summary>
/// <param name="Address">Counts bytes, also where the ROM holds several at each address.</param>
public sealed record Line(int Address, byte Byte, string Source, int Number = 0);

/// <summary>A command as it went into the ROM, with everything in it worked out.</summary>
public sealed record Step(int Address, byte[] Bytes, string Text, int Number, CommandRule Command);

/// <summary>A place in RAM that has a name.</summary>
public sealed record Variable(string Name, int Address, int Size);

/// <summary>All that can be told of a program: its bytes, with a zero for each that is wrong, and what is wrong.</summary>
public sealed record Checked(IReadOnlyList<Line> Program, IReadOnlyList<AssemblyException> Problems)
{
    public IReadOnlyList<Step> Steps { get; init; } = [];
    public IReadOnlyList<Variable> Variables { get; init; } = [];
}

/// <summary>
/// Turns text into bytes, in the language it is given. A line is a command or a statement of the language, "name:"
/// for a place, "name = value" for a number with a name, or a directive that starts with a dot.
/// </summary>
public static class Assembler
{
    private const int MostRounds = 16;

    /// <summary>The bytes of a program. Throws the first problem if there is one.</summary>
    public static IReadOnlyList<Line> Assemble(string source, Dialect dialect, Func<string, string>? include = null)
    {
        var result = Check(source, dialect, include);
        return result.Problems.Count == 0 ? result.Program : throw result.Problems[0];
    }

    /// <summary>
    /// Like <see cref="Assemble"/>, but goes on after a mistake, so that all of them can be shown. It goes over the
    /// program again until what it knew of every name was right from the start, since names can be used before they appear.
    /// </summary>
    /// <param name="include">Reads the file of an .include; null if there are none to read.</param>
    public static Checked Check(string source, Dialect dialect, Func<string, string>? include = null)
    {
        var files = new Dictionary<string, List<SourceLine>>();
        var lines = SplitLines(source, dialect);
        var known = new Dictionary<string, Symbol>(StringComparer.OrdinalIgnoreCase);
        for (var round = 1; ; round++)
        {
            var pass = new Pass(dialect, known, include, files, careful: round > MostRounds / 2);
            pass.Run(lines);
            var settled = pass.Agrees;
            if (!settled && round < MostRounds && !pass.Stopped)
            {
                known = pass.Symbols;
                continue;
            }
            var problems = pass.Problems;
            if (!settled && problems.Count == 0) problems.Add(new AssemblyException("What this program becomes depends on itself, and never settles."));
            return new Checked(pass.Bytes, [.. problems.OrderBy(p => p.Number == 0 ? int.MaxValue : p.Number)])
            {
                Steps = pass.Steps,
                Variables = [.. pass.Symbols.Where(s => s.Value.Kind == SymbolKind.Variable)
                    .Select(s => new Variable(s.Key[(s.Key.LastIndexOf('/') + 1)..], (int)s.Value.Value, s.Value.Size)).OrderBy(v => v.Address)],
            };
        }
    }

    /// <summary>Several statements on one line become lines of their own, with the same number.</summary>
    internal static List<SourceLine> SplitLines(string source, Dialect dialect)
    {
        var lines = new List<SourceLine>();
        var texts = source.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < texts.Length; i++)
            foreach (var tokens in dialect.Separate(dialect.Lexer.Split(texts[i])))
                lines.Add(new SourceLine(tokens, texts[i], i + 1));
        return lines;
    }

    /// <summary>The bytes as text for the ROM's "Paste hex", eight to a row, with those at one address together.</summary>
    public static string ToHex(IReadOnlyList<Line> program, int addressBytes = 1) =>
        string.Join('\n', program.Select(l => l.Byte).Chunk(8).Select(row => string.Join(' ', row.Chunk(addressBytes).Select(Convert.ToHexString))));
}
