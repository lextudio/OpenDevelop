using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Shell;

/// <summary>What is selected after elements were removed, and after Undo and Redo. An element's id is its path in the tree, so the
/// ids of a selection mean the same elements only in the text they were taken with.</summary>
public sealed class DesignerSelectionSteps
{
	sealed record Step(string Before, string After, string[] SelectedBefore, string[] SelectedAfter);
	readonly List<Step> steps = new();

	/// <summary>An edit made <paramref name="after"/> out of the text <paramref name="before"/>.</summary>
	public void Add(string before, string after, IEnumerable<string> selectedBefore, IEnumerable<string> selectedAfter)
	{
		if (before != after)
			steps.Add(new(before, after, selectedBefore.ToArray(), selectedAfter.ToArray()));
	}

	/// <summary>The selection that goes with a step back or forward between two texts; empty when none is known.</summary>
	public IReadOnlyList<string> Find(bool undo, string from, string to)
		=> (undo ? steps.FindLast(step => step.After == from && step.Before == to)?.SelectedBefore
			: steps.FindLast(step => step.Before == from && step.After == to)?.SelectedAfter) ?? Array.Empty<string>();

	/// <summary>The innermost element that held all the removed ones and is still there: a Paste goes where they were.</summary>
	/// <param name="before">The tree with the removed elements.</param>
	/// <param name="now">The tree without them.</param>
	public static string? ContainerOf(DesignerElementNode? before, IReadOnlyCollection<string> removed, DesignerElementNode? now)
	{
		if (before == null || now == null || removed.Count == 0)
			return null;
		var containers = removed.Select(id => Containers(before, id)).ToArray();
		return containers[0].FirstOrDefault(node => !removed.Contains(node.Id) && containers.All(others => others.Contains(node))
			&& Find(now, node.Id) is { IsDesignable: true } left && left.Type == node.Type)?.Id;
	}

	/// <summary>The elements around one, the innermost first.</summary>
	static List<DesignerElementNode> Containers(DesignerElementNode root, string id)
	{
		var path = new List<DesignerElementNode>();
		Visit(root);
		return path;

		bool Visit(DesignerElementNode node)
		{
			if (node.Id == id)
				return true;
			if (!node.Children.Any(Visit))
				return false;
			path.Add(node);
			return true;
		}
	}

	static DesignerElementNode? Find(DesignerElementNode node, string id)
		=> node.Id == id ? node : node.Children.Select(child => Find(child, id)).FirstOrDefault(found => found != null);
}
