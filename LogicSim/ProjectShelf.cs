using LogicSim.Core;

namespace LogicSim;

/// <summary>A project as it is listed. <see cref="Project"/> is null if its file cannot be read.</summary>
public sealed record ShelfEntry(string Name, DateTime Modified, Project? Project);

/// <summary>
/// The user's projects, one file each, named after the project. Deleting one only moves it aside.
/// </summary>
public sealed class ProjectShelf
{
    public const int NameLimit = 24;
    private const string FirstName = "My project";

    private readonly string _root;
    private IReadOnlyList<ShelfEntry>? _entries;
    private FileStream? _claim; // held on the open project, so that a second window stays off it

    public ProjectShelf(string root)
    {
        _root = root;
        if (Directory.Exists(Folder)) return;
        Directory.CreateDirectory(Folder);
        // There used to be only one project. It becomes the first; the old file is left as it was.
        var single = Path.Combine(root, "project.json");
        if (File.Exists(single)) File.Copy(single, PathOf(FirstName));
    }

    private const int BackupsKept = 10;

    /// <summary>Where everything is: the projects, the deleted ones and the backups.</summary>
    public string Root => _root;

    private string Folder => Path.Combine(_root, "projects");
    private string LastFile => Path.Combine(_root, "last.txt");

    /// <summary>The project that is open; null if none is, as after deleting it.</summary>
    public string? Current { get; private set; }

    public string PathOf(string name) => Path.Combine(Folder, name + ".json");

    /// <summary>Newest first. Read once, until something changes or <see cref="Refresh"/> is called.</summary>
    public IReadOnlyList<ShelfEntry> Entries => _entries ??= new DirectoryInfo(Folder).GetFiles("*.json")
        .OrderByDescending(f => f.LastWriteTime).ThenBy(f => f.Name)
        .Select(f =>
        {
            var name = Path.GetFileNameWithoutExtension(f.Name);
            Project? project = null;
            try { project = Load(name); }
            catch (Exception) { } // listed all the same, so that it can be seen and dealt with
            return new ShelfEntry(name, f.LastWriteTime, project);
        }).ToArray();

    public void Refresh() => _entries = null;

    /// <summary>Which project to start with: the one open last, or else the newest. Makes one if there is none.</summary>
    public string StartingName()
    {
        if (File.Exists(LastFile) && File.ReadAllText(LastFile).Trim() is { Length: > 0 } last && File.Exists(PathOf(last)))
            return last;
        if (Entries.Count == 0) Create(FirstName);
        return Entries[0].Name;
    }

    public Project Load(string name) =>
        File.Exists(PathOf(name)) ? Project.Load(PathOf(name)) : throw new FileNotFoundException("The project is gone.");

    /// <summary>
    /// Records which project is open and keeps a copy of how it was. Throws if another window has it open,
    /// since the two would keep overwriting each other.
    /// </summary>
    public void Open(string name)
    {
        if (_claim is null || !string.Equals(name, Current, StringComparison.OrdinalIgnoreCase)) // not ours already
        {
            var claim = Claim(name) ?? throw new IOException("it is open in another window.");
            _claim?.Dispose();
            _claim = claim;
        }
        Current = name;
        try
        {
            File.WriteAllText(LastFile, name);
            BackUp(name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it can be worked on without
    }

    /// <summary>Lets go of the open project.</summary>
    public void Close()
    {
        _claim?.Dispose();
        _claim = null;
        Current = null;
    }

    // Windows lets go of the file when the program ends, however that comes about.
    private FileStream? Claim(string name)
    {
        try
        {
            return new FileStream(PathOf(name) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Delete, 1,
                FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether another window has the project open.</summary>
    public bool IsBusy(string name)
    {
        if (name == Current) return false;
        using var claim = Claim(name);
        return claim is null;
    }

    private void DemandFree(string name)
    {
        if (IsBusy(name)) throw new InvalidOperationException($"{name} is open in another window.");
    }

    private string BackupsOf(string name) => Path.Combine(_root, "backups", name);

    // One copy for each time a project was opened and had changed since the one before.
    private void BackUp(string name)
    {
        var folder = Directory.CreateDirectory(BackupsOf(name));
        var kept = folder.GetFiles("*.json").OrderByDescending(f => f.Name).ToArray();
        var now = File.ReadAllBytes(PathOf(name));
        if (kept.Length > 0 && kept[0].Length == now.Length && File.ReadAllBytes(kept[0].FullName).AsSpan().SequenceEqual(now)) return;
        File.WriteAllBytes(Path.Combine(folder.FullName, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"), now);
        foreach (var old in kept.Skip(BackupsKept - 1)) old.Delete();
    }

    /// <summary>Why a project cannot have this name, or null if it can. <paramref name="own"/> is its present name.</summary>
    public string? CheckName(string name, string? own = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return "A project needs a name.";
        if (name.Length > NameLimit) return "That name is too long.";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.') || IsDevice(name))
            return "That name cannot be used for a file.";
        if (!string.Equals(name, own, StringComparison.OrdinalIgnoreCase) && File.Exists(PathOf(name)))
            return "There is already a project with that name.";
        return null;
    }

    // Windows keeps these for itself, with or without an extension.
    private static bool IsDevice(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" ||
               stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsAsciiDigit(stem[3]);
    }

    /// <summary>The name, or if it is taken, the name with the first number that is free.</summary>
    public string FreeName(string wanted)
    {
        var name = string.Concat(wanted.Split(Path.GetInvalidFileNameChars())).Trim();
        if (name.Length > NameLimit) name = name[..NameLimit];
        name = name.TrimEnd(' ', '.');
        if (name.Length == 0 || IsDevice(name)) name = "Project";
        for (var i = 1; ; i++)
        {
            var end = i == 1 ? "" : $" {i}";
            var tried = name[..Math.Min(name.Length, NameLimit - end.Length)].TrimEnd() + end;
            if (!File.Exists(PathOf(tried))) return tried;
        }
    }

    private void Demand(string name, string? own = null)
    {
        if (CheckName(name, own) is { } problem) throw new InvalidOperationException(problem);
    }

    public void Create(string name)
    {
        Demand(name);
        new Project().Save(PathOf(name));
        Refresh();
    }

    public void Rename(string name, string newName)
    {
        if (name == newName) return;
        Demand(newName, name);
        DemandFree(name);
        File.Move(PathOf(name), PathOf(newName));
        if (Directory.Exists(BackupsOf(name)) && !Directory.Exists(BackupsOf(newName)))
            Directory.Move(BackupsOf(name), BackupsOf(newName));
        if (Current == name) Open(newName);
        Refresh();
    }

    public void Duplicate(string name, string copy)
    {
        Demand(copy);
        File.Copy(PathOf(name), PathOf(copy));
        File.SetLastWriteTime(PathOf(copy), DateTime.Now);
        Refresh();
    }

    public void Delete(string name)
    {
        DemandFree(name);
        var bin = Path.Combine(_root, "deleted");
        Directory.CreateDirectory(bin);
        File.Move(PathOf(name), Path.Combine(bin, $"{name} {DateTime.Now:yyyyMMdd-HHmmss-fff}.json"));
        if (Current == name) Close();
        Refresh();
    }

    /// <summary>Copies a project file from elsewhere in, and says what it is called here.</summary>
    public string Import(string path)
    {
        Project.Deserialize(File.ReadAllText(path)); // throws if it is not a project
        var name = FreeName(Path.GetFileNameWithoutExtension(path));
        File.Copy(path, PathOf(name));
        File.SetLastWriteTime(PathOf(name), DateTime.Now);
        Refresh();
        return name;
    }
}
