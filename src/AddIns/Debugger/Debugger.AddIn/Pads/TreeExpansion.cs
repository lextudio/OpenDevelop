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

using System.Collections.Generic;
using System.Linq;
using Debugger.AddIn.Pads.Controls;
using ICSharpCode.ILSpyX.TreeView;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// The variable windows build their trees anew at every stop and after every edit. This keeps what the user had expanded: a node is known
	/// by the names on the way to it.
	/// </summary>
	static class TreeExpansion
	{
		const char Separator = '/';

		public static IReadOnlySet<string> Capture(IEnumerable<SharpTreeNode> nodes)
		{
			var paths = new HashSet<string>();
			Capture(nodes, string.Empty, paths);
			return paths;
		}

		static void Capture(IEnumerable<SharpTreeNode> nodes, string prefix, HashSet<string> paths)
		{
			foreach (var node in nodes.OfType<SharpTreeNodeAdapter>().Where(n => n.IsExpanded)) {
				string path = prefix + node.Node.Name;
				paths.Add(path);
				Capture(node.Children, path + Separator, paths);
			}
		}

		/// <summary>Expands the nodes of <paramref name="paths"/> that are still there and still have something to show.</summary>
		public static void Restore(IEnumerable<SharpTreeNode> nodes, IReadOnlySet<string> paths)
		{
			if (paths.Count > 0)
				Restore(nodes, string.Empty, paths);
		}

		static void Restore(IEnumerable<SharpTreeNode> nodes, string prefix, IReadOnlySet<string> paths)
		{
			foreach (var node in nodes.OfType<SharpTreeNodeAdapter>()) {
				string path = prefix + node.Node.Name;
				if (!paths.Contains(path) || !node.ShowExpander)
					continue;
				node.IsExpanded = true;
				Restore(node.Children, path + Separator, paths);
			}
		}
	}
}
