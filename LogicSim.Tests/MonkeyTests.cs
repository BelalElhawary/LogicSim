using System.Numerics;
using LogicSim.Core;
using SkiaSharp;
using Xunit;

namespace LogicSim.Tests;

/// <summary>Somebody who clicks, drags and types anywhere at all must not be able to break anything.</summary>
public class MonkeyTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void AnythingGoes(int seed)
    {
        var random = new Random(seed);
        var project = new Project();
        using var editor = new Editor(project) { HintDelay = 0 };
        using var surface = SKSurface.Create(new SKImageInfo(1280, 800));
        EditorKey[] keys =
        [
            EditorKey.Delete, EditorKey.Escape, EditorKey.Backspace, EditorKey.Undo, EditorKey.Undo, EditorKey.Redo, EditorKey.Copy,
            EditorKey.Cut, EditorKey.Paste, EditorKey.Duplicate, EditorKey.ToggleOrtho, EditorKey.ToggleSnap, EditorKey.Width,
            EditorKey.Clock, EditorKey.Home, EditorKey.ZoomIn, EditorKey.ZoomOut, EditorKey.View, EditorKey.Rename, EditorKey.Enter,
            EditorKey.EditChip, EditorKey.SaveChip, EditorKey.SelectAll, EditorKey.Find, EditorKey.Help, EditorKey.Focus,
            EditorKey.Left, EditorKey.Up, EditorKey.Right, EditorKey.Down,
        ];
        string[] parts = ["IN", "OUT", "SPLIT", "MERGE", "NAND", "@led", "@number", "@buzzer", "@note", "@constant", "@label",
            Project.RegisterName, Project.CounterName];

        editor.MouseDown(editor.ButtonPosition("list.@memory"), PointerButton.Left);
        editor.MouseUp(Vector2.Zero, PointerButton.Left);

        // Mostly at pins and wires, where the interesting things happen.
        Vector2 Somewhere()
        {
            var canvas = project.Canvas;
            if (canvas.Nodes.Count > 0 && random.Next(3) > 0 && !editor.IsViewing)
            {
                var node = canvas.Nodes[random.Next(canvas.Nodes.Count)];
                var pins = project.PinsOf(node);
                var isOutput = pins.Inputs.Count == 0 || pins.Outputs.Count > 0 && random.Next(2) == 0;
                var pin = editor.PinPosition(node, random.Next((isOutput ? pins.Outputs : pins.Inputs).Count), isOutput);
                if (canvas.Wires.Count > 0 && random.Next(2) == 0)
                {
                    var path = editor.WirePath(canvas.Wires[random.Next(canvas.Wires.Count)]);
                    var at = random.Next(1, path.Count);
                    pin = Vector2.Lerp(path[at - 1], path[at], random.NextSingle());
                }
                return editor.ToScreen(pin);
            }
            return new Vector2(random.Next(1280), random.Next(800));
        }

        for (var step = 0; step < 2500; step++)
        {
            // The same few parts over and over would soon fill everything up.
            if (project.Canvas.Nodes.Count > 40)
            {
                editor.KeyDown(EditorKey.Escape);
                editor.KeyDown(EditorKey.SelectAll);
                editor.KeyDown(EditorKey.Delete);
            }
            switch (random.Next(8))
            {
                case 0 when editor.HasButton("list." + parts[step % parts.Length]):
                    var item = editor.PalettePosition(parts[step % parts.Length]);
                    editor.MouseMove(item);
                    editor.MouseDown(item, PointerButton.Left);
                    editor.MouseUp(item, PointerButton.Left);
                    break;
                case 1:
                    editor.KeyDown(keys[random.Next(keys.Length)]);
                    break;
                case 2:
                    editor.TextInput((char)random.Next(32, 127));
                    break;
                case 3:
                    editor.Scroll(random.Next(-2, 3));
                    break;
                default:
                    var button = random.Next(6) == 0 ? PointerButton.Right : PointerButton.Left;
                    editor.MouseMove(Somewhere());
                    editor.MouseDown(Somewhere(), button, random.Next(5) == 0);
                    for (var move = random.Next(4); move > 0; move--) editor.MouseMove(Somewhere());
                    if (random.Next(12) == 0) editor.KeyDown(keys[random.Next(keys.Length)]); // half way through
                    editor.MouseUp(Somewhere(), button);
                    break;
            }
            if (step % 5 == 0) editor.Draw(surface.Canvas, 1280, 800);
            if (step % 25 == 0) Check(editor);
        }

        // Back to the start of what is remembered, and forward again to exactly here.
        for (var i = 0; i < 3; i++) editor.KeyDown(EditorKey.Escape);
        while (editor.IsPrompting) editor.KeyDown(EditorKey.Escape);
        var now = project.Canvas.ToJson();
        var steps = 0;
        for (; editor.CanUndo; steps++) editor.Undo();
        for (; steps > 0; steps--) editor.Redo();
        Assert.Equal(Places(now), Places(project.Canvas.ToJson()));
        Check(editor);
    }

    // A constant's value is part of the circuit. Without what the inputs are set to, which is not a step to undo.
    private static string Places(string json)
    {
        var circuit = Circuit.FromJson(json);
        foreach (var node in circuit.Nodes.Where(n => n.Kind != NodeKind.Constant)) node.Value = 0;
        circuit.NextId = 0;
        return circuit.ToJson();
    }

    private static void Check(Editor editor)
    {
        var canvas = editor.Project.Canvas;
        Assert.Equal(canvas.Wires.Count, canvas.Wires.Select(w => (w.To, w.ToPin)).Distinct().Count());
        foreach (var wire in canvas.Wires)
        {
            var (from, to) = (canvas.Find(wire.From)!, canvas.Find(wire.To)!);
            Assert.Equal(editor.Project.PinsOf(from).Outputs[wire.FromPin].Width, editor.Project.PinsOf(to).Inputs[wire.ToPin].Width);
            Assert.NotEqual(0, wire.Bends?.Count);
            if (editor.IsViewing) continue;

            var path = editor.WirePath(wire);
            Assert.Equal(editor.PinPosition(from, wire.FromPin, true), path[0]);
            Assert.Equal(editor.PinPosition(to, wire.ToPin, false), path[^1]);
            if (!editor.Ortho) continue;
            for (var i = 1; i < path.Count; i++)
                Assert.True(WireRouter.Level(path[i].X, path[i - 1].X) || WireRouter.Level(path[i].Y, path[i - 1].Y));
        }
        var loaded = Project.Deserialize(editor.Project.Serialize());
        Assert.Equal(canvas.ToJson(), loaded.Canvas.ToJson());
    }
}
