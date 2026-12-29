using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Search;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace SearchAndReplace
{
	/// <summary>Search &gt; Find (and the Search toolbar): the Find in Files dialog, seeded with the selected text.</summary>
	[Contribution]
	public sealed class Find : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.SearchMenu.Find}") {
			Placements = [CommandPlacement.KnownPlacements.SearchMenu, CommandPlacement.ToolBar("Search")],
			Icon = "Icons.16x16.FindIcon",
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "F"),
			InsertBefore = "SearchSeparator",
			Order = 1,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(Run);

		public static void SetSearchPattern()
		{
			ITextEditor textArea = SearchManager.GetActiveTextEditor();
			if (textArea != null) {
				string selectedText = textArea.SelectedText;
				if (selectedText != null && selectedText.Length > 0 && !IsMultipleLines(selectedText)) {
					SearchOptions.CurrentFindPattern = selectedText;
				}
			}
		}

		public static void Run()
		{
			SetSearchPattern();
			FindInFilesDialog.ShowOrActivate();
		}

		public static bool IsMultipleLines(string text)
		{
			return text.IndexOf('\n') != -1;
		}
	}

	/// <summary>Search &gt; Find Next: the next match of the current pattern, or Find when there is none.</summary>
	[Contribution]
	public sealed class FindNext : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.SearchMenu.FindNext}") {
			Placements = [CommandPlacement.KnownPlacements.SearchMenu],
			Icon = "Icons.16x16.FindNextIcon",
			Shortcut = new CommandShortcut(ModifierKey.None, "F3"),
			InsertBefore = "SearchSeparator",
			Order = 2,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(Run);

		static void Run()
		{
			if (SearchOptions.CurrentFindPattern.Length > 0) {
				var location = new SearchLocation(SearchOptions.SearchTarget, SearchOptions.LookIn, SearchOptions.LookInFiletypes, SearchOptions.IncludeSubdirectories, SearchOptions.SearchTarget == SearchTarget.CurrentSelection ? SearchManager.GetActiveSelection(true) : null);
				var strategy = SearchStrategyFactory.Create(SearchOptions.FindPattern, !SearchOptions.MatchCase, SearchOptions.MatchWholeWord, SearchOptions.SearchMode);
				var result = SearchManager.FindNext(strategy, location);
				SearchManager.SelectResult(result);
			} else {
				Find.Run();
			}
		}
	}

	/// <summary>Search &gt; Replace: the Find in Files dialog with what it needs to replace.</summary>
	[Contribution]
	public sealed class Replace : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.SearchMenu.Replace}") {
			Placements = [CommandPlacement.KnownPlacements.SearchMenu],
			Icon = "Icons.16x16.ReplaceIcon",
			Shortcut = new CommandShortcut(ModifierKey.Control, "H"),
			InsertBefore = "SearchSeparator",
			Order = 3,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(Run);

		static void Run()
		{
			Find.SetSearchPattern();
			FindInFilesDialog.ShowOrActivate(isReplace: true);
		}
	}
}
