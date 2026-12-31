using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LogicSim.Asm;

/// <summary>
/// A command of the CPU. Write is how it looks in a program, with a hole for each thing that goes with it, as in
/// "LD {to:register}, {value}". Bits is what it becomes, as in "0001aabb": the first hole's bits are the a's, the
/// next one's the b's, and so on, highest bit first.
/// </summary>
public sealed class CommandRule
{
    public string Write { get; set; } = "";
    public string Bits { get; set; } = "00000000";
    public string About { get; set; } = "";
}

/// <summary>
/// Something a program can say that turns into other lines: "while {test} ... end", or "{a} + {b}" in a calculation.
/// </summary>
public sealed class Rule
{
    public string Write { get; set; } = "";
    public string Becomes { get; set; } = "";
    public string About { get; set; } = "";

    /// <summary>Variables made by it, or inside its blocks, are its own, as in a function.</summary>
    public bool Own { get; set; }

    /// <summary>For calculations: what is worked out first. Higher goes first; null for the usual order.</summary>
    public int? Rank { get; set; }
}

/// <summary>Words that stand for a number in a command, such as the registers.</summary>
public sealed class NameSet
{
    public string Name { get; set; } = "";
    public List<(string Name, int Value)> Names { get; set; } = [];
}

/// <summary>Code that is added to a program only if something in it mentions its name.</summary>
public sealed class Routine
{
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public string About { get; set; } = "";
}

/// <summary>All that a language is, as it is kept in a file and changed in the builder.</summary>
public sealed class Language
{
    public string Name { get; set; } = "";
    public int RomSize { get; set; } = 256; // in bytes

    /// <summary>
    /// How many bytes the ROM holds at each address. Every command begins at an address of its own, and labels,
    /// jumps and .org count addresses.
    /// </summary>
    public int AddressBytes { get; set; } = 1;
    public static IReadOnlyList<int> AddressSizes { get; } = [1, 2, 4, 8];

    /// <summary>The bytes of the largest ROM that addresses of 16 bits reach.</summary>
    internal int MostRom => 65536 * AddressBytes;

    /// <summary>How many bits the CPU calculates with.</summary>
    public int WordBits { get; set; } = 8;
    public bool Signed { get; set; }

    /// <summary>Of a number that takes more than one byte, the lowest comes first.</summary>
    public bool LowFirst { get; set; }
    public string Comment { get; set; } = ";";

    /// <summary>What stands between two statements on one line; empty if there is only ever one.</summary>
    public string Separator { get; set; } = "";

    /// <summary>The first and last place in RAM that variables can have, and how many each takes.</summary>
    public int RamFrom { get; set; }
    public int RamTo { get; set; } = 255;
    public int RamStep { get; set; } = 1;

    /// <summary>A variable must be made before it is given something. Otherwise that makes it.</summary>
    public bool MustMake { get; set; }

    /// <summary>Lines in front of every program, and behind it.</summary>
    public string Start { get; set; } = "";
    public string End { get; set; } = "";

    /// <summary>How to keep what was just worked out in RAM, at {address}.</summary>
    public string Store { get; set; } = "";

    public List<CommandRule> Commands { get; set; } = [];
    public List<Rule> Statements { get; set; } = [];
    public List<Rule> Math { get; set; } = [];
    public List<NameSet> Sets { get; set; } = [];
    public List<Routine> Routines { get; set; } = [];

    // ---- reading --------------------------------------------------------------------------

    /// <summary>A language with nothing wrong in it. Throws the first problem if there is one.</summary>
    public static Language FromJson(string json)
    {
        var language = Read(json);
        return new Dialect(language).Problems is [var first, ..] ? throw new AssemblyException(first.Text) : language;
    }

