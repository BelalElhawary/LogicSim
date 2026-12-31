namespace LogicSim.Asm;

/// <summary>Something wrong with a language: the part of it that is wrong, or null for its settings.</summary>
public sealed record LanguageProblem(object? Item, string Text);

/// <summary>A line of a template or a program, taken apart. A number of 0 is a line that is not in the program.</summary>
internal sealed record SourceLine(List<Token> Tokens, string Text, int Number, int Block = -1);

internal sealed class CompiledCommand
{
    public required CommandRule Source { get; init; }
    public required Pattern Pattern { get; init; }
    public required string Bits { get; init; } // without spaces
    public int Size => Bits.Length / 8;

    /// <summary>For each hole the bits that are for it, that for the lowest bit of its number first.</summary>
    public required int[][] Places { get; init; }

    /// <summary>For each hole the numbers that may go in it.</summary>
    public required (long From, long To)[] Limits { get; init; }

    // The highest bits go first, except that a language can have the lowest byte first.
    public static int[] PlacesOf(string bits, int hole, bool lowFirst)
    {
        var bytes = Enumerable.Range(0, bits.Length).Where(i => bits[i] == 'a' + hole).GroupBy(i => i / 8);
        return [.. (lowFirst ? bytes : bytes.Reverse()).SelectMany(b => b.Reverse())];
    }

    public static (long From, long To) LimitsOf(string kind, int places)
    {
        var bits = Math.Min(40, places);
        var (all, half) = ((1L << bits) - 1, 1L << bits - 1);
        return kind is "signed" or "relative" ? (-half, half - 1)
            : Pattern.Range(kind) is var (from, to) ? (Math.Max(from, -half), Math.Min(to, all))
            : (bits < 2 ? 0 : -half, all);
    }
}

internal sealed class CompiledRule
{
    public required Rule Source { get; init; }
    public required Pattern Pattern { get; init; }
    public required List<SourceLine> Lines { get; init; }

    /// <summary>The places it marks for itself, such as "@done".</summary>
    public required HashSet<string> Labels { get; init; }
}

/// <summary>One way to write a calculation, such as "{} + {}", with every rule that is written that way.</summary>
internal sealed class Shape
{
    public required List<Token> Parts { get; init; }
    public required int Rank { get; init; }
    public Func<long[], long?>? Fold { get; init; } // for what the assembler can work out itself
    public bool Compares { get; init; }
    public List<CompiledRule> Rules { get; } = [];
    public bool StartsWithHole => Parts[0].Kind == TokenKind.Hole;
    public Token Sign => Parts[StartsWithHole ? 1 : 0];

    public static string KeyOf(List<Token> parts) =>
        string.Join(' ', parts.Select(p => p.Kind == TokenKind.Hole ? "{}" : p.Text.ToLowerInvariant()));
}

/// <summary>A language made ready for use, with all that is wrong with it.</summary>
public sealed class Dialect
{
    /// <summary>Directives, which every language has, and what each does.</summary>
    public static readonly (string Write, string About)[] Directives =
    [
        (".byte 1, 0x2F, \"text\"", "puts bytes in the ROM as they are"),
        (".word 1000", "puts in a number of two bytes"),
        (".long 100000", "puts in a number of four bytes"),
        (".text \"hello\"", "puts in the letters of a text"),
        (".fill 8, 0xFF", "puts in the same byte many times"),
        (".org 0x40", "goes on at another place in the ROM"),
        (".align 16", "goes on at the next multiple"),
        (".const size = 8", "names a number"),
        (".var x, 4", "takes places in RAM and names them"),
        (".repeat 4, i ... .end", "writes its lines many times"),
        (".if size > 4 ... .else ... .end", "writes its lines only if it is so"),
        (".macro twice {x} ... .end", "makes a statement of your own"),
        (".include \"file.asm\"", "puts in another file"),
        (".assert size < 9, \"why\"", "stops with a mistake if it is not so"),
    ];

