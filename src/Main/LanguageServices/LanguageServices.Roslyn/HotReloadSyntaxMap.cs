#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.CodeAnalysis;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn;

/// <summary>
/// Pairs the syntax of an edited method with the syntax it had in the running generation. With it the compiler updates the
/// lambdas, closures, locals and await points that are still there. Without it, every edit of a method gets lambdas of its
/// own, and a delegate the application already holds (a <c>MapGet</c> route, an event handler) keeps running the old code.
/// </summary>
sealed class HotReloadSyntaxMap
{
	readonly Dictionary<SyntaxNode, SyntaxNode> previousByCurrent = new();

	/// <summary>The node of the running generation that <paramref name="current"/> replaces, or null for a new one.</summary>
	public SyntaxNode? Previous(SyntaxNode current) => previousByCurrent.GetValueOrDefault(current);

	public void Add(SyntaxNode previous, SyntaxNode current)
	{
		if (previous.RawKind != current.RawKind)
			return;
		if (previous == current || string.Equals(previous.ToString(), current.ToString(), StringComparison.Ordinal)) {
			// The same text parses to the same tree, apart from what surrounds it.
			using var old = previous.DescendantNodesAndSelf().GetEnumerator();
			using var now = current.DescendantNodesAndSelf().GetEnumerator();
			while (old.MoveNext() && now.MoveNext() && old.Current.RawKind == now.Current.RawKind)
				previousByCurrent[now.Current] = old.Current;
			return;
		}
		previousByCurrent[current] = previous;
		AddChildren(previous.ChildNodes().ToArray(), current.ChildNodes().ToArray());
	}

	/// <summary>Unchanged children first, as the longest common run; between two of those, children of the same kind in order.</summary>
	void AddChildren(SyntaxNode[] previous, SyntaxNode[] current)
	{
		int start = 0, oldEnd = previous.Length, newEnd = current.Length;
		var oldTexts = Array.ConvertAll(previous, node => node.ToString());
		var newTexts = Array.ConvertAll(current, node => node.ToString());
		bool Same(int i, int j) => previous[i].RawKind == current[j].RawKind && string.Equals(oldTexts[i], newTexts[j], StringComparison.Ordinal);
		while (start < oldEnd && start < newEnd && Same(start, start))
			Add(previous[start], current[start++]);
		while (oldEnd > start && newEnd > start && Same(oldEnd - 1, newEnd - 1))
			Add(previous[--oldEnd], current[--newEnd]);

		int oldCount = oldEnd - start, newCount = newEnd - start;
		var lengths = new int[oldCount + 1, newCount + 1];
		for (var i = oldCount - 1; i >= 0; i--)
			for (var j = newCount - 1; j >= 0; j--)
				lengths[i, j] = Same(start + i, start + j) ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
		int oldGap = 0, newGap = 0;
		for (int i = 0, j = 0; i < oldCount && j < newCount;) {
			if (Same(start + i, start + j)) {
				AddChanged(previous, start + oldGap, start + i, current, start + newGap, start + j);
				Add(previous[start + i], current[start + j]);
				oldGap = ++i;
				newGap = ++j;
			} else if (lengths[i + 1, j] >= lengths[i, j + 1])
				i++;
			else
				j++;
		}
		AddChanged(previous, start + oldGap, oldEnd, current, start + newGap, newEnd);
	}

	void AddChanged(SyntaxNode[] previous, int oldStart, int oldEnd, SyntaxNode[] current, int newStart, int newEnd)
	{
		for (var j = newStart; j < newEnd && oldStart < oldEnd; j++) {
			var i = oldStart;
			while (i < oldEnd && previous[i].RawKind != current[j].RawKind)
				i++;
			if (i == oldEnd)
				continue;
			Add(previous[i], current[j]);
			oldStart = i + 1;
		}
	}
}
