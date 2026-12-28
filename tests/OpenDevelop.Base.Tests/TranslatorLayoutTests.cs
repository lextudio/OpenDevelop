using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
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
}

public sealed class TranslatorLayoutChildTests
{
	public sealed record FileData(string Name);

	public sealed record Row(string StateText, FileData File, string OriginText, string ReviewText, string Context, string Source, string Reference, string Translation,
		string ProblemText, string TranslatorComment, string Notes, string Replacement, string ReplacementProblems) {
		public bool IsFuzzy { get; set; }
		public bool IsAccepted { get; set; }
		public bool CanAccept => false;
		public bool IsReplacementSelected { get; set; } = true;
	}

	public sealed record Data(Row[] Rows, bool IsPreviewing) {
		static string Shown(bool value) => value ? "Visible" : "Collapsed";
		public string DetailsVisibility => Shown(!IsPreviewing);
		public string OriginColumnVisibility => Shown(!IsPreviewing);
		public string ContextVisibility => Shown(!IsPreviewing);
		public string ReferenceVisibility => Shown(!IsPreviewing);
		public string CommentVisibility => Shown(!IsPreviewing);
		public bool IsReplacing { get; set; } = IsPreviewing;
		public string PreviewVisibility => Shown(IsPreviewing);
		public string LanguagesVisibility => "Collapsed";
		public string TermsVisibility => "Collapsed";
		public string ContextHeader => "Key";
		public string ReferenceHeader => "French";
	}

	[UIFact]
	public void The_columns_fit_and_problems_are_readable_Light() => Check("Light");

	[UIFact]
	public void The_columns_fit_and_problems_are_readable_Dark() => Check("Dark");

	static void Check(string theme)
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by TranslatorLayoutTests in a fresh process.");
		string sources = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "AddIns", "Misc", "Translations", "Project", "Src");
		// The markup as the view puts it together; the icons need the IDE's resources.
		string xaml = Regex.Match(File.ReadAllText(Path.Combine(sources, "TranslationsExtension.cs")), "const string Xaml = \"\"\"(.*?)\"\"\";", RegexOptions.Singleline).Groups[1].Value;
		foreach (Match part in Regex.Matches(File.ReadAllText(Path.Combine(sources, "TranslationProjectView.cs")), "\\.Replace\\(\"(<!-- project: \\w+ -->)\", \"\"\"(.*?)\"\"\"\\)", RegexOptions.Singleline))
			xaml = xaml.Replace(part.Groups[1].Value, part.Groups[2].Value);
		xaml = Regex.Replace(Regex.Replace(xaml, @"Source=""\{core:GetBitmap [^}]+\}""", ""), @"\$\{res:[\w.]*?(\w+)\}", "$1");
		var view = (FrameworkElement)XamlReader.Parse(xaml);
		view.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenDevelop;component/Themes/Theme." + theme + ".xaml", UriKind.Relative) });
		var row = new Row("Translated", new("StringResources.resx"), "Machine", "Not reviewed", "Dialog.NewProject.Browse", "Choose the folder of the new project.",
			"Choisissez le dossier du nouveau projet.", "Projektverzeichnis auswählen", "The full stop at the end is missing.", "", "Button", "Projektordner auswählen.", "The term is not the preferred one.");
		var grid = (DataGrid)view.FindName("TranslatorGrid");
		var window = new WalkthroughViewChildTests.NoWindow { RootVisual = view };
		try {
			foreach (bool preview in new[] { false, true }) {
				view.DataContext = new Data([row, row with { ProblemText = "" }], preview);
				const int width = 1150; // a window of 1600 with the Projects pad and a pad at the right
				for (int pass = 0; pass < 5; pass++) {
					view.Measure(new Size(width, 500));
					view.Arrange(new Rect(0, 0, width, 500));
					view.UpdateLayout();
					Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
				}
				WalkthroughViewChildTests.Picture(view, "translator-" + theme + (preview ? "-preview" : ""));
				var shown = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToArray();
				Assert.Equal(preview ? 7 : 13, shown.Length);
				Assert.InRange(shown.Sum(c => c.ActualWidth), width - 40, width + 1); // the widths are not rounded

				var pressed = (System.Windows.Controls.Primitives.ToggleButton)view.FindName("ReplaceButton");
				Assert.Equal(preview, pressed.IsChecked);
				Assert.Same(preview ? view.FindResource("ToolBarCheckedBackground") : Brushes.Transparent, ((Border)pressed.Template.FindName("Frame", pressed)).Background);

				TextBlock problem = WalkthroughViewChildTests.All<TextBlock>(grid).First(t => t.Text == row.ProblemText);
				Assert.Same(view.FindResource("ErrorForeground"), problem.Foreground);
				Assert.InRange(problem.TransformToAncestor(view).TransformBounds(new Rect(problem.RenderSize)).Right, 0, width);
				Assert.InRange(Contrast(((SolidColorBrush)problem.Foreground).Color, ((SolidColorBrush)view.FindResource("WindowBackground")).Color), 4.5, 21);
			}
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
