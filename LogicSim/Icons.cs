using System.Numerics;
using SkiaSharp;

namespace LogicSim;

// Which icon goes with which button.
public sealed partial class Editor
{
    private const float IconSize = LineIcons.Size;

    /// <summary>The icon of a button, told from its id without the part saying where it is shown.</summary>
    private string? IconFor(string id) => id[(id.IndexOf('.') + 1)..] switch
    {
        "projects" or "files" => "folder",
        "save" or "chip.save" => "disk",
        "undo" => "undo",
        "redo" => "redo",
        "view" or "fit" => "fit",
        "memory" or "peek" => "memory",
        "before" => "before",
        "after" => "after",
        "assembler" or "rom.write" => "code",
        "close" => "cross",
        "pause" => _runner.Paused ? "play" : "pause",
        "step" => "step",
        "mute" => SoundOff ? "muted" : "sound",
        "chip" => "chip",
        "cancel" or "chip.cancel" or "unbend" or "clear" => "cross",
        "find" => "search",
        "note" => "note",
        "help" => "help",
        "hints" => "hint",
        "values" => "eye",
        "open" when id.StartsWith("status") => "ring",
        "align.row" => "row",
        "align.column" => "column",
        "spread.across" => "across",
        "spread.down" => "down",
        "ok" => "check",
        "delete" or "deletechip" => "trash",
        "duplicate" => "duplicate",
        "copy" => "copy",
        "paste" => "paste",
        "rename" or "renameall" or "constant" or "renamechip" or "edit" or "note.edit" => "pencil",
        "straighten" or "bend" => "line",
        "grid" => "grid",
        "snap" => "snap",
        "ortho" => "ortho",
        _ => null,
    };

    private void DrawGlyph(SKCanvas canvas, string icon, Vector2 center, SKColor color) =>
        LineIcons.Draw(canvas, icon, center, color, _bold);
}
