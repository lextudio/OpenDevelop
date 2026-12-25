using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Editor.ContextActions;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Refactoring;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Editor.Commands
{
	[Contribution]
	public class GoToDefinition : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ICSharpCode.NAntAddIn.GotoDefinitionMenuLabel}") {
			Placements = [CommandPlacement.KnownPlacements.SearchMenu.WithInsertPosition(insertAfter: "Separator2").WithPriority(70)],
			ItemId = "GotoDefinition",
			Icon = "Icons.16x16.SelectionArrow",
			Shortcut = new CommandShortcut(ModifierKey.Control, "Return"),
		};

		protected override void Run(IClientContext context)
		{
			// Fire-and-forget onto RunAsync, the pattern FindReferencesCommand already uses here.
			// F12 must not block the UI thread on the language service: in-process that is a stall
			// for as long as Roslyn takes, and once the service moves out of process it becomes a
			// cross-process round trip behind a keypress (roslyn-host-process.md §5.1).
			_ = RunAsync(SDExtensibilityHost.CallerOf(context) as ITextEditor ?? SD.GetActiveViewContentService<ITextEditor>());
		}

		async Task RunAsync(ITextEditor editor)
		{
			if (editor != null)
				await GoAsync(editor.FileName, editor.Document.Text, editor.Caret.Offset);
		}

		/// <summary>Goes to the definition of what stands at an offset of a file with this text, which no editor needs to show: a designer goes from
		/// a property to its resource this way. False when the language service has no target in a source file.</summary>
		public static async Task<bool> GoAsync(FileName fileName, string text, int offset)
		{
			var registry = SD.GetService<LanguageServiceRegistry>();
			// Routed through the protocol rather than ILanguageService directly: this call site is
			// then already written against the surface that survives the language service moving
			// out of process (roslyn-host-process.md Phase 2).
			if (registry == null || !registry.TryGetProtocol(fileName, out var protocol))
				return false;

			var document = new ICSharpCode.SharpDevelop.LanguageServices.Protocol.TextDocumentIdentifier(fileName);
			await protocol.TextDocumentDidChangeAsync(document, text, CancellationToken.None);
			var targets = (await protocol.TextDocumentDefinitionAsync(document, offset, CancellationToken.None)).Value;
			if (targets.Count > 0) {
				Show(targets, "${res:SharpDevelop.Refactoring.PartsOfClass}");
				return true;
			}
			await ICSharpCode.SharpDevelop.Debugging.DecompiledSourceNavigation.GoToDefinitionAsync(protocol, document, offset);
			return false;
		}

		/// <summary>Goes to the only target, or lets the user pick one at the caret.</summary>
		internal static void Show(System.Collections.Generic.IReadOnlyList<NavigationTarget> targets, string title)
		{
			// Without a text editor in front there is no place for the choice.
			var popup = SD.GetActiveViewContentService<IEditorUIService>();
			if (targets.Count == 1 || targets.Count > 1 && popup == null) {
				Jump(targets[0]);
			} else if (targets.Count > 1) {
				var model = new ContextActionsPopupViewModel {
					Title = MenuService.ConvertLabel(title),
					Actions = new ObservableCollection<ContextActionViewModel>(targets.Select(MakeViewModel))
				};
				popup.ShowContextActionsPopup(model);
			}
		}

		static ContextActionViewModel MakeViewModel(NavigationTarget target) => new() {
			Action = new GoToLocationAction(target),
			Image = IconService.GetImageSource(IconService.GetImageForFile(target.FileName)),
			Comment = "(in " + Path.GetDirectoryName(target.FileName) + ")"
		};

		static void Jump(NavigationTarget target) => SD.FileService.PreviewFilePosition(
			FileName.Create(target.FileName), target.Position.Line, target.Position.Column);

		sealed class GoToLocationAction : IContextAction
		{
			readonly NavigationTarget target;
			public GoToLocationAction(NavigationTarget target) => this.target = target;
			public string GetDisplayName(EditorRefactoringContext context) => Path.GetFileName(target.FileName) + ":" + target.Position.Line;
			public void Execute(EditorRefactoringContext context) => Jump(target);
			IContextActionProvider IContextAction.Provider => null;
		}
	}
}
