using LogicSim.Core;

namespace LogicSim;

// Filling a ROM: hex from the clipboard, or a binary file dropped on the window.
public sealed partial class Editor
{
    private Node? SelectedRom =>
        _dialog is null && _selected.Count == 1 &&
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
    public int? RomToFill => ShowingProjects ? null
        : (SelectedRom ?? (Canvas.Nodes.Where(n => n is { Kind: NodeKind.Chip, Type: Project.RomName }).Take(2).ToList() is [var only] ? only : null))?.Id;

    /// <summary>Puts a program in a ROM. Returns what is wrong, or null.</summary>
    /// <param name="addressBytes">How many bytes the language it was written in counts as one address.</param>
    public string? LoadRom(int id, byte[] bytes, int addressBytes = 1)
    {
        if (Canvas.Find(id) is not { Kind: NodeKind.Chip, Type: Project.RomName } rom) return "That ROM is no longer there.";
        if (bytes.Length > Project.BytesIn(rom)) return $"The program is {bytes.Length:N0} bytes, and this ROM holds {Project.BytesIn(rom):N0}.";
        ClearSelection();
        _selected.Add(id);
        Fill(rom, bytes);
        Commit();
        var each = Project.SizeOfMemory(rom).Width / 8;
        _message = $"Loaded {bytes.Length:N0} bytes into the ROM." + (each == addressBytes ? ""
            : $" It has {each} at each address, but the language counts {addressBytes}. If jumps go wrong, change one of them.");
        return null;
    }

    private static byte[] BytesOf(Node rom, int most = int.MaxValue) =>
        rom.Data is { } hex ? Convert.FromHexString(hex.AsSpan(0, (int)Math.Min(hex.Length, 2L * most))) : [];

    private void Fill(Node rom, byte[] bytes)
    {
        rom.Data = bytes.Length == 0 ? null : Convert.ToHexString(bytes);
        Changed();
    }

    private void PasteRom(Node rom)
    {
        if (Rom.Parse(ReadClipboard?.Invoke() ?? "", out var problem, Project.BytesIn(rom)) is not { } bytes)
        {
            _message = problem;
            return;
        }
        Fill(rom, bytes);
        _message = $"Loaded {bytes.Length} bytes into the ROM.";
    }

    private void CopyRom(Node rom)
    {
        WriteClipboard?.Invoke(string.Join('\n', BytesOf(rom).Chunk(8).Select(row =>
            string.Join(' ', row.Chunk(Project.SizeOfMemory(rom).Width / 8).Select(Convert.ToHexString)))));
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
            if (length > Project.BytesIn(rom)) _message = $"That file is {length:N0} bytes, and this ROM holds {Project.BytesIn(rom):N0}.";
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
    private string[] RomNotes(Node rom)
    {
        var length = (rom.Data?.Length ?? 0) / 2;
        var (address, width) = Project.SizeOfMemory(rom);
        var (each, across) = (width / 8, width switch { 8 => 6, 16 => 4, 32 => 2, _ => 1 });
        return
        [
            "Write a program, paste hex,", "or drop a .bin file on the", "window while this is selected.",
            .. each == 1 ? [] : Lines($"Each address holds {each} bytes, the highest first."),
            length == 0 ? "It is empty." : $"{length:N0} of {Project.BytesIn(rom):N0} bytes:",
            .. BytesOf(rom, 8 * across * each).Chunk(each).Chunk(across).Select((row, i) =>
                $"{(i * across).ToString($"X{address / 4}")}:  {string.Join(' ', row.Select(Convert.ToHexString))}"),
        ];
    }
}
