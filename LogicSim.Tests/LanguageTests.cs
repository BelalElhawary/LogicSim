using LogicSim.Asm;
using Xunit;

namespace LogicSim.Tests;

/// <summary>The languages that can be built, and that the programs in them do what they say.</summary>
public class LanguageTests
{
    private static string Folder([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "programs");

    private static string Text(string name) => File.ReadAllText(Path.Combine(Folder(), name));
    private static readonly Dialect Tiny = new(Language.FromJson(Text("tiny.json")));

    private static string Hex(string source, string language) =>
        Assembler.ToHex(Assembler.Assemble(source, new Dialect(Language.FromJson(language))));

    private static string Problem(string source, Dialect dialect) => Assembler.Check(source, dialect).Problems[0].Message;

    /// <summary>The CPU that tiny.json is for. Gives back what it showed.</summary>
    private static List<int> Run(string source)
    {
        var rom = Assembler.Assemble(source, Tiny).Select(l => l.Byte).ToArray();
        var ram = new byte[256];
        var calls = new Stack<int>();
        var shown = new List<int>();
        var (a, at) = ((byte)0, 0);
        for (var steps = 0; steps < 2_000_000; steps++)
        {
            var code = rom[at];
            if (code == 0 || code is >= 24 and <= 26)
            {
                at++;
                if (code == 24) at = calls.Pop();
                else if (code == 25) shown.Add(a);
                else if (code == 26) return shown;
                continue;
            }
            var value = rom[at + 1];
            at += 2;
            var other = code is >= 6 and < 20 && code % 2 != 0 ? ram[value] : value;
            switch (code)
            {
                case 1: a = value; break;
                case 2: a = ram[value]; break;
                case 3: a = ram[ram[value]]; break;
                case 4: ram[value] = a; break;
                case 5: ram[ram[value]] = a; break;
                case 6 or 7: a += other; break;
                case 8 or 9: a -= other; break;
                case 10 or 11: a &= other; break;
                case 12 or 13: a |= other; break;
                case 14 or 15: a ^= other; break;
                case 16 or 17: a = (byte)(a == other ? 1 : 0); break;
                case 18 or 19: a = (byte)(a < other ? 1 : 0); break;
                case 20: at = value; break;
                case 21: if (a == 0) at = value; break;
                case 22: if (a != 0) at = value; break;
                case 23: calls.Push(at); at = value; break;
                default: throw new InvalidOperationException($"No command {code} at {at - 2}.");
            }
        }
        throw new TimeoutException();
    }

    // ---- a whole language -----------------------------------------------------------------

    [Fact]
    public void TheExampleFindsThePrimes() =>
        Assert.Equal([2, 3, 5, 7, 11, 13, 17, 19, 23, 29, 31, 37, 41, 43, 47], Run(Text("tiny.asm")));

    [Theory]
    [InlineData("x = 3\nif x == 3\nshow 1\nelse\nshow 2\nend\nif x == 4\nshow 3\nelse\nshow 4\nend", new[] { 1, 4 })]
    [InlineData("for i = 1 to 5\nif i == 1\nshow 10\nelse if i == 2\nshow 20\nelse if i == 3\nshow 30\nelse\nshow i\nend\nnext", new[] { 10, 20, 30, 4, 5 })]
    [InlineData("i = 0\nwhile 1\ni = i + 1\nif i == 2\ncontinue\nend\nif i > 4\nbreak\nend\nshow i\nend\nshow 99", new[] { 1, 3, 4, 99 })]
    [InlineData("i = 3\nrepeat\nshow i\ni = i - 1\nuntil i == 0", new[] { 3, 2, 1 })]
    [InlineData("for i = 1 to 3\nfor j = i to 3\nshow i * 10 + j\nnext\nnext", new[] { 11, 12, 13, 22, 23, 33 })]
    [InlineData("for i = 254 to 255\nshow i\nnext", new[] { 254, 255 })]
    [InlineData("array a[4]\nfor i = 0 to 3\na[i] = i * i\nnext\nshow a[3] + a[a[1] + 1]", new[] { 13 })]
    [InlineData("show f(2, 3) + f(f(1, 1), 4)\nstop\nfunction f(a, b)\nreturn a * 10 + b\nend", new[] { 137 })]
    [InlineData("function f(x)\nx = x + 1\nreturn x\nend\nx = 5\nshow f(x)\nshow x", new[] { 6, 5 })]
    [InlineData("show 7 / 2 * 10 + 7 % 4\nshow 5 / 0", new[] { 33, 0 })]
    [InlineData("x = 0\nshow not x\nshow x and 1 or 5\nshow -1\nshow 200 + 100", new[] { 1, 1, 255, 44 })]
    [InlineData("a: x = 1 ; not a name but a place\nshow x", new[] { 1 })]
    public void DoesWhatItSays(string source, int[] shown) => Assert.Equal(shown, Run(source));

    /// <summary>Calculations of every kind come to what they should, however they are put together.</summary>
    [Fact]
    public void WorksOutAnything()
    {
        var random = new Random(7);
        string[] signs = ["+", "-", "*", "/", "%", "&", "|", "^", "==", "!=", "<", ">", "<=", ">=", "and", "or"];
        byte[] values = [0, 1, 7, 100, 250];
        for (var round = 0; round < 400; round++)
        {
            var (text, expected) = Make(random.Next(1, 4));
            var setUp = string.Join('\n', values.Select((v, i) => $"v{i} = {v}"));
            try { Assert.Equal([expected], Run($"{setUp}\nshow {text}")); }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException) { throw new InvalidOperationException(text, e); }
        }

        (string Text, byte Value) Make(int depth)
        {
            if (depth == 0)
            {
                var pick = random.Next(values.Length + 3);
                return pick < values.Length ? ($"v{pick}", values[pick]) : ((byte)random.Next(256)) is var n ? ($"{n}", n) : default;
            }
            var (left, a) = Make(random.Next(depth));
            var (right, b) = Make(depth - 1);
            var sign = signs[random.Next(signs.Length)];
            var value = sign switch
            {
                "+" => a + b, "-" => a - b, "*" => a * b, "/" => b == 0 ? 0 : a / b, "%" => b == 0 ? a : a % b, "&" => a & b, "|" => a | b, "^" => a ^ b,
                "==" => a == b ? 1 : 0, "!=" => a != b ? 1 : 0, "<" => a < b ? 1 : 0, ">" => a > b ? 1 : 0, "<=" => a <= b ? 1 : 0, ">=" => a >= b ? 1 : 0,
                "and" => a != 0 && b != 0 ? 1 : 0, _ => a != 0 || b != 0 ? 1 : 0,
            };
            return ($"({left} {sign} {right})", (byte)value);
        }
    }

