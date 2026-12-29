using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Files created, deleted or renamed outside the IDE show in the Projects pad by themselves.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class ProjectFilesChangedTests : IDisposable
{
    readonly string directory = Directory.CreateTempSubdirectory("od-files-").FullName;

    public void Dispose() => Directory.Delete(directory, true);

    [Fact]
    public async Task TheWatcherReportsProjectFilesAndNotBuildOutput()
    {
        foreach (var name in new[] { "src", "obj", "bin", ".git", "node_modules" })
            Directory.CreateDirectory(Path.Combine(directory, name));
        File.WriteAllText(Path.Combine(directory, "Old.cs"), "");
        var reported = new BlockingCollection<IReadOnlyCollection<string>>();
        // The nested directory is covered by the outer one, and one that does not exist is no error.
        using var watcher = new ProjectDirectoryWatcher([directory, Path.Combine(directory, "src"), Path.Combine(directory, "gone")], reported.Add, TimeSpan.FromMilliseconds(200));
        await watcher.Started;

        File.WriteAllText(Path.Combine(directory, "obj", "Generated.cs"), "");
        File.WriteAllText(Path.Combine(directory, "bin", "App.dll"), "");
        File.WriteAllText(Path.Combine(directory, ".git", "index"), "");
        File.WriteAllText(Path.Combine(directory, "node_modules", "x.js"), "");
        File.WriteAllText(Path.Combine(directory, "src", "New.cs"), "");
        File.Move(Path.Combine(directory, "Old.cs"), Path.Combine(directory, "Renamed.cs"));

        var names = new HashSet<string>();
        while (!names.IsSupersetOf(["New.cs", "Old.cs", "Renamed.cs"])) {
            Assert.True(reported.TryTake(out var paths, 10000, TestContext.Current.CancellationToken), "Reported only " + string.Join(", ", names));
            names.UnionWith(paths.Select(path => Path.GetFileName(path)!));
        }
        Assert.DoesNotContain(names, name => name is "Generated.cs" or "App.dll" or "index" or "x.js");
    }

    [Fact]
    public async Task TheWatcherNamesTheSourcesThatWereWritten()
    {
        foreach (var name in new[] { "obj", "moved" })
            Directory.CreateDirectory(Path.Combine(directory, name));
        foreach (var name in new[] { "Written.cs", "Replaced.vb", "Notes.txt", "Same.cs", "moved/Inner.cs" })
            File.WriteAllText(Path.Combine(directory, name), "");
        var changed = new BlockingCollection<IReadOnlyCollection<string>>();
        var written = new BlockingCollection<IReadOnlyCollection<string>>();
        using var watcher = new ProjectDirectoryWatcher([directory], changed.Add, TimeSpan.FromMilliseconds(200), sourcesWritten: written.Add);
        await watcher.Started;

        File.WriteAllText(Path.Combine(directory, "Written.cs"), "class C { }");
        File.WriteAllText(Path.Combine(directory, "Notes.txt"), "text");
        File.WriteAllText(Path.Combine(directory, "obj", "Generated.cs"), "class G { }");
        File.WriteAllText(Path.Combine(directory, "new"), "Class R : End Class");
        File.Move(Path.Combine(directory, "new"), Path.Combine(directory, "Replaced.vb"), overwrite: true);
        Directory.Move(Path.Combine(directory, "moved"), Path.Combine(directory, "there"));

        var names = new HashSet<string>();
        while (!names.IsSupersetOf(["Written.cs", "Replaced.vb", "Inner.cs"])) {
            Assert.True(written.TryTake(out var paths, 10000, TestContext.Current.CancellationToken), "Named only " + string.Join(", ", names));
            names.UnionWith(paths.Select(path => Path.GetFileName(path)!));
        }
        Assert.Equal(3, names.Count);
        // A file that was only written is not one that came or went. macOS also calls a file that was made a moment ago new.
        if (!OperatingSystem.IsMacOS())
            Assert.DoesNotContain(changed.ToArray().SelectMany(paths => paths), path => path.EndsWith("Written.cs") || path.EndsWith("Notes.txt"));
    }

    static ProjectBrowserNodeModel Node(string name, params ProjectBrowserNodeModel[] children)
    {
        var node = new ProjectBrowserNodeModel(name, "/" + name, children.Length > 0, children.Length > 0 ? ProjectBrowserNodeKind.Folder : ProjectBrowserNodeKind.File);
        foreach (var child in children)
            node.Children.Add(child);
        return node;
    }

    static string Describe(ProjectBrowserNodeModel node) => node.Name + (node.Children.Count > 0 ? "(" + string.Join(" ", node.Children.Select(Describe)) + ")" : "");

    [Fact]
    public void ANewTreeIsMergedIntoTheShownOne()
    {
        var folder = Node("folder", Node("b"), Node("d"));
        folder.IsExpanded = true;
        var shown = Node("root", folder, Node("gone"), Node("x"), Node("y"));
        var x = shown.Children[2];

        shown.MergeFrom(Node("root", Node("folder", Node("a"), Node("b"), Node("c"), Node("d")), Node("y"), Node("x"), Node("z")));

        Assert.Equal("root(folder(a b c d) y x z)", Describe(shown));
        Assert.Same(folder, shown.Children[0]);
        Assert.True(folder.IsExpanded);
        Assert.Same(x, shown.Children[2]);
    }

    [Fact]
    public void MergingAnEqualTreeLeavesTheViewAlone()
    {
        var shown = Node("root", Node("folder", Node("a"), Node("b")), Node("x"));
        var changes = new List<NotifyCollectionChangedAction>();
        shown.Children.CollectionChanged += (_, e) => changes.Add(e.Action);
        shown.Children[0].Children.CollectionChanged += (_, e) => changes.Add(e.Action);

        shown.MergeFrom(Node("root", Node("folder", Node("a"), Node("b")), Node("x")));

        Assert.Empty(changes);
    }
}
