using System.Diagnostics;
using System.Globalization;
using LogicSim;

if (args.Contains("--bench"))
{
    Benchmark.Run();
    return;
}

// --screenshot <file.png> draws a few frames, saves what is on screen and exits.
// --projects starts on the projects screen; --data <folder> keeps the projects somewhere else.
// --scale 1.5 draws everything that much larger, instead of what the display is set to.
// --assembler starts in the assembler, and so does a path to an .asm file, with that program.
// --language starts in the language builder.
// A path to a project file opens just that file.
string? screenshot = null;
string? path = null;
string? program = null;
var assembler = false;
var build = false;
var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LogicSim");
var browse = false;
float? scale = null;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--screenshot" && i + 1 < args.Length) screenshot = args[++i];
    else if (args[i] == "--data" && i + 1 < args.Length) data = args[++i];
    else if (args[i] == "--scale" && i + 1 < args.Length &&
             float.TryParse(args[i + 1], CultureInfo.InvariantCulture, out var wanted)) (scale, i) = (wanted, i + 1);
    else if (args[i] == "--projects") browse = true;
    else if (args[i] == "--assembler") assembler = true;
    else if (args[i] == "--language") (assembler, build) = (true, true);
    else if (EditorWindow.IsProgram(args[i])) (program, assembler) = (args[i], true);
    else path = args[i];
}

EditorWindow? window = null;
var failed = 0;
AppDomain.CurrentDomain.UnhandledException += (_, e) => Fail(e.ExceptionObject); // on another thread
try
{
    window = new EditorWindow(path is null ? new ProjectShelf(data) : null, path, screenshot, browse, scale,
        data, assembler, program, build);
    window.Run();
}
catch (Exception e)
{
    Fail(e);
}

// There is no console to read what went wrong in, so it goes to a file, and the work that was not saved to another.
void Fail(object problem)
{
    if (Interlocked.Exchange(ref failed, 1) != 0) Thread.Sleep(Timeout.Infinite); // the first one is being told, and ends it all
    var text = "LogicSim ran into a problem and has to close.";
    try
    {
        if (window?.Rescue() is { } rescued) text += $"\n\nWhat was not saved yet is in the project \"{rescued}\".";
        if (window?.RescueProgram() is { } kept) text += $"\n\nThe program in the assembler is in {kept}.";
    }
    catch (Exception e) { text += $"\n\nThe latest changes could not be saved: {e.Message}"; }
    try
    {
        Directory.CreateDirectory(data);
        var log = Path.Combine(data, "crash.log");
        File.AppendAllText(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{problem}\n\n");
        text += $"\n\nDetails are in {log}.";
    }
    catch (Exception) { text += $"\n\n{problem}"; }
    MessageBox.Tell(text);
    // Not an ordinary exit: the graphics driver and the sound are still running, and winding them down could fail again.
    Process.GetCurrentProcess().Kill();
}
