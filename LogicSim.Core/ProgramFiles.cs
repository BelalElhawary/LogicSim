using System.Text;

namespace LogicSim.Asm;

/// <summary>What is written for a program: text for "Paste hex", and the bytes as they are.</summary>
public static class ProgramFiles
{
    public static (string Hex, string Binary) Write(string path, IReadOnlyList<Line> program, int addressBytes = 1)
    {
        var (hex, binary) = (Path.ChangeExtension(path, ".hex"), Path.ChangeExtension(path, ".bin"));
        File.WriteAllText(hex, Assembler.ToHex(program, addressBytes) + "\n");
        File.WriteAllBytes(binary, [.. program.Select(l => l.Byte)]);
        return (hex, binary);
    }

    /// <summary>Written beside the old file first, so that nothing is lost if it goes wrong halfway.</summary>
    public static void WriteSafely(string path, string text)
    {
        var fresh = path + ".new";
        File.WriteAllText(fresh, text, new UTF8Encoding(false));
        File.Move(fresh, path, overwrite: true);
    }
}