    [Fact]
    public void RoutinesAreThereOnlyIfNeeded()
    {
        Assert.DoesNotContain(Assembler.Check("x = 2\nshow x + x", Tiny).Steps, s => s.Text == "RET");
        Assert.Contains(Assembler.Check("x = 2\nshow x * x", Tiny).Steps, s => s.Text == "RET");
    }

    [Theory]
    [InlineData("show y", "Line 1", "\"y\" is not a number or a known name")]
    [InlineData("x = 1\nwhile x\nshow x", "Line 2", "never ends")]
    [InlineData("x = 1\nend", "Line 2", "nothing here for \"end\"")]
    [InlineData("break", "Line 1", "Nothing around this")]
    [InlineData("while 1\nFLY\nend", "Line 2", "no command called FLY")]
    [InlineData("if 1 +", "Line 1", "not how it is written")]
    [InlineData("x = 1\nshow x << 2", "Line 2", "does not say how to work out")]
    [InlineData("array a[300]", "", "variables take")]
    public void SaysWhatIsWrong(string source, string where, string problem)
    {
        var message = Problem(source, Tiny);
        Assert.StartsWith(where, message);
        Assert.Contains(problem, message);
    }

    [Fact]
    public void OneMistakeInABlockIsOneProblem()
    {
        var result = Assembler.Check("x = 1\nwhile x\nif x\nshow y\nend\nx = 0\nend\nshow x", Tiny);
        Assert.Equal(4, Assert.Single(result.Problems).Number);
    }

