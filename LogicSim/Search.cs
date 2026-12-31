using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

// Finding a part by typing some of its name, in a box above the list.
public sealed partial class Editor
{
    private const float SearchHeight = 32;

    private readonly TextField _search = new();
    private bool _searching; // the box has the keyboard

    private static readonly string[] Groups = ["@controls", "@gates", "@decoders", "@memory", "@math", "@lcds"];

    // The built-in chips as they are grouped in the list.
    private static readonly string[] DecodingParts = 
        [.. Project.DecoderNames, .. Project.EnabledDecoderNames, .. Project.EncoderNames, Project.MuxName, .. Project.WideMuxNames];
    private static readonly string[] MemoryParts = [Project.RegisterName, Project.CounterName, Project.RomName, Project.RamName];
    private static readonly string[] MathParts = [.. Project.MathNames, Project.ShifterName];

    private static bool IsGroup(string item) => Groups.Contains(item);

    // Other words a part may be looked for by.
    private static readonly Dictionary<string, string> AlsoCalled = new()
    {
        ["IN"] = "pin switch toggle", ["OUT"] = "pin result", ["SPLIT"] = "bus splitter bits", ["MERGE"] = "bus join bits",
        ["@led"] = "light lamp bulb", ["@segments"] = "digit display seven", ["@number"] = "digit display hex decimal",
        ["@matrix"] = "display dots", ["@screen"] = "display pixels", ["@lcd"] = "display screen", ["@textlcd"] = "display screen",
        ["@rgblcd"] = "display screen color", ["@buzzer"] = "sound speaker beep", ["@pad"] = "controller joystick arrows",
        ["@keyboard"] = "keys typing", ["@switch"] = "toggle lever", ["@button"] = "press", ["@numberpad"] = "keypad digits",
        ["@note"] = "text comment", ["gate:NOT"] = "inverter", ["MUX"] = "multiplexer selector choose",
        ["ADD"] = "adder sum plus", ["SUBTRACT"] = "minus difference", ["MULTIPLY"] = "times product",
        ["DIVIDE"] = "quotient remainder", ["COMPARE"] = "equal less greater", [Project.RomName] = "memory program",
        [Project.RamName] = "memory store", ["@constant"] = "number fixed value one zero high low",
        ["@label"] = "name net tunnel named connection wireless", [Project.RegisterName] = "memory flip-flop latch store accumulator",
        [Project.CounterName] = "program pc count up", [Project.ShifterName] = "shift left right rotate",
        [Project.WideMuxNames[0]] = "multiplexer selector choose", [Project.WideMuxNames[1]] = "multiplexer selector choose",
        [Project.EnabledDecoderNames[0]] = "demux demultiplexer", [Project.EnabledDecoderNames[1]] = "demux demultiplexer",
        [Project.EnabledDecoderNames[2]] = "demux demultiplexer",
        [Project.EncoderNames[0]] = "priority keypad", [Project.EncoderNames[1]] = "priority keypad",
    };

    private static string NameOf(string item) => item switch
    {
        "IN" => "Input",
        "OUT" => "Output",
        "SPLIT" => "Split",
        "MERGE" => "Merge",
        _ => DeviceItems.FirstOrDefault(d => d.Item == item).Name ?? Project.TitleOf(item),
    };

    private IEnumerable<string> AllItems() =>
    [
        .. Project.Chips.Select(c => c.Name), "IN", "OUT", "SPLIT", "MERGE", Chip.Nand.Name, .. Project.GateNames,
        .. DecodingParts, .. MemoryParts, .. MathParts, .. DeviceItems.Select(d => d.Item),
    ];

    /// <summary>The parts that fit what was typed, the most likely first.</summary>
    private string[] Found()
    {
        var wanted = _search.Text.Trim();
        const StringComparison any = StringComparison.OrdinalIgnoreCase;
        return AllItems().Distinct()
            .Select(item => (Item: item, Rank: NameOf(item) is var name && name.Equals(wanted, any) ? 0
                : name.StartsWith(wanted, any) ? 1
                : name.Contains(wanted, any) ? 2
                : AlsoCalled.TryGetValue(item, out var words) && words.Split(' ').Any(w => w.StartsWith(wanted, any)) ? 3 : -1))
            .Where(f => f.Rank >= 0).OrderBy(f => f.Rank).Select(f => f.Item).ToArray();
    }

    private static SKRect SearchRect() => SKRect.Create(8, ToolbarHeight + 24 + 4, PaletteWidth - 16, SearchHeight - 6);

    private void Find()
    {
        DropWire();
        _placing = null;
        _searching = true;
        _search.SelectAll();
        _listScroll = 0;
    }

    private void EndSearch()
    {
        _searching = false;
        _search.Text = "";
        _listScroll = 0;
    }

    private void SearchKey(EditorKey key)
    {
        if (key == EditorKey.Escape) EndSearch();
        else if (key is EditorKey.Enter or EditorKey.SaveChip)
        {
            if (_search.Text.Trim().Length == 0) EndSearch();
            else if (Found().FirstOrDefault(CanPlace) is { } item)
            {
                EndSearch();
                PickFromList(item);
            }
        }
        else
        {
            EditText(_search, key);
            _listScroll = 0;
        }
    }

    private void DrawSearch(SKCanvas canvas)
    {
        var rect = SearchRect();
        DrawField(canvas, _search, rect, "Find a part", _searching ? Accent : Edge, _searching);
        if (_search.Text.Length == 0 && !_searching)
        {
            DrawGlyph(canvas, "search", new Vector2(rect.Left + 14, rect.MidY), Muted);
            DrawKeys(canvas, "Ctrl+F", new Vector2(rect.Right - 6 - KeysWidth("Ctrl+F"), rect.MidY));
        }
    }
}
