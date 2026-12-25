#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Something an add-in shows below a <see cref="ReadOnlyProject"/> in the Projects pad that is not one of its files, such as the
	/// metadata or the resources of a decompiled assembly. All members are used on the main thread.
	/// </summary>
	public interface IReadOnlyNode
	{
		string Name { get; }
		ImageSource? Icon { get; }
		bool HasChildren { get; }

		/// <summary>
		/// The full path of the project's file with the code the node stands for, such as a type or member; null when it has none. The file
		/// need not exist yet.
		/// </summary>
		string? SourceFile => null;

		/// <summary>Called when the node is expanded for the first time.</summary>
		Task<IReadOnlyList<IReadOnlyNode>> GetChildrenAsync(CancellationToken cancellationToken);

		/// <summary>The user double-clicked the node, or chose it and pressed Enter.</summary>
		void Open();

		/// <summary>A new menu for the node, or null when it has none.</summary>
		ContextMenu? CreateContextMenu();

		/// <summary>A new menu for several selected nodes, this one among them. Null when it has none; other providers' nodes can be among them.</summary>
		ContextMenu? CreateContextMenu(IReadOnlyList<IReadOnlyNode> nodes) => null;
	}

	/// <summary>Gives the nodes directly below a <see cref="ReadOnlyProject"/>. They stand above its folders and files, in the order given.</summary>
	public interface IReadOnlyNodeProvider
	{
		const string AddInTreePath = "/SharpDevelop/Services/ReadOnlyNodeProviders";

		/// <summary>Called on the main thread when the project is expanded for the first time, and again after <see cref="ReadOnlyProjects.NodesChanged"/>.</summary>
		Task<IReadOnlyList<IReadOnlyNode>> GetNodesAsync(ReadOnlyProject project, CancellationToken cancellationToken);
	}
}
