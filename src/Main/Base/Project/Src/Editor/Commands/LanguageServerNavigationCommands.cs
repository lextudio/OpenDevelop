using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor.Search;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.LanguageServices;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using DocumentId = ICSharpCode.SharpDevelop.LanguageServices.DocumentId;

namespace ICSharpCode.SharpDevelop.Editor.Commands
{
	/// <summary>A command about the symbol at the caret that a language server answers (<see cref="ILanguageServerFeatures"/>).
	/// Where nothing is found, or the file's language has no such server, the status bar says so.</summary>
	public abstract class LanguageServerNavigationCommand : MainThreadCommand
	{
		protected override void Run(IClientContext context)
		{
			// The editor context menu passes its editor; a designer as the active view has none.
			var editor = SDExtensibilityHost.CallerOf(context) as ITextEditor ?? SD.GetActiveViewContentService<ITextEditor>();
			if (editor?.FileName != null)
				RunAsync(editor).FireAndForget();
		}

		async Task RunAsync(ITextEditor editor)
		{
			try {
				if (SD.GetService<LanguageServiceRegistry>() is { } registry && registry.TryGetService(editor.FileName, out var service)
				    && service is ILanguageServerFeatures features) {
					var id = new DocumentId(editor.FileName);
					await service.UpsertDocumentAsync(id, editor.Document.Text, CancellationToken.None);
					if (await ShowAsync(editor, features, id))
						return;
				}
				SD.StatusBar.SetMessage(StringParser.Parse("${res:SharpDevelop.LanguageServer.NothingFound}"));
			} catch (Exception ex) {
				LoggingService.Warn(GetType().Name + " failed for '" + editor.FileName + "'. " + ex.Message);
			}
		}

		/// <summary>False when there is nothing to show.</summary>
		protected abstract Task<bool> ShowAsync(ITextEditor editor, ILanguageServerFeatures features, DocumentId id);

		protected static bool ShowTargets(IReadOnlyList<NavigationTarget> targets, string title)
		{
			GoToDefinition.Show(targets, title);
			return targets.Count > 0;
		}

		protected static async Task<bool> ShowCallsAsync(ITextEditor editor, ILanguageServerFeatures features, DocumentId id, bool incoming, string title)
		{
			var calls = await features.GetCallHierarchyAsync(id, editor.Caret.Offset, incoming, CancellationToken.None);
			if (calls == null || calls.Nodes.Count == 0)
				return false;
			var matches = calls.Nodes.Select(node => FindReferencesCommand.ToSearchResultMatch(node.Target, editor)).Where(match => match != null).ToArray();
			SearchResultsHost.Current.ShowSearchResults(StringParser.Parse(title).Replace("&", "") + " '" + calls.Subject + "'", matches);
			SearchResultsHost.Current.BringToFront();
			return true;
		}
	}

	[Contribution]
	public class GoToImplementationCommand : LanguageServerNavigationCommand
	{
		const string Title = "${res:SharpDevelop.LanguageServer.GoToImplementation}";

		public override CommandConfiguration CommandConfiguration => new(Title) {
			Placements = [CommandPlacement.KnownPlacements.SearchMenu.WithInsertPosition(insertAfter: "GotoDefinition").WithPriority(71)],
			ItemId = "GotoImplementation",
			Shortcut = new CommandShortcut(ModifierKey.Control, "F12"),
		};

		protected override async Task<bool> ShowAsync(ITextEditor editor, ILanguageServerFeatures features, DocumentId id)
			=> ShowTargets(await features.GoToImplementationAsync(id, editor.Caret.Offset, CancellationToken.None), Title);
	}

	[Contribution]
	public class GoToTypeDefinitionCommand : LanguageServerNavigationCommand
	{
		const string Title = "${res:SharpDevelop.LanguageServer.GoToTypeDefinition}";

		public override CommandConfiguration CommandConfiguration => new(Title) {
			Placements = [CommandPlacement.KnownPlacements.SearchMenu.WithInsertPosition(insertAfter: "GotoImplementation").WithPriority(72)],
			ItemId = "GotoTypeDefinition",
		};

		protected override async Task<bool> ShowAsync(ITextEditor editor, ILanguageServerFeatures features, DocumentId id)
			=> ShowTargets(await features.GoToTypeDefinitionAsync(id, editor.Caret.Offset, CancellationToken.None), Title);
	}

	[Contribution]
	public class FindCallersCommand : LanguageServerNavigationCommand
	{
		const string Title = "${res:SharpDevelop.LanguageServer.FindCallers}";

		public override CommandConfiguration CommandConfiguration => new(Title) {
			Placements = [CommandPlacement.KnownPlacements.SearchMenu.WithInsertPosition(insertAfter: "FindReferences").WithPriority(81)],
			ItemId = "FindCallers",
		};

		protected override Task<bool> ShowAsync(ITextEditor editor, ILanguageServerFeatures features, DocumentId id)
			=> ShowCallsAsync(editor, features, id, incoming: true, Title);
	}

	[Contribution]
	public class FindCalleesCommand : LanguageServerNavigationCommand
	{
		const string Title = "${res:SharpDevelop.LanguageServer.FindCallees}";

		public override CommandConfiguration CommandConfiguration => new(Title) {
			Placements = [CommandPlacement.KnownPlacements.SearchMenu.WithInsertPosition(insertAfter: "FindCallers").WithPriority(82)],
			ItemId = "FindCallees",
		};

		protected override Task<bool> ShowAsync(ITextEditor editor, ILanguageServerFeatures features, DocumentId id)
			=> ShowCallsAsync(editor, features, id, incoming: false, Title);
	}
}
