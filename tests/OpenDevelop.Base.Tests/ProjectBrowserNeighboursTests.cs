using System.Linq;
using System.Reflection;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ProjectBrowserNeighboursTests
{
	[Theory]
	[InlineData("b", "c a P Q S")]
	[InlineData("c", "b a P Q S")]
	[InlineData("d", "Q P S")] // the only file of its project
	public void TheNodeBesideADeletedOneIsSelected(string deleted, string expected)
	{
		var solution = Node("S", Node("P", Node("a"), Node("b"), Node("c")), Node("Q", Node("d")));
		var node = solution.Children.SelectMany(project => project.Children).Single(file => file.Name == deleted);

		Assert.Equal(expected, string.Join(" ", ProjectBrowserNodeModel.Neighbours([solution], node).Select(neighbour => neighbour.Name)));
	}

	[Fact]
	public void ARenamedSolutionFolderKeepsItsNode()
	{
		ISolutionItem first = DispatchProxy.Create<ISolutionFolder, NoSolutionFolder>(), second = DispatchProxy.Create<ISolutionFolder, NoSolutionFolder>();
		var solution = Solution(Folder("A", first), Folder("B", second));
		var renamed = solution.Children[0];
		renamed.IsExpanded = false;
		ProjectBrowserNodeModel[] updated = [Solution(Folder("B", second), Folder("C", first))];

		ProjectBrowserNodeModel.RenameSolutionFolders([solution], updated);
		solution.MergeFrom(updated[0]);

		Assert.Equal("B C", string.Join(" ", solution.Children.Select(node => node.Name)));
		Assert.Same(renamed, solution.Children[1]);
		Assert.False(renamed.IsExpanded);

		static ProjectBrowserNodeModel Folder(string name, ISolutionItem folder) => new(name, "", true, ProjectBrowserNodeKind.SolutionFolder, folder, isExpanded: true);

		static ProjectBrowserNodeModel Solution(params ProjectBrowserNodeModel[] folders)
		{
			var node = new ProjectBrowserNodeModel("S", "/S", true, ProjectBrowserNodeKind.Solution);
			foreach (var folder in folders)
				node.Children.Add(folder);
			return node;
		}
	}

	public class NoSolutionFolder : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? method, object?[]? arguments) => throw new System.NotSupportedException();
	}

	static ProjectBrowserNodeModel Node(string name, params ProjectBrowserNodeModel[] children)
	{
		var node = new ProjectBrowserNodeModel(name, "/" + name, children.Length > 0, children.Length > 0 ? ProjectBrowserNodeKind.Folder : ProjectBrowserNodeKind.File);
		foreach (var child in children)
			node.Children.Add(child);
		return node;
	}
}
