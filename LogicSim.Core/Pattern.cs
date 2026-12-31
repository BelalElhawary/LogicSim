using System.Globalization;
using System.Text;

namespace LogicSim.Asm;

/// <summary>Something wrong with a program or a language. Number is the line it is on, or 0 if it is on none.</summary>
public sealed class AssemblyException(string message, int number = 0) : Exception(message)
{
    public int Number => number;
}

public enum TokenKind { Word, Number, Text, Symbol, Hole, Block }

/// <summary>A piece of a line, and where in the line it is. Hole and Block are found only in what a language is made of.</summary>
public readonly record struct Token(TokenKind Kind, string Text, int From, int To, long Value = 0)
{
    public bool Is(string text) => Kind is TokenKind.Word or TokenKind.Symbol && Text.Equals(text, StringComparison.OrdinalIgnoreCase);
    public bool Same(Token other) => Kind == other.Kind && (Kind == TokenKind.Number ? Value == other.Value : Text.Equals(other.Text, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Takes a line apart into words, numbers, texts in quotes and signs.</summary>
public sealed class Lexer(string comment, string separator, IEnumerable<string> signs)
{
    public static readonly string[] Always = ["<<", ">>", "<=", ">=", "==", "!=", "&&", "||"];

    /// <summary>Signs of two characters that are one only in a language that uses them.</summary>
    public static readonly string[] Perhaps = ["+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "++", "--", "->", "=>", ":=", "<>", "**", "//", "::", "..", "<-"];

    private readonly string[] _signs = [.. Always, .. signs, .. separator.Length > 1 ? [separator] : Array.Empty<string>()];

    public static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c == '_';
    private static bool StartsName(char c) => char.IsLetter(c) || c == '_';
    public static bool IsName(string text) => text.Length > 0 && StartsName(text[0]) && text.All(IsNamePart);

    /// <summary>Where the comment of a line starts, or its end.</summary>
    public int CodeEnd(string line) { Split(line, false, out var end); return end; }

    public List<Token> Split(string line, bool holes = false) => Split(line, holes, out _);

    public List<Token> Split(string line, bool holes, out int end)
    {
        var tokens = new List<Token>();
        var at = 0;
        while (at < line.Length)
        {
            var c = line[at];
            if (char.IsWhiteSpace(c)) { at++; continue; }
            if (StartsComment(line, at)) break;
            var from = at;
            if (char.IsAsciiDigit(c) || c == '$' && at + 1 < line.Length && char.IsAsciiHexDigit(line[at + 1]))
            {
                at++;
                while (at < line.Length && IsNamePart(line[at])) at++;
                var text = line[from..at];
                // What looks like a number and is none is a name nobody can have; that is found out where it is used.
                tokens.Add(Number(text) is { } value ? new Token(TokenKind.Number, text, from, at, value) : new Token(TokenKind.Word, text, from, at));
            }
            else if (StartsName(c) || c is '.' or '@' && NameAfter(line, at) && (c == '@' || at == 0 || !IsNamePart(line[at - 1]) && line[at - 1] is not (')' or ']' or '}')))
            {
                while (at < line.Length && line[at] is '.' or '@' && at - from < 2) at++;
                while (at < line.Length && IsNamePart(line[at])) at++;
                tokens.Add(new Token(TokenKind.Word, line[from..at], from, at));
            }
            else if (c is '"' or '\'' && Quoted(line, ref at) is { } quoted)
                tokens.Add(c == '\'' && quoted.Length == 1
                    ? new Token(TokenKind.Number, line[from..at], from, at, quoted[0])
                    : new Token(TokenKind.Text, quoted, from, at));
            else if (holes && (c == '…' || string.CompareOrdinal(line, at, "...", 0, 3) == 0))
            {
                at += c == '…' ? 1 : 3;
                tokens.Add(new Token(TokenKind.Block, "...", from, at));
            }
            else if (holes && c is '{' or '}' && at + 1 < line.Length && line[at + 1] == c)
            {
                at += 2;
                tokens.Add(new Token(TokenKind.Symbol, c.ToString(), from, at));
            }
            else if (holes && c == '{' && line.IndexOf('}', at) is var close and > 0)
            {
                at = close + 1;
                tokens.Add(new Token(TokenKind.Hole, line[(from + 1)..close].Trim(), from, at));
            }
            else
            {
                var sign = _signs.FirstOrDefault(s => string.CompareOrdinal(line, from, s, 0, s.Length) == 0) ?? c.ToString();
                at += sign.Length;
                tokens.Add(new Token(TokenKind.Symbol, sign, from, at));
            }
        }
        end = Math.Min(at, line.Length);
        return tokens;
    }

    private static bool NameAfter(string line, int at)
    {
        var next = at + 1 < line.Length && line[at] == '@' && line[at + 1] == '@' ? at + 2 : at + 1;
        return next < line.Length && StartsName(line[next]);
    }

    private bool StartsComment(string line, int at)
    {
        if (comment.Length == 0 || string.Compare(line, at, comment, 0, comment.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
        // A word such as REM only counts on its own.
        return !IsNamePart(comment[^1]) || (at == 0 || !IsNamePart(line[at - 1])) && (at + comment.Length >= line.Length || !IsNamePart(line[at + comment.Length]));
    }

    public static long? Number(string text)
    {
        var (digits, style) = text switch
        {
            ['$', .. var rest] => (rest, NumberStyles.HexNumber),
            ['0', 'x' or 'X', .. var rest] => (rest, NumberStyles.HexNumber),
            ['0', 'b' or 'B', .. var rest] => (rest, NumberStyles.BinaryNumber),
            _ => (text, NumberStyles.None),
        };
        digits = digits.Replace("_", "");
        return uint.TryParse(digits, style, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static string? Quoted(string line, ref int at)
    {
        var quote = line[at];
        var text = new StringBuilder();
        for (var i = at + 1; i < line.Length; i++)
        {
            if (line[i] == quote)
            {
                at = i + 1;
                return text.ToString();
            }
            if (line[i] != '\\' || i + 1 >= line.Length) text.Append(line[i]);
            else
            {
                var c = line[++i];
                text.Append(c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '0' => '\0', _ => c });
            }
        }
        return null;
    }
}

/// <summary>A place in a pattern for something of the program's, and what may go there.</summary>
public sealed record Hole(string Name, string Kind);

/// <summary>
/// How something is written, taken apart: words and signs that stand for themselves, holes, and "..." where a block
/// of lines goes. Each part is what stands on one line, with a block between one part and the next.
/// </summary>
public sealed class Pattern
{
    /// <summary>What may go in a hole of a command, besides the names of the language's own.</summary>
    public static readonly string[] CommandKinds = ["number", "signed", "relative"];

    /// <summary>What may go in a hole of a statement or a calculation.</summary>
    public static readonly string[] RuleKinds = ["value", "number", "memory", "variable", "new", "size", "name", "text"];

    public List<List<Token>> Parts { get; } = [];
    public List<Hole> Holes { get; } = [];
    public string? Problem { get; }
    public string Source { get; }

    /// <summary>The word it starts with, if it starts with one.</summary>
    public string? FirstWord => Parts[0] is [{ Kind: TokenKind.Word } first, ..] ? first.Text : null;

    public Pattern(string source, Lexer lexer, string usual)
    {
        Source = source;
        var part = new List<Token>();
        Parts.Add(part);
        foreach (var token in lexer.Split(source.Replace('\n', ' '), true))
        {
            if (token.Kind == TokenKind.Block)
            {
                if (part.Count == 0) Problem ??= "Something must be written in front of a block.";
                Parts.Add(part = []);
            }
            else if (token.Kind == TokenKind.Hole)
            {
                var colon = token.Text.IndexOf(':');
                var name = (colon < 0 ? token.Text : token.Text[..colon]).Trim();
                var kind = colon < 0 ? usual : token.Text[(colon + 1)..].Trim();
                if (!Lexer.IsName(name)) Problem ??= $"\"{name}\" cannot be the name of a hole.";
                if (Holes.Any(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) Problem ??= $"There are two holes called {name}.";
                if (part.Count > 0 && part[^1].Kind == TokenKind.Hole && part[^1].To == token.From) Problem ??= $"Something must be written between {part[^1].Text} and {name}.";
                Holes.Add(new Hole(name, kind));
                part.Add(token with { Text = name });
            }
            else if (token is { Kind: TokenKind.Symbol, Text: "{" } && token.To - token.From == 1) Problem ??= "A { has no }.";
            else part.Add(token);
        }
        if (Parts.Count == 1 && part.Count == 0) Problem ??= "Nothing says how it is written.";
        else if (part.Count == 0) Problem ??= "Something must be written after a block, to say where it ends.";
    }

    /// <summary>What kind of hole a range is, such as "0-15"; null if it is none.</summary>
    public static (long From, long To)? Range(string kind)
    {
        var dash = kind.IndexOf('-', Math.Min(1, kind.Length)); // the first number can be below zero
        return dash > 0 && long.TryParse(kind[..dash], NumberStyles.AllowLeadingSign | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var from) &&
               long.TryParse(kind[(dash + 1)..], NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var to) &&
               from <= to ? (from, to) : null;
    }

    /// <summary>As someone would write it, with only the names of the holes.</summary>
    public string Shown => Show(Source, "...");

    public static string Show(string source, string block)
    {
        var text = new StringBuilder();
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] is '{' or '}' && i + 1 < source.Length && source[i + 1] == source[i]) text.Append(source[i++]);
            else if (source[i] == '{' && source.IndexOf('}', i) is var close and > 0)
            {
                text.Append(source[(i + 1)..close].Split(':')[0].Trim());
                i = close;
            }
            else text.Append(source[i]);
        }
        return text.ToString().Replace("...", block);
    }
}