    // ---- the other examples ---------------------------------------------------------------

    [Fact]
    public void TheExampleCpuCanBeToldInWords()
    {
        var cpu = Text("cpu.json");
        Assert.Equal("00 15 23 42 53 10 63 31\n70", Hex(Text("demo.asm"), cpu));
        // 20 is more than one command can hold, so it is put together.
        Assert.Equal("00 15 50 60 23 70 11 48\n42 24 70", Hex("let x = 5\nshow x + 3\nshow 20", cpu));
        Assert.Contains("no way for just these", Problem("let x = 1\nshow x + x", new Dialect(Language.FromJson(cpu))));
    }

    [Fact]
    public void TheRegistersShowFibonacci()
    {
        var rom = Assembler.Assemble(Text("registers.asm"), new Dialect(Language.FromJson(Text("registers.json")))).Select(l => l.Byte).ToArray();
        var r = new byte[4];
        var shown = new List<int>();
        for (var at = 0; ;)
        {
            var code = rom[at++];
            var (x, y) = (code & 3, code >> 2 & 3);
            switch (code >> 4)
            {
                case 1: r[x] = rom[at++]; break;
                case 2: r[y] = r[x]; break;
                case 3: r[y] += r[x]; break;
                case 4: r[y] -= r[x]; break;
                case 6: at += r[x] != 0 ? 1 + (sbyte)rom[at] : 1; break;
                case 7: shown.Add(r[x]); break;
                default:
                    Assert.Equal([0, 1, 1, 2, 3, 5, 8, 13, 21, 34, 55, 89], shown);
                    return;
            }
        }
    }

    // ---- commands -------------------------------------------------------------------------

    private const string Forms = """
        { "names": { "register": { "A": 0, "B": 1 } }, "lowFirst": true, "romSize": 1000, "commands": [
            { "write": "LD {r:register}, {v}", "bits": "0000000a bbbbbbbb" },
            { "write": "LD {r:register}, [{v}]", "bits": "0000001a bbbbbbbb" },
            { "write": "LD {r:register}, {s:register}", "bits": "000001ab" },
            { "write": "JMP {to}", "bits": "00010000 aaaaaaaa aaaaaaaa" },
            { "write": "JMP {to}", "bits": "00100000 aaaaaaaa" },
            { "write": "BR {to:relative}", "bits": "0011aaaa" },
            { "write": "ADJ {by:signed}", "bits": "0100aaaa" },
            { "write": "SET {bit:0-7}", "bits": "01010aaa" },
            { "write": "PICK {x} {y}", "bits": "1abaabb1" } ] }
        """;

    [Theory]
    [InlineData("LD A, 5", "00 05")]
    [InlineData("ld b, [5]", "03 05")]
    [InlineData("LD B, A", "06")]
    [InlineData("JMP 5", "20 05")]                      // the shorter one, as it fits
    [InlineData("JMP 0x1234", "10 34 12")]              // and the longer one, lowest byte first
    [InlineData("JMP end\n.fill 300\nend: LD A, B", null)]
    [InlineData("here: BR here", "3F")]
    [InlineData("BR on\nLD A, B\non:", "31 05")]
    [InlineData("ADJ -8\nADJ 7", "48 47")]
    [InlineData("LD A, -1", "00 FF")]
    [InlineData("SET 7", "57")]
    [InlineData("PICK 5 2", "CD")]                      // 101 and 010, wherever their bits are
    [InlineData("LD A, (2 + 3) * 4 - 1", "00 13")]
    [InlineData("LD A, 'a'", "00 61")]
    [InlineData("LD A, low(0x1234)\nLD A, high(0x1234)", "00 34 00 12")]
    [InlineData("x = y + 1\ny = 2\nLD A, x", "00 03")]
    [InlineData("LD A, 1 << 3 | 1 ; and so on", "00 09")]
    public void PutsEverythingWhereItBelongs(string source, string? hex)
    {
        if (hex is not null) Assert.Equal(hex, Hex(source, Forms));
        else Assert.StartsWith("10 2F 01", Hex(source, Forms));
    }

