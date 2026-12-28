using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The grid of a translation project shows all its columns in the room a window of 1600 leaves for it.</summary>
public sealed class TranslatorLayoutTests
{
	[Theory]
	[InlineData("Light")]
	[InlineData("Dark")]
	public void The_columns_fit_and_problems_are_readable(string theme)
		=> WpfTestChild.Run("-method", "*TranslatorLayoutChildTests.The_columns_fit_and_problems_are_readable_" + theme);

	[Fact]
	public void The_diagram_draws_a_card_for_each_translation_and_goes_to_its_entry()
		=> WpfTestChild.Run("-method", "*TranslatorLayoutChildTests.The_diagram_draws_a_card_for_each_translation_and_goes_to_its_entry");

	[Fact]
	public void The_tip_of_a_state_shows_the_step_and_what_to_do()
		=> WpfTestChild.Run("-method", "*TranslatorLayoutChildTests.The_tip_of_a_state_shows_the_step_and_what_to_do");

	[Fact]
	public void The_menu_shows_the_entry_among_the_others_and_marks_a_key_used_twice()
		=> WpfTestChild.Run("-method", "*TranslatorLayoutChildTests.The_menu_shows_the_entry_among_the_others_and_marks_a_key_used_twice");
}

public sealed class TranslatorLayoutChildTests
{
	public sealed record FileData(string Name);

	public sealed record Row(string StateText, FileData File, string OriginText, string ReviewText, string Context, string Source, string Reference, string Translation,
		string ProblemText, string TranslatorComment, string Notes, string Replacement, string ReplacementProblems) {
		public bool IsFuzzy { get; set; }
		public bool IsAccepted { get; set; }
		public bool CanAccept => false;
		public LeXtudio.Translation.TranslationState State => LeXtudio.Translation.TranslationState.Translated;
		public LeXtudio.Translation.ReviewLevel Level { get; init; } = LeXtudio.Translation.ReviewLevel.Done;
		public bool IsReplacementSelected { get; set; } = true;
	}

	public sealed record RelatedRow(string Relation, string Kind, Row Row);

	public sealed record PlaceRow(string Text, string Source);

	public sealed record Data(Row[] Rows, bool IsPreviewing) {
		public string MoreVisibility => Shown(AllColumns && !IsPreviewing);
		public string FuzzyVisibility => Shown(AllColumns);
		public string AcceptVisibility => Shown(AllColumns);
		public string ReviewColumnVisibility => Shown(AllColumns && !IsPreviewing);
		public string WorkflowVisibility => Shown(!AllColumns && !IsPreviewing);
		public string StateVisibility => Shown(AllColumns && !IsPreviewing);
		public RelatedRow[] Related => [new("Same text", "SameText", Rows[0]), new("Similar text", "SimilarText", Rows[1]), new("Term: folder", "SameTerm", Rows[1]), new("Same area", "Nearby", Rows[0])];
		public PlaceRow[] Places => [new("Options \u203A Text Editor \u203A General \u203A Check Box", "GeneralEditorOptions.xaml:12")];
		public string RelatedVisibility => "Visible";
		public string MarkVisibility => "Collapsed";
		public bool CanGoOn => true;
		public string DiagramVisibility => "Collapsed";
		public string RelatedListVisibility => "Visible";
		public string PlacesMessageVisibility => "Collapsed";
		public string PlacesVisibility => Shown(!AllColumns); // unknown for the entry with all columns
		public string OriginVisibility => "Visible";
		public GridLength RelatedHeight { get; set; } = new(400);
		public Row SelectedRow { get; set; } = Rows[0];
		public string EntryText => "StringResources.resx \u203A Dialog.NewProject.Browse";
		public string NoteText => "Compared with Microsoft's documentation";
		public string NoteLink => "https://github.com/dotnet/wpf/blob/main/Strings.de.xlf#L1";
		public bool AllColumns { get; init; }
		static string Shown(bool value) => value ? "Visible" : "Collapsed";
		public string DetailsVisibility => Shown(!IsPreviewing);
		public string OriginColumnVisibility => Shown(AllColumns && !IsPreviewing);
		public string ContextVisibility => Shown(AllColumns && !IsPreviewing);
		public string ReferenceVisibility => Shown(!IsPreviewing);
		public string CommentVisibility => Shown(AllColumns && !IsPreviewing);
		public bool IsReplacing { get; set; } = IsPreviewing;
		public string PreviewVisibility => Shown(IsPreviewing);
		public string LanguagesVisibility => "Collapsed";
		public string ReviewVisibility => "Collapsed";
		public string BackVisibility => "Collapsed";
		public string GlossaryVisibility => "Collapsed";
		public string CancelTranslateVisibility => "Collapsed";
		public string ReplaceVisibility => Shown(IsPreviewing);
		public string[] Filters => ["All entries"];
		public int FilterIndex { get; set; }
		public string[] FileNames => ["All files"];
		public int FileIndex { get; set; }
		public string UserName { get; set; } = "Ada Lovelace";
		public string UserNameTip => "From Git";
		public string Progress => "Still to do in this list: 3120 of 3879";
		public string TermsVisibility => "Collapsed";
		public string ContextHeader => "Key";
		public string ReferenceHeader => "French";
	}

