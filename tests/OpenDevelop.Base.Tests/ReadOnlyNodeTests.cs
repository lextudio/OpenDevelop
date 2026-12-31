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

	// The pad asks again when the language of the IDE changes: "References" became "Verweise" only after a restart.
	[Fact]
	public void NodesWithNamesInAnotherLanguage_ReplaceTheOldOnes()
	{
		var project = new ReadOnlyProject("Lib", "/x/Lib", new[] { "A.cs" });
		var root = Tree(project, new Provider(new Node("Metadata"), new Node("References", new Node("System")), new Node("N", new Node("T"))));
		root.IsExpanded = true;
		var shown = root.Children[2];
		shown.IsExpanded = true;

		ReadOnlyNodeLoader.LoadAsync(root, project, new[] { new Provider(new Node("Metadaten"), new Node("Verweise", new Node("System")), new Node("N", new Node("T"))) });

		Assert.Equal(new[] { "Metadaten", "Verweise", "N", "A.cs" }, root.Children.Select(node => node.Name));
		Assert.Same(shown, root.Children[2]);
		Assert.True(shown.IsExpanded);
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

	[Fact]
	public void TypesOfASourceFile_StandBelowItsNestedFiles_AndFollowEveryEdit()
	{
		var customer = new Node("Customer", new Node("id : int"));
		var types = new Types(customer, new Node("Kind"));
		var project = Project(types);
		var file = project.Children[0];
		Assert.Equal(new[] { ProjectBrowserNodeKind.File, ProjectBrowserNodeKind.SourceMember }, file.Children.Select(node => node.Kind));
		file.UpdateIfExpanded();
		Assert.Equal(0, types.Asked);

		file.IsExpanded = true;
		Assert.Equal(new[] { "Form1.Designer.cs", "Customer", "Kind" }, file.Children.Select(node => node.Name));
		var shown = file.Children[1];
		Assert.Equal((ProjectBrowserNodeKind.SourceMember, "/x/Form1.cs", "/x/A.csproj", false), (shown.Kind, shown.FullPath, shown.ProjectPathHint, shown.IsReadOnly));
		shown.IsExpanded = true;
		Assert.Equal("id : int", Assert.Single(shown.Children).Name);

		types.Nodes = new[] { new Node("New"), new Node("Customer", new Node("id : int"), new Node("Save() : void")) };
		file.UpdateIfExpanded();
		Assert.Equal(new[] { "Form1.Designer.cs", "New", "Customer" }, file.Children.Select(node => node.Name));
		Assert.Same(shown, file.Children[2]);
		Assert.Equal(new[] { "id : int", "Save() : void" }, shown.Children.Select(node => node.Name));

		// Without types it has no arrow for them, and gets them back.
		types.Nodes = Array.Empty<Node>();
		file.UpdateIfExpanded();
		Assert.Equal("Form1.Designer.cs", Assert.Single(file.Children).Name);
		types.Nodes = new[] { customer };
		file.UpdateIfExpanded();
		Assert.Equal(2, file.Children.Count);

		// Collapsed, it costs nothing until it is expanded again.
		file.IsExpanded = false;
		int asked = types.Asked;
		types.Nodes = new[] { new Node("Last") };
		file.UpdateIfExpanded();
		Assert.Equal(asked, types.Asked);
		file.IsExpanded = true;
		Assert.Equal(new[] { "Form1.Designer.cs", "Last" }, file.Children.Select(node => node.Name));
	}

	[Fact]
	public void TypesOfASourceFile_StayWhenTheTreeIsBuiltAgain()
	{
		var types = new Types(new Node("Form1", new Node("Load()")));
		var project = Project(types);
		var file = project.Children[0];
		project.MergeFrom(Project(types));
		Assert.Equal(new[] { ProjectBrowserNodeKind.File, ProjectBrowserNodeKind.SourceMember }, file.Children.Select(node => node.Kind));
		Assert.Equal(0, types.Asked);

		file.IsExpanded = true;
		var type = file.Children[1];
		type.IsExpanded = true;
		var updated = Project(types);
		updated.Children[0].Children.Insert(0, new ProjectBrowserNodeModel("Form1.cs.md", "/x/Form1.cs.md", false, ProjectBrowserNodeKind.File));
		project.MergeFrom(updated);
		Assert.Same(file, project.Children[0]);
		Assert.Equal(new[] { "Form1.cs.md", "Form1.Designer.cs", "Form1" }, file.Children.Select(node => node.Name));
		Assert.Same(type, file.Children[2]);
		Assert.Equal("Load()", Assert.Single(type.Children).Name);

		updated = Project(types);
		updated.Children[0].Children.RemoveAt(0);
		project.MergeFrom(updated);
		Assert.Same(type, Assert.Single(file.Children));
	}

	[Fact]
	public void ExpandAll_ReadsNoFileThatHasOnlyTypes()
	{
		var types = new Types(new Node("A"));
		var project = Project(types);
		project.Children[0].Children.RemoveAt(0);
		project.SetExpandedRecursive(true);
		Assert.True(project.IsExpanded);
		Assert.False(project.Children[0].IsExpanded);
		Assert.Equal(0, types.Asked);

		// The nested file is to be seen.
		project = Project(types);
		project.SetExpandedRecursive(true);
		Assert.Equal(new[] { "Form1.Designer.cs", "A" }, project.Children[0].Children.Select(node => node.Name));
	}

	static ProjectBrowserNodeModel Project(Types types)
	{
		var project = new ProjectBrowserNodeModel("A", "/x/A.csproj", false, ProjectBrowserNodeKind.Project);
		var file = new ProjectBrowserNodeModel("Form1.cs", "/x/Form1.cs", false, ProjectBrowserNodeKind.File, projectPathHint: "/x/A.csproj");
		file.Children.Add(new ProjectBrowserNodeModel("Form1.Designer.cs", "/x/Form1.Designer.cs", false, ProjectBrowserNodeKind.File));
		ReadOnlyNodeLoader.ShowMembers(file, types.GetAsync);
		project.Children.Add(file);
		return project;
	}

	sealed class Types(params Node[] nodes)
	{
		public Node[] Nodes { get; set; } = nodes;
		public int Asked { get; private set; }

		public Task<IReadOnlyList<IReadOnlyNode>> GetAsync()
		{
			Asked++;
			return Task.FromResult<IReadOnlyList<IReadOnlyNode>>(Nodes);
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
