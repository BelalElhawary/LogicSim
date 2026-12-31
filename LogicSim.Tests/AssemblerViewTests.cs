using LogicSim.Asm;
using Silk.NET.Input;
using SkiaSharp;
using Xunit;

namespace LogicSim.Tests;

public sealed class AssemblerViewTests : IDisposable
{
    private sealed class Answers : IQuestions
    {
        public string? File { get; set; }
        public bool? Keep { get; set; }
        public bool Sure { get; set; }
        public List<string> Asked { get; } = [];

        public string? AskOpen(string title, string kind, string? folder) { Asked.Add("open"); return File; }
        public string? AskSave(string title, string kind, string suggested) { Asked.Add("save"); return File; }
        public bool? AskKeep(string text) { Asked.Add("keep"); return Keep; }
        public bool AskSure(string text) { Asked.Add("sure"); return Sure; }
    }

    private const string Cpu = """
        { "start": ["NOP"], "commands": { "NOP": { "code": 0 }, "LDI": { "code": 1, "value": true, "about": "A = value" }, "OUT": { "code": 7 } } }
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("logicsim-asm").FullName;
    private readonly Answers _answers = new();
    private string _clipboard = "";

    public void Dispose() => Directory.Delete(_folder, true);

    private string At(string name) => Path.Combine(_folder, name);

    private string Put(string name, string text)
    {
        File.WriteAllText(At(name), text);
        return At(name);
    }

    private AssemblerView View(string? program = null, string? cpu = null)
    {
        var view = new AssemblerView(_answers, At("data"), program, cpu) { ReadClipboard = () => _clipboard, WriteClipboard = t => _clipboard = t };
        Draw(view);
        return view;
    }

    private static void Draw(AssemblerView view, int width = 1100, int height = 700)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        view.Update();
        view.Draw(surface.Canvas, width, height);
    }

    private static void Type(AssemblerView view, string text)
    {
        foreach (var c in text)
            if (c == '\n') view.KeyDown(Key.Enter, false, false);
            else view.TextInput(c);
        view.Update();
    }

    private static void Click(AssemblerView view, string id)
    {
        view.MouseDown(view.PositionOf(id), false);
        view.MouseUp();
        view.Update();
    }

    private static void Press(AssemblerView view, Key key, bool control = false, bool shift = false)
    {
        view.KeyDown(key, control, shift);
        view.Update();
    }

    // ---- the assembler ---------------------------------------------------------------------

    [Fact]
    public void ChecksEveryLineAndKeepsTheAddresses()
    {
        var set = new Dialect(Language.FromJson(Cpu));
        var (program, problems) = Assembler.Check("LDI 99\nend: OUT\n,\nJMP end\n.byte 1, x, 3\nLDI end", set);
        Assert.Equal([1, 3, 4, 5], problems.Select(p => p.Number));
        Assert.Equal("00 00 70 00 01 00 03 12", Assembler.ToHex(program));
        Assert.Equal([0, 1, 2, 4, 5, 5, 5, 6], program.Select(l => l.Number));
    }

    [Theory]
    [InlineData("""{ "commands": null, "start": null }""")]
    [InlineData("{}")]
    public void ACpuWithoutCommandsIsNoCrash(string json) => Assert.Empty(Language.FromJson(json).Commands);

    [Fact]
    public void ACommandWithoutACodeIsAProblem() =>
        Assert.Throws<AssemblyException>(() => Language.FromJson("""{ "commands": { "NOP": null } }"""));

    // ---- the text --------------------------------------------------------------------------

    [Fact]
    public void AWordTypedIsOneStepBack()
    {
        var code = new CodeText();
        code.Load("");
        foreach (var c in "LDI five") code.Type(c);
        code.Undo();
        Assert.Equal("LDI", code.Text);
        code.Undo();
        Assert.Equal("", code.Text);
        code.Redo();
        code.Redo();
        Assert.Equal("LDI five", code.Text);
    }

    [Fact]
    public void TabsLineUpAndEnterKeepsThem()
    {
        var code = new CodeText();
        code.Load("ab");
        code.MoveTo(2, false);
        code.Tab(false);
        Assert.Equal("ab      ", code.Text);
        code.Load("        OUT");
        code.MoveTo(code.Text.Length, false);
        code.Break();
        Assert.Equal("        OUT\n        ", code.Text);
        code.Erase(false, false);
        Assert.Equal("        OUT\n", code.Text);
        code.Load("\tx");
        Assert.Equal(8, code.ColumnOf(1));
        Assert.Equal(1, code.PositionAt(0, 7));
    }

    [Fact]
    public void LinesMoveInAndOutAndBecomeCommentsTogether()
    {
        var code = new CodeText();
        code.Load("a\n\nb\nc");
        code.Select(0, 5); // up to the start of the last line, which is not in it
        code.Tab(false);
        Assert.Equal("        a\n\n        b\nc", code.Text);
        code.Tab(true);
        Assert.Equal("a\n\nb\nc", code.Text);
        code.Select(0, 4);
        code.ToggleComment();
        Assert.Equal("; a\n\n; b\nc", code.Text);
        code.ToggleComment();
        Assert.Equal("a\n\nb\nc", code.Text);
    }

    // ---- the window ------------------------------------------------------------------------

    [Fact]
    public void StartsWithAnExampleThatIsReady()
    {
        using var view = View();
        Assert.True(view.Ready);
        Assert.False(view.Dirty);
        Click(view, "copy");
        Assert.Equal("00 15 23 42 53 10 63 31\n70", _clipboard);
    }

    [Fact]
    public void PutsTheProgramInTheRomAndGoesBack()
    {
        var project = new LogicSim.Core.Project();
        using var editor = new Editor(project);
        var asked = 0;
        editor.AssemblerRequested += () => asked++;
        Assert.Null(editor.RomToFill);
        var rom = project.Canvas.Add(LogicSim.Core.NodeKind.Chip, 0, 0, LogicSim.Core.Project.RomName);
        Assert.Equal(rom.Id, editor.RomToFill); // the only one there is
        project.Canvas.Add(LogicSim.Core.NodeKind.Chip, 200, 0, LogicSim.Core.Project.RomName);
        Assert.Null(editor.RomToFill);          // which one?
        editor.KeyDown(EditorKey.Assembler);
        Assert.Equal(1, asked);

        using var view = View();
        var left = 0;
        view.Leave = () => left++;
        Press(view, Key.F5);
        Assert.Contains("Which ROM", view.Message);
        view.FillRom = bytes => editor.LoadRom(rom.Id, bytes);
        Draw(view);
        Click(view, "rom");
        Assert.Equal(1, left);
        Assert.Equal("001523425310633170", rom.Data);
        Assert.Equal(rom.Id, editor.RomToFill); // selected now
        editor.KeyDown(EditorKey.Undo);
        Assert.Null(project.Canvas.Find(rom.Id)!.Data);
        Assert.NotNull(editor.LoadRom(rom.Id, new byte[257]));
        Assert.NotNull(editor.LoadRom(9999, [1]));
        Press(view, Key.Escape);
        Assert.Equal(2, left);
    }

    [Fact]
    public void TypingShowsTheBytesAndMistakesAreFound()
    {
        Put("cpu.json", Cpu);
        using var view = View(Put("a.asm", ""));
        Type(view, "LDI 5\nOUT\nLDI 77");
        Assert.False(view.Ready);
        Assert.Equal(3, Assert.Single(view.Result.Problems).Number);
        Press(view, Key.Home, control: true);
        Press(view, Key.F5); // cannot go anywhere yet, so it shows what is wrong
        Assert.Equal("", _clipboard);
        Assert.Equal("LDI 77", view.Code.Selected);
        Type(view, "LDI 7");
        Press(view, Key.C, control: true, shift: true);
        Assert.Equal("00 15 70 17", _clipboard);
    }

    [Fact]
    public void ACommandFromTheListGoesOnItsOwnLine()
    {
        Put("cpu.json", Cpu);
        using var view = View(Put("a.asm", ""));
        Click(view, "LDI");
        Type(view, "5");
        Click(view, "OUT");
        Assert.Equal("        LDI 5\n        OUT", view.Code.Text);
    }

    [Fact]
    public void SavesWithTheLineEndingsItFound()
    {
        Put("cpu.json", Cpu);
        var path = Put("a.asm", "OUT\r\nOUT\r\n");
        using var view = View(path);
        Press(view, Key.End, control: true);
        Type(view, "OUT");
        Assert.True(view.Dirty);
        Press(view, Key.S, control: true);
        Assert.False(view.Dirty);
        Assert.Equal("OUT\r\nOUT\r\nOUT", File.ReadAllText(path));
        Assert.Empty(_answers.Asked);
        Click(view, "export");
        Assert.Equal([0x00, 0x70, 0x70, 0x70], File.ReadAllBytes(At("a.bin")));
        Assert.Equal("00 70 70 70\n", File.ReadAllText(At("a.hex")));
    }

    [Fact]
    public void AsksBeforeChangesAreLost()
    {
        Put("cpu.json", Cpu);
        var path = Put("a.asm", "OUT");
        using var view = View(path);
        Assert.True(view.MayClose());
        Type(view, " ; x");
        _answers.Keep = null;
        Assert.False(view.MayClose());
        Press(view, Key.N, control: true);
        Assert.Equal("OUT ; x", view.Code.Text);
        _answers.Keep = false;
        Assert.True(view.MayClose());
        Assert.Equal("OUT", File.ReadAllText(path));
        _answers.Keep = true;
        Press(view, Key.N, control: true);
        Assert.Equal("", view.Code.Text);
        Assert.Equal("OUT ; x", File.ReadAllText(path));

        // A new program has no place yet; not choosing one leaves everything as it is.
        Type(view, "OUT");
        Assert.False(view.MayClose());
        Assert.True(view.Dirty);
    }

    [Fact]
    public void DoesNotSaveOverWhatAnotherProgramWrote()
    {
        Put("cpu.json", Cpu);
        var path = Put("a.asm", "OUT");
        using var view = View(path);
        Type(view, " ; mine");
        File.WriteAllText(path, "theirs");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        Press(view, Key.S, control: true);
        Assert.Equal("theirs", File.ReadAllText(path));
        _answers.Sure = true;
        Press(view, Key.S, control: true);
        Assert.Equal("OUT ; mine", File.ReadAllText(path));
    }

    [Fact]
    public void TakesOverChangesToTheFiles()
    {
        var cpu = Put("cpu.json", Cpu);
        var path = Put("a.asm", "HLT");
        using var view = View(path);
        Assert.False(view.Ready);

        File.WriteAllText(cpu, Cpu.Replace("OUT", "HLT"));
        File.SetLastWriteTimeUtc(cpu, DateTime.UtcNow.AddSeconds(5));
        Thread.Sleep(1050);
        view.Update();
        Assert.True(view.Ready);

        // A mistake in the file keeps the commands there were, but nothing can be copied.
        File.WriteAllText(cpu, "{ \"commands\": ");
        File.SetLastWriteTimeUtc(cpu, DateTime.UtcNow.AddSeconds(9));
        File.WriteAllText(path, "HLT\nHLT");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(9));
        Thread.Sleep(1050);
        Draw(view);
        Assert.False(view.Ready);
        Assert.Contains("HLT", view.Language.Commands.Select(c => c.Write));
        Assert.Equal("HLT\nHLT", view.Code.Text);
        Assert.False(view.Dirty);
    }

    [Fact]
    public void RemembersWhatWasOpen()
    {
        Put("cpu.json", Cpu);
        var path = Put("a.asm", "OUT");
        View(path).Dispose();
        using (var again = View())
        {
            Assert.Equal(path, again.ProgramPath);
            Assert.Equal(At("cpu.json"), again.LanguagePath);
        }
        File.Delete(path);
        using var example = View();
        Assert.Null(example.ProgramPath);
        Assert.True(example.Ready);
    }

    [Fact]
    public void ChangingTheLanguageIsInUseAtOnceAndAsksBeforeItIsLost()
    {
        using var view = View();
        Assert.False(view.LanguageDirty);
        Click(view, "cpu.edit");
        view.Builder!.Language.Commands[0].About = "";
        view.Builder.Choose(LanguageView.Section.Commands, 7); // OUT
        view.MouseDown(view.Builder.PositionOf("write"), false);
        view.MouseUp();
        foreach (var c in "PUT") view.TextInput(c);
        view.Update();
        Assert.True(view.LanguageDirty);
        Assert.False(view.Ready); // the program still says OUT
        Assert.False(view.MayClose());
        _answers.File = At("mine.json"); // it has no file of its own yet
        Press(view, Key.S, control: true);
        Assert.False(view.LanguageDirty);
        Assert.True(view.MayClose());
        Assert.Equal(At("mine.json"), view.LanguagePath);
        Assert.Contains(Language.FromJson(File.ReadAllText(At("mine.json"))).Commands, c => c.Write == "OUTPUT");
        Press(view, Key.Escape); // out of the field
        Press(view, Key.Escape); // and back to the program
        Assert.Null(view.Builder);
    }

    [Fact]
    public void StartingALanguageBringsItsProgram()
    {
        using var view = View();
        view.BuildLanguage();
        view.Builder!.Start("tiny");
        view.Update();
        Assert.True(view.Ready);
        Assert.Contains("function prime(n)", view.Code.Text);
        Assert.Null(view.LanguagePath);
        view.Dispose();
        using var again = View();
        Assert.Equal("Tiny", again.LanguageName); // it is remembered

        // But never in place of what was written.
        Type(again, "x");
        var text = again.Code.Text;
        again.BuildLanguage();
        again.Builder!.Start("registers");
        again.Update();
        Assert.Equal(text, again.Code.Text);
    }

    [Fact]
    public void NotesInALanguageAreNotLostWithoutAsking()
    {
        var path = Put("cpu.json", "// mine\n" + Cpu);
        using var view = View(Put("a.asm", "OUT"));
        view.BuildLanguage();
        view.Builder!.Choose(LanguageView.Section.Commands, 0);
        view.MouseDown(view.Builder.PositionOf("duplicate"), false);
        view.MouseUp();
        Press(view, Key.S, control: true);
        Assert.StartsWith("// mine", File.ReadAllText(path));
        _answers.Sure = true;
        Press(view, Key.S, control: true);
        Assert.Contains("NOP2", File.ReadAllText(path));
    }

    [Fact]
    public void AStatementFromTheListIsWrittenOutInFull()
    {
        using var view = View(Put("a.asm", ""), Put("b.json", Language.FromJson(AssemblerView.Resource("tiny.json")).ToJson()));
        Click(view, "LD");
        Type(view, "5");
        view.Code.MoveTo(view.Code.Text.Length, false);
        view.Scroll(0, false);
        Assert.Equal("        LD 5", view.Code.Text);
    }

    [Fact]
    public void IncludesWhatIsBesideTheProgram()
    {
        Put("cpu.json", Cpu);
        Put("more.asm", "five = 5\nOUT");
        using var view = View(Put("a.asm", ".include \"more.asm\"\nLDI five"));
        Assert.True(view.Ready);
        Click(view, "copy");
        Assert.Equal("00 70 15", _clipboard);
    }

    [Fact]
    public void WhatCannotBeOpenedLeavesTheProgram()
    {
        using var view = View();
        var text = view.Code.Text;
        view.DropFile(At("nowhere.asm"));
        view.Update();
        Assert.Contains("Cannot open", view.Message);
        view.DropFile(Put("picture.asm", "a\0b"));
        view.Update();
        Assert.Equal(text, view.Code.Text);
        view.DropFile(At("nowhere.json"));
        Draw(view);
        Assert.False(view.Ready);
        Assert.NotEmpty(view.Language.Commands);
    }

    [Fact]
    public void RescuesOnlyWhatWasNotSaved()
    {
        using var view = View();
        Assert.Null(view.Rescue());
        Type(view, "x");
        Assert.Equal(view.Code.Text, File.ReadAllText(view.Rescue()!));
    }

    /// <summary>Nothing that is pressed, in any order and at any size, may break it.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void SurvivesAnything(int seed)
    {
        var random = new Random(seed);
        _answers.File = At("monkey.asm");
        _answers.Keep = false;
        using var view = View();
        Key[] keys = [Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End, Key.PageUp, Key.PageDown, Key.Backspace, Key.Delete, Key.Enter,
            Key.Tab, Key.A, Key.C, Key.X, Key.V, Key.Z, Key.Y, Key.N, Key.O, Key.S, Key.E, Key.Slash, Key.Equal, Key.Minus, Key.F2, Key.F5, Key.F8, Key.Escape];
        const string letters = "LDIOUTx19 ;:=,.\t\"é";
        for (var step = 0; step < 4000; step++)
        {
            var at = new System.Numerics.Vector2(random.Next(-20, 1130), random.Next(-20, 730));
            switch (random.Next(9))
            {
                case < 4: view.TextInput(letters[random.Next(letters.Length)]); break;
                case < 6: view.KeyDown(keys[random.Next(keys.Length)], random.Next(3) == 0, random.Next(3) == 0); break;
                case 6: view.MouseDown(at, random.Next(4) == 0); break;
                case 7: view.MouseMove(at); if (random.Next(2) == 0) view.MouseUp(); break;
                default: view.Scroll(random.Next(-3, 4), random.Next(5) == 0); break;
            }
            Assert.InRange(view.Code.Caret, 0, view.Code.Text.Length);
            Assert.InRange(view.Code.Anchor, 0, view.Code.Text.Length);
            if (step % 25 == 0) Draw(view, random.Next(300, 1400), random.Next(150, 900));
            else view.Update();
        }
        while (view.Code.CanUndo) view.Code.Undo();
        while (view.Code.CanRedo) view.Code.Redo();
        Draw(view);
    }
}