    private static readonly Dictionary<string, int> Ranks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["||"] = 10, ["or"] = 10, ["xor"] = 15, ["&&"] = 20, ["and"] = 20, ["|"] = 30, ["^"] = 40, ["&"] = 50,
        ["=="] = 60, ["!="] = 60, ["="] = 60, ["<>"] = 60, ["is"] = 60, ["<"] = 70, [">"] = 70, ["<="] = 70, [">="] = 70,
        ["<<"] = 80, [">>"] = 80, ["shl"] = 80, ["shr"] = 80, ["+"] = 90, ["-"] = 90, ["plus"] = 90, ["minus"] = 90,
        ["*"] = 100, ["/"] = 100, ["%"] = 100, ["times"] = 100, ["div"] = 100, ["mod"] = 100, ["**"] = 105,
        ["["] = 120, ["("] = 120, ["."] = 120,
    };

    public Language Language { get; }
    public Lexer Lexer { get; }
    public List<LanguageProblem> Problems { get; } = [];

    /// <summary>Words that are a part of how something is written, for coloring.</summary>
    public HashSet<string> Keywords { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names that stand for a number in commands, such as those of registers.</summary>
    public HashSet<string> Reserved { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal Dictionary<string, Dictionary<string, int>> Sets { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal List<CompiledCommand> Commands { get; } = [];
    internal List<CompiledRule> Statements { get; } = [];
    internal Dictionary<string, Shape> Shapes { get; } = [];
    private readonly Dictionary<(bool AfterHole, string Sign), Shape[]> _shapes = [];
    internal List<CompiledRule> Leaves { get; } = []; // for a number or a variable on its own
    internal Dictionary<string, (Routine Source, List<SourceLine> Lines)> Routines { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal List<SourceLine> Start { get; }
    internal List<SourceLine> End { get; }
    internal List<SourceLine> Store { get; }

    public Dialect(Language language)
    {
        Language = language;
        var written = language.Commands.Select(c => c.Write).Concat(language.Statements.Concat(language.Math).Select(r => r.Write)).ToList();
        Lexer = new Lexer(language.Comment, language.Separator, Lexer.Perhaps.Where(s => written.Any(w => w.Contains(s))));

        if (language.Comment.Trim().Length == 0) Wrong(null, "Nothing says how a comment starts.");
        if (!Language.AddressSizes.Contains(language.AddressBytes)) Wrong(null, "The ROM must hold 1, 2, 4 or 8 bytes at each address.");
        else if (language.RomSize < 1 || language.RomSize > language.MostRom) Wrong(null, $"The ROM must have from 1 to {language.MostRom} bytes.");
        if (language.WordBits is < 1 or > 32) Wrong(null, "The CPU must calculate with 1 to 32 bits.");
        if (language.RamFrom < 0 || language.RamTo < language.RamFrom) Wrong(null, "The last place for variables comes before the first.");
        if (language.RamStep < 1) Wrong(null, "A variable must take at least one place.");

        foreach (var set in language.Sets) Add(set);
        AddBuiltIn();
        foreach (var command in language.Commands) Add(command);
        foreach (var rule in language.Statements) Add(rule);
        foreach (var rule in language.Math) AddMath(rule);
        foreach (var routine in language.Routines)
        {
            if (!Lexer.IsName(routine.Name)) Wrong(routine, $"\"{routine.Name}\" cannot be the name of a routine.");
            else if (!Routines.TryAdd(routine.Name, (routine, Template(routine.Code, routine, null)))) Wrong(routine, $"There are two routines called {routine.Name}.");
        }
        foreach (var signs in Shapes.Values.GroupBy(s => (s.StartsWithHole, s.Sign.Text.ToUpperInvariant())))
            _shapes.Add(signs.Key, [.. signs]);
        Start = Template(language.Start, null, null);
        End = Template(language.End, null, null);
        Store = Template(language.Store, null, ["address"]);
    }

    /// <summary>The ways to write a calculation that can go on, or start, with this sign.</summary>
    internal Shape[] ShapesWith(Token sign, bool afterHole) =>
        sign.Kind is TokenKind.Word or TokenKind.Symbol && _shapes.TryGetValue((afterHole, sign.Text.ToUpperInvariant()), out var shapes) ? shapes : [];

    private void Wrong(object? item, string text) => Problems.Add(new LanguageProblem(item, text));

    private void Add(NameSet set)
    {
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!Lexer.IsName(set.Name)) Wrong(set, $"\"{set.Name}\" cannot be the name of a group.");
        else if (Pattern.CommandKinds.Contains(set.Name) || Pattern.RuleKinds.Contains(set.Name)) Wrong(set, $"{set.Name} already means something in a hole.");
        else if (!Sets.TryAdd(set.Name, names)) Wrong(set, $"There are two groups called {set.Name}.");
        foreach (var (name, value) in set.Names)
        {
            if (!Lexer.IsName(name)) Wrong(set, $"\"{name}\" cannot be a name.");
            else if (!names.TryAdd(name, value)) Wrong(set, $"{name} is in {set.Name} twice.");
            if (value < 0) Wrong(set, $"{name}: the number must be 0 or more.");
            Reserved.Add(name);
        }
    }

    private bool Known(string kind, bool command) =>
        (command ? Pattern.CommandKinds : Pattern.RuleKinds).Contains(kind) || Sets.ContainsKey(kind) || Pattern.Range(kind) is not null;

    private void Add(CommandRule command)
    {
        var pattern = new Pattern(command.Write, Lexer, "number");
        var bits = string.Concat(command.Bits.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
        var problem = pattern.Problem;
        if (pattern.Parts.Count > 1) problem ??= "A command has no blocks. A statement can.";
        if (pattern.FirstWord is null) problem ??= "A command starts with a word.";
        if (pattern.Holes.Find(h => !Known(h.Kind, true)) is { } odd) problem ??= $"{odd.Name}: there is nothing called {odd.Kind}.";
        if (bits.Length == 0 || bits.Length % 8 != 0) problem ??= $"{pattern.Shown} has {bits.Length} bits, which is not a whole number of bytes.";
        else if (Language.AddressBytes > 1 && bits.Length / 8 % Language.AddressBytes != 0)
            problem ??= $"{pattern.Shown} has {bits.Length} bits, and an address holds {8 * Language.AddressBytes}. It must fill whole addresses.";
        foreach (var c in bits)
            if (c is not ('0' or '1') && (c < 'a' || c >= 'a' + pattern.Holes.Count)) problem ??= $"{pattern.Shown}: the bit {c} belongs to nothing.";
        for (var i = 0; i < pattern.Holes.Count; i++)
        {
            var hole = pattern.Holes[i];
            if (!bits.Contains((char)('a' + i))) problem ??= $"{pattern.Shown}: no bits are for {hole.Name}.";
            else if (Sets.TryGetValue(hole.Kind, out var names) && bits.Count(b => b == 'a' + i) is var room and < 31 &&
                     names.FirstOrDefault(n => n.Value >> room != 0) is { Key: { } large }) problem ??= $"{pattern.Shown}: {large} does not fit in the bits for {hole.Name}.";
        }
        if (problem is null && Commands.Find(c => Fixed(c.Bits) == Fixed(bits)) is { } same)
            problem = $"{pattern.Shown} and {same.Pattern.Shown} have the same code.";
        if (problem is not null) Wrong(command, problem);
        else
        {
            var places = pattern.Holes.Select((_, i) => CompiledCommand.PlacesOf(bits, i, Language.LowFirst)).ToArray();
            Commands.Add(new CompiledCommand
            {
                Source = command, Pattern = pattern, Bits = bits, Places = places,
                Limits = [.. pattern.Holes.Select((h, i) => CompiledCommand.LimitsOf(h.Kind, places[i].Length))],
            });
        }
        if (pattern.Problem is null) Words(pattern);

        static string Fixed(string bits) => string.Concat(bits.Select(b => b is '0' or '1' ? b : 'x'));
    }

    /// <summary>Whether some byte could be the start of both.</summary>
    public static bool Overlap(string one, string other)
    {
        var (a, b) = (string.Concat(one.Where(c => c != ' ')), string.Concat(other.Where(c => c != ' ')));
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
            if (a[i] is '0' or '1' && b[i] is '0' or '1' && a[i] != b[i]) return false;
        return a.Length > 0 && b.Length > 0;
    }

    private void Words(Pattern pattern)
    {
        foreach (var word in pattern.Parts.SelectMany(p => p).Where(t => t.Kind == TokenKind.Word)) Keywords.Add(word.Text);
    }

    private void Add(Rule rule)
    {
        if (Compile(rule, Lexer, out var problem) is { } compiled)
        {
            Statements.Add(compiled);
            Words(compiled.Pattern);
        }
        if (problem is not null) Wrong(rule, problem);
    }

    /// <summary>Makes a statement ready. Null if there is no way to use it.</summary>
    internal CompiledRule? Compile(Rule rule, Lexer lexer, out string? problem)
    {
        var pattern = new Pattern(rule.Write, lexer, "value");
        problem = pattern.Problem;
        if (pattern.Parts.All(p => p.All(t => t.Kind == TokenKind.Hole))) problem ??= "It needs a word or a sign to know it by.";
        if (pattern.Holes.Find(h => !Known(h.Kind, false)) is { } odd) problem ??= $"{odd.Name}: there is nothing called {odd.Kind}.";
        if (problem is not null) return null;
        var found = Problems.Count;
        var lines = Template(rule.Becomes, rule, [.. pattern.Holes.Select(h => h.Name)]);
        var blocks = lines.Count(l => l.Block >= 0);
        if (Problems.Count == found && blocks != pattern.Parts.Count - 1)
            problem = blocks < pattern.Parts.Count - 1
                ? $"{pattern.Shown}: a line of \"...\" must say where {(pattern.Parts.Count == 2 ? "the block" : "each block")} goes."
                : $"{pattern.Shown}: there are more lines of \"...\" than blocks.";
        var labels = lines.Where(l => l.Tokens is [{ Kind: TokenKind.Word } first, { Text: ":" }, ..] && first.Text.StartsWith('@')).Select(l => l.Tokens[0].Text);
        return new CompiledRule { Source = rule, Pattern = pattern, Lines = lines, Labels = new HashSet<string>(labels, StringComparer.OrdinalIgnoreCase) };
    }

    internal IEnumerable<List<Token>> Separate(List<Token> tokens)
    {
        if (Language.Separator.Length == 0) return [tokens];
        var pieces = new List<List<Token>> { new() };
        foreach (var token in tokens)
            if (token.Is(Language.Separator)) pieces.Add([]);
            else pieces[^1].Add(token);
        return pieces.Where(p => p.Count > 0);
    }

    // The holes are null where there can be none, as in what is put in front of every program.
    private List<SourceLine> Template(string text, object? item, string[]? holes)
    {
        var lines = new List<SourceLine>();
        var blocks = 0;
        foreach (var line in text.Split('\n'))
        foreach (var tokens in Separate(Lexer.Split(line, true)))
        {
            foreach (var hole in tokens.Where(t => t.Kind == TokenKind.Hole && holes?.Contains(t.Text, StringComparer.OrdinalIgnoreCase) != true))
                Wrong(item, $"{{{hole.Text}}} is not a part of how it is written.");
            if (tokens is [{ Kind: TokenKind.Block }]) lines.Add(new SourceLine(tokens, line.Trim(), 0, blocks++));
            else if (tokens.Exists(t => t.Kind == TokenKind.Block)) Wrong(item, "\"...\" must have a line of its own.");
            else if (tokens.Count > 0) lines.Add(new SourceLine(tokens, line.Trim(), 0));
        }
        return lines;
    }

    // ---- calculations ---------------------------------------------------------------------

    private void AddBuiltIn()
    {
        void Two(string sign, Func<long, long, long?> work, bool compares = false) =>
            Put($"{{a}} {sign} {{b}}", Ranks[sign], v => work(v[0], v[1]), compares);
        void One(string sign, Func<long, long> work) => Put($"{sign}{{a}}", 110, v => work(v[0]));
        Two("||", (a, b) => a != 0 || b != 0 ? 1 : 0, true);
        Two("&&", (a, b) => a != 0 && b != 0 ? 1 : 0, true);
        Two("|", (a, b) => a | b);
        Two("^", (a, b) => a ^ b);
        Two("&", (a, b) => a & b);
        Two("==", (a, b) => a == b ? 1 : 0, true);
        Two("!=", (a, b) => a != b ? 1 : 0, true);
        Two("<", (a, b) => a < b ? 1 : 0, true);
        Two(">", (a, b) => a > b ? 1 : 0, true);
        Two("<=", (a, b) => a <= b ? 1 : 0, true);
        Two(">=", (a, b) => a >= b ? 1 : 0, true);
        Two("<<", (a, b) => b is < 0 or > 40 ? null : a << (int)b);
        Two(">>", (a, b) => b is < 0 or > 40 ? null : a >> (int)b);
        Two("+", (a, b) => a + b);
        Two("-", (a, b) => a - b);
        Two("*", (a, b) => a * b);
        Two("/", (a, b) => b == 0 ? null : a / b);
        Two("%", (a, b) => b == 0 ? null : a % b);
        One("-", a => -a);
        One("~", a => ~a);
        One("low", a => a & 0xFF);
        One("high", a => a >> 8 & 0xFF);
        Put("!{a}", 110, v => v[0] == 0 ? 1 : 0, true);
    }

    private void Put(string write, int rank, Func<long[], long?> fold, bool compares = false)
    {
        var parts = new Pattern(write.Replace("low{a}", "low({a})").Replace("high{a}", "high({a})"), Lexer, "value").Parts[0];
        Shapes[Shape.KeyOf(parts)] = new Shape { Parts = parts, Rank = rank, Fold = fold, Compares = compares };
    }

    private void AddMath(Rule rule)
    {
        var pattern = new Pattern(rule.Write, Lexer, "value");
        var problem = pattern.Problem;
        if (pattern.Parts.Count > 1) problem ??= "A calculation has no blocks. A statement can.";
        if (pattern.Holes.Find(h => !Known(h.Kind, false)) is { } odd) problem ??= $"{odd.Name}: there is nothing called {odd.Kind}.";
        if (pattern.Holes.Find(h => h.Kind is "new" or "size") is { } making) problem ??= $"{making.Name}: a calculation cannot make a variable.";
        if (pattern.Parts[0] is [{ Kind: TokenKind.Hole }, { Kind: TokenKind.Hole }, ..]) problem ??= "Something must be written between the first two holes.";
        var alone = pattern.Parts[0] is [{ Kind: TokenKind.Hole }];
        if (alone && pattern.Holes is [{ Kind: "value" or "memory" or "name" }])
            problem ??= "On its own a hole must be a number or a variable, as in {n:number}.";
        if (problem is not null)
        {
            Wrong(rule, problem);
            return;
        }
        var lines = Template(rule.Becomes, rule, [.. pattern.Holes.Select(h => h.Name)]);
        if (lines.Exists(l => l.Block >= 0)) Wrong(rule, "A calculation has no blocks. A statement can.");
        var labels = lines.Where(l => l.Tokens is [{ Kind: TokenKind.Word } first, { Text: ":" }, ..] && first.Text.StartsWith('@')).Select(l => l.Tokens[0].Text);
        var compiled = new CompiledRule { Source = rule, Pattern = pattern, Lines = lines, Labels = new HashSet<string>(labels, StringComparer.OrdinalIgnoreCase) };
        Words(pattern);
        if (alone)
        {
            Leaves.Add(compiled);
            return;
        }
        var parts = pattern.Parts[0];
        var key = Shape.KeyOf(parts);
        if (!Shapes.TryGetValue(key, out var shape))
        {
            var sign = parts[parts[0].Kind == TokenKind.Hole ? 1 : 0].Text;
            var rank = rule.Rank ?? (parts[0].Kind == TokenKind.Hole ? Ranks.GetValueOrDefault(sign, 85) : sign.Equals("not", StringComparison.OrdinalIgnoreCase) ? 55 : 110);
            Shapes[key] = shape = new Shape { Parts = parts, Rank = rank };
        }
        else if (rule.Rank is { } wanted && wanted != shape.Rank)
        {
            var changed = new Shape { Parts = shape.Parts, Rank = wanted, Fold = shape.Fold, Compares = shape.Compares };
            changed.Rules.AddRange(shape.Rules);
            Shapes[key] = shape = changed;
        }
        shape.Rules.Add(compiled);
    }
}
