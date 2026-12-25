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
using ICSharpCode.ILSpy.TreeNodes;
using ICSharpCode.ILSpyX;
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
			IlSpyWorkspaceHost.EnsureInitialized(showPanes: false);
			var model = IlSpyWorkspaceHost.AssemblyTreeModel;
			bool wasOpen = model.AssemblyList.FindAssembly(file) != null;
			// Auto-loaded: ILSpy's saved list of assemblies stays as the user left it.
			var assembly = model.AssemblyList.OpenAssembly(file, isAutoLoaded: true);
			await assembly.GetLoadResultAsync();
			if (!wasOpen)
				UnloadWithProject(project, assembly);
			return model.FindAssemblyNode(assembly) is { } node ? ChildrenOf(node, child => child is not NamespaceTreeNode) : [];
		}

		static void UnloadWithProject(ReadOnlyProject project, LoadedAssembly assembly)
		{
			ReadOnlyProjects.Closed += Closed;

			void Closed(ReadOnlyProject closed)
			{
				if (closed != project)
					return;
				ReadOnlyProjects.Closed -= Closed;
				ICSharpCode.SharpDevelop.SD.MainThread.InvokeAsyncAndForget(() => assembly.AssemblyList.Unload(assembly));
			}
		}

		static IReadOnlyList<IReadOnlyNode> ChildrenOf(SharpTreeNode node, Func<SharpTreeNode, bool>? shows = null)
		{
			node.EnsureLazyChildren();
			return node.Children.Where(child => !child.IsHidden && shows?.Invoke(child) != false).Select(child => new Node(child)).ToArray();
		}

		sealed class Node(SharpTreeNode node) : IReadOnlyNode
		{
			public string Name => node.Text?.ToString() ?? "";
			public ImageSource? Icon => node.Icon as ImageSource;
			public bool HasChildren => node.ShowExpander;

			public Task<IReadOnlyList<IReadOnlyNode>> GetChildrenAsync(CancellationToken cancellationToken) => Task.FromResult(ChildrenOf(node));

			public void Open() => IlSpyWorkspaceHost.ShowNode(node);

			public ContextMenu? CreateContextMenu() => ContextMenuProvider.CreateMenu(Application.Current.MainWindow, IlSpyWorkspaceHost.AssemblyTreeModel, [node]);
		}
	}
}
