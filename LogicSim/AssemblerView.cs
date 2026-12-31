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
internal sealed partial class AssemblerView
{
    private const int LargestFile = 1_000_000;

    /// <summary>The languages that come with LogicSim, each with a program to show it.</summary>
    internal static readonly (string Name, string Title, string About)[] Examples =
    [
        ("cpu", "Example CPU", "Commands of one byte, with a few statements on top"),
        ("tiny", "Tiny", "A complete language: if, while, for, functions, lists and all of arithmetic"),
        ("registers", "Four registers", "Commands of one or two bytes, with registers A to D"),
        ("", "Empty", "Only a name. Everything else is yours to make"),
    ];

    private sealed record Memory(string? Program, string? Cpu, string? Example = null);

    private readonly IQuestions _questions;
    private readonly string _memoryPath;
    private readonly Queue<Action> _later = [];

    private string _saved = "";       // the text as it is on the disk
    private string _newline = "\n";
    private DateTime? _programStamp;  // when the files were last written, as far as is known here
    private DateTime? _languageStamp;
    private string? _languageProblem;
    private string _savedLanguage = "";
    private bool _hasNotes;           // the language's file has comments in it, which are not kept
    private string? _example = "cpu"; // the example in use, as long as it is one
    private long _lookAt;             // when to see whether another program changed the files
    private int _checkedRevision = -1;
    private Dictionary<int, List<Line>> _bytesOf = [];
    private Dictionary<int, List<Step>> _stepsOf = [];
    private Dictionary<int, string> _problemOf = [];
    private string _message = "";
    private long _messageUntil;

    public CodeText Code { get; } = new();
    public string? ProgramPath { get; private set; }

    /// <summary>The file of the language; null for one that has none yet, or is an example.</summary>
    public string? LanguagePath { get; private set; }

    /// <summary>The language programs are written in, as it is now in the builder.</summary>
    public Dialect Dialect { get; private set; } = null!;
    public Language Language => Dialect.Language;
    public bool LanguageDirty { get; private set; }
    public string LanguageName => Language.Name.Trim().Length > 0 ? Language.Name : LanguagePath is null ? "New language" : Path.GetFileName(LanguagePath);

    /// <summary>The language builder, while it is open. It is given all that is pressed and draws the whole window.</summary>
    public LanguageView? Builder { get; private set; }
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

    /// <summary>The bytes are complete, and the ROM can have them.</summary>
    public bool Ready => _languageProblem is null && Result.Problems.Count == 0 && Result.Program.Count > 0;

    /// <param name="folder">Where to remember what was open.</param>
    /// <param name="program">What to open; null for what was open last, or else an example.</param>
    /// <param name="cpu">The file of the language; null for the one beside the program.</param>
    public AssemblerView(IQuestions questions, string folder, string? program = null, string? cpu = null)
    {
        _questions = questions;
        _memoryPath = Path.Combine(folder, "assembler.json");
        var last = program is null ? Recall() : null;
        if (last?.Program is { } path && !File.Exists(path)) last = null;
        if (last?.Cpu is { } gone && !File.Exists(gone)) last = last with { Cpu = null };

        UseExample(last is { Cpu: null, Example: { } example } && Examples.Any(e => e.Name == example) ? example : "cpu");
        Code.Load(ExampleProgram(_example!));
        _saved = Code.Text;
        if ((program ?? last?.Program) is { } wanted) Load(wanted);
        if ((cpu ?? last?.Cpu) is { } chosen) UseLanguage(chosen);
        StartAtFirstCommand();
    }

    // There the panel at the side has something to show.
    private void StartAtFirstCommand()
    {
        Recheck();
        if (_bytesOf.Keys.Where(n => n > 0).Order().FirstOrDefault() is var number and > 0) Code.MoveTo(Code.EndOf(number - 1), false);
        ShowCaret();
    }

