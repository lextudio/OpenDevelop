using System.Xml;
using System.Xml.Linq;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Shell;

/// <summary>An element as it was when the user pointed at it. See <see cref="DesignerElementTracker"/>.</summary>
public readonly record struct DesignerElementReference(string Id, string? Name, string Type, int Revision);

/// <summary>
/// Finds an element again after edits that ran in between. An element's id is its path in the tree, so an edit that moves, adds
/// or removes elements can give the id to a neighbour. A designer that queues its edits takes a reference when the user asks for
/// one, and resolves it when the edit's turn comes.
/// </summary>
public sealed class DesignerElementTracker
{
	DesignerElementNode? tree;
	Dictionary<string, DesignerElementNode> nodes = new(StringComparer.Ordinal);
	int revision;

	/// <summary>Takes the tree of a new state. <paramref name="idsMoved"/> says that the edit can have given an id to another
	/// element, which the tree does not show when both have the same type and no name.</summary>
	public void Update(DesignerElementNode? newTree, bool idsMoved = false)
	{
		if (ReferenceEquals(tree, newTree) && !idsMoved)
			return;
		var newNodes = new Dictionary<string, DesignerElementNode>(StringComparer.Ordinal);
		if (newTree != null)
			Index(newTree, newNodes);
		if (idsMoved || nodes.Values.Any(old => !newNodes.TryGetValue(old.Id, out var now) || now.Type != old.Type || NameOf(now) != NameOf(old)))
			revision++;
		tree = newTree;
		nodes = newNodes;
	}

	/// <summary>The element that has <paramref name="id"/> now.</summary>
	public DesignerElementReference Take(string id)
		=> nodes.TryGetValue(id, out var node) ? new(id, NameOf(node), node.Type, revision) : new(id, null, "", revision);

	/// <summary>The id the element has now, or null when it is gone or cannot be told from others.</summary>
	public string? Resolve(DesignerElementReference reference)
	{
		if (reference.Revision == revision)
			return reference.Id;
		if (reference.Name == null)
			// Only the root keeps its place whatever happens below it.
			return tree != null && reference.Id == tree.Id && reference.Type == tree.Type ? reference.Id : null;
		var matches = nodes.Values.Where(node => NameOf(node) == reference.Name && node.Type == reference.Type).Take(2).ToArray();
		return matches.Length == 1 ? matches[0].Id : null;
	}

	/// <summary>Whether every element of one XML text is at the same place in another one: the tree has the same shape, and at most
	/// one element has other attributes or another text. Two elements that changed places would be two such elements.</summary>
	public static bool KeepsPlaces(string before, string after)
	{
		try {
			var old = XDocument.Parse(before).Descendants().ToArray();
			var now = XDocument.Parse(after).Descendants().ToArray();
			return old.Length == now.Length
				&& old.Zip(now).All(pair => pair.First.Name == pair.Second.Name && pair.First.Ancestors().Count() == pair.Second.Ancestors().Count())
				&& old.Zip(now).Count(pair => ContentOf(pair.First) != ContentOf(pair.Second)) <= 1;
		} catch (XmlException) {
			return false;
		}
	}

	static string ContentOf(XElement element)
		=> string.Join("\n", element.Attributes().Select(attribute => attribute.ToString()).Concat(element.Nodes().OfType<XText>().Select(text => text.Value.Trim())));

	static string? NameOf(DesignerElementNode node) => string.IsNullOrEmpty(node.Name) ? null : node.Name;

	static void Index(DesignerElementNode node, Dictionary<string, DesignerElementNode> nodes)
	{
		nodes.TryAdd(node.Id, node);
		foreach (var child in node.Children)
			Index(child, nodes);
	}
}
