#nullable enable
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.ILSpy;

using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.ILSpyAddIn.Commands
{
	/// <summary>An entry of ILSpy's menu for a type or member, for the symbol at the caret of a decompiled file.</summary>
	public abstract class SymbolCommand : Command
	{
		private protected static CommandConfiguration InMenu(string text, string after) => new(text) {
			Placements = [CommandPlacement.KnownPlacements.EditorContextMenu],
			VisibleWhen = ScopeSearch.InDecompiledFile,
			InsertAfter = after,
		};

		private protected abstract IContextMenuEntry Entry { get; }

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DecompiledEntity.UseAtCaretAsync((_, entity) => {
				var model = IlSpyWorkspaceHost.AssemblyTreeModel;
				if (model.FindTreeNode(entity) is not { } node)
					return;
				var selection = TextViewContext.Create(model, [node]);
				if (Entry.IsVisible(selection) && Entry.IsEnabled(selection))
					Entry.Execute(selection);
			}, cancellationToken);
	}

	[Contribution]
	public sealed class CopyNameOfSymbolCommand : SymbolCommand
	{
		public override CommandConfiguration CommandConfiguration => InMenu("${res:ILSpy.CopyName}", typeof(SearchInNamespaceOfSymbolCommand).FullName!);
		private protected override IContextMenuEntry Entry { get; } = new CopyFullyQualifiedNameContextMenuEntry();
	}

	/// <summary>Opens the browser; not for what is not public, as in ILSpy.</summary>
	[Contribution]
	public sealed class SearchDocumentationOfSymbolCommand : SymbolCommand
	{
		public override CommandConfiguration CommandConfiguration => InMenu("${res:ILSpy.SearchMSDN}", typeof(CopyNameOfSymbolCommand).FullName!);
		private protected override IContextMenuEntry Entry { get; } = new SearchMsdnContextMenuEntry();
	}
}