	[UIFact]
	public void The_columns_fit_and_problems_are_readable_Light() => Check("Light");

	[UIFact]
	public void The_columns_fit_and_problems_are_readable_Dark() => Check("Dark");

	// The icons of the toolbars, for the pictures. Each one has to be there. The IDE changes their black for a dark theme.
	static void ShowIcons(DependencyObject parent, string theme)
	{
		if (parent is Image { Tag: string icon } image) {
			string file = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "Main", "ICSharpCode.Core.Presentation", "Resources", "VS2026", icon, icon + "_16x.xaml");
			var drawing = (FrameworkElement)XamlReader.Parse(File.ReadAllText(file).Replace("#202020", theme == "Dark" ? "#F1F1F1" : "#202020"));
			drawing.Measure(new Size(16, 16));
			drawing.Arrange(new Rect(0, 0, 16, 16));
			var bitmap = new RenderTargetBitmap(32, 32, 192, 192, PixelFormats.Pbgra32);
			bitmap.Render(drawing);
			image.Source = bitmap;
		}
		foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()) ShowIcons(child, theme);
	}

	static void Check(string theme)
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by TranslatorLayoutTests in a fresh process.");
		string sources = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "AddIns", "Misc", "Translations", "Project", "Src");
		// The markup as the view puts it together; the icons need the IDE's resources.
		string xaml = Regex.Match(File.ReadAllText(Path.Combine(sources, "TranslationsExtension.cs")), "const string Xaml = \"\"\"(.*?)\"\"\";", RegexOptions.Singleline).Groups[1].Value;
		foreach (Match part in Regex.Matches(File.ReadAllText(Path.Combine(sources, "TranslationProjectView.cs")), "\\.Replace\\(\"(<!-- project: \\w+ -->)\", \"\"\"(.*?)\"\"\"\\)", RegexOptions.Singleline))
			xaml = xaml.Replace(part.Groups[1].Value, part.Groups[2].Value);
		xaml = Regex.Replace(Regex.Replace(xaml, @"Source=""\{core:GetBitmap Icons\.16x16\.([^}]+)\}""", "Tag=\"$1\""), @"\$\{res:[\w.]*?(\w+)\}", "$1");
		xaml = xaml.Replace("assembly=ICSharpCode.Translations", "assembly=" + typeof(ICSharpCode.Translations.NameConverter).Assembly.GetName().Name);
		var view = (FrameworkElement)XamlReader.Parse(xaml);
		view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenDevelop;component/Themes/Theme." + theme + ".xaml", UriKind.Relative) });
		var row = new Row("Translated", new("StringResources.resx"), "Machine", "Reviewed", "Dialog.NewProject.Browse", "Choose the folder of the new project.",
			"Choisissez le dossier du nouveau projet.", "Projektverzeichnis auswählen", "The full stop at the end is missing.", "", "Button", "Projektordner auswählen.", "The term is not the preferred one.");
		var grid = (DataGrid)view.FindName("TranslatorGrid");
		ShowIcons(view, theme);
		var window = new WalkthroughViewChildTests.NoWindow { RootVisual = view };
		try {
			foreach (var (preview, all) in new[] { (false, false), (false, true), (true, false) }) {
				view.DataContext = new Data([row, row with { ProblemText = "The term is not the preferred one.", ReviewText = "Not reviewed", Level = LeXtudio.Translation.ReviewLevel.None }], preview) { AllColumns = all };
				const int width = 1150; // a window of 1600 with the Projects pad and a pad at the right
				for (int pass = 0; pass < 5; pass++) {
					view.Measure(new Size(width, 700));
					view.Arrange(new Rect(0, 0, width, 700));
					view.UpdateLayout();
					Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
				}
				WalkthroughViewChildTests.Picture(view, "translator-" + theme + (preview ? "-preview" : all ? "-all" : ""));
				var shown = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToArray();
				Assert.Equal(preview ? 5 : all ? 13 : 5, shown.Length); // with a reference language and problems
				Assert.InRange(shown.Sum(c => c.ActualWidth), width - 40, width + 3); // the widths are not rounded

				// Nothing that is needed all the time is in the overflow.
				var bar = (ToolBar)view.FindName("MainToolBar");
				Assert.All(new[] { "FileBox", "HideReviewedBox", "StartHereBox", "RelatedButton", "DiagramButton", "TermsButton", "ReplaceButton", "ReferenceBox" }, name => Assert.False(ToolBar.GetIsOverflowItem((DependencyObject)view.FindName(name)), name));
				Assert.InRange(bar.ActualHeight, 22, 36);

				var pressed = (System.Windows.Controls.Primitives.ToggleButton)view.FindName("ReplaceButton");
				Assert.Equal(preview, pressed.IsChecked);
				Assert.Same(preview ? view.FindResource("ToolBarCheckedBackground") : Brushes.Transparent, ((Border)pressed.Template.FindName("Frame", pressed)).Background);

				var progress = (TextBlock)view.FindName("ProgressText");
				Assert.Equal("Still to do in this list: 3120 of 3879", progress.Text);
				Assert.True(progress.ActualWidth > 150);

				var below = (FrameworkElement)view.FindName("RelatedPanel");
				Assert.Equal(400, below.ActualHeight, 1.0);
				var box = (TextBox)view.FindName("TranslationBox");
				Assert.Equal(row.Translation, box.Text);
				Assert.InRange(box.ActualWidth, width / 2 - 40, width / 2);
				Assert.Contains(WalkthroughViewChildTests.All<TextBlock>(view.FindName("EditorPanel") as FrameworkElement), t => t.Text == row.ProblemText && t.ActualHeight > 0);
				var related = (DataGrid)view.FindName("RelatedGrid");
				Assert.InRange(related.Columns.Sum(c => c.ActualWidth), width - 40, width + 1);
				Assert.Equal(grid.ActualWidth, related.ActualWidth, 1.0); // both lists have the same edges
				Assert.InRange(related.ActualHeight, 120, 300);
				Assert.Equal(!all, WalkthroughViewChildTests.All<TextBlock>(below).Any(t => t.Text.EndsWith("Check Box", StringComparison.Ordinal) && t.ActualWidth > 100));
				Assert.True(((FrameworkElement)view.FindName("HelpText")).ActualWidth > 0);

				// Each relation has its colour, and so has each state, which is in another column.
				Color Tint(string text) => ((SolidColorBrush)((Border)VisualTreeHelper.GetParent(WalkthroughViewChildTests.All<TextBlock>(below).First(t => t.Text == text))).Background).Color;
				Assert.Equal(5, new[] { "Same text", "Similar text", "Term: folder", "Same area" }.Select(Tint).Append(Colors.Transparent).Distinct().Count());
				Assert.NotEqual(Tint("ToReview"), Tint("Done"));

				// The usual view says in one column how far an entry is; all columns keep the state and the review apart.
				string[] states = WalkthroughViewChildTests.All<TextBlock>(grid).Select(t => t.Text).ToArray();
				Assert.Equal((!preview && !all, all, all), (states.Contains("ToReview"), states.Contains("Translated"), states.Contains("Not reviewed")));

				TextBlock problem = WalkthroughViewChildTests.All<TextBlock>(grid).First(t => t.Text == "The term is not the preferred one." && t.ActualHeight > 0);
				// A problem of a reviewed entry has the usual colour of a text.
				Assert.All(WalkthroughViewChildTests.All<TextBlock>(view).Where(t => t.Text == row.ProblemText), t => Assert.Equal((0.75, view.FindResource(SystemColors.ControlTextBrushKey)), (t.Opacity, (object)t.Foreground)));
				Assert.Equal(Visibility.Collapsed, ((FrameworkElement)view.FindName("MarkReviewedButton")).Visibility);
				Assert.True(((FrameworkElement)view.FindName("MarkAndNextButton")).IsEnabled);
				Assert.Same(view.FindResource("ErrorForeground"), problem.Foreground);
				Assert.InRange(problem.TransformToAncestor(view).TransformBounds(new Rect(problem.RenderSize)).Right, 0, width);
				Assert.InRange(Contrast(((SolidColorBrush)problem.Foreground).Color, ((SolidColorBrush)view.FindResource("WindowBackground")).Color), 4.5, 21);
			}
		} finally {
			window.RootVisual = null;
		}
	}

	[UIFact]
	public void The_tip_of_a_state_shows_the_step_and_what_to_do()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by TranslatorLayoutTests in a fresh process.");
		static string NameOf(ICSharpCode.Translations.WorkflowStep step) => step switch { ICSharpCode.Translations.WorkflowStep.Check => "Needs checking", ICSharpCode.Translations.WorkflowStep.ToReview => "To review", _ => step.ToString() };
		foreach (var dark in new[] { false, true }) {
			var tips = Enum.GetValues<ICSharpCode.Translations.WorkflowStep>().Select(step => ICSharpCode.Translations.WorkflowTip.Draw(step, ["Translated by Ada Lovelace", "Read the translation and correct it if necessary. Then press Ctrl+Enter."], NameOf)).ToArray();
			var list = new StackPanel { Margin = new Thickness(8) };
			foreach (var tip in tips) list.Children.Add(new Border { Child = tip, Margin = new Thickness(0, 0, 0, 12) });
			var view = new Border { Background = dark ? new SolidColorBrush(Color.FromRgb(0x2D, 0x2D, 0x30)) : Brushes.White, Child = list };
			System.Windows.Documents.TextElement.SetForeground(view, dark ? Brushes.White : Brushes.Black);
			var window = new WalkthroughViewChildTests.NoWindow { RootVisual = view };
			try {
				view.Measure(new Size(440, 420));
				view.Arrange(new Rect(0, 0, 440, 420));
				view.UpdateLayout();
				WalkthroughViewChildTests.Picture(view, "state-tip-" + (dark ? "dark" : "light"));
				// The present step is the only one that is filled; the way back is there only for an entry to check.
				Assert.Equal([1, 1, 1, 1], tips.Select(t => WalkthroughViewChildTests.All<Border>(t).Count(b => b.Background is SolidColorBrush { Color.A: > 0 and < 255 })));
				Assert.Equal([2, 3, 2, 2], tips.Select(t => WalkthroughViewChildTests.All<System.Windows.Shapes.Path>(t).Count()));
				Assert.Equal([0, 1, 1, 2], tips.Select(t => WalkthroughViewChildTests.All<TextBlock>(t).Count(b => b.Text.StartsWith('\u2713'))));
				Assert.Equal("Needs checking. Translated by Ada Lovelace Read the translation and correct it if necessary. Then press Ctrl+Enter.", System.Windows.Automation.AutomationProperties.GetName(tips[1]));
			} finally {
				window.RootVisual = null;
			}
		}
	}

	[UIFact]
	public void The_menu_shows_the_entry_among_the_others_and_marks_a_key_used_twice()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by TranslatorLayoutTests in a fresh process.");
		var model = TranslatorHelpTests.Model(("File", "&File", "&Datei"), ("Open", "&Open", "\u00D6&ffnen"), ("Print", "P&rint...", "D&rucken..."), ("Preview", "Print Pre&view", "D&ruckvorschau"), ("Exit", "E&xit", ""));
		var rows = model.AllRows.ToDictionary(r => r.Context);
		LeXtudio.Translation.TranslatorRow gone = null;
		ICSharpCode.Translations.MenuEntry Entry(string name, string shortcut = "", bool menu = false) => new(name, name.Length == 0 ? "" : "${res:" + name + "}", shortcut, menu);
		var preview = new ICSharpCode.Translations.MenuPreview("Menu", "The access key {0} is used more than once in this menu.") { Go = row => gone = row };
		var view = new Border { Background = Brushes.White, Child = preview };
		var window = new WalkthroughViewChildTests.NoWindow { RootVisual = view };
		try {
			preview.Show(new(false, ["${res:File}"], [Entry("Open", "Ctrl+O", true), Entry(""), Entry("Print", "Ctrl+P"), Entry("Preview"), Entry(""), Entry("Exit", "Alt+F4")]), rows["Print"], rows.GetValueOrDefault);
			view.Measure(new Size(300, 260));
			view.Arrange(new Rect(0, 0, 300, 260));
			view.UpdateLayout();
			WalkthroughViewChildTests.Picture(view, "menu");
			var items = preview.Items.ToArray();
			Assert.Equal(["\u00D6ffnen", "Drucken...", "Druckvorschau", "Exit"], items.Select(System.Windows.Automation.AutomationProperties.GetName));
			Assert.Equal("The access key R is used more than once in this menu.", preview.Keys);
			items[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
			Assert.Same(rows["Open"], gone);
			preview.Show(null, rows["Print"], rows.GetValueOrDefault);
			Assert.Equal(Visibility.Collapsed, preview.Visibility);
		} finally {
			window.RootVisual = null;
		}
	}

	[UIFact]
	public void The_diagram_draws_a_card_for_each_translation_and_goes_to_its_entry()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by TranslatorLayoutTests in a fresh process.");
		var model = TranslatorHelpTests.Model(("Dialog.None", "None", "Keine Aktion"), ("A.None", "&None", "Kei&ne"), ("B.None", "None", "Keine"), ("C.None", "(none)", "(keine)"), ("D.None", "None:", "Keine Aktion:"),
			("Dialog.Folder", "Choose the folder of the new project", "Projektordner auswählen"), ("Dialog.Save", "Save", "Speichern"));
		var entry = model.AllRows.First(r => r.Context == "Dialog.None");
		var related = new ICSharpCode.Translations.RelatedEntries(model.AllRows).Of(entry);
		LeXtudio.Translation.TranslatorRow gone = null;
		var diagram = new ICSharpCode.Translations.RelatedDiagram(new() {
			Name = (relation, _) => relation == ICSharpCode.Translations.EntryRelation.SameText ? "Same text" : relation == ICSharpCode.Translations.EntryRelation.Nearby ? "Same area" : relation.ToString(),
			Why = (relation, common) => relation == ICSharpCode.Translations.EntryRelation.SameText ? "Both have the same text." : "Words in common: " + common,
			Differs = "The same text is translated differently here.", Hint = "Point at a card to see how it is related.",
		}) { Go = row => gone = row };
		var view = new Border { Background = Brushes.White, Child = diagram };
		var window = new WalkthroughViewChildTests.NoWindow { RootVisual = view };
		try {
			diagram.Show(entry, related);
			view.Measure(new Size(1150, 300));
			view.Arrange(new Rect(0, 0, 1150, 300));
			view.UpdateLayout();
			WalkthroughViewChildTests.Picture(view, "diagram");
			var cards = diagram.Cards.ToArray();
			// "Keine" of A and B, "(keine)" of C, the one that agrees, and the two entries beside it.
			Assert.Equal(5, cards.Length);
			Assert.Contains(WalkthroughViewChildTests.All<TextBlock>(cards[0]), t => t.Text == "\u00D72");
			Assert.Contains(WalkthroughViewChildTests.All<TextBlock>(cards[0]), t => t.Text.StartsWith("\u2260 ", StringComparison.Ordinal));
			Assert.All(cards, c => Assert.InRange(Canvas.GetLeft(c) + c.ActualWidth, 0, 1150));
			// The card under the mouse says why, and what is not on the way to it fades.
			cards[0].RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
			Assert.Equal("Both have the same text. The same text is translated differently here.", diagram.Explanation);
			var frame = new System.Windows.Threading.DispatcherFrame();
			new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(400), System.Windows.Threading.DispatcherPriority.Background, (s, _) => { ((System.Windows.Threading.DispatcherTimer)s).Stop(); frame.Continue = false; }, diagram.Dispatcher).Start();
			System.Windows.Threading.Dispatcher.PushFrame(frame);
			view.UpdateLayout();
			WalkthroughViewChildTests.Picture(view, "diagram-over");
			view.Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x2D, 0x30));
			System.Windows.Documents.TextElement.SetForeground(view, Brushes.White);
			view.UpdateLayout();
			WalkthroughViewChildTests.Picture(view, "diagram-over-dark");
			Assert.Contains(WalkthroughViewChildTests.All<System.Windows.Shapes.Path>(diagram), p => p.StrokeThickness == 3);
			cards[0].RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.MouseLeaveEvent });
			Assert.DoesNotContain(WalkthroughViewChildTests.All<System.Windows.Shapes.Path>(diagram), p => p.StrokeThickness == 3);
			cards[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
			Assert.Equal("A.None", gone?.Context);
		} finally {
			window.RootVisual = null;
		}
	}

	/// <summary>The contrast ratio of WCAG, which asks for 4.5 for a text of this size.</summary>
	static double Contrast(Color one, Color other)
	{
		static double Part(byte value) => value / 255.0 is var v && v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
		static double Luminance(Color c) => 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
		double a = Luminance(one), b = Luminance(other);
		return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
	}
}
