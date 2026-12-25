#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.AssemblyTree;
using ICSharpCode.ILSpy.TreeNodes;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.ILSpyAddIn
{
	/// <summary>
	/// Shows ILSpy's own nodes of an assembly (metadata, references, resources) below it in the Projects pad. Its namespaces and
	/// types are left out: they are the project's folders and files. Opening a node selects it in ILSpy's tree, and
	/// <see cref="IlSpyWorkspaceHost"/> shows what is selected there.
	/// </summary>
	public sealed class DecompilerNodeProvider : IReadOnlyNodeProvider
	{
		public async Task<IReadOnlyList<IReadOnlyNode>> GetNodesAsync(ReadOnlyProject project, CancellationToken cancellationToken)
		{
			if (project.DecompiledFrom?.AssemblyFile is not { } file || !File.Exists(file))
				return [];
			var model = IlSpyWorkspaceHost.AssemblyTreeModel;
			OpenAssembliesInILSpy.Update();
			var assembly = model.AssemblyList.OpenAssembly(file, isAutoLoaded: true);
			await assembly.GetLoadResultAsync();
			// A .wasm file has no files in the pad that would stand for its namespaces and types.
			return model.FindAssemblyNode(assembly) is { } node ? ChildrenOf(node, child => project.Files.Count == 0 || child is not NamespaceTreeNode) : [];
		}

		static IReadOnlyList<IReadOnlyNode> ChildrenOf(SharpTreeNode node, Func<SharpTreeNode, bool>? shows = null)
		{
			node.EnsureLazyChildren();
			return node.Children.Where(child => !child.IsHidden && shows?.Invoke(child) != false).Select(child => new Node(child)).ToArray();
		}

		sealed class Node(SharpTreeNode shown) : IReadOnlyNode
		{
			// ILSpy makes its whole tree again when its list of assemblies is reloaded, for another API visibility.
			SharpTreeNode node {
				get {
					var model = IlSpyWorkspaceHost.AssemblyTreeModel;
					return shown.AncestorsAndSelf().Contains(model.Root) ? shown
						: shown = model.FindNodeByPath(AssemblyTreeModel.GetPathForNode(shown), returnBestMatch: false) ?? shown;
				}
			}

			public string Name => node.Text?.ToString() ?? "";
			public ImageSource? Icon => node.Icon as ImageSource;
			public bool HasChildren => node.ShowExpander;

			public Task<IReadOnlyList<IReadOnlyNode>> GetChildrenAsync(CancellationToken cancellationToken) => Task.FromResult(ChildrenOf(node));

			public void Open() => IlSpyWorkspaceHost.ShowNode(node);

			public ContextMenu? CreateContextMenu() => CreateContextMenu([this]);

			public ContextMenu? CreateContextMenu(IReadOnlyList<IReadOnlyNode> nodes) => nodes.All(node => node is Node)
				? ContextMenuProvider.CreateMenu(Application.Current.MainWindow, IlSpyWorkspaceHost.AssemblyTreeModel, nodes.Select(other => ((Node)other).node).ToArray()) : null;
		}
	}
}