    internal static string Resource(string name)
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
        Builder?.Update();
        if (Environment.TickCount64 >= _lookAt) LookAtFiles();
        Recheck();
    }

    private void Recheck()
    {
        if (_checkedRevision == Code.Revision) return;
        _checkedRevision = Code.Revision;
        Result = Assembler.Check(Code.Text, Dialect, ProgramPath is null ? null : Beside);
        _bytesOf = Result.Program.GroupBy(l => l.Number).ToDictionary(g => g.Key, g => g.ToList());
        _stepsOf = Result.Steps.GroupBy(s => s.Number).ToDictionary(g => g.Key, g => g.ToList());
        _problemOf = Result.Problems.Where(p => p.Number > 0).GroupBy(p => p.Number)
            .ToDictionary(g => g.Key, g => g.First().Message[(g.First().Message.IndexOf(": ", StringComparison.Ordinal) + 2)..]);
    }

    // A file that a program puts in itself is looked for beside it.
    private string Beside(string name) => Read(Path.Combine(FolderOf(ProgramPath)!, name));

    /// <summary>A line without its comment.</summary>
    private string CodeOf(string line) => line[..Dialect.Lexer.CodeEnd(line)];

    /// <summary>Takes a language into use, whatever is wrong with it.</summary>
    private void Speak(Language language)
    {
        Dialect = new Dialect(language);
        Code.Comment = language.Comment.Trim().Length == 0 ? ";" : language.Comment.Trim();
        _languageProblem = Dialect.Problems is [var first, ..] ? $"Language: {first.Text}" : null;
        Listed = [.. language.Commands.Select(c => (c.Write, c.About, (CommandRule?)c)), .. language.Statements.Select(s => (s.Write, s.About, (CommandRule?)null))];
        _checkedRevision = -1;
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
        UseLanguageBeside();
        Remember();
        StartAtFirstCommand();
        return true;
    }

    private void UseLanguageBeside()
    {
        if (ProgramPath is not null && Language.FileFor(ProgramPath) is { } beside && beside != LanguagePath && MayLeaveLanguage()) UseLanguage(beside);
    }

    private void UseLanguage(string path)
    {
        LanguagePath = Path.GetFullPath(path);
        _example = null;
        ReadLanguage();
        Remember();
    }

    /// <summary>One of the examples, as a new language that has no file yet.</summary>
    private void UseExample(string name)
    {
        var language = name.Length == 0 ? new Language { Name = "My language" } : Language.FromJson(Resource($"{name}.json"));
        Speak(language);
        (_example, LanguagePath, _languageStamp, _savedLanguage, LanguageDirty, _hasNotes) = (name, null, null, language.ToJson(), false, false);
        Remember();
    }

    private static string ExampleProgram(string name) => name.Length == 0 ? "" : Resource(name == "cpu" ? "demo.asm" : $"{name}.asm");

    /// <summary>Starts a new language from an example. The program goes with it, if there was only an example there as well.</summary>
    private void StartLanguage(string name)
    {
        if (!MayLeaveLanguage()) return;
        var untouched = ProgramPath is null && !Dirty;
        UseExample(name);
        Builder?.Show(Language);
        if (!untouched) return;
        Code.Load(ExampleProgram(name));
        _saved = Code.Text;
        StartAtFirstCommand();
    }

    // With a mistake in the file, the language as it was stays, but nothing is copied until the file is right again.
    private void ReadLanguage()
    {
        try
        {
            var stamp = StampOf(LanguagePath);
            var text = Read(LanguagePath!);
            var language = Language.Read(text);
            Speak(language);
            (_savedLanguage, _languageStamp, LanguageDirty, _hasNotes) = (language.ToJson(), stamp, false, HasNotes(text));
            Builder?.Show(language);
        }
        catch (Exception e) when (IsFileProblem(e) || e is AssemblyException or JsonException)
        {
            _languageProblem = $"{Path.GetFileName(LanguagePath)}: {e.Message}";
            if (e is AssemblyException or JsonException) _languageStamp = StampOf(LanguagePath); // else it is tried again
        }
        _checkedRevision = -1;
    }

    private static bool HasNotes(string json)
    {
        try
        {
            JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true }).Dispose();
            return false;
        }
        catch (JsonException) { return true; }
    }

    /// <summary>Takes over what another program wrote, unless that would lose what was typed here.</summary>
    private void LookAtFiles()
    {
        _lookAt = Environment.TickCount64 + 1000;
        if (LanguagePath is not null && !LanguageDirty && StampOf(LanguagePath) != _languageStamp) ReadLanguage();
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
    public bool MayClose() => MayLeave() && MayLeaveLanguage();

    private bool MayLeaveLanguage()
    {
        if (!LanguageDirty) return true;
        return _questions.AskKeep($"Save the changes to the language {LanguageName}?") switch
        {
            true => SaveLanguage(false),
            false => true,
            null => false,
        };
    }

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
        _checkedRevision = -1; // what it includes can be found now, or is somewhere else
        if (moved && LanguagePath is null && !LanguageDirty) UseLanguageBeside();
        Remember();
        Tell($"Saved {ProgramName}.");
        return true;
    }

    private void ChooseCpu()
    {
        if (_questions.AskOpen("Choose the language", "json", FolderOf(LanguagePath ?? ProgramPath)) is { } path && MayLeaveLanguage()) UseLanguage(path);
    }

    private bool SaveLanguage(bool elsewhere)
    {
        var path = LanguagePath;
        if (path is null || elsewhere)
        {
            path = _questions.AskSave("Save the language", "json", LanguagePath ?? Path.Combine(FolderOf(ProgramPath) ?? "", "cpu.json"));
            if (path is null) return false;
            path = Path.GetFullPath(path);
        }
        else if (StampOf(path) is { } stamp && stamp != _languageStamp &&
                 !_questions.AskSure($"{Path.GetFileName(path)} was changed by another program.\n\nSave over those changes?")) return false;
        if (_hasNotes && path == LanguagePath && !_questions.AskSure($"The notes in {Path.GetFileName(path)}, which start with //, are not kept.\n\nSave without them?")) return false;
        var json = Language.ToJson();
        try { ProgramFiles.WriteSafely(path, json); }
        catch (Exception e) when (IsFileProblem(e))
        {
            Tell($"Not saved: {e.Message}");
            return false;
        }
        (LanguagePath, _example, _savedLanguage, _languageStamp, LanguageDirty, _hasNotes) = (path, null, json, StampOf(path), false, false);
        Remember();
        Tell($"Saved {Path.GetFileName(path)}.");
        return true;
    }

    /// <summary>Opens the builder over the program. What is changed there is in use at once.</summary>
    public void BuildLanguage()
    {
        if (Builder is not null) return;
        _drag = Drag.None;
        Builder = new LanguageView(Language)
        {
            ReadClipboard = () => ReadClipboard(), WriteClipboard = text => WriteClipboard(text),
            Changed = language =>
            {
                Speak(language);
                LanguageDirty = language.ToJson() != _savedLanguage;
            },
            Leave = () => _later.Enqueue(() =>
            {
                Builder?.Dispose();
                Builder = null;
            }),
            Start = name => _later.Enqueue(() => StartLanguage(name)),
            Open = () => _later.Enqueue(ChooseCpu),
            Save = elsewhere => _later.Enqueue(() => SaveLanguage(elsewhere)),
            FileState = () => (LanguagePath is null ? "" : Path.GetFileName(LanguagePath), LanguageDirty, LanguageDirty || LanguagePath is null, Message),
        };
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
        WriteClipboard(Assembler.ToHex(Result.Program, Language.AddressBytes));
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
            var (hex, binary) = ProgramFiles.Write(ProgramPath!, Result.Program, Language.AddressBytes);
            Tell($"Wrote {Path.GetFileName(hex)} and {Path.GetFileName(binary)} beside the program.");
        }
        catch (Exception e) when (IsFileProblem(e)) { Tell($"Not written: {e.Message}"); }
    }

    private static string Count(int bytes) => bytes == 1 ? "1 byte" : $"{bytes} bytes";

    /// <summary>A program or a configuration that was dropped on the window.</summary>
    public void DropFile(string path) => _later.Enqueue(() =>
    {
        if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)) {
            if (MayLeaveLanguage()) UseLanguage(path);
        }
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
            File.WriteAllText(_memoryPath, JsonSerializer.Serialize(new Memory(ProgramPath, LanguagePath, _example)));
        }
        catch (Exception e) when (IsFileProblem(e)) { } // only a convenience
    }

    /// <summary>After a crash: puts what was not saved yet beside what is remembered. Returns where, or null.</summary>
    public string? Rescue()
    {
        var kept = new List<string>();
        void Keep(string kind, string text)
        {
            var path = Path.Combine(Path.GetDirectoryName(_memoryPath)!, $"rescued {DateTime.Now:yyyy-MM-dd HHmmss}.{kind}");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            kept.Add(path);
        }
        if (Dirty) Keep("asm", Code.Text);
        if (LanguageDirty) Keep("json", Language.ToJson());
        return kept.Count == 0 ? null : string.Join(" and ", kept);
    }

    // ---- keys -----------------------------------------------------------------------------

    public void TextInput(char character)
    {
        if (Builder is not null)
        {
            Builder.TextInput(character);
            return;
        }
        Code.Type(character);
        ShowCaret();
    }

    public void KeyDown(Key key, bool control, bool shift)
    {
        if (Builder is not null)
        {
            Builder.KeyDown(key, control, shift);
            return;
        }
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
                case Key.F2: BuildLanguage(); return;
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
        Code.Select(Code.StartOf(line) + text.Length - text.TrimStart().Length, Code.StartOf(line) + CodeOf(text).TrimEnd().Length);
        ShowCaret();
    }

    /// <summary>
    /// Puts something from the list on a line of its own below the caret, or on this one if it is empty, with the
    /// caret where its first hole is.
    /// </summary>
    private void Write(string write)
    {
        var line = Code.CaretLine;
        var before = Code.Line(line);
        var free = before.Trim().Length == 0;
        var indent = free && before.Length > 0 ? before : before.Length > before.TrimStart().Length || free ? before[..(before.Length - before.TrimStart().Length)] : "";
        if (indent.Length == 0 && (free || before.Contains(':'))) indent = new string(' ', CodeText.TabWidth);
        if (free) Code.Select(Code.StartOf(line), Code.EndOf(line));
        else Code.MoveTo(Code.EndOf(line), false);

        var text = new System.Text.StringBuilder(free ? "" : "\n").Append(indent);
        var hole = -1;
        for (var at = 0; at < write.Length; at++)
            if (string.CompareOrdinal(write, at, "...", 0, 3) == 0)
            {
                while (text[^1] == ' ') text.Length--;
                text.Append('\n').Append(indent).Append(new string(' ', CodeText.TabWidth / 2)).Append('\n').Append(indent);
                at += 2;
                while (at + 1 < write.Length && write[at + 1] == ' ') at++;
            }
            else if (at + 1 < write.Length && write[at] is '{' or '}' && write[at + 1] == write[at]) text.Append(write[at++]);
            else if (write[at] == '{' && write.IndexOf('}', at) is var close and > 0)
            {
                if (hole < 0) hole = text.Length;
                at = close;
            }
            else text.Append(write[at]);
        var start = Code.Start;
        Code.Insert(text.ToString());
        if (hole >= 0) Code.MoveTo(start + hole, false);
        ShowCaret();
    }

    public override void Dispose()
    {
        Builder?.Dispose();
        base.Dispose();
    }
}
