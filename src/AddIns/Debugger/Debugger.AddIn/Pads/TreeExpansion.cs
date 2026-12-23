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
using System.Threading.Tasks;
using Debugger.AddIn.Pads.Controls;
using ICSharpCode.ILSpyX.TreeView;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// The variable windows build their trees anew at every stop and after every edit. This keeps what the user had expanded: a node is known
	/// by the names on the way to it.
	/// </summary>
	sealed class TreeExpansion
	{
		IReadOnlySet<string> paths = new HashSet<string>();
		Task restoring = Task.CompletedTask;

		/// <summary>
		/// Notes what is expanded, before the rows are replaced. No rows say nothing: a window is empty while the program runs. Rows that
		/// are still being expanded again do not take away from what was noted before.
		/// </summary>
		public void Keep(IEnumerable<SharpTreeNode> nodes)
		{
			if (!nodes.Any())
				return;
			var shown = Capture(nodes);
			paths = restoring.IsCompleted ? shown : new HashSet<string>(shown.Concat(paths));
		}

		/// <summary>Expands the new rows that were expanded before and still have something to show.</summary>
		public Task RestoreAsync(IEnumerable<SharpTreeNode> nodes)
			=> restoring = paths.Count > 0 ? RestoreAsync(nodes, string.Empty, paths) : Task.CompletedTask;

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

		static async Task RestoreAsync(IEnumerable<SharpTreeNode> nodes, string prefix, IReadOnlySet<string> paths)
		{
			foreach (var node in nodes.OfType<SharpTreeNodeAdapter>().ToList()) {
				string path = prefix + node.Node.Name;
				if (!paths.Contains(path))
					continue;
				await node.Evaluated.ConfigureAwait(true);
				// Taken out of the window meanwhile: newer rows are there.
				if (node.Parent == null)
					return;
				if (!node.ShowExpander)
					continue;
				node.IsExpanded = true;
				await node.LoadAsync().ConfigureAwait(true);
				await RestoreAsync(node.Children, path + Separator, paths).ConfigureAwait(true);
			}
		}
	}
}
