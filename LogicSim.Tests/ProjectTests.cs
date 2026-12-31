using LogicSim.Core;
using Xunit;

namespace LogicSim.Tests;

public sealed class ProjectTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("logicsim").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void TheOldSingleProjectBecomesTheFirstAndIsKept()
    {
        var old = Path.Combine(_root, "project.json");
        new Project().Save(old);

        var shelf = new ProjectShelf(_root);

        Assert.Equal("My project", shelf.StartingName());
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void ProjectsCanBeMadeRenamedCopiedAndDeleted()
    {
        var shelf = new ProjectShelf(_root);
        shelf.Create("One");
        shelf.Open("One");
        shelf.Rename("One", "Two");
        shelf.Duplicate("Two", shelf.FreeName("Two copy"));

        Assert.Equal("Two", shelf.Current);
        Assert.Equal(["Two", "Two copy"], shelf.Entries.Select(e => e.Name).Order());

        shelf.Delete("Two");

        Assert.Null(shelf.Current);
        Assert.Equal("Two copy", shelf.StartingName());
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "deleted")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("..\\up")]
    [InlineData("CON")]
    [InlineData("ends.")]
    [InlineData("taken")]
    public void NamesThatCannotBeFilesAreRefused(string name)
    {
        var shelf = new ProjectShelf(_root);
        shelf.Create("Taken");

        Assert.NotNull(shelf.CheckName(name));
    }

    [Fact]
    public void ADamagedProjectIsStillListed()
    {
        var shelf = new ProjectShelf(_root);
        File.WriteAllText(shelf.PathOf("Broken"), "not a project");

        Assert.Null(Assert.Single(shelf.Entries).Project);
        Assert.ThrowsAny<Exception>(() => shelf.Import(shelf.PathOf("Broken")));
    }

    [Fact]
    public void AProjectOpenInOneWindowIsKeptFromOthers()
    {
        var first = new ProjectShelf(_root);
        first.Create("One");
        first.Create("Two");
        first.Open("One");
        var second = new ProjectShelf(_root);

        Assert.True(second.IsBusy("One"));
        Assert.Throws<IOException>(() => second.Open("One"));
        Assert.Throws<InvalidOperationException>(() => second.Rename("One", "Three"));
        Assert.Throws<InvalidOperationException>(() => second.Delete("One"));
        Assert.Null(second.Current);
        Assert.Equal(["One", "Two"], second.Entries.Select(e => e.Name).Order()); // it can still be seen

        first.Rename("One", "ONE"); // its own claim is not in its way
        Assert.Equal("ONE", first.Current);
        first.Open("Two");
        second.Open("One");
        Assert.Equal("One", second.Current);
        first.Close();
        second.Close();
    }

    [Fact]
    public void OpeningKeepsTheLastTenVersions()
    {
        var shelf = new ProjectShelf(_root);
        shelf.Create("One");
        string[] Backups() => Directory.GetFiles(Path.Combine(_root, "backups", "One"));
        shelf.Open("One");
        shelf.Open("One"); // nothing changed since
        Assert.Single(Backups());

        for (var i = 0; i < 12; i++)
        {
            var project = shelf.Load("One");
            project.Canvas.Add(NodeKind.Led, i, 0);
            project.Save(shelf.PathOf("One"));
            shelf.Open("One");
            Thread.Sleep(2); // they are named after the time
        }
        Assert.Equal(10, Backups().Length);
        Assert.Contains(Backups(), b => Project.Load(b).Canvas.Nodes.Count == 12);
        shelf.Close();
    }

    private const string Pins = """{"Id":1,"Kind":"Input","Label":"a"},{"Id":2,"Kind":"Output","Label":"q"}""";
    private const string Joined = """{"From":1,"FromPin":0,"To":2,"ToPin":0}""";

    [Theory]
    [InlineData(Joined + "," + Joined)]
    [InlineData(Joined)]
    public void SmallDamageToAFileIsRepaired(string wires)
    {
        var project = Project.Deserialize($$"""{ "Chips": [], "Canvas": { "NextId": 1, "Nodes": [{{Pins}}], "Wires": [{{wires}}] } }""");
        using var editor = new Editor(project);

        Assert.Single(project.Canvas.Wires);
        Assert.Equal(3, project.Canvas.Add(NodeKind.Led, 0, 0).Id); // not one that is taken
    }

    [Theory]
    [InlineData("""{"Id":1,"Kind":"Input","Label":"a"},{"Id":1,"Kind":"Led"}""", "")]
    [InlineData("""{"Id":1,"Kind":"Input","Label":null}""", "")]
    [InlineData(Pins, "\"Editing\": \"GONE\",")]
    public void ADamagedFileIsRefusedRatherThanOpened(string nodes, string rest) =>
        Assert.Throws<System.Text.Json.JsonException>(() =>
            Project.Deserialize($$"""{ "Chips": [], {{rest}} "Canvas": { "NextId": 3, "Nodes": [{{nodes}}], "Wires": [] } }"""));

    [Theory]
    [InlineData("@led")]
    [InlineData("gate:AND")]
    public void AChipCannotTakeTheNameOfABuiltInPart(string name) => Assert.NotNull(new Project().CheckNewChip(name));

    [Fact]
    public void DeletingTheOpenProjectFromTheScreenDoesNotBringItBack()
    {
        var shelf = new ProjectShelf(_root);
        shelf.Create("One");
        shelf.Open("One");
        using var editor = new Editor(shelf.Load("One")) { Shelf = shelf };
        editor.SaveRequested += () =>
        {
            if (shelf.Current is { } name) editor.Project.Save(shelf.PathOf(name));
            editor.Dirty = false;
        };
        editor.ShowProjects();

        var delete = editor.ButtonPosition("shelf.delete.One");
        editor.MouseDown(delete, PointerButton.Left);
        editor.MouseUp(delete, PointerButton.Left);
        editor.KeyDown(EditorKey.Enter);
        editor.KeyDown(EditorKey.Escape); // nothing to go back to

        Assert.Empty(shelf.Entries);
        Assert.True(editor.ShowingProjects);
        Assert.False(editor.Dirty);
    }
}