    [Theory]
    [InlineData("ADJ 8", "the most here is 7")]
    [InlineData("ADJ -9", "the least here is -8")]
    [InlineData("SET 8", "the most here is 7")]
    [InlineData("BR 100", "too far")]
    [InlineData("LD A, A, A", "not how it is written")]
    [InlineData("LD C, 1", "not how it is written")]
    [InlineData("A = 5", "already means something")]
    [InlineData("x = 1\nx = 2", "defined twice")]
    [InlineData("x = x + 1", "not a number")]
    [InlineData(".if x == 0\n.byte 1\n.end\nx:", "never settles")]
    [InlineData("LD A, 1 / 0", "cannot be worked out")]
    public void RefusesWhatDoesNotFit(string source, string problem) => Assert.Contains(problem, Problem(source, new Dialect(Language.FromJson(Forms))));

    // ---- directives -----------------------------------------------------------------------

    [Theory]
    [InlineData(".byte 1, 0x2F \"Hi\\n\" 'x'", "01 2F 48 69 0A 78")]
    [InlineData(".word 258, 1", "02 01 01 00")]
    [InlineData(".byte 1\n.align 4\n.byte 2\n.org 6\n.byte $", "01 00 00 00 02 00 06")]
    [InlineData(".fill 3, 7", "07 07 07")]
    [InlineData(".repeat 3, i\n.byte i * 2\n.end", "00 02 04")]
    [InlineData(".repeat 2\n@x: BR @x\n.end", "3F 3F")]
    [InlineData("n = 2\n.if n == 1\n.byte 1\n.elseif n == 2\n.byte 2\n.else\n.byte 3\n.end\n.byte 9", "02 09")]
    [InlineData(".macro twice {x:number} times {n:number}\n.repeat {n}\n.byte {x} * 2\n.end\n.end\ntwice 5 times 2", "0A 0A")]
    [InlineData(".macro both ... done\nLD A, B\n...\nLD B, A\n.end\nboth\nboth\n.byte 1\ndone\ndone", "05 05 01 06 06")]
    [InlineData("one: @x: BR @x\ntwo: @x: BR @x", "3F 3F")]
    [InlineData(".var x\n.var y, 4\n.var z\n.byte x, y, z", "00 01 05")]
    [InlineData(".assert 1 < 2\n.include \"other\"\n.byte n", "07 03")]
    public void Directives(string source, string hex) =>
        Assert.Equal(hex, Assembler.ToHex(Assembler.Assemble(source, new Dialect(Language.FromJson(Forms)), name => name == "other" ? "n = 3\n.byte 7" : throw new IOException("gone"))));

    [Theory]
    [InlineData(".org 5\n.org 2", "past 2")]
    [InlineData(".if 1", "never ends")]
    [InlineData(".end", "nothing here for .end")]
    [InlineData(".byte 256", "the most here is 255")]
    [InlineData(".assert 1 > 2, \"no room\"", "no room")]
    [InlineData(".include \"gone\"", "cannot be read")]
    [InlineData(".fill 1000000000", "not a number of bytes")]
    [InlineData(".repeat 65000\n.repeat 65000\n.byte 1\n.end\n.end", "more")]
    [InlineData(".macro a\nb\n.end\n.macro b\na\n.end\na", "made of itself")]
    [InlineData(".fly", "no command called .fly")]
    public void DirectivesGoneWrong(string source, string problem) =>
        Assert.Contains(problem, Assembler.Check(source, new Dialect(Language.FromJson(Forms)), _ => throw new IOException("no such file")).Problems[0].Message);

