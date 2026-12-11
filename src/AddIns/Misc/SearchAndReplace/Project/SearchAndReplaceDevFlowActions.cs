// DevFlow actions used by tests/OpenDevelop.IntegrationTests to drive the real plain-text
// Find/Replace engine (SearchManager) end-to-end, distinct from the Roslyn-based symbol
// find-references/rename actions in OpenDevelopDevFlowActions.cs. SearchManager is fully headless
// already (no modal dialog in its execution path - only the optional Find/Replace *settings* UI
// is a dialog), so these call it directly rather than needing a non-modal Show() workaround.
// The od.search.dialog-* actions at the bottom drive the real non-modal Find in Files window
// instead, so an integration test can type into and search from the dialog the user actually uses.

using OpenDevelop.Extensibility;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.AvalonEdit.Search;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor.Search;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace SearchAndReplace
{
	[DevFlowUIThread]
	public static class SearchAndReplaceDevFlowActions
	{
		[DevFlowAction("od.search.editor-panel", Description = "Whether the active text editor has AvalonEdit's search panel (Ctrl+F) installed by the Search & Replace text view extension")]
		public static string EditorPanel()
		{
			var textArea = SearchManager.GetActiveTextEditor()?.GetService(typeof(ICSharpCode.AvalonEdit.Editing.TextArea)) as ICSharpCode.AvalonEdit.Editing.TextArea;
			return JsonSerializer.Serialize(new {
				editor = textArea != null,
				installed = textArea != null && textArea.DefaultInputHandler.NestedInputHandlers.OfType<SearchInputHandler>().Any(),
			});
		}

		[DevFlowAction("od.search.find", Description = "Run a real plain-text search via SearchManager (not Roslyn symbol search - see od.find-references for that) across a scope: 'solution' (WholeSolution), 'open-files' (AllOpenFiles), or 'current-document' (the active editor's file), returning per-file line/column matches")]
		public static string Find(string pattern, string scope = "solution", bool matchCase = false, bool wholeWord = false, bool useRegex = false, string filter = "*.*")
		{
			try {
				var results = RunFindParallel(pattern, scope, matchCase, wholeWord, useRegex, filter);
				return JsonSerializer.Serialize(new {
					success = true,
					matchCount = results.Sum(f => f.Matches.Count),
					fileCount = results.Count,
					files = results.Select(f => new {
						file = f.FileName.ToString(),
						matches = f.Matches.Select(m => new {
							line = m.StartLocation.Line,
							column = m.StartLocation.Column,
							length = m.Length,
							text = m.DisplayText?.Text
						}).ToArray()
					}).ToArray()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.search.replace", Description = "Run a real plain-text find-and-replace via SearchManager.ReplaceAll across the same scopes as od.search.find. Replaces text in each match's already-open (or newly opened) editor buffer - it does NOT save to disk; call od.file.save-all afterwards to persist")]
		public static string Replace(string pattern, string replacement, string scope = "solution", bool matchCase = false, bool wholeWord = false, bool useRegex = false, string filter = "*.*")
		{
			try {
				var results = RunFindParallel(pattern, scope, matchCase, wholeWord, useRegex, filter);
				var affectedFiles = results.Select(f => f.FileName.ToString()).ToArray();
				int replacedCount = SearchManager.ReplaceAll(results, replacement, CancellationToken.None);
				return JsonSerializer.Serialize(new {
					success = true,
					replacedCount,
					affectedFiles
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.search.clear-last-results", Description = "Forget the Search Results pad's previous searches, so od.search.last-results afterwards reports only what a later command shows")]
		public static string ClearLastResults()
		{
			SearchResultsHost.Current?.ClearLastSearchesList();
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.search.last-results", Description = "What the Search Results pad last showed: title, the pad's own text (with the occurrence count) and every match's file/line/column. count is -1 when no search was shown or the last result is not a DefaultSearchResult (the Find References and plain-text search flows both produce one). Lets a test verify what a real command, such as the editor's Find References context-menu item, put into the pad.")]
		public static string LastResults()
		{
			var last = SearchResultsHost.Current?.LastSearches.LastOrDefault();
			if (last is not SearchAndReplace.DefaultSearchResult result)
				return JsonSerializer.Serialize(new { count = -1, found = last != null });
			// A streamed search (ObserverSearchResult) keeps its matches in the pad's result nodes;
			// DefaultSearchResult.Matches is empty for it. Reading Matches alone reported zero for
			// everything the Find in Files dialog's Find All now streams into the pad.
			IReadOnlyList<SearchResultMatch> matches = result is ObserverSearchResult observer
				? observer.StreamedMatches
				: result.Matches;
			return JsonSerializer.Serialize(new {
				found = true,
				text = result.Text,
				count = matches.Count,
				matches = matches.Select(m => new {
					filePath = m.FileName?.ToString(),
					line = m.StartLocation.Line,
					column = m.StartLocation.Column
				})
			});
		}

		[DevFlowAction("od.search.show-results", Description = "Run the same real plain-text search as od.search.find, but display the results in the Search Results pad (SearchResultsPad.ShowSearchResults), mirroring the FindReferences flow - unlike od.search.find, which never populates the pad")]
		public static string ShowResults(string pattern, string scope = "solution", bool matchCase = false, bool wholeWord = false, bool useRegex = false, string filter = "*.*")
		{
			try {
				// Uses the parallel SearchManager.FindAllParallel + IObservable overload of
				// ShowSearchResults: this returns immediately and streams results into the pad as
				// they're found, instead of blocking this DevFlow-dispatched call (which runs on the
				// UI thread - see [DevFlowUIThread] below) for the entire duration of a whole-solution
				// scan. Safe now that SD.MainThread.SynchronizationContext is set from the real
				// Dispatcher at startup (WorkbenchStartup.InitializeWorkbench) - ObserveOnUIThread,
				// which both the parallel search's progress reporting and DefaultSearchResult's
				// subscription go through, no longer NREs on a null context.
				var strategy = SearchStrategyFactory.Create(pattern, !matchCase, wholeWord, useRegex ? SearchMode.RegEx : SearchMode.Normal);
				var location = new SearchLocation(ResolveTarget(scope), null, filter, true, null);
				var monitor = SD.StatusBar.CreateProgressMonitor();
				var results = SearchManager.FindAllParallel(strategy, location, monitor);
				SearchManager.ShowSearchResults(pattern, results);
				SearchResultsHost.Current.BringToFront();
				return JsonSerializer.Serialize(new { success = true });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.search.dialog-open", Description = "Open the real non-modal Find in Files dialog (the SearchAndReplace.Find menu command), reusing it when it is already open, so an integration test can drive the dialog's own controls instead of the headless od.search.find path")]
		public static string OpenDialog()
		{
			try {
				var reused = FindInFilesDialogInstance() != null;
				var dialog = FindInFilesDialog.ShowOrActivate();
				return JsonSerializer.Serialize(new { success = true, open = true, reused, owner = dialog.Owner?.GetType().Name });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, open = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.search.dialog-status", Description = "Report the real Find in Files dialog: whether it is open, whether its search ComboBox is editable and has the PART_EditableTextBox part WPF needs to accept typing, the text in both, the look-in scope selected by index, and the theme colours of the window and search box")]
		public static string DialogStatus()
		{
			var dialog = FindInFilesDialogInstance();
			if (dialog == null)
				return JsonSerializer.Serialize(new { open = false });

			var combo = dialog.SearchPatternCombo;
			var textBox = dialog.EditableSearchTextBox;
			return JsonSerializer.Serialize(new {
				open = true,
				editable = combo.IsEditable,
				textBoxPresent = textBox != null,
				textBoxVisible = textBox?.IsVisible == true,
				textBoxEnabled = textBox?.IsEnabled == true,
				textBoxFocused = textBox != null && (textBox.IsKeyboardFocused || textBox.IsFocused),
				comboText = combo.Text,
				textBoxText = textBox?.Text,
				findNextEnabled = dialog.FindNextButton.IsEnabled,
				useRegex = dialog.UseRegexCheckBox.IsChecked == true,
				lookInIndex = dialog.LookInCombo.SelectedIndex,
				lookInItems = dialog.LookInCombo.Items.Count,
				scope = ((SearchTarget)dialog.LookInCombo.SelectedIndex).ToString(),
				windowBackground = ToHex(dialog.Background),
				comboBackground = ToHex(combo.Background),
				textBoxForeground = ToHex(textBox?.Foreground),
				textBoxBackground = ToHex(textBox?.Background)
			});
		}

		[DevFlowAction("od.search.dialog-type-text", Description = "Type into the Find in Files dialog's search box the way a keyboard does: focus it and raise PreviewTextInput/TextInput per character, then report what the ComboBox and its PART_EditableTextBox ended up holding. Fails with textBoxPresent=false when the editable ComboBox template has no text box, which is the state that made the dialog unable to accept a search term")]
		public static string DialogTypeText(string text)
		{
			var dialog = FindInFilesDialogInstance();
			if (dialog == null)
				return JsonSerializer.Serialize(new { success = false, error = "The Find in Files dialog is not open." });

			var combo = dialog.SearchPatternCombo;
			var textBox = dialog.EditableSearchTextBox;
			if (textBox == null)
				return JsonSerializer.Serialize(new {
					success = false,
					textBoxPresent = false,
					editable = combo.IsEditable,
					error = "The editable ComboBox has no PART_EditableTextBox, so it cannot accept typed text."
				});

			dialog.Activate();
			combo.Focus();
			textBox.Focus();
			combo.Text = string.Empty;
			foreach (char c in text ?? string.Empty) {
				var composition = new TextComposition(InputManager.Current, textBox, c.ToString());
				var preview = new TextCompositionEventArgs(InputManager.Current.PrimaryKeyboardDevice, composition) {
					RoutedEvent = UIElement.PreviewTextInputEvent
				};
				textBox.RaiseEvent(preview);
				if (preview.Handled)
					continue;
				var input = new TextCompositionEventArgs(InputManager.Current.PrimaryKeyboardDevice, composition) {
					RoutedEvent = UIElement.TextInputEvent
				};
				textBox.RaiseEvent(input);
			}

			return JsonSerializer.Serialize(new {
				success = true,
				textBoxPresent = true,
				textBoxVisible = textBox.IsVisible,
				comboText = combo.Text,
				textBoxText = textBox.Text,
				focused = textBox.IsKeyboardFocused || textBox.IsFocused
			});
		}

		[DevFlowAction("od.search.dialog-select-scope", Description = "Select the Find in Files dialog's look-in scope through its own ComboBox (the dialog maps SelectedIndex to SearchTarget, so this exercises the item order), and report the SearchTarget that index now means")]
		public static string DialogSelectScope(string scope = "solution")
		{
			var dialog = FindInFilesDialogInstance();
			if (dialog == null)
				return JsonSerializer.Serialize(new { success = false, error = "The Find in Files dialog is not open." });

			var target = ResolveTarget(scope);
			var index = (int)target;
			if (index < 0 || index >= dialog.LookInCombo.Items.Count)
				return JsonSerializer.Serialize(new {
					success = false,
					error = $"Scope {target} needs item {index}, but the dialog has {dialog.LookInCombo.Items.Count} items."
				});

			dialog.LookInCombo.SelectedIndex = index;
			return JsonSerializer.Serialize(new {
				success = true,
				index,
				scope = ((SearchTarget)dialog.LookInCombo.SelectedIndex).ToString()
			});
		}

		[DevFlowAction("od.search.dialog-find-all", Description = "Press the Find in Files dialog's Find All button, running the real search path the dialog owns (including showing the matches in the Search Results pad), and report the saved pattern and scope")]
		public static string DialogFindAll()
		{
			var dialog = FindInFilesDialogInstance();
			if (dialog == null)
				return JsonSerializer.Serialize(new { success = false, error = "The Find in Files dialog is not open." });

			dialog.FindAllButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
			return JsonSerializer.Serialize(new {
				success = true,
				pattern = SearchOptions.FindPattern,
				scope = SearchOptions.SearchTarget.ToString()
			});
		}

		[DevFlowAction("od.search.dialog-close", Description = "Close the Find in Files dialog if it is open")]
		public static string DialogClose()
		{
			var dialog = FindInFilesDialogInstance();
			dialog?.Close();
			return JsonSerializer.Serialize(new { success = true, open = FindInFilesDialogInstance() != null });
		}

		static FindInFilesDialog FindInFilesDialogInstance()
			=> Application.Current?.Windows.OfType<FindInFilesDialog>().FirstOrDefault();

		static string ToHex(Brush brush)
		{
			if (brush is not SolidColorBrush solid)
				return null;
			return $"#{solid.Color.R:X2}{solid.Color.G:X2}{solid.Color.B:X2}";
		}

		// Runs a search with SearchManager.FindAllParallel (multi-threaded across files) and blocks
		// until it completes, for actions that need the full match list back synchronously
		// (od.search.find's JSON response, od.search.replace's edits). Blocking here is safe: the
		// parallel search runs on the thread pool via Task.Run, not the Dispatcher, so waiting for
		// it from this [DevFlowUIThread]-dispatched call can't deadlock against it.
		static List<SearchedFile> RunFindParallel(string pattern, string scope, bool matchCase, bool wholeWord, bool useRegex, string filter)
		{
			var strategy = SearchStrategyFactory.Create(pattern, !matchCase, wholeWord, useRegex ? SearchMode.RegEx : SearchMode.Normal);
			var location = new SearchLocation(ResolveTarget(scope), null, filter, true, null);
			var fileList = location.GenerateFileList().ToList();
			var activeEditor = SD.GetActiveViewContentService<ICSharpCode.SharpDevelop.Editor.ITextEditor>();
			SearchAndReplace.SearchLog.Log.Debug($"[SearchDiag] scope={scope} fileListCount={fileList.Count} files=[{string.Join(",", fileList)}] activeEditorFileName={activeEditor?.FileName} activeViewContent={SD.Workbench.ActiveViewContent?.GetType().FullName} activeViewContentFile={SD.Workbench.ActiveViewContent?.PrimaryFileName}");
			var monitor = SD.StatusBar.CreateProgressMonitor();
			var found = new List<SearchedFile>();
			using var done = new ManualResetEventSlim(false);
			Exception error = null;
			SearchManager.FindAllParallel(strategy, location, monitor).Subscribe(
				found.Add,
				ex => { error = ex; done.Set(); },
				() => done.Set());
			done.Wait();
			if (error != null)
				throw error;
			return found;
		}

		static SearchTarget ResolveTarget(string scope)
		{
			switch ((scope ?? "solution").ToLowerInvariant()) {
				case "solution": return SearchTarget.WholeSolution;
				case "open-files": return SearchTarget.AllOpenFiles;
				case "current-document": return SearchTarget.CurrentDocument;
				default: throw new ArgumentException("Unknown scope '" + scope + "' - expected 'solution', 'open-files', or 'current-document'");
			}
		}
	}
}
