namespace LogicSim.Asm;

internal enum SymbolKind { Constant, Label, Variable }

/// <param name="Implied">It was made by being given a value.</param>
internal sealed record Symbol(SymbolKind Kind, long Value, int Size = 1, bool Implied = false);

// What a calculation is made of once it is read.
internal abstract record Node;
internal sealed record NumberNode(long Value) : Node;
internal sealed record NameNode(string Id, string Shown) : Node; // the name with the place it belongs to in front
internal sealed record TextNode(string Text) : Node;
internal sealed record SpareNode(int Address, int Index) : Node; // a place in RAM for something half worked out
internal sealed record SumNode(Shape Shape, Node[] Parts) : Node;

/// <summary>One time over a program. It knows of names that come later only what the time before found out.</summary>
internal sealed class Pass(Dialect dialect, Dictionary<string, Symbol> known, Func<string, string>? include,
    Dictionary<string, List<SourceLine>> files, bool careful)
{
    private const int MostWork = 400_000;
    private const int Deepest = 160;

    private sealed class TooMuch(string message) : Exception(message);

    /// <summary>Where names are looked for: a function has names of its own, and sees those around it.</summary>
    private sealed record Scope(string Id, Scope? Around);

    private sealed record Block(IReadOnlyList<SourceLine> Lines, Frame Frame);

    /// <summary>Some of the lines there are, without copying them. The first can be what is left of that line.</summary>
    private sealed class Stretch : IReadOnlyList<SourceLine>
    {
        private readonly IReadOnlyList<SourceLine> _lines;
        private readonly int _from;
        private readonly SourceLine? _first;

        private Stretch(IReadOnlyList<SourceLine> lines, int from, int count, SourceLine? first) =>
            (_lines, _from, Count, _first) = (lines, from, count, first);

        public static Stretch Of(IReadOnlyList<SourceLine> lines, int from, int to, SourceLine? first = null) =>
            lines is Stretch inside ? new Stretch(inside._lines, inside._from + from, to - from, first ?? (from == 0 ? inside._first : null))
                : new Stretch(lines, from, to - from, first);

        public int Count { get; }
        public SourceLine this[int index] => index == 0 && _first is not null ? _first : _lines[_from + index];

        public IEnumerator<SourceLine> GetEnumerator()
        {
            for (var i = 0; i < Count; i++) yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>What a line is in the middle of: the program itself, or a rule that is being written out.</summary>
    private sealed class Frame
    {
        public required Scope Scope { get; init; }
        public required string Places { get; set; } // whose "@here" is meant
        public Dictionary<string, Node> Holes { get; init; } = None;
        public Block[] Blocks { get; init; } = [];
        public CompiledRule? Rule { get; init; }
        public Frame? Around { get; init; }
        public bool Own { get; init; }

        private static readonly Dictionary<string, Node> None = [];
    }

    private sealed class Cursor(List<Token> tokens, int at = 0)
    {
        public int At = at;
        public bool Ended => At >= tokens.Count;
        public Token Now => tokens[At];
        public Token? Next => At + 1 < tokens.Count ? tokens[At + 1] : null;
        public bool Touches => At + 1 < tokens.Count && tokens[At + 1].From == tokens[At].To;
    }

    private readonly Language _language = dialect.Language;
    private readonly List<CompiledRule> _macros = [];
    private readonly Dictionary<string, int> _live = [];  // how many spare places are in use, for each function
    private readonly Dictionary<(string, int), int> _spares = [];
    private readonly HashSet<string> _mentioned = new(StringComparer.OrdinalIgnoreCase);
    private int _number;     // the line of the program that is being worked on
    private string? _file;   // the file it is in, if it is another one
    private int _expansions;
    private int _work;
    private int _depth;
    private int _nesting;    // of brackets
    private int _ram = dialect.Language.RamFrom;

    public Dictionary<string, Symbol> Symbols { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Line> Bytes { get; } = [];
    public List<Step> Steps { get; } = [];
    public List<AssemblyException> Problems { get; } = [];

    // Addresses count what the ROM holds at each of them, which can be several bytes.
    private int Unit => _language.AddressBytes;
    private int MostBytes => 70_000 * Unit;

    /// <summary>The address of what comes next, which starts at one of its own.</summary>
    private int Here => (Bytes.Count + Unit - 1) / Unit;

    /// <summary>Fills up the address that the data before this left half empty, and gives the next one.</summary>
    private int Align()
    {
        if (Bytes.Count % Unit != 0) // it belongs to the line that did that
            for (var last = Bytes[^1]; Bytes.Count % Unit != 0;) Bytes.Add(last with { Address = Bytes.Count, Byte = 0 });
        return Here;
    }
    public bool Stopped { get; private set; }

    /// <summary>What was known beforehand was right.</summary>
    public bool Agrees => Symbols.Count == known.Count && Symbols.All(s => known.TryGetValue(s.Key, out var before) && before == s.Value);

    public void Run(List<SourceLine> program)
    {
        var scope = new Scope("", null);
        try
        {
            Lines(dialect.Start, new Frame { Scope = scope, Places = "start" });
            Lines(program, new Frame { Scope = scope, Places = "" });
            _number = 0;
            Lines(dialect.End, new Frame { Scope = scope, Places = "end" });
            // Routines can need others, so it goes on until none is missing.
            for (var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase); ;)
            {
                var missing = dialect.Routines.FirstOrDefault(r => !added.Contains(r.Key) && !Symbols.ContainsKey(r.Key) && _mentioned.Contains(r.Key));
                if (missing.Key is null) break;
                added.Add(missing.Key);
                Try(() => Define(missing.Key, new Symbol(SymbolKind.Label, Align())));
                Lines(missing.Value.Lines, new Frame { Scope = new Scope($"{missing.Key}", scope), Places = missing.Key });
            }
        }
        catch (TooMuch e)
        {
            Problems.Clear();
            Problems.Add(Wrong(e.Message));
            Stopped = true;
            return;
        }
        _number = 0;
        if (Bytes.Count > _language.RomSize)
            Problems.Add(new AssemblyException($"The program is {Bytes.Count} bytes, and the ROM holds {_language.RomSize}."));
        var needed = _ram - _language.RamFrom + _spares.Count * _language.RamStep;
        if (needed > _language.RamTo - _language.RamFrom + 1)
            Problems.Add(new AssemblyException($"The variables take {needed} places, and there are {_language.RamTo - _language.RamFrom + 1} for them."));
    }

    private AssemblyException Wrong(string text) =>
        new(_number == 0 ? $"Language: {text}" : _file is null ? $"Line {_number}: {text}" : $"Line {_number}: In {_file}: {text}", _number);

    private void Try(Action work)
    {
        try { work(); }
        catch (AssemblyException e) { Problems.Add(e); }
    }

    private void Work()
    {
        if (++_work > MostWork || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new TooMuch("This becomes more than can be worked out.");
    }

    // ---- lines ----------------------------------------------------------------------------

    private void Lines(IReadOnlyList<SourceLine> lines, Frame frame)
    {
        if (++_depth > Deepest)
        {
            _depth--;
            throw Wrong(frame.Rule is { } rule ? $"{rule.Pattern.Shown} is made of itself." : "This goes too deep.");
        }
        var number = _number;
        try
        {
            for (var i = 0; i < lines.Count;)
            {
                Work();
                if (lines[i].Number > 0 && _file is null) _number = lines[i].Number;
                try { i = OneLine(lines, i, frame); }
                catch (AssemblyException e) when (frame.Rule is null) // the first in a rule says enough for all of it
                {
                    Problems.Add(e);
                    i++;
                }
            }
        }
        finally
        {
            _number = number;
            _depth--;
        }
    }

    /// <summary>Does the statement at the start of a line, and gives back which line comes next.</summary>
    private int OneLine(IReadOnlyList<SourceLine> lines, int at, Frame frame)
    {
        var line = lines[at];
        if (line.Block >= 0)
        {
            RunBlock(frame, line.Block);
            return at + 1;
        }
        var tokens = line.Tokens;
        if (tokens.Count == 0) return at + 1;

        if (tokens[0] is { Kind: TokenKind.Word } first && first.Text.StartsWith('.')) return Directive(lines, at, frame);
        if (tokens is [{ Kind: TokenKind.Hole } only] && frame.Holes.TryGetValue(only.Text, out var alone))
        {
            Evaluate(alone, frame);
            return at + 1;
        }
        if (Statement(lines, at, frame) is { } after) return after;

        var cursor = new Cursor(tokens);
        if (NameAt(cursor, frame) is { } label && !cursor.Ended && cursor.Now.Is(":"))
        {
            if (!label.Shown.StartsWith('@')) frame.Places = frame.Rule is null ? label.Id : frame.Places;
            Define(label.Id, new Symbol(SymbolKind.Label, Align()));
            if (cursor.At + 1 == tokens.Count) return at + 1;
            return at + OneLine(Stretch.Of(lines, at, lines.Count, line with { Tokens = tokens[(cursor.At + 1)..] }), 0, frame);
        }
        if (Command(line, frame)) return at + 1;
        if (frame.Rule is not null) // a rule can work something out by way of another one
        {
            cursor = new Cursor(tokens);
            if (Read(cursor, frame, 0, null, false) is SumNode sum && cursor.Ended)
            {
                Evaluate(sum, frame);
                return at + 1;
            }
        }

        cursor = new Cursor(tokens);
        if (NameAt(cursor, frame) is { } name && !cursor.Ended && cursor.Now.Is("="))
        {
            Define(name.Id, new Symbol(SymbolKind.Constant, Exact(tokens, cursor.At + 1, frame)));
            return at + 1;
        }
        var problem = Explain(tokens, frame);
        // Most likely it will be a command once it is right, so what follows is best left where it would be then.
        if (frame.Rule is null && tokens[0].Kind == TokenKind.Word) Emit([0], line.Text.Trim());
        throw Wrong(problem);
    }

    private void RunBlock(Frame frame, int index)
    {
        if (index >= frame.Blocks.Length) return;
        var block = frame.Blocks[index];
        var inside = new Frame
        {
            Scope = frame.Own ? frame.Scope : block.Frame.Scope, Places = block.Frame.Places, Holes = block.Frame.Holes,
            Blocks = block.Frame.Blocks, Rule = block.Frame.Rule, Own = block.Frame.Own, Around = frame,
        };
        Lines(block.Lines, inside);
    }

    private void Define(string id, Symbol symbol)
    {
        var shown = id[(id.LastIndexOf('/') + 1)..];
        if (!Lexer.IsName(shown.TrimStart('@'))) throw Wrong($"\"{shown}\" is not a name.");
        if (dialect.Reserved.Contains(shown)) throw Wrong($"{shown} already means something in this language.");
        if (!Symbols.TryAdd(id, symbol)) throw Wrong($"{shown} is defined twice.");
    }

    // ---- statements -----------------------------------------------------------------------

    private IEnumerable<CompiledRule> Rules => _macros.Concat(dialect.Statements);

    private int? Statement(IReadOnlyList<SourceLine> lines, int at, Frame frame)
    {
        var tokens = lines[at].Tokens;
        var open = new List<(CompiledRule Rule, Dictionary<string, Node> Holes)>();
        foreach (var rule in Rules)
        {
            if (Match(rule.Pattern, 0, tokens, frame, false) is not { } holes) continue;
            if (rule.Pattern.Parts.Count > 1) open.Add((rule, holes));
            else if (open.Count == 0)
            {
                Expand(rule, holes, [], frame);
                return at + 1;
            }
        }
        if (open.Count == 0) return null;
        var (found, parts, end) = FindEnd([.. open.Select(o => o.Rule)], lines, at, frame);
        var taken = open.First(o => o.Rule == found).Holes;
        foreach (var (name, node) in parts.Holes) taken[name] = node;
        try { Expand(found, taken, [.. parts.Blocks.Select(b => new Block(b, frame))], frame); }
        catch (AssemblyException e) when (frame.Rule is null) { Problems.Add(e); } // what is inside must not be done again as if it stood alone
        return end + 1;
    }

    private sealed class Parted
    {
        public List<IReadOnlyList<SourceLine>> Blocks { get; } = [];
        public Dictionary<string, Node> Holes { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Finds the line that ends a statement with blocks, which also tells which of the statements it is.</summary>
    private (CompiledRule Rule, Parted Parts, int End) FindEnd(List<CompiledRule> rules, IReadOnlyList<SourceLine> lines, int at, Frame frame)
    {
        if (++_nesting > Deepest)
        {
            _nesting = 0;
            throw Wrong("This goes too deep.");
        }
        var parts = new Parted();
        var (part, from) = (1, at + 1);
        for (var i = at + 1; i < lines.Count; i++)
        {
            Work();
            var tokens = lines[i].Tokens;
            if (tokens.Count == 0 || lines[i].Block >= 0) continue;
            var next = new List<CompiledRule>();
            Dictionary<string, Node>? holes = null;
            foreach (var rule in rules)
                if (rule.Pattern.Parts.Count > part && Match(rule.Pattern, part, tokens, frame, false) is { } match)
                {
                    next.Add(rule);
                    holes ??= match;
                }
            if (next.Count > 0)
            {
                parts.Blocks.Add(Stretch.Of(lines, from, i));
                foreach (var (name, node) in holes!) parts.Holes[name] = node;
                if (next.Find(r => r.Pattern.Parts.Count == part + 1) is { } done)
                {
                    _nesting--;
                    return (done, parts, i);
                }
                (rules, part, from) = (next, part + 1, i + 1);
                continue;
            }

            // "else if": the rest of the line is the same statement again, and both end at once.
            foreach (var rule in rules)
            {
                if (rule.Pattern.Parts.Count != part + 2 || ElseIf(rule.Pattern, part, tokens) is not (> 0 and var again)) continue;
                var rest = Stretch.Of(lines, i, lines.Count, lines[i] with { Tokens = tokens[again..] });
                var inner = Opening(rest[0].Tokens, frame).Where(r => r.Pattern.Parts[0][0].Same(rule.Pattern.Parts[0][0])).ToList();
                if (inner.Count == 0) continue;
                var end = FindEnd(inner, rest, 0, frame).End;
                parts.Blocks.Add(Stretch.Of(lines, from, i));
                parts.Blocks.Add(Stretch.Of(rest, 0, end + 1));
                _nesting--;
                return (rule, parts, i + end);
            }

            if (Opens(tokens)) i = DirectiveEnd(lines, i).End;
            else if (Opening(tokens, frame) is { Count: > 0 } nested)
            {
                var number = _number;
                if (lines[i].Number > 0 && _file is null) _number = lines[i].Number;
                i = FindEnd(nested, lines, i, frame).End;
                _number = number;
            }
        }
        _nesting = 0;
        var last = rules[^1].Pattern;
        throw Wrong($"This never ends. Close it with: {Shown(last.Parts[^1])}");
    }

    // Where the second "if" is in a line such as "else if x" or "} else if (x) {"; 0 if it is no such line.
    private static int ElseIf(Pattern pattern, int part, List<Token> tokens)
    {
        var (first, middle) = (pattern.Parts[0], pattern.Parts[part]);
        var same = 0;
        while (same < middle.Count && same < tokens.Count && middle[same].Kind != TokenKind.Hole && middle[same].Same(tokens[same])) same++;
        var left = middle.Count - same; // such as the bracket that opens the block, which the second one has as well
        return same < tokens.Count && tokens[same].Same(first[0]) && left < first.Count && middle.Skip(same).Zip(first.TakeLast(left)).All(p => p.First.Same(p.Second)) ? same : 0;
    }

    private List<CompiledRule> Opening(List<Token> tokens, Frame frame) =>
        [.. Rules.Where(r => r.Pattern.Parts.Count > 1 && Match(r.Pattern, 0, tokens, frame, false) is not null)];

    private static string Shown(List<Token> part) =>
        string.Join(' ', part.Select(t => t.Text)).Replace("( ", "(").Replace(" )", ")").Replace(" ,", ",");

    /// <summary>Writes a rule out, with what was found for its holes.</summary>
    private void Expand(CompiledRule rule, Dictionary<string, Node> holes, Block[] blocks, Frame caller)
    {
        var id = ++_expansions;
        var own = rule.Source.Own;
        var scope = own ? new Scope($"{id}", caller.Scope) : caller.Scope;
        var pool = PoolOf(caller.Scope);
        var before = _live.GetValueOrDefault(pool);
        var ready = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var hole in rule.Pattern.Holes)
            {
                if (!holes.TryGetValue(hole.Name, out var node)) continue;
                if (hole.Kind == "new" && node is NameNode made)
                {
                    var size = rule.Pattern.Holes.Find(h => h.Kind == "size") is { } sized && holes.TryGetValue(sized.Name, out var given) ? ConstantOf(given) ?? 1 : 1;
                    node = Declare(made.Shown, scope, size);
                }
                else if (hole.Kind == "variable" && node is NameNode used && !Symbols.ContainsKey(used.Id) && Find(used.Id) is null or { Implied: true })
                {
                    if (_language.MustMake) throw Wrong($"{used.Shown} is not known. Has it been made?");
                    node = Declare(used.Shown, Find(used.Id) is null ? caller.Scope : ScopeOf(used.Id, caller.Scope), 1, true);
                }
                else if (hole.Kind == "memory" && !IsVariable(node))
                {
                    var spare = Spare(pool);
                    Evaluate(node, caller);
                    if (dialect.Store.Count == 0) throw Wrong("The language does not say how to keep something in RAM. That is in its settings.");
                    Lines(dialect.Store, new Frame
                    {
                        Scope = caller.Scope, Places = $"{id}.store", Around = caller, Rule = rule,
                        Holes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase) { ["address"] = spare },
                    });
                    node = spare;
                }
                else if (node is SumNode && (hole.Kind is "number" or "size" || Pattern.Range(hole.Kind) is not null) && ConstantOf(node) is { } worth)
                    node = new NumberNode(worth); // as the CPU would have it, so gone round if it is too large
                ready[hole.Name] = node;
            }
            Lines(rule.Lines, new Frame { Scope = scope, Places = $"{id}", Holes = ready, Blocks = blocks, Rule = rule, Around = caller, Own = own });
        }
        finally { _live[pool] = before; }
    }

    // A function has spare places of its own, so that what it works out does not get in the way of who calls it.
    private static string PoolOf(Scope scope) => scope.Id;

    private SpareNode Spare(string pool)
    {
        var index = _live.GetValueOrDefault(pool);
        _live[pool] = index + 1;
        if (!_spares.TryGetValue((pool, index), out var place)) _spares[(pool, index)] = place = _spares.Count;
        return new SpareNode(_language.RamTo + 1 - (place + 1) * _language.RamStep, place + 1);
    }

    private static Scope ScopeOf(string id, Scope scope)
    {
        var prefix = id.LastIndexOf('/') is var cut and > 0 ? id[..cut] : "";
        while (scope.Id != prefix && scope.Around is not null) scope = scope.Around;
        return scope;
    }

    private NameNode Declare(string name, Scope scope, long size, bool implied = false)
    {
        if (size is < 1 or > 65536) throw Wrong($"{name} cannot have {size} places.");
        var id = scope.Id.Length == 0 ? name : $"{scope.Id}/{name}";
        Define(id, new Symbol(SymbolKind.Variable, _ram, (int)size, implied));
        _ram += (int)size * _language.RamStep;
        return new NameNode(id, name);
    }

    // ---- matching -------------------------------------------------------------------------

    private Dictionary<string, Node>? Match(Pattern pattern, int index, List<Token> tokens, Frame frame, bool command)
    {
        var part = pattern.Parts[index];
        if (part[0].Kind != TokenKind.Hole && !part[0].Same(tokens[0])) return null;
        var holes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
        var cursor = new Cursor(tokens);
        for (var i = 0; i < part.Count; i++)
        {
            if (cursor.Ended) return null;
            if (part[i].Kind != TokenKind.Hole)
            {
                if (!part[i].Same(cursor.Now)) return null;
                cursor.At++;
                continue;
            }
            var kind = pattern.Holes.Find(h => h.Name == part[i].Text)!.Kind;
            Token? stop = i + 1 < part.Count ? part[i + 1] : null;
            var simple = kind is "variable" or "new" or "name" or "text" || dialect.Sets.ContainsKey(kind);
            var node = simple ? Primary(cursor, frame, null, command) : Read(cursor, frame, 0, stop, command);
            if (node is null || !(command ? Accepts(kind, node) : Takes(kind, node))) return null;
            holes[part[i].Text] = node;
        }
        return cursor.Ended ? holes : null;
    }

    private bool Accepts(string kind, Node node) => kind switch
    {
        "number" or "signed" or "relative" or "value" or "memory" or "size" when node is TextNode || node is NameNode n && dialect.Reserved.Contains(n.Shown) => false,
        "value" or "memory" or "signed" or "relative" => true,
        "number" or "size" => true, // whether it is one is known only later: see Takes
        "variable" => node is SpareNode || node is NameNode name && !dialect.Reserved.Contains(name.Shown) && Find(name.Id) is null or { Kind: SymbolKind.Variable },
        "new" or "name" => node is NameNode,
        "text" => node is TextNode,
        _ when dialect.Sets.TryGetValue(kind, out var set) => node is NameNode name && set.ContainsKey(name.Shown),
        _ => node is not TextNode && !(node is NameNode word && dialect.Reserved.Contains(word.Shown)),
    };

    /// <summary>The same for what has to be a number that is known, in a statement or a calculation.</summary>
    private bool Takes(string kind, Node node)
    {
        if (!Accepts(kind, node)) return false;
        if (kind is "number" or "size") return ConstantOf(node) is not null;
        return Pattern.Range(kind) is not var (from, to) || ConstantOf(node) is { } value && value >= from && value <= to;
    }

    /// <summary>A name, put together where a rule writes a hole and a word without a space, as in "{name}_size".</summary>
    private NameNode? NameAt(Cursor cursor, Frame frame)
    {
        var text = "";
        NameNode? whole = null;
        while (!cursor.Ended)
        {
            var token = cursor.Now;
            if (token.Kind == TokenKind.Word) (text, whole) = (text + token.Text, null);
            else if (token.Kind == TokenKind.Hole && frame.Holes.TryGetValue(token.Text, out var node) && node is NameNode name)
                (whole, text) = (text.Length == 0 ? name : null, text + name.Shown);
            else break;
            var more = cursor.Touches && cursor.Next is { Kind: TokenKind.Word or TokenKind.Hole };
            cursor.At++;
            if (!more) return whole ?? new NameNode(Resolve(text, frame), text);
        }
        return text.Length == 0 ? null : whole ?? new NameNode(Resolve(text, frame), text);
    }

    private Symbol? Find(string id) => Symbols.TryGetValue(id, out var now) ? now : known.GetValueOrDefault(id);

    private string Resolve(string name, Frame frame)
    {
        if (name.StartsWith("@@"))
        {
            for (var around = frame.Around; around is not null; around = around.Around)
                if (around.Rule?.Labels.Contains(name[1..]) == true) return $"{around.Places}/{name[1..]}";
            throw Wrong($"Nothing around this has a place called {name[1..]}.");
        }
        if (name.StartsWith('@')) return $"{frame.Places}/{name}";
        for (var scope = frame.Scope; scope.Around is not null; scope = scope.Around)
            if (Find($"{scope.Id}/{name}") is not null) return $"{scope.Id}/{name}";
        return name;
    }

    // ---- reading calculations -------------------------------------------------------------

    /// <summary>
    /// Reads as much of a calculation as there is. Stop is the sign that comes after it in what is being matched, and
    /// so is not a part of it. In a command only what the assembler can work out itself is read.
    /// </summary>
    private Node? Read(Cursor cursor, Frame frame, int least, Token? stop, bool exact)
    {
        Work();
        if (++_nesting > Deepest)
        {
            _nesting = 0;
            throw Wrong("This goes too deep.");
        }
        try
        {
            var left = Primary(cursor, frame, stop, exact);
            while (left is not null && !cursor.Ended)
            {
                if (stop is { } end && end.Same(cursor.Now)) break;
                if (Shaped(cursor, frame, left, least, stop, exact) is not { } more) break;
                left = more;
            }
            return left;
        }
        finally { _nesting = Math.Max(0, _nesting - 1); }
    }

    private Node? Primary(Cursor cursor, Frame frame, Token? stop, bool exact)
    {
        Work();
        if (cursor.Ended) return null;
        var token = cursor.Now;
        if (Shaped(cursor, frame, null, 0, stop, exact) is { } shaped) return shaped;
        switch (token.Kind)
        {
            case TokenKind.Number:
                cursor.At++;
                return new NumberNode(token.Value);
            case TokenKind.Text:
                cursor.At++;
                return new TextNode(token.Text);
            case TokenKind.Hole when frame.Holes.TryGetValue(token.Text, out var node) && node is not NameNode:
                cursor.At++;
                return node;
            case TokenKind.Word or TokenKind.Hole: return NameAt(cursor, frame);
        }
        if (token.Is("$"))
        {
            cursor.At++;
            return new NumberNode(Here);
        }
        if (!token.Is("(")) return null;
        var from = cursor.At++;
        if (Read(cursor, frame, 0, null, exact) is { } inner && !cursor.Ended && cursor.Now.Is(")"))
        {
            cursor.At++;
            return inner;
        }
        cursor.At = from;
        return null;
    }

    private SumNode? Shaped(Cursor cursor, Frame frame, Node? left, int least, Token? stop, bool exact)
    {
        var from = cursor.At;
        var token = cursor.Now;
        SumNode? best = null;
        var furthest = from;
        foreach (var shape in dialect.ShapesWith(token, left is not null))
        {
            if (!shape.Sign.Same(token) || exact && shape.Fold is null || left is not null && shape.Rank < least) continue;
            cursor.At = from;
            var parts = new List<Node>();
            if (left is not null) parts.Add(left);
            var good = true;
            for (var i = left is null ? 0 : 1; good && i < shape.Parts.Count; i++)
            {
                var part = shape.Parts[i];
                if (part.Kind != TokenKind.Hole)
                {
                    good = !cursor.Ended && part.Same(cursor.Now);
                    cursor.At++;
                    continue;
                }
                var last = i + 1 == shape.Parts.Count;
                var node = Read(cursor, frame, last ? shape.Rank + 1 : 0, last ? stop : shape.Parts[i + 1], exact);
                good = node is not null;
                if (good) parts.Add(node!);
            }
            if (!good || cursor.At <= furthest) continue;
            (best, furthest) = (new SumNode(shape, [.. parts]), cursor.At);
        }
        cursor.At = best is null ? from : furthest;
        return best;
    }

    // ---- working out ----------------------------------------------------------------------

    private bool IsVariable(Node node) => node is SpareNode || node is NameNode name && Find(name.Id) is null or { Kind: SymbolKind.Variable };

    /// <summary>
    /// What a calculation comes to if the assembler can tell, just as the CPU would have it: a result that is too
    /// large for it goes round. Null if the CPU has to work it out.
    /// </summary>
    private long? ConstantOf(Node node)
    {
        switch (node)
        {
            case NumberNode number: return number.Value;
            case NameNode name:
                _mentioned.Add(name.Id);
                return Find(name.Id) is { Kind: not SymbolKind.Variable } symbol ? symbol.Value : null;
            // A comparison is left to the CPU where it can do one, since only it knows what it gives for "yes".
            case SumNode { Shape: { Fold: { } fold } shape } sum when !shape.Compares || shape.Rules.Count == 0:
                var values = new long[sum.Parts.Length];
                for (var i = 0; i < values.Length; i++)
                {
                    if (ConstantOf(sum.Parts[i]) is not { } value) return null;
                    values[i] = value;
                }
                if (fold(values) is not { } result) return null;
                return HasPlace(node) ? result : Rounded(result);
            default: return null;
        }
    }

    // A place in the ROM can be further away than the CPU can count.
    private bool HasPlace(Node node) => node switch
    {
        NameNode name => Find(name.Id) is { Kind: SymbolKind.Label },
        SumNode sum => sum.Parts.Any(HasPlace),
        _ => false,
    };

    private long Rounded(long value)
    {
        var size = 1L << _language.WordBits;
        value = (value % size + size) % size;
        return _language.Signed && value >= size / 2 ? value - size : value;
    }

    /// <summary>A number for a command or a directive, where a variable is its place in RAM.</summary>
    private long? Exact(Node node, out string? problem)
    {
        problem = null;
        switch (node)
        {
            case NumberNode number: return number.Value;
            case SpareNode spare: return spare.Address;
            case NameNode name:
                _mentioned.Add(name.Id);
                if (Find(name.Id) is { } symbol) return symbol.Value;
                problem = $"\"{name.Shown}\" is not a number or a known name.";
                return null;
            case SumNode { Shape.Fold: { } fold } sum:
                var values = new long[sum.Parts.Length];
                for (var i = 0; i < values.Length; i++)
                {
                    if (Exact(sum.Parts[i], out problem) is not { } value) return null;
                    values[i] = value;
                }
                if (fold(values) is { } result && Math.Abs(result) < 1L << 40) return result;
                problem = $"{Show(node)} cannot be worked out.";
                return null;
            default:
                problem = $"{Show(node)} must be a number here.";
                return null;
        }
    }

    private long Exact(List<Token> tokens, int from, Frame frame)
    {
        var cursor = new Cursor(tokens, from);
        var value = Exact(cursor, frame);
        return cursor.Ended ? value : throw Wrong($"\"{cursor.Now.Text}\" does not belong here.");
    }

    private long Exact(Cursor cursor, Frame frame)
    {
        if (cursor.Ended) throw Wrong("A number is missing.");
        var token = cursor.Now;
        var node = Read(cursor, frame, 0, null, true) ?? throw Wrong($"\"{token.Text}\" is not a number or a known name.");
        return Exact(node, out var problem) ?? throw Wrong(problem!);
    }

    /// <summary>Writes the commands that work something out and leave it where the CPU keeps such things.</summary>
    private void Evaluate(Node node, Frame frame)
    {
        if (++_nesting > Deepest)
        {
            _nesting = 0;
            throw Wrong("This goes too deep.");
        }
        try
        {
            if (ConstantOf(node) is { } number) node = new NumberNode(number);
            var (rules, parts) = node is SumNode sum ? (sum.Shape.Rules, sum.Parts) : (dialect.Leaves, new[] { node });
            foreach (var rule in rules)
            {
                var holes = rule.Pattern.Holes;
                if (holes.Count != parts.Length || !holes.Zip(parts).All(p => Takes(p.First.Kind, p.Second))) continue;
                var given = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < parts.Length; i++) given[holes[i].Name] = parts[i];
                if (node is NameNode unknown && Find(unknown.Id) is null) break;
                Expand(rule, given, [], frame);
                return;
            }
            throw Wrong(node switch
            {
                NameNode name => Find(name.Id) is null ? $"\"{name.Shown}\" is not a number or a known name." : "The language does not say how to get a variable.",
                NumberNode value => $"The language does not say how to get the number {value.Value}.",
                SumNode { Shape.Rules.Count: > 0 } => $"The language cannot work out {Show(node)}: it has no way for just these.",
                SumNode unknown => $"The language does not say how to work out {Shown(unknown.Shape.Parts)}.",
                _ => $"{Show(node)} is not something to work out.",
            });
        }
        finally { _nesting = Math.Max(0, _nesting - 1); }
    }

    private static string Show(Node node) => node switch
    {
        NumberNode number => $"{number.Value}",
        NameNode name => name.Shown,
        TextNode text => $"\"{text.Text}\"",
        SpareNode spare => $"spare{spare.Index}",
        SumNode sum => ShowSum(sum),
        _ => "",
    };

    private static string ShowSum(SumNode sum)
    {
        var next = 0;
        var pieces = sum.Shape.Parts.Select(p => p.Kind != TokenKind.Hole ? p.Text
            : sum.Parts[next++] is var part && part is SumNode inner && inner.Shape.StartsWithHole && inner.Shape.Rank < sum.Shape.Rank ? $"({Show(part)})" : Show(part)).ToList();
        return !sum.Shape.StartsWithHole || pieces.Count != 3 ? string.Concat(pieces.Select(p => p.All(char.IsLetter) && p != pieces[^1] && pieces.Count == 2 ? p + " " : p)) : string.Join(' ', pieces);
    }

    // ---- commands -------------------------------------------------------------------------

    private bool Command(SourceLine line, Frame frame)
    {
        CompiledCommand? best = null, largest = null;
        long?[]? values = null, others = null;
        Dictionary<string, Node>? holes = null, large = null;
        foreach (var command in dialect.Commands)
        {
            if (Match(command.Pattern, 0, line.Tokens, frame, true) is not { } found) continue;
            var numbers = new long?[command.Pattern.Holes.Count];
            var fits = true;
            for (var i = 0; i < numbers.Length; i++)
            {
                var hole = command.Pattern.Holes[i];
                numbers[i] = ValueOf(hole, found[hole.Name], out _);
                fits = fits && numbers[i] is { } value && !(careful && IsAhead(found[hole.Name])) && Misfit(command, i, value) is null;
            }
            if (fits && (best is null || command.Size < best.Size)) (best, values, holes) = (command, numbers, found);
            if (largest is null || command.Size > largest.Size) (largest, others, large) = (command, numbers, found);
        }
        if (largest is null) return false;
        if (best is null) (best, values, holes) = (largest, others, large);

        // Even with a mistake in it the command takes its place, so that everything after it stays where it is.
        Align();
        string? problem = null;
        var bytes = new byte[best.Size];
        void Set(int bit) => bytes[bit / 8] |= (byte)(0x80 >> bit % 8);
        for (var i = 0; i < values!.Length; i++)
        {
            var hole = best.Pattern.Holes[i];
            if (values[i] is not { } value)
            {
                ValueOf(hole, holes![hole.Name], out var why);
                problem ??= why;
            }
            else if (Misfit(best, i, value) is { } misfit) problem ??= misfit;
            else
            {
                var left = hole.Kind == "relative" ? value - Here - best.Size / Unit : value;
                foreach (var place in best.Places[i])
                {
                    if ((left & 1) != 0) Set(place);
                    left >>= 1;
                }
            }
        }
        if (problem is not null) Array.Clear(bytes);
        else
            for (var i = 0; i < best.Bits.Length; i++)
                if (best.Bits[i] == '1') Set(i);
        var text = Written(best.Pattern, holes!);
        Steps.Add(new Step(Bytes.Count, bytes, text, _number, best.Source));
        Emit(bytes, frame.Rule is null && _file is null && line.Number > 0 ? line.Text.Trim() : text);
        // It is told but not thrown: what a rule writes after this, such as a place that is meant here, must be found.
        if (problem is not null) Problems.Add(Wrong(problem));
        return true;
    }

    private bool IsAhead(Node node) => node switch
    {
        NameNode name => !Symbols.ContainsKey(name.Id),
        SumNode sum => sum.Parts.Any(IsAhead),
        _ => false,
    };

    private long? ValueOf(Hole hole, Node node, out string? problem)
    {
        problem = null;
        return dialect.Sets.TryGetValue(hole.Kind, out var set) ? set[((NameNode)node).Shown] : Exact(node, out problem);
    }

    private string? Misfit(CompiledCommand command, int hole, long value)
    {
        var (from, to) = command.Limits[hole];
        if (command.Pattern.Holes[hole].Kind == "relative") value -= Here + command.Size / Unit;
        return value > to ? command.Pattern.Holes[hole].Kind == "relative" ? $"This is too far: it is {value} away, and the most is {to}." : $"{value} does not fit: the most here is {to}."
            : value < from ? from == 0 ? $"{value} does not fit: it cannot be below 0 here." : $"{value} does not fit: the least here is {from}." : null;
    }

    private void Emit(ReadOnlySpan<byte> bytes, string source)
    {
        foreach (var value in bytes) Bytes.Add(new Line(Bytes.Count, value, source, _number));
        if (Bytes.Count > MostBytes) throw new TooMuch("This becomes far more bytes than any ROM holds.");
    }

    private static string Written(Pattern pattern, Dictionary<string, Node> holes)
    {
        var text = new System.Text.StringBuilder();
        var end = -1;
        foreach (var part in pattern.Parts[0])
        {
            if (end >= 0 && part.From > end) text.Append(' ');
            text.Append(part.Kind == TokenKind.Hole ? Show(holes[part.Text]) : part.Text);
            end = part.To;
        }
        return text.ToString();
    }

    // ---- what is wrong --------------------------------------------------------------------

    private string Explain(List<Token> tokens, Frame frame)
    {
        if (tokens[0].Kind is TokenKind.Symbol or TokenKind.Number or TokenKind.Text) return "There is no command here.";
        var word = tokens[0].Text;
        var from = frame.Rule is { } rule ? $" It is in {rule.Pattern.Shown}." : "";
        var commands = dialect.Commands.Where(c => c.Pattern.Parts[0][0].Same(tokens[0])).Select(c => c.Pattern).ToList();
        var statements = Rules.Where(r => r.Pattern.Parts[0][0].Same(tokens[0])).Select(r => r.Pattern).ToList();
        if (commands.Count + statements.Count > 0)
        {
            if (commands.Count == 1 && statements.Count == 0 && commands[0].Parts[0] is var part)
            {
                if (part.Count == 1) return $"{word} takes no value.{from}";
                if (part.Count == 2 && part[1].Kind == TokenKind.Hole && commands[0].Holes[0].Kind == "number")
                {
                    if (tokens.Count == 1) return $"{word} needs one value.{from}";
                    var cursor = new Cursor(tokens, 1);
                    return Read(cursor, frame, 0, null, true) is null ? $"\"{cursor.Now.Text}\" is not a number or a known name.{from}" : $"{word} needs one value.{from}";
                }
            }
            return $"This is not how it is written: {string.Join("  or  ", commands.Concat(statements).Select(p => p.Shown).Distinct().Take(3))}{(from.Length > 0 ? "." + from : "")}";
        }
        if (Rules.Any(r => r.Pattern.Parts.Skip(1).Any(p => p[0].Same(tokens[0])))) return $"There is nothing here for \"{word}\" to end.{from}";
        return tokens[0].Kind == TokenKind.Hole ? $"{{{word}}} cannot stand here.{from}" : $"There is no command called {word}.{from}";
    }

    // ---- directives -----------------------------------------------------------------------

    private static bool Opens(List<Token> tokens) => tokens[0].Is(".if") || tokens[0].Is(".repeat") || tokens[0].Is(".macro");

    /// <summary>The .end that goes with a directive, and the lines in between that part it.</summary>
    private (List<int> Parts, int End) DirectiveEnd(IReadOnlyList<SourceLine> lines, int at)
    {
        var parts = new List<int>();
        var depth = 0;
        for (var i = at + 1; i < lines.Count; i++)
        {
            if (lines[i].Tokens is not [{ Kind: TokenKind.Word } first, ..]) continue;
            if (Opens(lines[i].Tokens)) depth++;
            else if (first.Is(".end") && depth-- == 0) return (parts, i);
            else if (depth == 0 && (first.Is(".else") || first.Is(".elseif"))) parts.Add(i);
        }
        throw Wrong($"This never ends. Close it with: .end");
    }

    private int Directive(IReadOnlyList<SourceLine> lines, int at, Frame frame)
    {
        var line = lines[at];
        var tokens = line.Tokens;
        var cursor = new Cursor(tokens, 1);
        var name = tokens[0].Text.ToLowerInvariant();
        switch (name)
        {
            case ".byte" or ".word" or ".long" or ".text":
                Data(line, cursor, name switch { ".word" => 2, ".long" => 4, _ => 1 }, frame);
                break;
            case ".fill":
                var (count, with) = (Exact(cursor, frame), 0L);
                if (Comma(cursor)) with = Fits(Exact(cursor, frame), 1);
                if (count < 0 || count > MostBytes) throw Wrong($"{count} is not a number of bytes.");
                Emit(Enumerable.Repeat((byte)with, (int)count).ToArray(), line.Text.Trim());
                break;
            case ".org" or ".align":
                var to = Exact(cursor, frame);
                if (name == ".align") to = to is < 1 or > 65536 ? throw Wrong($"{to} is not a number of {(Unit == 1 ? "bytes" : "addresses")}.") : (Here + to - 1) / to * to;
                if (to < Here) throw Wrong($"The program is already at {Here}, which is past {to}.");
                if (to > MostBytes / Unit) throw Wrong($"{to} is further than any ROM goes.");
                Emit(new byte[to * Unit - Bytes.Count], line.Text.Trim());
                break;
            case ".const":
                var constant = NameAt(cursor, frame) ?? throw Wrong("A name is missing.");
                if (!cursor.Ended && cursor.Now.Is("=")) cursor.At++;
                Define(constant.Id, new Symbol(SymbolKind.Constant, Exact(cursor, frame)));
                break;
            case ".var":
                var variable = NameAt(cursor, frame) ?? throw Wrong("A name is missing.");
                var size = Comma(cursor) ? Exact(cursor, frame) : 1;
                // What a rule needs for itself it can ask for each time it is used.
                if (frame.Rule is null || !Symbols.ContainsKey(variable.Shown)) Declare(variable.Shown, frame.Rule is null ? frame.Scope : new Scope("", null), size);
                break;
            case ".assert":
                var holds = Exact(cursor, frame) != 0;
                var why = Comma(cursor) && !cursor.Ended && cursor.Now.Kind == TokenKind.Text ? cursor.Now.Text : null;
                if (why is not null) cursor.At++;
                if (!holds) throw Wrong(why ?? "This is not so.");
                break;
            case ".include":
                Include(cursor, frame);
                break;
            case ".if":
                return Choose(lines, at, frame);
            case ".repeat":
                var end = DirectiveEnd(lines, at).End;
                var times = Exact(cursor, frame);
                if (times is < 0 or > 65536) throw Wrong($"It cannot be done {times} times.");
                var counter = Comma(cursor) ? NameAt(cursor, frame) : null;
                Ended(cursor);
                var body = Stretch.Of(lines, at + 1, end);
                for (var i = 0; i < times; i++)
                {
                    var scope = new Scope($"{++_expansions}", frame.Scope);
                    if (counter is not null) Define($"{scope.Id}/{counter.Shown}", new Symbol(SymbolKind.Constant, i));
                    Lines(body, new Frame { Scope = scope, Places = scope.Id, Holes = frame.Holes, Blocks = frame.Blocks, Rule = frame.Rule, Around = frame.Around, Own = frame.Own });
                }
                return end + 1;
            case ".macro":
                return Macro(lines, at, frame);
            default:
                throw Wrong(name is ".end" or ".else" or ".elseif" ? $"There is nothing here for {name} to end." : $"There is no command called {tokens[0].Text}.");
        }
        Ended(cursor);
        return at + 1;
    }

    private void Ended(Cursor cursor)
    {
        if (!cursor.Ended) throw Wrong($"\"{cursor.Now.Text}\" does not belong here.");
    }

    private static bool Comma(Cursor cursor)
    {
        if (cursor.Ended || !cursor.Now.Is(",")) return false;
        cursor.At++;
        return true;
    }

    private long Fits(long value, int size)
    {
        var most = (1L << 8 * size) - 1;
        return value > most ? throw Wrong($"{value} does not fit: the most here is {most}.")
            : value < -(most + 1) / 2 ? throw Wrong($"{value} does not fit: the least here is {-(most + 1) / 2}.") : value;
    }

    private void Data(SourceLine line, Cursor cursor, int size, Frame frame)
    {
        AssemblyException? wrong = null;
        while (!cursor.Ended)
        {
            var value = 0L;
            var from = cursor.At;
            try
            {
                var node = Read(cursor, frame, 0, null, true) ?? throw Wrong($"\"{cursor.Now.Text}\" is not a number or a known name.");
                if (node is TextNode text)
                {
                    foreach (var letter in text.Text) Put(Fits(letter, size));
                    Comma(cursor);
                    continue;
                }
                value = Fits(Exact(node, out var problem) ?? throw Wrong(problem!), size);
            }
            catch (AssemblyException e)
            {
                wrong ??= e;
                if (cursor.At == from) cursor.At++;
            }
            Put(value);
            Comma(cursor);
        }
        if (wrong is not null) throw wrong;

        void Put(long value)
        {
            var bytes = Enumerable.Range(0, size).Select(i => (byte)(value >> 8 * i)).ToArray();
            if (!_language.LowFirst) Array.Reverse(bytes);
            Emit(bytes, line.Text.Trim());
        }
    }

    private int Choose(IReadOnlyList<SourceLine> lines, int at, Frame frame)
    {
        var (parts, end) = DirectiveEnd(lines, at);
        List<int> starts = [at, .. parts, end];
        for (var i = 0; i + 1 < starts.Count; i++)
        {
            var tokens = lines[starts[i]].Tokens;
            if (!tokens[0].Is(".else") && Exact(tokens, 1, frame) == 0) continue;
            Lines(Stretch.Of(lines, starts[i] + 1, starts[i + 1]), frame);
            break;
        }
        return end + 1;
    }

    private int Macro(IReadOnlyList<SourceLine> lines, int at, Frame frame)
    {
        var end = DirectiveEnd(lines, at).End;
        if (frame.Rule is not null) throw Wrong("A macro cannot be made here.");
        var line = lines[at];
        if (line.Tokens.Count < 2) throw Wrong("Nothing says how it is written.");
        var rule = new Rule
        {
            Write = line.Text[line.Tokens[1].From..line.Tokens[^1].To],
            Becomes = string.Join('\n', Stretch.Of(lines, at + 1, end).Select(l => l.Text)),
        };
        var before = dialect.Problems.Count;
        var made = dialect.Compile(rule, dialect.Lexer, out var problem);
        if (dialect.Problems.Count > before)
        {
            problem ??= dialect.Problems[before].Text;
            dialect.Problems.RemoveRange(before, dialect.Problems.Count - before);
        }
        if (problem is not null) throw Wrong(problem);
        _macros.Insert(0, made!);
        return end + 1;
    }

    private void Include(Cursor cursor, Frame frame)
    {
        if (cursor.Ended || cursor.Now.Kind != TokenKind.Text) throw Wrong("The name of a file goes here, in quotes.");
        var path = cursor.Now.Text;
        cursor.At++;
        if (include is null) throw Wrong("Save the program first, so that the file can be looked for beside it.");
        if (!files.TryGetValue(path, out var lines))
        {
            try { files[path] = lines = Assembler.SplitLines(include(path), dialect); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { throw Wrong($"{path} cannot be read: {e.Message}"); }
        }
        var before = _file;
        _file = path;
        try { Lines(lines, new Frame { Scope = frame.Scope, Places = $"{++_expansions}" }); }
        finally { _file = before; }
    }
}
