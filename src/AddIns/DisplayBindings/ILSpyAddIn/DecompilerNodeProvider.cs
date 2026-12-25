#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using ICSharpCode.Decompiler.TypeSystem;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.AssemblyTree;
using ICSharpCode.ILSpy.TreeNodes;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.SharpDevelop.Project;

using OpenDevelop.AssemblyProjects;

namespace ICSharpCode.ILSpyAddIn
{
	/// <summary>
	/// Shows ILSpy's own nodes of an assembly (metadata, references, resources, namespaces with their types and members) below it in
	/// the Projects pad. Opening a node selects it in ILSpy's tree, and <see cref="IlSpyWorkspaceHost"/> shows what is selected there.
	/// </summary>
	public sealed class DecompilerNodeProvider : IReadOnlyNodeProvider, ISourceMemberIcons
	{
		/// <summary>The same icon as for the member in an assembly: the kinds have the names of ILSpy's icons.</summary>
		public ImageSource GetIcon(SourceMember member)
		{
			var access = Enum.Parse<AccessOverlayIcon>(member.Access.ToString());
			return Enum.TryParse<TypeIcon>(member.Kind.ToString(), out var type) ? Images.GetIcon(type, access, member.IsStatic)
				: Images.GetIcon(Enum.Parse<MemberIcon>(member.Kind.ToString()), access, member.IsStatic, member.IsExtension);
		}

		public async Task<IReadOnlyList<IReadOnlyNode>> GetNodesAsync(ReadOnlyProject project, CancellationToken cancellationToken)
		{
			if (project.DecompiledFrom?.AssemblyFile is not { } file || !File.Exists(file))
				return [];
			var model = IlSpyWorkspaceHost.AssemblyTreeModel;
			OpenAssembliesInILSpy.Update();
			var assembly = model.AssemblyList.OpenAssembly(file, isAutoLoaded: true);
			await assembly.GetLoadResultAsync();
			if (model.FindAssemblyNode(assembly) is not { } node)
				return [];
			// The node asks for the type system and the symbols of the whole assembly. Both are kept once they are read: not on this thread.
			var version = model.CurrentLanguageVersion;
			var settings = App.ExportProvider.GetExportedValue<SettingsService>();
			await Task.Run(() => {
				if (assembly.GetMetadataFileOrNull() is { } module) {
					module.GetTypeSystemWithCurrentOptionsOrNull(settings, version);
					assembly.GetDebugInfoOrNull();
				}
			});
			return await ChildrenOfAsync(node);
		}

		static async Task<IReadOnlyList<IReadOnlyNode>> ChildrenOfAsync(SharpTreeNode node)
		{
			node.EnsureLazyChildren();
			await LoadedAsync(node);
			// ILSpy hides what its API visibility leaves out when a tree shows the node, and no tree does.
			(node as ILSpyTreeNode)?.EnsureChildrenFiltered();
			return node.Children.Where(child => !child.IsHidden).Select(child => new Node(child)).ToArray();
		}

		/// <summary>Derived types are looked for in the background; meanwhile the last child says so.</summary>
		static Task LoadedAsync(SharpTreeNode node)
		{
			var loaded = new TaskCompletionSource();
			node.Children.CollectionChanged += Check;
			Check(null, null);
			return loaded.Task;

			void Check(object? sender, NotifyCollectionChangedEventArgs? e)
			{
				if (node.Children.Any(child => child is ThreadingSupport.LoadingTreeNode))
					return;
				node.Children.CollectionChanged -= Check;
				loaded.TrySetResult();
			}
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

			public string? SourceFile {
				get {
					if (node is not IMemberTreeNode { Member: { } entity } || IlSpyWorkspaceHost.PlaceOf(node) is not var (file, _))
						return null;
					var type = entity as ITypeDefinition ?? entity.DeclaringTypeDefinition;
					while (type?.DeclaringTypeDefinition is { } outer)
						type = outer;
					return type != null ? OpenAssemblies.FileOfType(file, (TypeDefinitionHandle)type.MetadataToken) : null;
				}
			}

			public Task<IReadOnlyList<IReadOnlyNode>> GetChildrenAsync(CancellationToken cancellationToken) => ChildrenOfAsync(node);

			public void Open() => IlSpyWorkspaceHost.ShowNode(node);

			public ContextMenu? CreateContextMenu() => CreateContextMenu([this]);

			public ContextMenu? CreateContextMenu(IReadOnlyList<IReadOnlyNode> nodes) => nodes.All(node => node is Node)
				? ContextMenuProvider.CreateMenu(Application.Current.MainWindow, IlSpyWorkspaceHost.AssemblyTreeModel, nodes.Select(other => ((Node)other).node).ToArray()) : null;
		}
	}
}
