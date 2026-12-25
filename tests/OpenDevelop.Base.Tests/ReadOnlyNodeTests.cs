using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What add-ins show below an opened assembly in the Projects pad.</summary>
public sealed class ReadOnlyNodeTests
{
	[Fact]
	public void NodesOfAddIns_StandFirst_AreAskedForOnce_AndSurviveARefresh()
	{
		var table = new Node("Tables");
		var metadata = new Node("Metadata", table);
		var project = new ReadOnlyProject("Lib", "/x/Lib", new[] { "A.cs", "B.cs" });
		var provider = new Provider(metadata, new Node("Resources"));
		var root = Tree(project, provider);
		Assert.Equal(0, provider.Asked);

		root.IsExpanded = true;
		root.IsExpanded = false;
		root.IsExpanded = true;
		Assert.Equal(1, provider.Asked);
		Assert.Equal(new[] { "Metadata", "Resources", "A.cs", "B.cs" }, root.Children.Select(node => node.Name));

		var shown = root.Children[0];
		Assert.Single(shown.Children); // the place holder, so that it can be expanded
		Assert.Empty(root.Children[1].Children);
		shown.IsExpanded = true;
		Assert.Same(table, Assert.Single(shown.Children).Source);

		// The solution changed: the pad builds a new tree and merges it.
		root.MergeFrom(Tree(new ReadOnlyProject("Lib", "/x/Lib", new[] { "A.cs", "C.cs" }), provider));
		Assert.Equal(new[] { "Metadata", "Resources", "A.cs", "C.cs" }, root.Children.Select(node => node.Name));
		Assert.Same(shown, root.Children[0]);
		Assert.Same(table, Assert.Single(shown.Children).Source);
		Assert.Equal(1, metadata.Asked);
	}

	[Fact]
	public void ExpandAll_LeavesNodesOfAddInsClosed()
	{
		var metadata = new Node("Metadata", new Node("Tables"));
		var root = Tree(new ReadOnlyProject("Lib", "/x/Lib", new[] { "A.cs" }), new Provider(metadata));
		root.IsExpanded = true;
		root.SetExpandedRecursive(true);
		Assert.False(root.Children[0].IsExpanded);
		Assert.Equal(0, metadata.Asked);
	}

	[Fact]
	public void AProviderThatFails_DoesNotHideTheOthers()
	{
		var root = Tree(new ReadOnlyProject("Lib", "/x/Lib", new[] { "A.cs" }), new Provider(null!), new Provider(new Node("Resources")));
		root.IsExpanded = true;
		Assert.Equal(new[] { "Resources", "A.cs" }, root.Children.Select(node => node.Name));
	}

	[Fact]
	public void FilesStandInTheSourceFolder_WhichIsClosed()
	{
		var root = ProjectBrowserTreeBuilder.BuildReadOnlyTree(new ReadOnlyProject("Lib", "/x/Lib", new[] { "Program.cs", "Lib/Sub/B.cs", "Lib/A.cs" }));
		var source = Assert.Single(root.Children);
		Assert.Equal(ProjectBrowserNodeKind.ReadOnlySource, source.Kind);
		Assert.False(source.IsExpanded);
		Assert.Equal(new[] { "Lib", "Program.cs" }, source.Children.Select(node => node.Name));
		Assert.Equal(new[] { "Sub", "A.cs" }, source.Children[0].Children.Select(node => node.Name));

		// A .wasm or .pdb file has no code.
		Assert.Empty(ProjectBrowserTreeBuilder.BuildReadOnlyTree(new ReadOnlyProject("Lib.pdb", "/x/Lib.pdb", Array.Empty<string>())).Children);
	}

	[Fact]
	public void OtherNodesOfTheSameProject_KeepWhatIsExpanded()
	{
		var project = new ReadOnlyProject("Lib", "/x/Lib", new[] { "A.cs" });
		var root = Tree(project, new Provider(new Node("N", new Node("Hidden"), new Node("T", new Node("M"))), new Node("Closed", new Node("X"))));
		root.IsExpanded = true;
		var ns = root.Children[0];
		ns.IsExpanded = true;
		var type = ns.Children[1];
		type.IsExpanded = true;
		root.Children[1].IsExpanded = true;
		root.Children[1].IsExpanded = false;

		var member = new Node("M2");
		var closed = new Node("Closed", new Node("Y"));
		ReadOnlyNodeLoader.LoadAsync(root, project, new[] { new Provider(new Node("N", new Node("T", member)), closed) });
		Assert.Equal(new[] { "N", "Closed", "A.cs" }, root.Children.Select(node => node.Name));
		Assert.Same(ns, root.Children[0]);
		Assert.Same(type, Assert.Single(ns.Children));
		Assert.Same(member, Assert.Single(type.Children).Source);
		// What is closed is asked for again when it is expanded.
		Assert.Equal(0, closed.Asked);
		root.Children[1].IsExpanded = true;
		Assert.Equal("Y", Assert.Single(root.Children[1].Children).Name);
	}