    [Fact]
    public void ALanguageCanLookLikeC()
    {
        var language = Language.FromJson("""
            { "comment": "//", "separator": ";", "store": "ST {address}",
              "commands": [ { "write": "LD {v}", "bits": "0001aaaa" }, { "write": "GET {v}", "bits": "0010aaaa" }, { "write": "ST {address}", "bits": "0011aaaa" }, { "write": "SKIP {v}", "bits": "0100aaaa" } ],
              "statements": [
                { "write": "{x:variable} = {v}", "becomes": ["{v}", "ST {x}"] },
                { "write": "if ({t}) {{ ... }}", "becomes": ["{t}", "SKIP @no", "...", "@no:"] },
                { "write": "if ({t}) {{ ... }} else {{ ... }}", "becomes": ["{t}", "SKIP @no", "...", "@no:", "..."] } ],
              "math": [ { "write": "{n:number}", "becomes": "LD {n}" }, { "write": "{x:variable}", "becomes": "GET {x}" } ] }
            """);
        var dialect = new Dialect(language);
        Assert.Equal("11 30 12 31 20 47 13", Assembler.ToHex(Assembler.Assemble("x = 1; y = 2; // two\nif (x) {\n  LD 3;\n}", dialect)));
        Assert.Equal("11 30 20 45 13 20 48 14", Assembler.ToHex(Assembler.Assemble("x = 1\nif (x) {\nLD 3\n} else if (x) {\nLD 4\n}", dialect)));
        Assert.Equal("11 30 20 45 13 20 48 14\n15", Assembler.ToHex(Assembler.Assemble("x = 1\nif (x) {\nLD 3\n} else if (x) {\nLD 4\n} else {\nLD 5\n}", dialect)));
    }

    // ---- the file -------------------------------------------------------------------------

    [Theory]
    [InlineData("cpu.json")]
    [InlineData("tiny.json")]
    [InlineData("registers.json")]
    public void ComesBackAsItWas(string name)
    {
        var language = Language.FromJson(Text(name));
        var json = language.ToJson();
        Assert.Equal(json, Language.FromJson(json).ToJson());
        Assert.Equal(language.Statements.Select(s => (s.Write, s.Becomes, s.Own)), Language.Read(json).Statements.Select(s => (s.Write, s.Becomes, s.Own)));
    }

    [Theory]
    [InlineData("""{ "commands": [ { "write": "A {x}", "bits": "00000000" } ] }""", "no bits are for x")]
    [InlineData("""{ "commands": [ { "write": "A", "bits": "0000000a" } ] }""", "belongs to nothing")]
    [InlineData("""{ "commands": [ { "write": "A", "bits": "000" } ] }""", "whole number of bytes")]
    [InlineData("""{ "commands": [ { "write": "A {x:reg}", "bits": "aaaaaaaa" } ] }""", "nothing called reg")]
    [InlineData("""{ "names": { "reg": { "R9": 9 } }, "commands": [ { "write": "A {x:reg}", "bits": "00000aaa" } ] }""", "R9 does not fit")]
    [InlineData("""{ "statements": [ { "write": "do ... end", "becomes": "" } ] }""", "must say where")]
    [InlineData("""{ "statements": [ { "write": "do {x}", "becomes": "{y}" } ] }""", "{y} is not a part")]
    [InlineData("""{ "statements": [ { "write": "{x}", "becomes": "" } ] }""", "word or a sign")]
    [InlineData("""{ "math": [ { "write": "{x}", "becomes": "{x}" } ] }""", "On its own")]
    [InlineData("""{ "routines": [ { "name": "a b", "code": "" } ] }""", "cannot be the name")]
    [InlineData("""{ "statements": 5 }""", "must be a list")]
    [InlineData("""{ "name": 5 }""", "must be text")]
    public void TellsWhatIsWrongWithALanguage(string json, string problem) =>
        Assert.Contains(problem, Assert.Throws<AssemblyException>(() => Language.FromJson(json)).Message);
}
