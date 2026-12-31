using System.Numerics;
using LogicSim.Core;
using Xunit;

namespace LogicSim.Tests;

public class ControlTests
{
    private static Node Place(Editor editor, string item, float x, float y)
    {
        if (!editor.HasButton("list." + item)) Click(editor, editor.PalettePosition("@controls"));
        Click(editor, editor.PalettePosition(item));
        Click(editor, editor.ToScreen(new Vector2(x, y)));
        return editor.Project.Canvas.Nodes[^1];
    }

    private static void Click(Editor editor, Vector2 at)
    {
        editor.MouseMove(at);
        editor.MouseDown(at, PointerButton.Left);
        editor.MouseUp(at, PointerButton.Left);
    }

    private static ulong Output(Editor editor, Node node, int pin = 0, int width = 1)
    {
        editor.Session.Advance(1, 500);
        var built = editor.Project.Build(editor.Project.Canvas);
        ulong value = 0;
        for (var i = 0; i < width; i++)
            if (built.SourceOf(node.Id, pin, i) is { } source && editor.Session.Read(source))
                value |= 1UL << i;
        return value;
    }

    [Fact]
    public void PadFollowsKeysControllerAndPointer()
    {
        using var editor = new Editor(new Project());
        var pad = Place(editor, "@pad", 200, 200);

        editor.PressPad(PadButtons.Left);
        editor.SetGamepad(PadButtons.A);
        Assert.Equal(1UL, Output(editor, pad, 2));
        Assert.Equal(1UL, Output(editor, pad, 4));
        Assert.Equal(0UL, Output(editor, pad, 0));

        editor.ReleasePad(PadButtons.Left);
        editor.SetGamepad(PadButtons.None);
        Assert.Equal(0UL, Output(editor, pad, 2));
        Assert.Equal(0UL, Output(editor, pad, 4));

        var up = editor.ToScreen(editor.FacePosition(pad, (int)PadButtons.Up));
        editor.MouseMove(up);
        editor.MouseDown(up, PointerButton.Left);
        Assert.Equal(1UL, Output(editor, pad, 0));
        editor.MouseUp(up, PointerButton.Left);
        Assert.Equal(0UL, Output(editor, pad, 0));
    }

    [Fact]
    public void KeyboardTypesOnlyWhileSelected()
    {
        using var editor = new Editor(new Project());
        var keyboard = Place(editor, "@keyboard", 200, 200); // placing leaves it selected
        Assert.True(editor.IsTyping);

        editor.TypingKeyDown(1);
        Assert.Equal(0UL, Output(editor, keyboard, 1)); // not before the character is known
        editor.TextInput('a');
        Assert.Equal((ulong)'a', Output(editor, keyboard, 0, 8));
        Assert.Equal(1UL, Output(editor, keyboard, 1));

        // A second key while the first is held makes "down" fall and rise again.
        editor.TypingKeyDown(2);
        editor.TextInput('b');
        Assert.Equal(0UL, Output(editor, keyboard, 1));
        editor.Update();
        Assert.Equal(1UL, Output(editor, keyboard, 1));

        editor.TypingKeyUp(1);
        editor.TypingKeyUp(2);
        Assert.Equal(0UL, Output(editor, keyboard, 1));
        Assert.Equal((ulong)'b', Output(editor, keyboard, 0, 8));

        editor.KeyDown(EditorKey.Escape);
        Assert.False(editor.IsTyping);
        editor.TypingKeyDown(3);
        editor.TextInput('c');
        Assert.Equal((ulong)'b', Output(editor, keyboard, 0, 8));
    }

    [Fact]
    public void SwitchStaysAndPushButtonLetsGo()
    {
        using var editor = new Editor(new Project());
        var toggle = Place(editor, "@switch", 200, 100);
        var button = Place(editor, "@button", 200, 250);

        Click(editor, editor.ToScreen(editor.FacePosition(toggle)));
        Assert.Equal(1UL, Output(editor, toggle));
        Click(editor, editor.ToScreen(editor.FacePosition(toggle)));
        Assert.Equal(0UL, Output(editor, toggle));

        var cap = editor.ToScreen(editor.FacePosition(button));
        editor.MouseMove(cap);
        editor.MouseDown(cap, PointerButton.Left);
        Assert.Equal(1UL, Output(editor, button));
        editor.MouseUp(cap, PointerButton.Left);
        Assert.Equal(0UL, Output(editor, button));
    }

    [Fact]
    public void NumberPadHoldsTheLastDigit()
    {
        using var editor = new Editor(new Project());
        var numbers = Place(editor, "@numberpad", 200, 200);

        var seven = editor.ToScreen(editor.FacePosition(numbers, 7));
        editor.MouseMove(seven);
        editor.MouseDown(seven, PointerButton.Left);
        Assert.Equal(7UL, Output(editor, numbers, 0, 4));
        Assert.Equal(1UL, Output(editor, numbers, 1));
        editor.MouseUp(seven, PointerButton.Left);
        Assert.Equal(7UL, Output(editor, numbers, 0, 4));
        Assert.Equal(0UL, Output(editor, numbers, 1));

        editor.PressDigit(100, 3);
        Assert.Equal(3UL, Output(editor, numbers, 0, 4));
        editor.ReleaseDigit(100);
        Assert.Equal(0UL, Output(editor, numbers, 1));
    }

    [Fact]
    public void TheListScrollsWithoutAWheel()
    {
        var project = new Project();
        for (var i = 0; i < 12; i++)
        {
            project.Canvas.Add(NodeKind.Output, 0, 0, label: "out");
            project.SaveCanvasAsChip($"chip {i}");
        }
        using var editor = new Editor(project);
        editor.Resize(1280, 800);
        Assert.False(editor.HasButton("list.chip 11"));

        // Drag the bar at the right edge of the list from its top to the bottom of the window.
        var from = new Vector2(175, 130);
        editor.MouseMove(from);
        editor.MouseDown(from, PointerButton.Left);
        editor.MouseMove(new Vector2(175, 790));
        editor.MouseUp(new Vector2(175, 790), PointerButton.Left);
        Assert.True(editor.HasButton("list.chip 11"));
        Assert.False(editor.HasButton("list.IN"));
    }

    [Fact]
    public void ControlsDoNothingInsideASavedChip()
    {
        var project = new Project();
        var pad = project.Canvas.Add(NodeKind.Pad, 0, 0);
        var result = project.Canvas.Add(NodeKind.Output, 300, 0, label: "out");
        project.Canvas.Connect(pad.Id, 0, result.Id, 0);
        Assert.Single(project.Build(project.Canvas).Chip.Inputs.Skip(5));

        project.SaveCanvasAsChip("STEER");
        Assert.Empty(project.ChipNamed("STEER").Inputs);
        Assert.Single(Project.Deserialize(project.Serialize()).Chips);
    }
}