	[Fact]
	public void AssemblyDecompiledWithOtherOptions_IsShownAsBefore()
	{
		var old = ProjectBrowserTreeBuilder.BuildReadOnlyTree(new ReadOnlyProject("Lib", "/x/Lib-1", new[] { "Lib/A.cs", "Other/B.cs" }));
		var node = new ProjectBrowserNodeModel("Metadata", "", true, ProjectBrowserNodeKind.ReadOnlyNode) { Source = new Node("Metadata") };
		old.LoadChildrenAsync = null;
		old.Children.Insert(0, node);
		old.IsExpanded = old.Children[1].IsExpanded = old.Children[1].Children[0].IsExpanded = true;

		var shown = ProjectBrowserTreeBuilder.BuildReadOnlyTree(new ReadOnlyProject("Lib", "/x/Lib-2", new[] { "Lib/A.cs", "Other/B.cs" }));
		shown.TakeOver(old);
		Assert.True(shown.IsExpanded);
		Assert.Same(node, shown.Children[0]);
		Assert.True(shown.Children[1].IsExpanded);
		Assert.Equal(new[] { true, false }, shown.Children[1].Children.Select(folder => folder.IsExpanded));
	}

	[Fact]
	public void ProjectThatReplacesAnother_IsOneChange()
	{
		var old = new ReadOnlyProject("Lib", "/x/Replaced", Array.Empty<string>());
		var project = new ReadOnlyProject("Lib", "/x/Replaced", Array.Empty<string>());
		var seen = new List<ReadOnlyProject>();
		int changes = 0;
		void Changed(object? sender, EventArgs e) { changes++; seen.AddRange(ReadOnlyProjects.Items.Where(item => item.Folder == old.Folder)); }
		Assert.True(ReadOnlyProjects.Open(old));
		ReadOnlyProjects.Changed += Changed;
		try {
			Assert.False(ReadOnlyProjects.Open(project));
			Assert.True(ReadOnlyProjects.Open(project, new[] { old }));
			Assert.Same(project, Assert.Single(seen));
			Assert.Equal(1, changes);
		} finally {
			ReadOnlyProjects.Changed -= Changed;
			ReadOnlyProjects.Close(old);
			ReadOnlyProjects.Close(project);
		}
	}

	static ProjectBrowserNodeModel Tree(ReadOnlyProject project, params IReadOnlyNodeProvider[] providers)
	{
		var root = new ProjectBrowserNodeModel(project.Name, project.Folder, true, ProjectBrowserNodeKind.ReadOnlyProject) {
			LoadChildrenAsync = node => ReadOnlyNodeLoader.LoadAsync(node, project, providers)
		};
		foreach (var file in project.Files)
			root.Children.Add(new ProjectBrowserNodeModel(file, project.Folder + "/" + file, false, ProjectBrowserNodeKind.ReadOnlyFile));
		return root;
	}

	sealed class Provider(params IReadOnlyNode[] nodes) : IReadOnlyNodeProvider
	{
		public int Asked { get; private set; }

		public Task<IReadOnlyList<IReadOnlyNode>> GetNodesAsync(ReadOnlyProject project, CancellationToken cancellationToken)
		{
			Asked++;
			return nodes != null ? Task.FromResult<IReadOnlyList<IReadOnlyNode>>(nodes) : throw new InvalidOperationException();
		}
	}

	sealed class Node(string name, params IReadOnlyNode[] children) : IReadOnlyNode
	{
		public int Asked { get; private set; }
		public string Name => name;
		public ImageSource? Icon => null;
		public bool HasChildren => children.Length > 0;
		public void Open() { }
		public ContextMenu? CreateContextMenu() => null;

		public Task<IReadOnlyList<IReadOnlyNode>> GetChildrenAsync(CancellationToken cancellationToken)
		{
			Asked++;
			return Task.FromResult<IReadOnlyList<IReadOnlyNode>>(children);
		}
	}
}
