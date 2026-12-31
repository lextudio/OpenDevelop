using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.Properties;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class ManageAssemblyListsDialogTests
{
	/// <summary>The button with the longest text of the dialog was cut, in Russian for example.</summary>
	[Fact]
	public void TheTextOfTheLongButtonFitsInEveryLanguage()
		=> WpfTestChild.Run("-method", "*ManageAssemblyListsDialogChildTests.LongButton_Child");
}

public sealed class ManageAssemblyListsDialogChildTests
{
	[UIFact]
	public void LongButton_Child()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by ManageAssemblyListsDialogTests in a fresh process.");
		ILSpyComposition.Start();
		CultureInfo? before = Resources.Culture;
		using (var theme = File.OpenRead(Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "Main", "SharpDevelop", "Themes", "Theme.Light.xaml")))
			Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(theme));
		try {
			var cut = new List<string>();
			foreach (string language in new[] { "en", "cs", "de", "es", "es-mx", "fi", "fr", "hu", "it", "ja", "ko", "nl", "no", "pl", "pt", "pt-br", "ro", "ru", "sv", "tr", "zh-Hans", "zh-Hant" }) {
				Resources.Culture = CultureInfo.GetCultureInfo(language);
				var dialog = new ManageAssemblyListsDialog(new SettingsService());
				var content = (Grid)dialog.Content;
				double width = dialog.MinWidth - 20; // the borders of the window
				content.Measure(new Size(width, dialog.MinHeight));
				content.Arrange(new Rect(0, 0, width, dialog.MinHeight));
				content.UpdateLayout();

				var button = (Button)dialog.FindName("addPreconfiguredListButton");
				var close = content.Children.OfType<Button>().Single(b => b.IsCancel);
				double room = content.ColumnDefinitions.Take(4).Sum(c => c.ActualWidth) - close.ActualWidth - 8;
				button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
				if (button.DesiredSize.Width > room)
					cut.Add($"{language}: {button.DesiredSize.Width:0} of {room:0}");
			}
			Assert.Empty(cut);
		} finally {
			Resources.Culture = before;
			SD.TearDownForUnitTests();
		}
	}
}
