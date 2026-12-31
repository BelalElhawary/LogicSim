using System.Numerics;
using System.Text.Json;
using LogicSim.Asm;
using Silk.NET.Input;
using SkiaSharp;

namespace LogicSim;

/// <summary>The questions that need a window of the system's own.</summary>
internal interface IQuestions
{
    /// <summary>A file to open, or null. The folder is where to start looking.</summary>
    string? AskOpen(string title, string kind, string? folder);

    /// <summary>Where to save, or null.</summary>
    string? AskSave(string title, string kind, string suggested);

    /// <summary>Yes, no, or null to call it off.</summary>
    bool? AskKeep(string text);

    bool AskSure(string text);
}

/// <summary>
/// The assembler, over the whole window: the program being written, with the bytes it turns into beside it. This
/// part keeps the text and the files and takes the keys; the other part arranges and draws.
/// </summary>
internal sealed partial class AssemblerView : IDisposable
{
    private const int LargestFile = 1_000_000;
    private const string BuiltIn = "Example CPU";

    private sealed record Memory(string? Program, string? Cpu);

    private readonly IQuestions _questions;
    private readonly string _memoryPath;
    private readonly Queue<Action> _later = [];

    private string _saved = "";       // the text as it is on the disk
    private string _newline = "\n";
    private DateTime? _programStamp;  // when the files were last written, as far as is known here
    private DateTime? _cpuStamp;
    private string? _cpuProblem;
    private long _lookAt;             // when to see whether another program changed the files
    private int _checkedRevision = -1;
    private Dictionary<int, List<Line>> _bytesOf = [];
    private Dictionary<int, string> _problemOf = [];
    private string _message = "";
    private long _messageUntil;

    public CodeText Code { get; } = new();
    public string? ProgramPath { get; private set; }

    /// <summary>The configuration in use; null for the one that comes with the assembler.</summary>
    public string? CpuPath { get; private set; }

    public InstructionSet Cpu { get; private set; } = InstructionSet.FromJson(Resource("cpu.json"));
    public Checked Result { get; private set; } = new([], []);
    public string Message => Environment.TickCount64 < _messageUntil ? _message : "";
    public bool Dirty => Code.Text != _saved;
    private string ProgramName => ProgramPath is null ? "New program" : Path.GetFileName(ProgramPath);

    public Func<string?> ReadClipboard { get; set; } = () => null;
    public Action<string> WriteClipboard { get; set; } = _ => { };

    /// <summary>Puts the bytes in the ROM the program is for. Returns what is wrong, or null. Null if there is no such ROM.</summary>
    public Func<byte[], string?>? FillRom { get; set; }

    /// <summary>Back to the circuit is wanted.</summary>
    public Action Leave { get; set; } = () => { };

    /// <summary>Shows a file in whatever the user edits such files with.</summary>
    public Action<string> OpenElsewhere { get; set; } = _ => { };

    /// <summary>The bytes are complete, and the ROM can have them.</summary>
    public bool Ready => _cpuProblem is null && Result.Problems.Count == 0 && Result.Program.Count > 0;

    /// <param name="folder">Where to remember what was open.</param>
    /// <param name="program">What to open; null for what was open last, or else an example.</param>
    /// <param name="cpu">The configuration; null for the cpu.json beside the program.</param>
    public AssemblerView(IQuestions questions, string folder, string? program = null, string? cpu = null)
    {
        _questions = questions;
        _memoryPath = Path.Combine(folder, "assembler.json");
        var last = program is null ? Recall() : null;
        if (last?.Program is { } path && !File.Exists(path)) last = null;
        if (last?.Cpu is { } gone && !File.Exists(gone)) last = last with { Cpu = null };

        Code.Load(Resource("demo.asm"));
        _saved = Code.Text;
        if ((program ?? last?.Program) is { } wanted) Load(wanted);
        if ((cpu ?? last?.Cpu) is { } chosen) UseCpu(chosen);
        StartAtFirstCommand();
    }

    // There the panel at the side has something to show.
    private void StartAtFirstCommand()
    {
        Recheck();
        if (_bytesOf.Keys.Where(n => n > 0).Order().FirstOrDefault() is var number and > 0) Code.MoveTo(Code.EndOf(number - 1), false);
        ShowCaret();
    }

