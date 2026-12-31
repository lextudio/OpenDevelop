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
		internal ComboBox ReplacementCombo => replacementCombo;
		internal Button ReplaceButton => replaceButton;
		internal Button ReplaceAllButton => replaceAllButton;
		internal CheckBox UseRegexCheckBox => useRegexCheckBox;
		internal TextBox EditableSearchTextBox =>
			searchPatternCombo.Template.FindName("PART_EditableTextBox", searchPatternCombo) as TextBox;

		/// <summary>Shows the single Find in Files dialog, centred over the workbench, and focuses
		/// the search box. The command used to create one non-modal window per invocation, each in
		/// the taskbar and each with its own unsaved options.</summary>
		/// <param name="isReplace">For Search &gt; Replace: with the box and the buttons to replace, instead of Find All.</param>
		public static FindInFilesDialog ShowOrActivate(bool isReplace = false)
		{
			var existing = Application.Current?.Windows.OfType<FindInFilesDialog>().FirstOrDefault();
			if (existing != null) {
				existing.IsReplace = isReplace;
				if (existing.GetSelectedText() is { Length: > 0 } selected)
					existing.searchPatternCombo.Text = selected;
				existing.Activate();
				existing.FocusSearchBox();
				return existing;
			}

			var dialog = new FindInFilesDialog { IsReplace = isReplace };
			if (Application.Current?.MainWindow is Window mainWindow)
				dialog.Owner = mainWindow;
			dialog.Show();
			return dialog;
		}

		bool isReplace;

		internal bool IsReplace {
			get => isReplace;
			set {
				isReplace = value;
				Title = StringParser.Parse(value ? "${res:FindInFiles.Replace}" : "${res:FindInFiles.Title}");
				Width = value ? 540 : 440;
				replaceLabel.Visibility = replacementCombo.Visibility = replaceButton.Visibility = replaceAllButton.Visibility
					= value ? Visibility.Visible : Visibility.Collapsed;
				findAllButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
				findAllButton.IsDefault = !value;
				findNextButton.IsDefault = value;
			}
		}

		public FindInFilesDialog()
		{
			InitializeComponent();
			IsReplace = false;
			replacementCombo.ItemsSource = SearchOptions.ReplacePatterns;
			replacementCombo.Text = SearchOptions.ReplacePattern;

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
			// Windows brings another program to the front when this window closes after a message box was open over it.
			Closing += (_, _) => Owner?.Activate();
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
			findNextButton.IsEnabled = replaceButton.IsEnabled = replaceAllButton.IsEnabled = !string.IsNullOrWhiteSpace(searchPatternCombo.Text);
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
			if (isReplace)
				SearchOptions.ReplacePattern = replacementCombo.Text;
		}

		/// <summary>What to search for and where, from the dialog. Null after a message when the pattern is no valid regular expression.</summary>
		(ISearchStrategy Strategy, SearchLocation Location)? CreateSearch()
		{
			SaveOptions();
			return CreateSearchFromOptions();
		}

		/// <summary>The same from the options of the last search, for Find Next without the dialog.</summary>
		internal static (ISearchStrategy Strategy, SearchLocation Location)? CreateSearchFromOptions()
		{
			var location = new SearchLocation(
				SearchOptions.SearchTarget,
				SearchOptions.LookIn,
				SearchOptions.LookInFiletypes,
				SearchOptions.IncludeSubdirectories,
				SearchOptions.SearchTarget == SearchTarget.CurrentSelection
					? SearchManager.GetActiveSelection(true) : null);
			try {
				return (SearchStrategyFactory.Create(
					SearchOptions.FindPattern,
					!SearchOptions.MatchCase,
					SearchOptions.MatchWholeWord,
					SearchOptions.SearchMode), location);
			} catch (SearchPatternException ex) {
				SD.MessageService.ShowWarning(ex.Message);
				return null;
			}
		}

		void FindAllClick(object sender, RoutedEventArgs e)
		{
			if (CreateSearch() is not var (strategy, location))
				return;
			// Stream the matches into the Search Results pad. FindAll returns the matches to its
			// caller and shows nothing; calling it here used to search the whole solution and then
			// drop the results on the floor, so the dialog's Find All appeared to do nothing.
			var results = SearchManager.FindAllParallel(strategy, location, SD.StatusBar.CreateProgressMonitor());
			SearchManager.ShowSearchResults(SearchOptions.FindPattern, results);
		}

		SearchResultMatch lastMatch;

		void FindNextClick(object sender, RoutedEventArgs e) => SelectNext(replacesSelected: false);

		/// <summary>Replaces the match that is selected and goes to the next one; with none selected it only goes there.</summary>
		void ReplaceClick(object sender, RoutedEventArgs e) => SelectNext(replacesSelected: true);

		void SelectNext(bool replacesSelected)
		{
			if (searchPatternCombo.Text.Length == 0 || CreateSearch() is not var (strategy, location))
				return;
			if (replacesSelected)
				SearchManager.Replace(SearchManager.GetSelectedMatch(strategy, location, lastMatch), SearchOptions.ReplacePattern);
			lastMatch = SearchManager.SelectNext(strategy, location);
			// Going to a match in another file takes the focus there.
			Activate();
		}

		void ReplaceAllClick(object sender, RoutedEventArgs e)
		{
			if (searchPatternCombo.Text.Length == 0 || CreateSearch() is not var (strategy, location))
				return;
			lastMatch = null;
			int replaced, inReadOnlyFiles;
			Mouse.OverrideCursor = Cursors.Wait;
			try {
				var results = SearchManager.FindAllAndWait(strategy, location, SD.StatusBar.CreateProgressMonitor());
				replaced = SearchManager.ReplaceAll(results, SearchOptions.ReplacePattern, default, out inReadOnlyFiles);
			} finally {
				Mouse.OverrideCursor = null;
			}
			if (replaced == 0 && inReadOnlyFiles > 0)
				SD.MessageService.ShowMessage("${res:FindInFiles.OnlyReadOnly}", "${res:FindInFiles.Replace}");
			else
				SearchManager.ShowReplaceDoneMessage(replaced);
		}

		void CloseClick(object sender, RoutedEventArgs e)
		{
			Close();
		}
	}
}
