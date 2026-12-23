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