    private static string Resource(string name)
    {
        using var stream = typeof(AssemblerView).Assembly.GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"{name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private void Tell(string message)
    {
        _message = message;
        _messageUntil = Environment.TickCount64 + 6000;
    }

    /// <summary>
    /// To be called between frames. Whatever may open a window of the system's waits for this, since a click is
    /// reported from native code that must not be held up.
    /// </summary>
    public void Update()
    {
        while (_later.TryDequeue(out var action)) action();
        if (Environment.TickCount64 >= _lookAt) LookAtFiles();
        Recheck();
    }

    private void Recheck()
    {
        if (_checkedRevision == Code.Revision) return;
        _checkedRevision = Code.Revision;
        Result = Assembler.Check(Code.Text, Cpu);
        _bytesOf = Result.Program.GroupBy(l => l.Number).ToDictionary(g => g.Key, g => g.ToList());
        _problemOf = Result.Problems.Where(p => p.Number > 0).GroupBy(p => p.Number)
            .ToDictionary(g => g.Key, g => g.First().Message[(g.First().Message.IndexOf(": ", StringComparison.Ordinal) + 2)..]);
    }

    // ---- files ----------------------------------------------------------------------------

    private static bool IsFileProblem(Exception e) =>
        e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException;

    private static string Read(string path)
    {
        if (new FileInfo(path).Length > LargestFile) throw new IOException($"{Path.GetFileName(path)} is too large.");
        return File.ReadAllText(path);
    }

    private static DateTime? StampOf(string? path) =>
        path is not null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;

    private bool Load(string path)
    {
        try
        {
            path = Path.GetFullPath(path);
            var stamp = StampOf(path);
            var text = Read(path);
            if (text.Contains('\0')) throw new IOException($"{Path.GetFileName(path)} is not a program.");
            _newline = text.Contains("\r\n") ? "\r\n" : "\n";
            Code.Load(text);
            (_saved, ProgramPath, _programStamp) = (Code.Text, path, stamp);
            _scroll = Vector2.Zero;
        }
        catch (Exception e) when (IsFileProblem(e))
        {
            Tell($"Cannot open it: {e.Message}");
            return false;
        }
        UseCpuBeside();
        Remember();
        StartAtFirstCommand();
        return true;
    }

    private void UseCpuBeside()
    {
        if (ProgramPath is null) return;
        var beside = Path.Combine(Path.GetDirectoryName(ProgramPath)!, "cpu.json");
        if (File.Exists(beside)) UseCpu(beside);
    }

    private void UseCpu(string path)
    {
        CpuPath = Path.GetFullPath(path);
        ReadCpu();
        Remember();
    }

    // With a mistake in the file, the CPU as it was stays, but nothing is copied until the file is right again.
    private void ReadCpu()
    {
        try
        {
            var stamp = StampOf(CpuPath);
            Cpu = InstructionSet.FromJson(Read(CpuPath!));
            _cpuProblem = null;
            _cpuStamp = stamp;
        }
        catch (Exception e) when (IsFileProblem(e) || e is AssemblyException or JsonException)
        {
            _cpuProblem = $"{Path.GetFileName(CpuPath)}: {e.Message}";
            if (e is AssemblyException or JsonException) _cpuStamp = StampOf(CpuPath); // else it is tried again
        }
        _checkedRevision = -1;
    }

    /// <summary>Takes over what another program wrote, unless that would lose what was typed here.</summary>
    private void LookAtFiles()
    {
        _lookAt = Environment.TickCount64 + 1000;
        if (CpuPath is not null && StampOf(CpuPath) != _cpuStamp) ReadCpu();
        if (ProgramPath is null || Dirty || StampOf(ProgramPath) is not { } stamp || stamp == _programStamp) return;
        try
        {
            var text = Read(ProgramPath);
            var (caret, scroll) = (Code.Caret, _scroll);
            if (text.ReplaceLineEndings("\n") != Code.Text)
            {
                Code.Load(text);
                Code.MoveTo(caret, false);
                _scroll = scroll;
                Tell($"{ProgramName} was changed by another program and read again.");
            }
            (_saved, _programStamp) = (Code.Text, stamp);
        }
        catch (Exception e) when (IsFileProblem(e)) { } // still being written; there is a next time
    }

    /// <summary>False if the user wants to stay with what is there.</summary>
    private bool MayLeave()
    {
        if (!Dirty) return true;
        return _questions.AskKeep($"Save the changes to {ProgramName}?") switch
        {
            true => Save(false),
            false => true,
            null => false,
        };
    }

    /// <summary>Asks what is to happen to unsaved changes when all of LogicSim closes. False if it is to stay open.</summary>
    public bool MayClose() => MayLeave();

    private void New()
    {
        if (!MayLeave()) return;
        Code.Load("");
        (_saved, ProgramPath, _programStamp, _scroll) = ("", null, null, Vector2.Zero);
    }

    private void Open()
    {
        if (_questions.AskOpen("Open a program", "asm", FolderOf(ProgramPath)) is not { } path || !MayLeave()) return;
        Load(path);
    }

    private static string? FolderOf(string? path) => path is null ? null : Path.GetDirectoryName(path);

    private bool Save(bool elsewhere)
    {
        var path = ProgramPath;
        if (path is null || elsewhere)
        {
            path = _questions.AskSave("Save the program", "asm", ProgramPath ?? "program.asm");
            if (path is null) return false;
        }
        else if (StampOf(path) is { } stamp && stamp != _programStamp &&
                 !_questions.AskSure($"{ProgramName} was changed by another program.\n\nSave over those changes?")) return false;
        try
        {
            ProgramFiles.WriteSafely(path, Code.Text.Replace("\n", _newline));
        }
        catch (Exception e) when (IsFileProblem(e))
        {
            Tell($"Not saved: {e.Message}");
            return false;
        }
        var moved = path != ProgramPath;
        (_saved, ProgramPath, _programStamp) = (Code.Text, path, StampOf(path));
        if (moved && CpuPath is null) UseCpuBeside();
        Remember();
        Tell($"Saved {ProgramName}.");
        return true;
    }

    private void ChooseCpu()
    {
        if (_questions.AskOpen("Choose the CPU", "json", FolderOf(CpuPath ?? ProgramPath)) is { } path) UseCpu(path);
    }

    private void EditCpu()
    {
        if (CpuPath is null) // the built-in one cannot be changed, but a copy can
        {
            var suggested = Path.Combine(FolderOf(ProgramPath) ?? "", "cpu.json");
            if (_questions.AskSave("Save a copy of the example CPU to change", "json", suggested) is not { } path) return;
            try { ProgramFiles.WriteSafely(path, Resource("cpu.json")); }
            catch (Exception e) when (IsFileProblem(e))
            {
                Tell($"Not saved: {e.Message}");
                return;
            }
            UseCpu(path);
        }
        OpenElsewhere(CpuPath!);
        Tell("Save the file there, and the change shows up here.");
    }

    private void PutInRom()
    {
        Recheck();
        if (!Ready) GoToProblem();
        else if (FillRom is null) Tell("Which ROM? Go back, select one, and open the assembler from there.");
        else if (FillRom([.. Result.Program.Select(l => l.Byte)]) is { } problem) Tell(problem);
        else Leave(); // to see it run
    }

    private void CopyBytes()
    {
        Recheck();
        if (!Ready)
        {
            GoToProblem();
            return;
        }
        WriteClipboard(Assembler.ToHex(Result.Program));
        Tell($"Copied {Count(Result.Program.Count)}, for Paste hex in a ROM.");
    }

    private void Export()
    {
        Recheck();
        if (!Ready)
        {
            GoToProblem();
            return;
        }
        if (ProgramPath is null && !Save(false)) return;
        try
        {
            var (hex, binary) = ProgramFiles.Write(ProgramPath!, Result.Program);
            Tell($"Wrote {Path.GetFileName(hex)} and {Path.GetFileName(binary)} beside the program.");
        }
        catch (Exception e) when (IsFileProblem(e)) { Tell($"Not written: {e.Message}"); }
    }

    private static string Count(int bytes) => bytes == 1 ? "1 byte" : $"{bytes} bytes";

    /// <summary>A program or a configuration that was dropped on the window.</summary>
    public void DropFile(string path) => _later.Enqueue(() =>
    {
        if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)) UseCpu(path);
        else if (MayLeave()) Load(path);
    });

    private Memory? Recall()
    {
        try { return JsonSerializer.Deserialize<Memory>(File.ReadAllText(_memoryPath)); }
        catch (Exception e) when (IsFileProblem(e) || e is JsonException) { return null; }
    }

    private void Remember()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_memoryPath)!);
            File.WriteAllText(_memoryPath, JsonSerializer.Serialize(new Memory(ProgramPath, CpuPath)));
        }
        catch (Exception e) when (IsFileProblem(e)) { } // only a convenience
    }

    /// <summary>After a crash: puts what was not saved yet beside what is remembered. Returns where, or null.</summary>
    public string? Rescue()
    {
        if (!Dirty) return null;
        var path = Path.Combine(Path.GetDirectoryName(_memoryPath)!, $"rescued {DateTime.Now:yyyy-MM-dd HHmmss}.asm");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Code.Text);
        return path;
    }

    // ---- keys -----------------------------------------------------------------------------

    public void TextInput(char character)
    {
        Code.Type(character);
        ShowCaret();
    }

    public void KeyDown(Key key, bool control, bool shift)
    {
        if (control)
            switch (key)
            {
                case Key.N: _later.Enqueue(New); return;
                case Key.O: _later.Enqueue(Open); return;
                case Key.S: _later.Enqueue(() => Save(shift)); return;
                case Key.E: _later.Enqueue(Export); return;
                case Key.Z when !shift: Code.Undo(); break;
                case Key.Z or Key.Y: Code.Redo(); break;
                case Key.A: Code.Select(0, Code.Text.Length); return; // and the view stays where it is
                case Key.C when shift: CopyBytes(); return;
                case Key.C: Copy(); return;
                case Key.X:
                    Copy();
                    if (Code.HasSelection) Code.Insert("");
                    break;
                case Key.V: Code.Insert(ReadClipboard() ?? ""); break;
                case Key.Slash: Code.ToggleComment(); break;
                case Key.Equal or Key.KeypadAdd: Zoom(1); return;
                case Key.Minus or Key.KeypadSubtract: Zoom(-1); return;
                case Key.Left or Key.Right: Code.MoveTo(Code.NextWord(Code.Caret, key == Key.Right), shift); break;
                case Key.Home: Code.MoveTo(0, shift); break;
                case Key.End: Code.MoveTo(Code.Text.Length, shift); break;
                case Key.Up or Key.Down:
                    Scroll(key == Key.Up ? 0.34f : -0.34f, false);
                    return;
                case Key.Backspace or Key.Delete: Code.Erase(key == Key.Delete, true); break;
                default: return;
            }
        else
            switch (key)
            {
                case Key.F5: _later.Enqueue(PutInRom); return;
                case Key.Escape or Key.F4: _later.Enqueue(Leave); return;
                case Key.F8: GoToProblem(); return;
                case Key.Left: Code.MoveTo(Code.HasSelection && !shift ? Code.Start : Code.Caret - 1, shift); break;
                case Key.Right: Code.MoveTo(Code.HasSelection && !shift ? Code.End : Code.Caret + 1, shift); break;
                case Key.Up: MoveLines(-1, shift); return;
                case Key.Down: MoveLines(1, shift); return;
                case Key.PageUp: MoveLines(-LinesInView, shift); return;
                case Key.PageDown: MoveLines(LinesInView, shift); return;
                case Key.Home: Code.MoveTo(HomeOf(Code.CaretLine), shift); break;
                case Key.End: Code.MoveTo(Code.EndOf(Code.CaretLine), shift); break;
                case Key.Backspace or Key.Delete: Code.Erase(key == Key.Delete, false); break;
                case Key.Enter or Key.KeypadEnter: Code.Break(); break;
                case Key.Tab: Code.Tab(shift); break;
                default: return;
            }
        ShowCaret();
    }

    // The first letter of the line, or its very start if the caret is there already.
    private int HomeOf(int line)
    {
        var text = Code.Line(line);
        var first = Code.StartOf(line) + text.Length - text.TrimStart().Length;
        return Code.Caret == first ? Code.StartOf(line) : first;
    }

    private int? _column; // where the caret wants to be while it goes up and down past shorter lines

    private void MoveLines(int lines, bool selecting)
    {
        var column = _column ?? Code.ColumnOf(Code.Caret);
        var line = Code.CaretLine + lines;
        if (line < 0) Code.MoveTo(0, selecting);
        else if (line >= Code.LineCount) Code.MoveTo(Code.Text.Length, selecting);
        else Code.MoveTo(Code.PositionAt(line, column), selecting);
        ShowCaret();
        _column = column;
    }

    private void Copy()
    {
        if (Code.HasSelection) WriteClipboard(Code.Selected.Replace("\n", Environment.NewLine));
    }

    /// <summary>To the next problem after the caret, or the first one.</summary>
    private void GoToProblem()
    {
        var lines = _problemOf.Keys.Order().ToList();
        if (lines.Count == 0) return;
        var next = lines.Find(n => n - 1 > Code.CaretLine);
        GoToLine((next == 0 ? lines[0] : next) - 1);
    }

    private void GoToLine(int line)
    {
        var text = Code.Line(line);
        Code.Select(Code.StartOf(line) + text.Length - text.TrimStart().Length, Code.StartOf(line) + text.Split(';')[0].TrimEnd().Length);
        ShowCaret();
    }

    /// <summary>Puts a command from the list on a line of its own below the caret, or on this one if it is empty.</summary>
    private void Write(string command)
    {
        var line = Code.CaretLine;
        var free = Code.Line(line).Trim().Length == 0;
        if (free) Code.Select(Code.StartOf(line), Code.EndOf(line));
        else Code.MoveTo(Code.EndOf(line), false);
        Code.Insert((free ? "" : "\n") + new string(' ', CodeText.TabWidth) + command + (Cpu.Commands[command].Value ? " " : ""));
        ShowCaret();
    }
}
