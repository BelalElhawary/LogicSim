using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LogicSim.Asm;

// LogicSim.Asm                                          opens the window, with what was open last
// LogicSim.Asm --edit programs/demo.asm                 opens the window with that program
// LogicSim.Asm programs/demo.asm [--config cpu.json]    writes a .hex and a .bin, without a window
// For the window there are also --screenshot <file.png>, which draws a few frames, saves what is on screen and exits;
// --data <folder>, to remember what was open somewhere else; and --scale 1.5, to draw everything that much larger.
internal static partial class Program
{
    [STAThread] // the system's file dialogs need it
    private static int Main(string[] args)
    {
        string? path = null, config = null, screenshot = null;
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LogicSim");
        float? scale = null;
        var window = args.Length == 0;
        for (var i = 0; i < args.Length; i++)
        {
            var next = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--config" when next is not null: (config, i) = (next, i + 1); break;
                case "--screenshot" when next is not null: (screenshot, window, i) = (next, true, i + 1); break;
                case "--data" when next is not null: (data, window, i) = (next, true, i + 1); break;
                case "--scale" when float.TryParse(next, CultureInfo.InvariantCulture, out var wanted): (scale, window, i) = (wanted, true, i + 1); break;
                case "--edit": window = true; break;
                case var option when option.StartsWith("--"):
                    Console.Error.WriteLine($"Unknown option {option}.\nUsage: LogicSim.Asm [--edit] [<program.asm>] [--config <cpu.json>]");
                    return 1;
                default: path = args[i]; break;
            }
        }
        if (window || path is null) return Show(path, config, data, screenshot, scale);

        try
        {
            // Without --config, the cpu.json next to the program is used.
            config ??= Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "cpu.json");
            var program = Assembler.Assemble(File.ReadAllText(path), InstructionSet.FromJson(File.ReadAllText(config)));

            foreach (var line in program) Console.WriteLine($"{line.Address:X2}:  {line.Byte:X2}   {line.Source}");
            var (hex, binary) = ProgramFiles.Write(path, program);
            Console.WriteLine($"\n{program.Count} bytes written to {hex} and {binary}");
            return 0;
        }
        catch (Exception e) when (e is AssemblyException or JsonException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static int Show(string? path, string? config, string data, string? screenshot, float? scale)
    {
        HideOwnConsole();
        var questions = new SystemQuestions();
        AssemblerView? view = null;
        try
        {
            view = new AssemblerView(questions, data, path, config);
            new AssemblerWindow(view, questions, screenshot, scale).Run();
            return 0;
        }
        catch (Exception e)
        {
            var text = "The assembler ran into a problem and has to close.";
            try
            {
                if (view?.Rescue() is { } rescued) text += $"\n\nWhat was not saved yet is in {rescued}.";
                Directory.CreateDirectory(data);
                var log = Path.Combine(data, "crash.log");
                File.AppendAllText(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} assembler\n{e}\n\n");
                text += $"\n\nDetails are in {log}.";
            }
            catch (Exception) { text += $"\n\n{e}"; }
            if (screenshot is not null) Console.Error.WriteLine($"{text}\n{e}"); // nobody is there to press OK
            else questions.Tell(text);
            // Not an ordinary exit: the graphics driver is still running, and winding it down could fail again.
            Process.GetCurrentProcess().Kill();
            return 1;
        }
    }

    [LibraryImport("kernel32.dll")]
    private static unsafe partial uint GetConsoleProcessList(uint* processes, uint room);

    [LibraryImport("kernel32.dll")]
    private static partial int FreeConsole();

    // Started from the desktop, a console program may get a console that is of no use to a window. One it
    // shares with a command prompt is left alone. The manifest does the same on new enough versions of Windows.
    private static unsafe void HideOwnConsole()
    {
        if (!OperatingSystem.IsWindows()) return;
        var processes = stackalloc uint[2];
        if (GetConsoleProcessList(processes, 2) == 1) FreeConsole();
    }
}
