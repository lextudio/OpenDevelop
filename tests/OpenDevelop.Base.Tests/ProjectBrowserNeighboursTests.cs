using System.Linq;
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

		Assert.Equal(expected, string.Join(" ", ProjectBrowserViewModel.Neighbours([solution], node).Select(neighbour => neighbour.Name)));
	}

	static ProjectBrowserNodeModel Node(string name, params ProjectBrowserNodeModel[] children)
	{
		var node = new ProjectBrowserNodeModel(name, "/" + name, children.Length > 0, children.Length > 0 ? ProjectBrowserNodeKind.Folder : ProjectBrowserNodeKind.File);
		foreach (var child in children)
			node.Children.Add(child);
		return node;
	}
}
