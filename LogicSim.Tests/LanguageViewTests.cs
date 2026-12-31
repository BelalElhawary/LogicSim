using System.Numerics;
using LogicSim.Asm;
using Silk.NET.Input;
using SkiaSharp;
using Xunit;

namespace LogicSim.Tests;

public sealed class LanguageViewTests
{
    private static Language Example(string name) => name.Length == 0 ? new Language() : Language.FromJson(AssemblerView.Resource($"{name}.json"));

    private static LanguageView View(string name)
    {
        var view = new LanguageView(Example(name));
        Draw(view);
        return view;
    }

    private static void Draw(LanguageView view, int width = 1280, int height = 1400)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        view.Draw(surface.Canvas, width, height);
    }

    private static void Click(LanguageView view, string id)
    {
        view.MouseDown(view.PositionOf(id), false);
        view.MouseUp();
        Draw(view);
    }

    /// <summary>Writes something in a field in place of what is there.</summary>
    private static void Fill(LanguageView view, string id, string text)
    {
        Click(view, id);
        view.KeyDown(Key.A, true, false);
        view.KeyDown(Key.Delete, false, false);
        foreach (var c in text)
            if (c == '\n') view.KeyDown(Key.Enter, false, false);
            else view.TextInput(c);
        Draw(view);
    }

    private static string Hex(LanguageView view, string source) => Assembler.ToHex(Assembler.Assemble(source, new Dialect(view.Language)));

    [Fact]
    public void ALanguageIsBuiltFromNothing()
    {
        using var view = View("");
        Click(view, "add Commands");
        Fill(view, "write", "LD {value}");        // a hole gets a byte of its own
        Click(view, "bit 7");
        Assert.Equal("00000001 aaaaaaaa", view.Language.Commands[0].Bits);

        Click(view, "code 32");                   // a free code becomes a command
        Fill(view, "write", "ST {address}");
        Assert.Equal("00100000 aaaaaaaa", view.Language.Commands[1].Bits);
        Click(view, "code 48");
        Fill(view, "write", "OUT");

        view.Choose(LanguageView.Section.Settings, 0);
        Fill(view, "store", "ST {address}");
        Click(view, "add Math");
        Click(view, "idea {n:number}");           // filled in from the commands there are
        Assert.Equal("LD {n}", view.Language.Math[0].Becomes);
        Click(view, "add Statements");
        Click(view, "idea {x:variable} = {value}");
        Click(view, "add Statements");
        Click(view, "idea show {value}");
        Assert.Empty(new Dialect(view.Language).Problems);
        Assert.Equal("01 05 20 00 01 07 30", Hex(view, "x = 5\nshow 7"));
    }

    [Fact]
    public void PaintingGivesBitsToAHole()
    {
        using var view = View("cpu");
        view.Choose(LanguageView.Section.Commands, 1); // LDI {value}, 0001aaaa
        Click(view, "bit 7");
        Assert.Equal("0001aaa0", view.Language.Commands[1].Bits);
        Click(view, "brush 1");
        view.MouseDown(view.PositionOf("bit 7"), false);
        view.MouseMove(view.PositionOf("bit 3")); // a drag paints what it goes over
        view.MouseMove(view.PositionOf("bit 2"));
        view.MouseUp();
        Assert.Equal("00aaaaaa", view.Language.Commands[1].Bits);
        view.KeyDown(Key.Z, true, false);
        Assert.Equal("0001aaa0", view.Language.Commands[1].Bits); // the whole drag at once
        view.KeyDown(Key.Z, true, false);
        Assert.Equal("0001aaaa", view.Language.Commands[1].Bits);
        view.KeyDown(Key.Y, true, false);
        Assert.Equal("0001aaa0", view.Language.Commands[1].Bits);
    }

    [Fact]
    public void BitsStayWithTheirHoles()
    {
        using var view = View("registers");
        view.Choose(LanguageView.Section.Commands, 1); // LD {to:register}, {value}
        var before = view.Language.Commands[1].Bits;
        Click(view, "write");
        view.KeyDown(Key.Backspace, false, false); // the } of {value} is gone, and with it the hole
        Assert.Equal("000100aa 00000000", view.Language.Commands[1].Bits);
        view.TextInput('}');
        Assert.Equal(before, view.Language.Commands[1].Bits);

        Fill(view, "hole 0", "into");
        Assert.Equal("LD {into:register}, {value}", view.Language.Commands[1].Write);
        Click(view, "kind 1 signed");
        Assert.Equal("LD {into:register}, {value:signed}", view.Language.Commands[1].Write);
        Assert.Equal(before, view.Language.Commands[1].Bits);
    }

    [Fact]
    public void ARenamedHoleIsRenamedInWhatItTurnsInto()
    {
        using var view = View("tiny");
        view.Choose(LanguageView.Section.Statements, 6);
        Fill(view, "hole 0", "question");
        Assert.Equal("while {question} ... end", view.Language.Statements[6].Write);
        Assert.Contains("{question}", view.Language.Statements[6].Becomes);
        Assert.Empty(new Dialect(view.Language).Problems);
    }

    [Fact]
    public void ARenamedGroupIsRenamedInItsHoles()
    {
        using var view = View("registers");
        view.Choose(LanguageView.Section.Names, 0);
        Fill(view, "name", "reg");
        Assert.Contains("{to:reg}", view.Language.Commands[1].Write);
        Assert.Empty(new Dialect(view.Language).Problems);
    }

    [Fact]
    public void ButtonsPutThingsWhereTheCaretWas()
    {
        using var view = View("tiny");
        view.Choose(LanguageView.Section.Statements, 3); // show {value}
        Fill(view, "write", "show  now");
        for (var i = 0; i < 4; i++) view.KeyDown(Key.Left, false, false);
        Click(view, "put value");
        Assert.Equal("show {value} now", view.Language.Statements[3].Write);
        Fill(view, "becomes", "{value}");
        Click(view, "put command 0");
        Click(view, "put @");
        Assert.Equal("{value}\nNOP\n@again:", view.Language.Statements[3].Becomes);
    }

    [Fact]
    public void WhatIsRemovedComesBack()
    {
        using var view = View("cpu");
        var before = view.Language.ToJson();
        view.Choose(LanguageView.Section.Commands, 2);
        Click(view, "remove");
        Assert.Equal(7, view.Language.Commands.Count);
        Click(view, "duplicate");
        Click(view, "earlier");
        view.KeyDown(Key.Z, true, false);
        view.KeyDown(Key.Z, true, false);
        view.KeyDown(Key.Z, true, false);
        Assert.Equal(before, view.Language.ToJson());
        Assert.Equal((LanguageView.Section.Commands, 2), view.Chosen);
    }

    [Fact]
    public void ACopyGetsACodeOfItsOwn()
    {
        using var view = View("cpu");
        view.Choose(LanguageView.Section.Commands, 1);
        Click(view, "duplicate");
        Assert.Equal("1000aaaa", view.Language.Commands[2].Bits);
        Assert.DoesNotContain(new Dialect(view.Language).Problems, p => p.Text.Contains("same code"));
    }

    /// <summary>Every idea fits a language that has the commands for it.</summary>
    [Fact]
    public void EveryIdeaWorksInTiny()
    {
        var language = Example("tiny");
        language.Statements.Clear();
        language.Math.Clear();
        using var view = new LanguageView(language);
        foreach (var (section, ideas) in new[]
        {
            ("Math", new[] { "{n:number}", "{x:variable}", "{a} + {b:memory}", "{a} == {b:number}", "{a} < {b:memory}", "{f:name}({a})" }),
            ("Statements", ["{x:variable} = {value}", "show {value}", "if {test} ... else ... end", "while {test} ... end", "break", "function {f:name}({a:new}) ... end", "return {value}"]),
        })
            foreach (var idea in ideas)
            {
                Draw(view);
                Click(view, $"add {section}");
                Click(view, $"idea {idea}");
            }
        Assert.Empty(new Dialect(view.Language).Problems);
        var result = Assembler.Check("function twice(n)\nreturn n + n\nend\ni = 0\nwhile 1\ni = i + twice(1)\nif i == 6\nbreak\nelse\nshow i\nend\nend", new Dialect(view.Language));
        Assert.Empty(result.Problems);
        Assert.DoesNotContain(";", view.Language.Statements[3].Becomes); // nothing was left to be filled in
    }

    /// <summary>Nothing that is pressed, in any order and at any size, may break it.</summary>
    [Theory]
    [InlineData(1, "cpu")]
    [InlineData(2, "tiny")]
    [InlineData(3, "registers")]
    [InlineData(4, "")]
    public void SurvivesAnything(int seed, string name)
    {
        var random = new Random(seed);
        using var view = new LanguageView(Example(name));
        var clipboard = "";
        view.ReadClipboard = () => clipboard;
        view.WriteClipboard = text => clipboard = text;
        Key[] keys = [Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End, Key.Backspace, Key.Delete, Key.Enter, Key.Tab, Key.A, Key.C, Key.X, Key.V, Key.Z, Key.Y,
            Key.N, Key.F8, Key.Escape];
        const string letters = "{}:.@x1 a=+(,)\"é-;";
        for (var step = 0; step < 2500; step++)
        {
            var at = new Vector2(random.Next(-20, 1300), random.Next(-20, 830));
            switch (random.Next(9))
            {
                case < 3: view.TextInput(letters[random.Next(letters.Length)]); break;
                case 3: view.KeyDown(keys[random.Next(keys.Length)], random.Next(3) == 0, random.Next(3) == 0); break;
                case < 7: view.MouseDown(at, random.Next(4) == 0); break;
                case 7: view.MouseMove(at); if (random.Next(2) == 0) view.MouseUp(); break;
                default: view.Scroll(random.Next(-3, 4)); break;
            }
            if (step % 10 == 0) Draw(view, random.Next(300, 1400), random.Next(150, 900));
            // Whatever it is by now, it can be kept and read again.
            if (step % 50 == 0) Assert.Equal(view.Language.ToJson(), Language.Read(view.Language.ToJson()).ToJson());
        }
        for (var i = 0; i < 400; i++) view.KeyDown(Key.Z, true, false);
        for (var i = 0; i < 400; i++) view.KeyDown(Key.Y, true, false);
        Draw(view);
    }
}
