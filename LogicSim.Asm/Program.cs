using System.Text.Json;
using LogicSim.Asm;

// dotnet run --project LogicSim.Asm -- programs/demo.asm [--config programs/cpu.json]
var config = (string?)null;
var path = (string?)null;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--config" && i + 1 < args.Length) config = args[++i];
    else path = args[i];
}
if (path is null)
{
    Console.Error.WriteLine("Usage: LogicSim.Asm <program.asm> [--config <cpu.json>]");
    return 1;
}

try
{
    // Without --config, the cpu.json next to the program is used.
    config ??= Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "cpu.json");
    var program = Assembler.Assemble(File.ReadAllText(path), InstructionSet.FromJson(File.ReadAllText(config)));

    foreach (var line in program) Console.WriteLine($"{line.Address:X2}:  {line.Byte:X2}   {line.Source}");
    var hex = Path.ChangeExtension(path, ".hex");
    var binary = Path.ChangeExtension(path, ".bin");
    File.WriteAllText(hex, Assembler.ToHex(program) + "\n");
    File.WriteAllBytes(binary, [.. program.Select(l => l.Byte)]);
    Console.WriteLine($"\n{program.Count} bytes written to {hex} and {binary}");
    return 0;
}
catch (Exception e) when (e is AssemblyException or JsonException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
