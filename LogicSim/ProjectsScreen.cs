using System.Numerics;
using LogicSim.Core;
using SkiaSharp;

namespace LogicSim;

// The screen for managing projects: a card for each, over the whole window.
public sealed partial class Editor
{
    private const float CardWidth = 244;
    private const float CardHeight = 184;
    private const float CardGap = 18;
    private const float PreviewHeight = 122;

    private float _shelfScroll;

    /// <summary>The user's projects, if whoever owns the editor keeps any.</summary>
    public ProjectShelf? Shelf { get; set; }

    public bool ShowingProjects { get; private set; }

    /// <summary>Another project was picked. Whoever owns the editor replaces it with one for this.</summary>
    public event Action<Project, string>? OpenRequested;

    /// <summary>The folder with the user's files is to be shown.</summary>
    public event Action<string>? ShowFilesRequested;

    public void ShowProjects()
    {
        if (Shelf is null) return;
        SaveNow();
        ReleaseControls();
        _placing = null;
        DropWire();
        _menu = null;
        _drag = Drag.None;
        _message = "";
        _shelfScroll = 0;
        ShowingProjects = true;
        Shelf.Refresh();
    }

    /// <summary>False if there are changes that could not be written.</summary>
    private bool SaveNow()
    {
        if (Shelf?.Current is null || !Dirty) return true;
        SaveRequested?.Invoke();
        if (!Dirty) return true;
        _message = "Could not save the open project.";
        return false;
    }

    private void CloseProjects()
    {
        if (Shelf?.Current is null) return; // there is nothing to go back to
        ShowingProjects = false;
        _message = "";
    }

    private void OpenProject(string name)
    {
        if (Shelf is null) return;
        if (name == Shelf.Current)
        {
            CloseProjects();
            return;
        }
        if (!SaveNow()) return;
        if (Shelf.IsBusy(name))
        {
            _message = $"{name} is open in another window.";
            return;
        }
        Project project;
        try { project = Shelf.Load(name); }
        catch (Exception e)
        {
            _message = $"{name} cannot be opened: {e.Message}";
            return;
        }
        OpenRequested?.Invoke(project, name);
    }

