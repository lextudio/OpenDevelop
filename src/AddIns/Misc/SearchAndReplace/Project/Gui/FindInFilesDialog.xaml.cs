using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

using ICSharpCode.AvalonEdit.Search;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.Search;

namespace SearchAndReplace
{
	public partial class FindInFilesDialog : Window
	{
		// The controls the DevFlow actions in SearchAndReplaceDevFlowActions drive. Keeping the
		// template part lookup here means the tests and the dialog agree on the name WPF's editable
		// ComboBox requires; there is no way to type into the dialog without that part.
		internal ComboBox SearchPatternCombo => searchPatternCombo;
		internal ComboBox LookInCombo => lookInCombo;
		internal Button FindAllButton => findAllButton;
		internal Button FindNextButton => findNextButton;
		internal CheckBox UseRegexCheckBox => useRegexCheckBox;
		internal TextBox EditableSearchTextBox =>
			searchPatternCombo.Template.FindName("PART_EditableTextBox", searchPatternCombo) as TextBox;

		/// <summary>Shows the single Find in Files dialog, centred over the workbench, and focuses
		/// the search box. The command used to create one non-modal window per invocation, each in
		/// the taskbar and each with its own unsaved options.</summary>
		public static FindInFilesDialog ShowOrActivate()
		{
			var existing = Application.Current?.Windows.OfType<FindInFilesDialog>().FirstOrDefault();
			if (existing != null) {
				existing.Activate();
				existing.FocusSearchBox();
				return existing;
			}

			var dialog = new FindInFilesDialog();
			if (Application.Current?.MainWindow is Window mainWindow)
				dialog.Owner = mainWindow;
			dialog.Show();
			return dialog;
		}

		public FindInFilesDialog()
		{
			InitializeComponent();

			searchPatternCombo.ItemsSource = SearchOptions.FindPatterns;
			if (SearchOptions.CurrentFindPattern.Length > 0)
				searchPatternCombo.Text = SearchOptions.CurrentFindPattern;
			else
				searchPatternCombo.Text = GetSelectedText();

			matchCaseCheckBox.IsChecked = SearchOptions.MatchCase;
			matchWholeWordCheckBox.IsChecked = SearchOptions.MatchWholeWord;
			useRegexCheckBox.IsChecked = SearchOptions.SearchMode == SearchMode.RegEx;
			lookInCombo.SelectedIndex = (int)SearchOptions.SearchTarget;
			fileTypesTextBox.Text = SearchOptions.LookInFiletypes;

			// The inner TextBox's TextChanged bubbles through the ComboBox, so Find Next follows
			// typing as well as a pattern set from the selection. A disabled Find Next is clearer
			// than one that silently returns because the pattern is empty.
			searchPatternCombo.AddHandler(TextBoxBase.TextChangedEvent,
				new TextChangedEventHandler((_, _) => UpdateFindNextButton()));
			UpdateFindNextButton();
			Loaded += (_, _) => FocusSearchBox();
			// IsCancel covers the dialog convention, but this window is non-modal; handle Escape
			// explicitly so it always closes whatever has focus.
			PreviewKeyDown += (_, e) => {
				if (e.Key == Key.Escape) {
					e.Handled = true;
					Close();
				}
			};
		}

		void FocusSearchBox()
		{
			searchPatternCombo.Focus();
			var textBox = EditableSearchTextBox;
			if (textBox != null) {
				textBox.Focus();
				textBox.SelectAll();
			}
		}

		void UpdateFindNextButton()
		{
			findNextButton.IsEnabled = !string.IsNullOrWhiteSpace(searchPatternCombo.Text);
		}

		string GetSelectedText()
		{
			var editor = SD.GetActiveViewContentService<ITextEditor>();
			if (editor != null)
			{
				string text = editor.SelectedText;
				if (!string.IsNullOrEmpty(text) && text.IndexOf('\n') == -1)
					return text;
			}
			return "";
		}

		void SaveOptions()
		{
			SearchOptions.CurrentFindPattern = searchPatternCombo.Text;
			SearchOptions.FindPattern = searchPatternCombo.Text;
			SearchOptions.MatchCase = matchCaseCheckBox.IsChecked == true;
			SearchOptions.MatchWholeWord = matchWholeWordCheckBox.IsChecked == true;
			SearchOptions.SearchMode = useRegexCheckBox.IsChecked == true ? SearchMode.RegEx : SearchMode.Normal;
			SearchOptions.SearchTarget = (SearchTarget)lookInCombo.SelectedIndex;
			SearchOptions.LookInFiletypes = fileTypesTextBox.Text;
		}

		void FindAllClick(object sender, RoutedEventArgs e)
		{
			SaveOptions();
			SearchOptions.FindPattern = searchPatternCombo.Text;

			var location = new SearchLocation(
				SearchOptions.SearchTarget,
				SearchOptions.LookIn,
				SearchOptions.LookInFiletypes,
				SearchOptions.IncludeSubdirectories,
				SearchOptions.SearchTarget == SearchTarget.CurrentSelection
					? SearchManager.GetActiveSelection(true) : null);

			var strategy = SearchStrategyFactory.Create(
				SearchOptions.FindPattern,
				!SearchOptions.MatchCase,
				SearchOptions.MatchWholeWord,
				SearchOptions.SearchMode);

			// Stream the matches into the Search Results pad. FindAll returns the matches to its
			// caller and shows nothing; calling it here used to search the whole solution and then
			// drop the results on the floor, so the dialog's Find All appeared to do nothing.
			var results = SearchManager.FindAllParallel(strategy, location, SD.StatusBar.CreateProgressMonitor());
			SearchManager.ShowSearchResults(SearchOptions.FindPattern, results);
			SearchResultsHost.Current.BringToFront();
		}

		void FindNextClick(object sender, RoutedEventArgs e)
		{
			SaveOptions();
			if (SearchOptions.CurrentFindPattern.Length == 0)
				return;

			var location = new SearchLocation(
				SearchOptions.SearchTarget,
				SearchOptions.LookIn,
				SearchOptions.LookInFiletypes,
				SearchOptions.IncludeSubdirectories,
				SearchOptions.SearchTarget == SearchTarget.CurrentSelection
					? SearchManager.GetActiveSelection(true) : null);

			var strategy = SearchStrategyFactory.Create(
				SearchOptions.FindPattern,
				!SearchOptions.MatchCase,
				SearchOptions.MatchWholeWord,
				SearchOptions.SearchMode);

			var result = SearchManager.FindNext(strategy, location);
			SearchManager.SelectResult(result);
		}

		void CloseClick(object sender, RoutedEventArgs e)
		{
			Close();
		}
	}
}
