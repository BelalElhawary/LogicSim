using LogicSim.Core;

namespace LogicSim;

// Filling a ROM: hex from the clipboard, or a binary file dropped on the window.
public sealed partial class Editor
{
    private Node? SelectedRom =>
        _view is null && _dialog is null && _selected.Count == 1 &&
        Canvas.Find(_selected.First()) is { Kind: NodeKind.Chip, Type: Project.RomName } rom ? rom : null;

    /// <summary>The assembler is wanted. Whoever owns the editor shows it.</summary>
    public event Action? AssemblerRequested;

    private void OpenAssembler()
    {
        ReleaseControls();
        _placing = null;
        DropWire();
        AssemblerRequested?.Invoke();
    }

    /// <summary>The ROM a program is for: the selected one, or the only one there is.</summary>
    public int? RomToFill => _view is not null || ShowingProjects ? null
        : (SelectedRom ?? (Canvas.Nodes.Where(n => n is { Kind: NodeKind.Chip, Type: Project.RomName }).Take(2).ToList() is [var only] ? only : null))?.Id;

    /// <summary>Puts a program in a ROM. Returns what is wrong, or null.</summary>
    public string? LoadRom(int id, byte[] bytes)
    {
        if (Canvas.Find(id) is not { Kind: NodeKind.Chip, Type: Project.RomName } rom) return "That ROM is no longer there.";
        if (bytes.Length > Rom.Size) return $"The program is {bytes.Length} bytes, and a ROM holds {Rom.Size}.";
        ClearSelection();
        _selected.Add(id);
        Fill(rom, bytes);
        Commit();
        _message = $"Loaded {bytes.Length} bytes into the ROM.";
        return null;
    }

    private static byte[] BytesOf(Node rom) => Convert.FromHexString(rom.Data ?? "");

    private void Fill(Node rom, byte[] bytes)
    {
        rom.Data = bytes.Length == 0 ? null : Convert.ToHexString(bytes);
        Changed();
    }

    private void PasteRom(Node rom)
    {
        if (Rom.Parse(ReadClipboard?.Invoke() ?? "", out var problem) is not { } bytes)
        {
            _message = problem;
            return;
        }
        Fill(rom, bytes);
        _message = $"Loaded {bytes.Length} bytes into the ROM.";
    }

    private void CopyRom(Node rom)
    {
        WriteClipboard?.Invoke(string.Join('\n', BytesOf(rom).Chunk(8).Select(row => string.Join(' ', row.Select(b => $"{b:X2}")))));
        _message = "Copied the ROM's bytes.";
    }

    /// <summary>Loads a binary file, byte for byte, into the selected ROM.</summary>
    public void DropFile(string path)
    {
        if (ShowingProjects)
        {
            if (_dialog is null) ImportProject(path);
            return;
        }
        if (SelectedRom is not { } rom)
        {
            _message = "Select a ROM first, then drop the file.";
            return;
        }
        try
        {
            var length = new FileInfo(path).Length;
            if (length > Rom.Size) _message = $"That file is {length} bytes, and a ROM holds {Rom.Size}.";
            else
            {
                Fill(rom, File.ReadAllBytes(path));
                _message = $"Loaded {length} bytes into the ROM.";
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _message = "That file could not be read.";
        }
        Commit();
    }

    // The first bytes, as they are listed in the properties panel.
    private static string[] RomNotes(Node rom)
    {
        var bytes = BytesOf(rom);
        return
        [
            "Write a program, paste hex,", "or drop a .bin file on the", "window while this is selected.",
            bytes.Length == 0 ? "It is empty." : $"{bytes.Length} bytes:",
            .. bytes.Take(48).Chunk(6).Select((row, i) => $"{i * 6:X2}:  {string.Join(' ', row.Select(b => $"{b:X2}"))}"),
        ];
    }
}
