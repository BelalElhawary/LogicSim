using System.Text.Json;
using LogicSim.Asm;

// The assembler without its window, which is a part of LogicSim.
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
    // Without --config, the language is in the .json of the same name, or else in the cpu.json next to the program.
    config ??= Language.FileFor(path) ?? throw new IOException("There is no cpu.json beside the program. Give one with --config.");
    var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
    var language = Language.FromJson(File.ReadAllText(config));
    var program = Assembler.Assemble(File.ReadAllText(path), new Dialect(language),
        name => File.ReadAllText(Path.Combine(folder, name)));

    foreach (var (address, lines) in program.Chunk(language.AddressBytes).Index())
        Console.WriteLine($"{address:X2}:  {string.Concat(lines.Select(l => $"{l.Byte:X2}")).PadRight(2 * language.AddressBytes)}   {lines[0].Source}");
    var (hex, binary) = ProgramFiles.Write(path, program, language.AddressBytes);
    Console.WriteLine($"\n{program.Count} bytes written to {hex} and {binary}");
    return 0;
}
catch (Exception e) when (e is AssemblyException or JsonException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
