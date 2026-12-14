// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;

namespace ICSharpCode.Core
{
	/// <summary>
	/// Supports sorting codons using InsertBefore/InsertAfter
	/// </summary>
	static class TopologicalSort
	{
		sealed class Node
		{
			internal Codon codon;
			internal bool visited;
			internal List<Node> previous = new List<Node>();
			
			internal void Visit(List<Codon> output)
			{
				if (visited)
					return;
				visited = true;
				foreach (Node n in previous)
					n.Visit(output);
				output.Add(codon);
			}
		}
		
		public static List<Codon> Sort(IEnumerable<IEnumerable<Codon>> codonInput)
		{
			// Step 1: create nodes for graph
			Dictionary<string, Node> nameToNodeDict = new Dictionary<string, Node>();
			List<Node> allNodes = new List<Node>();
			var implicitPrevious = new Dictionary<Node, Node>();
			foreach (IEnumerable<Codon> codonList in codonInput) {
				// create entries to preserve order within
				Node previous = null;
				foreach (Codon codon in codonList) {
					Node node = new Node();
					node.codon = codon;
					if (!string.IsNullOrEmpty(codon.Id))
						nameToNodeDict[codon.Id] = node;
					// implicit edges: added after the explicit ones (Step 2b), first in the list as before
					if (previous != null)
						implicitPrevious[node] = previous;
					
					allNodes.Add(node);
					previous = node;
				}
			}
			// Step 2: create edges from InsertBefore/InsertAfter values
			foreach (Node node in allNodes) {
				if (!string.IsNullOrEmpty(node.codon.InsertBefore)) {
					foreach (string beforeReference in node.codon.InsertBefore.Split(',')) {
						Node referencedNode;
						if (nameToNodeDict.TryGetValue(beforeReference, out referencedNode)) {
							referencedNode.previous.Add(node);
						} else {
							LoggingService.WarnFormatted("Codon ({0}) specified in the insertbefore of the {1} codon does not exist!", beforeReference, node.codon);
						}
					}
				}
				if (!string.IsNullOrEmpty(node.codon.InsertAfter)) {
					foreach (string afterReference in node.codon.InsertAfter.Split(',')) {
						Node referencedNode;
						if (nameToNodeDict.TryGetValue(afterReference, out referencedNode)) {
							node.previous.Add(referencedNode);
						} else {
							LoggingService.WarnFormatted("Codon ({0}) specified in the insertafter of the {1} codon does not exist!", afterReference, node.codon);
						}
					}
				}
			}
			// Step 2b: the implicit "after the codon before it in its file" edges, except one that would close a
			// cycle with the stated positions: there the stated position wins. A generated manifest writes its
			// items in an order of its own; on the Error List toolbar that order (Scope, Source, Errors, ...)
			// and Source's insertafter="Messages" formed a cycle, which the visit below broke at Errors, so the
			// Errors button came last. Without a cycle every edge is kept, so nothing else moves.
			foreach (Node node in allNodes) {
				Node previousInFile;
				if (implicitPrevious.TryGetValue(node, out previousInFile)) {
					if (DependsOn(previousInFile, node))
						LoggingService.DebugFormatted("Codon {0} is not kept after {1}: that contradicts the stated insertbefore/insertafter positions.", node.codon, previousInFile.codon);
					else
						node.previous.Insert(0, previousInFile);
				}
			}
			// Step 3: Perform Topological Sort
			List<Codon> output = new List<Codon>();
			foreach (Node node in allNodes) {
				node.Visit(output);
			}
			return output;
		}

		/// <summary>Whether <paramref name="node"/> must come after <paramref name="target"/> through the edges so far.</summary>
		static bool DependsOn(Node node, Node target)
		{
			var seen = new HashSet<Node>();
			var pending = new Stack<Node>();
			pending.Push(node);
			while (pending.Count > 0) {
				Node current = pending.Pop();
				if (current == target)
					return true;
				if (seen.Add(current))
					foreach (Node n in current.previous)
						pending.Push(n);
			}
			return false;
		}
	}
}
