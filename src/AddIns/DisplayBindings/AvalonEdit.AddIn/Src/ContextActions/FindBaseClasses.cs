using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.ContextActions;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.AvalonEdit.AddIn.ContextActions
{
	[Contribution]
	public sealed class FindBaseClassesOrMembers : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:SharpDevelop.Refactoring.FindBaseClassesOrMembersCommand}") {
			Placements = [CommandPlacement.KnownPlacements.SearchMenu],
			Icon = "Icons.16x16.Interface",
			Order = 20,
			InsertAfter = typeof(FindDerivedClassesOrOverrides).FullName,
			// macOS keeps Ctrl+F6 for itself.
			Shortcuts = [new CommandShortcut(ModifierKey.Shift, "F6"), new CommandShortcut(ModifierKey.Control, "F6")],
		};

		// The language service is queried without blocking the UI thread (roslyn-host-process.md §5.1); the popup
		// opens once the query completes. The editor context menu passes its editor as the caller.
		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var owner = SDExtensibilityHost.CallerOf(context) as ITextEditor;
			return SD.MainThread.InvokeAsync(() => RunAsync(owner, Extensibility, cancellationToken)).Unwrap();
		}

		internal static async Task RunAsync(ITextEditor owner, OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			var result = await QueryAsync(owner);
			if (result == null) {
				await extensibility.Shell().ShowPromptAsync("${res:ICSharpCode.Refactoring.NoClassOrMemberUnderCursorError}", PromptOptions.ErrorConfirm, cancellationToken);
				return;
			}
			CreatePopup(result).OpenAtCaretAndFocus();
		}

		internal static ContextActionsPopup CreatePopup(SymbolHierarchyResult result)
		{
			var model = new ContextActionsPopupViewModel {
				Title = MenuService.ConvertLabel(StringParser.Parse("${res:SharpDevelop.Refactoring.BaseClassesOf}", new StringTagPair("Name", result.Subject))),
				Actions = new ObservableCollection<ContextActionViewModel>(result.Nodes.Select(GoToEntityAction.MakeViewModel))
			};
			return new ContextActionsPopup { Actions = model };
		}

		internal static async Task<SymbolHierarchyResult> QueryAsync(ITextEditor owner)
		{
			// The context menu passes its editor as owner; a designer as active view has no ITextEditor.
			ITextEditor editor = owner ?? SD.GetActiveViewContentService<ITextEditor>();
			var registry = SD.GetService<LanguageServiceRegistry>();
			if (editor == null || registry == null || !registry.TryGetProtocol(editor.FileName, out var protocol))
				return null;
			var document = new ICSharpCode.SharpDevelop.LanguageServices.Protocol.TextDocumentIdentifier(editor.FileName);
			await protocol.TextDocumentDidChangeAsync(document, editor.Document.Text, CancellationToken.None);
			return (await protocol.TypeHierarchySupertypesAsync(document, editor.Caret.Offset, CancellationToken.None)).Value;
		}
	}

	/// <summary>The same command on a type or member's context menu.</summary>
	[Contribution]
	public sealed class EntityFindBaseClassesOrMembers : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:SharpDevelop.Refactoring.FindBaseClassesOrMembersCommand}") {
			Placements = [CommandPlacement.KnownPlacements.EntityContextMenu],
			Icon = "Icons.16x16.Interface",
			Order = 20,
			InsertAfter = typeof(EntityFindDerivedClassesOrOverrides).FullName,
			VisibleWhen = AvalonEditExtension.TypeOrMember,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var owner = SDExtensibilityHost.CallerOf(context) as ITextEditor;
			return SD.MainThread.InvokeAsync(() => FindBaseClassesOrMembers.RunAsync(owner, Extensibility, cancellationToken)).Unwrap();
		}
	}
}