    /// <summary>A language as it is, right or wrong. Throws only if the file cannot be made sense of.</summary>
    public static Language Read(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new AssemblyException("The configuration is empty.");
        var language = new Language
        {
            Name = TextOf(root, "name"),
            RomSize = NumberOf(root, "romSize", 256),
            AddressBytes = NumberOf(root, "addressBytes", 1),
            WordBits = NumberOf(root, "bits", 8),
            Signed = Is(root, "signed"),
            LowFirst = Is(root, "lowFirst"),
            Comment = Find(root, "comment") is null ? ";" : TextOf(root, "comment"),
            Separator = TextOf(root, "separator"),
            RamFrom = NumberOf(root, "ramFrom", 0),
            RamTo = NumberOf(root, "ramTo", 255),
            RamStep = NumberOf(root, "ramStep", 1),
            MustMake = Is(root, "mustMake"),
            Start = TextOf(root, "start"),
            End = TextOf(root, "end"),
            Store = TextOf(root, "store"),
        };
        if (!AddressSizes.Contains(language.AddressBytes)) throw new AssemblyException("addressBytes must be 1, 2, 4 or 8.");
        if (language.RomSize < 1 || language.RomSize > language.MostRom) throw new AssemblyException($"romSize must be from 1 to {language.MostRom}.");

        if (Find(root, "commands") is { } commands)
        {
            if (commands.ValueKind == JsonValueKind.Object) ReadNumbered(language, commands, NumberOf(root, "valueBits", 4));
            else
                foreach (var item in Items(commands, "commands"))
                    language.Commands.Add(new CommandRule { Write = TextOf(item, "write"), Bits = TextOf(item, "bits"), About = TextOf(item, "about") });
        }
        foreach (var (key, list) in new[] { ("statements", language.Statements), ("math", language.Math) })
            if (Find(root, key) is { } rules)
                foreach (var item in Items(rules, key))
                    list.Add(new Rule
                    {
                        Write = TextOf(item, "write"), Becomes = TextOf(item, "becomes"), About = TextOf(item, "about"),
                        Own = Is(item, "own"), Rank = Find(item, "rank") is null ? null : NumberOf(item, "rank", 0),
                    });
        if (Find(root, "names") is { } sets)
        {
            if (sets.ValueKind != JsonValueKind.Object) throw new AssemblyException("names must be { \"register\": { \"A\": 0 } }.");
            foreach (var set in sets.EnumerateObject())
            {
                if (set.Value.ValueKind != JsonValueKind.Object) throw new AssemblyException($"{set.Name} must list names with their numbers.");
                language.Sets.Add(new NameSet
                {
                    Name = set.Name,
                    Names = [.. set.Value.EnumerateObject().Select(n => (n.Name, Whole(n.Value, n.Name)))],
                });
            }
        }
        if (Find(root, "routines") is { } routines)
            foreach (var item in Items(routines, "routines"))
                language.Routines.Add(new Routine { Name = TextOf(item, "name"), Code = TextOf(item, "code"), About = TextOf(item, "about") });
        return language;
    }