    // What went wrong with the files, or null.
    private static string? Attempt(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return e.Message;
        }
    }

    private void AskNewProject() => Ask("New project", Shelf!.FreeName("Untitled"), "Create", name =>
    {
        if (Shelf.CheckName(name) is { } problem) return problem;
        if (!SaveNow()) return _message;
        if (Attempt(() => Shelf.Create(name)) is { } failed) return failed;
        OpenProject(name);
        return null;
    });

    private void AskRenameProject(string project) => Ask($"Rename {project}", project, "Rename", name =>
    {
        if (name == project) return null;
        if (Shelf!.CheckName(name, project) is { } problem) return problem;
        return SaveNow() ? Attempt(() => Shelf.Rename(project, name)) : _message;
    });

    private void DuplicateProject(string project)
    {
        if (!SaveNow()) return;
        var copy = Shelf!.FreeName($"{project} copy");
        _message = Attempt(() => Shelf.Duplicate(project, copy)) ?? $"Made {copy}.";
    }

    private void AskDeleteProject(string project) =>
        Confirm($"Delete {project}? A copy stays in the \"deleted\" folder.", "Delete project", () =>
        {
            var open = project == Shelf!.Current;
            _message = Attempt(() => Shelf.Delete(project)) ?? $"Deleted {project}.";
            if (open && Shelf.Current is null) Dirty = false; // or it would be written back
        });

    /// <summary>A project file dropped on this screen is copied into the list.</summary>
    private void ImportProject(string path)
    {
        try { _message = $"Imported {Shelf!.Import(path)}."; }
        catch (Exception) { _message = "That is not a LogicSim project."; }
        _shelfScroll = 0;
    }

    // ---- layout ---------------------------------------------------------------------------

    private void ArrangeProjects(Layout layout)
    {
        layout.Panels.Add(new SKRect(0, 0, _viewport.X, ToolbarHeight));

        var entries = Shelf!.Entries;
        var columns = Math.Max(1, (int)((_viewport.X - CardGap) / (CardWidth + CardGap)));
        var rows = (entries.Count + columns - 1) / columns;
        var length = rows * (CardHeight + CardGap) + CardGap;
        _shelfScroll = Math.Clamp(_shelfScroll, 0, Math.Max(0, length - (_viewport.Y - ToolbarHeight - StatusHeight)));
        var left = (_viewport.X - columns * (CardWidth + CardGap) + CardGap) / 2;

        for (var i = 0; i < entries.Count; i++)
        {
            var name = entries[i].Name;
            var rect = SKRect.Create(left + i % columns * (CardWidth + CardGap),
                ToolbarHeight + CardGap + i / columns * (CardHeight + CardGap) - _shelfScroll, CardWidth, CardHeight);
            if (rect.Bottom < ToolbarHeight || rect.Top > _viewport.Y - StatusHeight) continue;
            layout.Widgets.Add(new Widget(new Command("shelf.open." + name, name, () => OpenProject(name)), rect));

            var x = rect.Right - 88;
            void Small(string id, Action run)
            {
                layout.Widgets.Add(new Widget(new Command($"shelf.{id}.{name}", "", run),
                    SKRect.Create(x, rect.Bottom - 30, 26, 24)));
                x += 28;
            }
            Small("rename", () => AskRenameProject(name));
            Small("duplicate", () => DuplicateProject(name));
            Small("delete", () => AskDeleteProject(name));
        }

        // After the cards, so that it wins over one scrolled beneath it.
        layout.Widgets.Add(new Widget(new Command("shelf.new", "New project…", AskNewProject) { Style = Style.Primary },
            SKRect.Create(_viewport.X - 158, 14, 142, 30)));
        if (Shelf.Current is not null)
            layout.Widgets.Add(new Widget(new Command("shelf.back", "Back", CloseProjects),
                SKRect.Create(_viewport.X - 256, 14, 90, 30)));
        layout.Widgets.Add(new Widget(new Command("shelf.files", "Show files", () => ShowFilesRequested?.Invoke(Shelf.Root)),
            SKRect.Create(_viewport.X - (Shelf.Current is null ? 276 : 374), 14, 110, 30)));
    }

    private void ProjectsMouseDown(Vector2 screen, PointerButton button)
    {
        var layout = Arrange();
        var hit = layout.Widgets.LastOrDefault(w => w.Rect.Contains(screen.X, screen.Y));

        if (_dialog is not null || _menu is not null)
        {
            InterfaceMouseDown(screen, button);
            return;
        }
        if (hit is null) return;
        var id = hit.Command.Id;
        var onHeader = id is "shelf.new" or "shelf.back" or "shelf.files";
        if (!onHeader && (screen.Y < ToolbarHeight || screen.Y > _viewport.Y - StatusHeight)) return;

        if (button == PointerButton.Left)
        {
            _message = "";
            hit.Command.Run();
        }
        else if (button == PointerButton.Right && !onHeader)
        {
            var name = id[(id.IndexOf('.', "shelf.".Length) + 1)..];
            _menu = new Menu(screen, name,
            [
                new Row(null, new Command("open", "Open", () => OpenProject(name)) { Style = Style.Primary }),
                new Row(null, new Command("rename", "Rename…", () => AskRenameProject(name))),
                new Row(null, new Command("duplicate", "Duplicate", () => DuplicateProject(name))),
                new Row(null, new Command("delete", "Delete project…", () => AskDeleteProject(name)) { Style = Style.Danger }),
            ]);
        }
    }

    // ---- drawing --------------------------------------------------------------------------

    private void DrawProjects(SKCanvas canvas, Layout layout)
    {
        var entries = Shelf!.Entries.ToDictionary(e => e.Name);

        canvas.Save();
        canvas.ClipRect(new SKRect(0, ToolbarHeight, _viewport.X, _viewport.Y - StatusHeight));
        foreach (var (command, rect) in layout.Widgets.Where(w => w.Command.Id.StartsWith("shelf.open.")))
            DrawCard(canvas, entries[command.Text], rect);
        foreach (var (command, rect) in layout.Widgets.Where(w => w.Command.Id.StartsWith("shelf.")))
        {
            var icon = command.Id.Split('.')[1] switch
            {
                "rename" => "pencil",
                "duplicate" => "duplicate",
                "delete" => "trash",
                _ => null,
            };
            if (icon is null) continue;
            var hover = _menu is null && _dialog is null && rect.Contains(_mouse.X, _mouse.Y);
            if (hover)
            {
                _fill.Color = Hover;
                canvas.DrawRoundRect(rect, 3, 3, _fill);
            }
            DrawGlyph(canvas, icon, new Vector2(rect.MidX, rect.MidY),
                hover && icon == "trash" ? Danger : Mix(Accent, Text, 0.35f));
        }
        if (entries.Count == 0)
            DrawText(canvas, "No projects yet. Make a new one, or drop a project file here.",
                new Vector2(_viewport.X / 2, ToolbarHeight + 60), Muted, SKTextAlign.Center);
        canvas.Restore();

        foreach (var bar in new[] { layout.Panels[0], new SKRect(0, _viewport.Y - StatusHeight, _viewport.X, _viewport.Y) })
        {
            _fill.Color = Panel;
            canvas.DrawRect(bar, _fill);
            _stroke.Color = Edge;
            _stroke.StrokeWidth = 1;
            canvas.DrawRect(bar, _stroke);
        }
        DrawGlyph(canvas, "folder", new Vector2(24, ToolbarHeight / 2), Mix(Accent, Text, 0.35f));
        DrawText(canvas, "PROJECTS", new Vector2(40, ToolbarHeight / 2 + 4), Text, font: _bold);
        foreach (var widget in layout.Widgets.Where(w => w.Command.Id is "shelf.new" or "shelf.back" or "shelf.files"))
        {
            // Framed like the buttons of the side panels.
            DrawWidget(canvas, widget);
            if (widget.Command.Style == Style.Primary) continue;
            _stroke.Color = Edge;
            _stroke.StrokeWidth = 1;
            canvas.DrawRoundRect(widget.Rect, 3, 3, _stroke);
        }

        DrawText(canvas, "Click a project to open it. Drop a .json project on the window to import it. Show files leads to earlier versions.",
            new Vector2(12, _viewport.Y - 9), Muted);
        if (_message.Length > 0)
            DrawText(canvas, _message, new Vector2(_viewport.X - 12, _viewport.Y - 9), Warning, SKTextAlign.Right);
    }

    private void DrawCard(SKCanvas canvas, ShelfEntry entry, SKRect rect)
    {
        var open = entry.Name == Shelf!.Current;
        var hover = _menu is null && _dialog is null && rect.Contains(_mouse.X, _mouse.Y) &&
                    _mouse.Y > ToolbarHeight && _mouse.Y < _viewport.Y - StatusHeight;

        _fill.Color = Shade;
        canvas.DrawRoundRect(SKRect.Create(rect.Left, rect.Top + 2, rect.Width, rect.Height), 6, 6, _fill);
        _fill.Color = Card;
        canvas.DrawRoundRect(rect, 6, 6, _fill);

        var preview = new SKRect(rect.Left + 6, rect.Top + 6, rect.Right - 6, rect.Top + PreviewHeight);
        _fill.Color = Background;
        canvas.DrawRoundRect(preview, 4, 4, _fill);
        DrawPreview(canvas, entry.Project, preview);

        _stroke.Color = open || hover ? Accent : Edge;
        _stroke.StrokeWidth = open ? 2 : 1;
        canvas.DrawRoundRect(rect, 6, 6, _stroke);

        DrawText(canvas, entry.Name, new Vector2(rect.Left + 10, rect.Top + PreviewHeight + 21), Text);
        var days = (DateTime.Today - entry.Modified.Date).Days;
        var when = days switch
        {
            0 => $"Today {entry.Modified:HH:mm}",
            1 => "Yesterday",
            _ => entry.Modified.ToString("d MMM yyyy"),
        };
        DrawText(canvas, open ? $"Open  ·  {when}" : when, new Vector2(rect.Left + 10, rect.Bottom - 13),
            open ? Accent : Muted, font: _small);
    }

    // A rough picture of the canvas: a block for each part, in its color, and straight wires.
    private void DrawPreview(SKCanvas canvas, Project? project, SKRect area)
    {
        var middle = new Vector2(area.MidX, area.MidY + 4);
        if (project is null)
        {
            DrawText(canvas, "Cannot be read", middle, Danger, SKTextAlign.Center, _small);
            return;
        }

        var circuit = project.Stash ?? project.Canvas;
        var nodes = circuit.Nodes;
        var chips = project.Chips.Count;
        var count = $"{nodes.Count} part{(nodes.Count == 1 ? "" : "s")}  ·  {chips} chip{(chips == 1 ? "" : "s")}";
        DrawText(canvas, count, new Vector2(area.Left + 6, area.Bottom - 6), Muted, font: _small);
        if (nodes.Count == 0)
        {
            DrawText(canvas, "Empty canvas", middle, Low, SKTextAlign.Center, _small);
            return;
        }
        DrawMiniature(canvas, circuit, new SKRect(area.Left, area.Top, area.Right, area.Bottom - 14));
    }

    private void DrawMiniature(SKCanvas canvas, Circuit circuit, SKRect area)
    {
        var nodes = circuit.Nodes;
        if (nodes.Count == 0) return;
        var size = new Vector2(70, 40); // near enough for every part
        var low = new Vector2(nodes.Min(n => n.X), nodes.Min(n => n.Y));
        var high = new Vector2(nodes.Max(n => n.X), nodes.Max(n => n.Y)) + size;
        var scale = Math.Min(0.35f, Math.Min((area.Width - 16) / (high.X - low.X), (area.Height - 16) / (high.Y - low.Y)));
        var shift = new Vector2(area.MidX, area.MidY) - (low + high) / 2 * scale;
        var places = nodes.ToDictionary(n => n.Id, n => new Vector2(n.X, n.Y) * scale + shift);

        _stroke.Color = Low;
        _stroke.StrokeWidth = 1;
        foreach (var wire in circuit.Wires)
        {
            var from = places[wire.From] + new Vector2(size.X, size.Y / 2) * scale;
            var to = places[wire.To] + new Vector2(0, size.Y / 2) * scale;
            canvas.DrawLine(from.X, from.Y, to.X, to.Y, _stroke);
        }
        foreach (var node in nodes)
        {
            _fill.Color = node.Kind switch
            {
                NodeKind.Input => InputColor,
                NodeKind.Output => OutputColor,
                NodeKind.Chip when node.Type == Chip.Nand.Name || Project.IsGate(node.Type) => NandColor,
                NodeKind.Chip => ChipColors[0],
                NodeKind.Label => LabelColor(node.Label),
                NodeKind.Note => NoteColors[(uint)node.Color % NoteColors.Length],
                _ => BusPartColor,
            };
            var at = places[node.Id];
            canvas.DrawRoundRect(SKRect.Create(at.X, at.Y, Math.Max(2, size.X * scale), Math.Max(2, size.Y * scale)), 1.5f, 1.5f, _fill);
        }
    }
}
