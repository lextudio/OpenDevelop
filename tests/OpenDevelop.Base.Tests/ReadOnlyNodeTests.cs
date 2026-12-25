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