    // The first kind of file there was: every command is one byte, with its number in the top bits and perhaps a value below.
    private static void ReadNumbered(Language language, JsonElement commands, int valueBits)
    {
        if (valueBits is < 0 or > 7) throw new AssemblyException("valueBits must be from 0 to 7.");
        var highest = (1 << (8 - valueBits)) - 1;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in commands.EnumerateObject())
        {
            if (item.Value.ValueKind != JsonValueKind.Object || Find(item.Value, "code") is null) throw new AssemblyException($"{item.Name} has no code.");
            var code = NumberOf(item.Value, "code", 0);
            if (code < 0 || code > highest) throw new AssemblyException($"{item.Name}: code must be from 0 to {highest}.");
            if (!seen.Add(item.Name)) throw new AssemblyException($"{item.Name} is listed twice.");
            var value = Is(item.Value, "value") && valueBits > 0;
            language.Commands.Add(new CommandRule
            {
                Write = value ? item.Name + " {value}" : item.Name,
                Bits = Convert.ToString(code, 2).PadLeft(8 - valueBits, '0') + new string(value ? 'a' : '0', valueBits),
                About = TextOf(item.Value, "about"),
            });
        }
    }

    private static JsonElement? Find(JsonElement item, string name)
    {
        foreach (var property in item.EnumerateObject())
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.Null ? null : property.Value;
        return null;
    }

    private static IEnumerable<JsonElement> Items(JsonElement list, string name)
    {
        if (list.ValueKind != JsonValueKind.Array) throw new AssemblyException($"{name} must be a list.");
        return list.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.Object ? i : throw new AssemblyException($"{name} has something in it that does not belong."));
    }

    // Text of more than one line can be a list of lines.
    private static string TextOf(JsonElement item, string name) => Find(item, name) switch
    {
        null => "",
        { ValueKind: JsonValueKind.String } text => text.GetString()!.ReplaceLineEndings("\n"),
        { ValueKind: JsonValueKind.Array } lines => string.Join('\n', lines.EnumerateArray().Select(l => l.ValueKind == JsonValueKind.String ? l.GetString() : l.ToString())),
        _ => throw new AssemblyException($"{name} must be text."),
    };

    private static int NumberOf(JsonElement item, string name, int otherwise) => Find(item, name) is { } value ? Whole(value, name) : otherwise;

    private static int Whole(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : throw new AssemblyException($"{name} must be a whole number.");

    private static bool Is(JsonElement item, string name) => Find(item, name) is { ValueKind: JsonValueKind.True };

    // ---- writing --------------------------------------------------------------------------

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>One thing to a line, so that the file can be read and changed by hand as well.</summary>
    public string ToJson()
    {
        var json = new StringBuilder("{\n");
        var parts = new List<string>
        {
            $"  \"name\": {Quoted(Name)}", $"  \"romSize\": {RomSize}", $"  \"bits\": {WordBits}",
        };
        if (AddressBytes != 1) parts.Insert(2, $"  \"addressBytes\": {AddressBytes}");
        if (Signed) parts.Add("  \"signed\": true");
        if (LowFirst) parts.Add("  \"lowFirst\": true");
        if (Comment != ";") parts.Add($"  \"comment\": {Quoted(Comment)}");
        if (Separator.Length > 0) parts.Add($"  \"separator\": {Quoted(Separator)}");
        parts.Add($"  \"ramFrom\": {RamFrom}");
        parts.Add($"  \"ramTo\": {RamTo}");
        if (RamStep != 1) parts.Add($"  \"ramStep\": {RamStep}");
        if (MustMake) parts.Add("  \"mustMake\": true");
        if (Start.Length > 0) parts.Add($"  \"start\": {Lines(Start, "  ")}");
        if (End.Length > 0) parts.Add($"  \"end\": {Lines(End, "  ")}");
        if (Store.Length > 0) parts.Add($"  \"store\": {Lines(Store, "  ")}");
        if (Sets.Count > 0)
            parts.Add("  \"names\": {\n" + string.Join(",\n", Sets.Select(s =>
                $"    {Quoted(s.Name)}: {{ {string.Join(", ", s.Names.Select(n => $"{Quoted(n.Name)}: {n.Value}"))} }}")) + "\n  }");
        parts.Add(List("commands", Commands.Select(c =>
            $"    {{ \"write\": {Quoted(c.Write)}, \"bits\": {Quoted(c.Bits)}{About(c.About)} }}")));
        if (Statements.Count > 0) parts.Add(List("statements", Statements.Select(Written)));
        if (Math.Count > 0) parts.Add(List("math", Math.Select(Written)));
        if (Routines.Count > 0)
            parts.Add(List("routines", Routines.Select(r =>
                $"    {{ \"name\": {Quoted(r.Name)}, \"code\": {Lines(r.Code, "    ")}{About(r.About)} }}")));
        return json.AppendJoin(",\n", parts).Append("\n}\n").ToString();

        static string Quoted(string text) => JsonSerializer.Serialize(text, Plain);
        static string About(string text) => text.Length == 0 ? "" : $", \"about\": {Quoted(text)}";
        static string List(string name, IEnumerable<string> items) =>
            items.ToList() is { Count: > 0 } all ? $"  \"{name}\": [\n{string.Join(",\n", all)}\n  ]" : $"  \"{name}\": []";
        static string Lines(string text, string indent)
        {
            var lines = text.Split('\n').Select(Quoted).ToList();
            var short_ = $"[{string.Join(", ", lines)}]";
            return lines.Count == 1 ? lines[0] : short_.Length < 80 ? short_ : $"[\n{string.Join(",\n", lines.Select(l => $"{indent}  {l}"))}\n{indent}]";
        }
        static string Written(Rule r) =>
            $"    {{ \"write\": {Quoted(r.Write)}, \"becomes\": {Lines(r.Becomes, "    ")}{(r.Own ? ", \"own\": true" : "")}{(r.Rank is { } rank ? $", \"rank\": {rank}" : "")}{About(r.About)} }}";
    }

    /// <summary>The language a program is in, by the files beside it: one of the same name, or else cpu.json.</summary>
    public static string? FileFor(string program)
    {
        var path = Path.GetFullPath(program);
        var own = Path.ChangeExtension(path, ".json");
        var shared = Path.Combine(Path.GetDirectoryName(path)!, "cpu.json");
        return File.Exists(own) ? own : File.Exists(shared) ? shared : null;
    }
}
