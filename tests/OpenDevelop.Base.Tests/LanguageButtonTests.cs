using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class LanguageButtonTests : IDisposable
{
	public LanguageButtonTests() => AddInTestSupport.InitializeServices();

	public void Dispose() => SD.TearDownForUnitTests();

	static readonly UILanguage[] Languages = [
		new("English", "en", "uk.png", false), new("简体中文", "zh-Hans", "chinalg.png", false), new("Deutsch", "de", "germany.png", false)
	];

	static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

	[UIFact]
	public void TheMenuNamesEveryLanguageAndChecksTheCurrentOne()
	{
		var chosen = new List<string>();
		var items = LanguageButton.CreateMenu(Languages, Languages[1], language => chosen.Add(language.Code)).Items.Cast<MenuItem>().ToList();

		Assert.Equal(["English", "简体中文", "Deutsch"], items.Select(item => item.Header));
		Assert.Equal([false, true, false], items.Select(item => item.IsChecked));
		Assert.All(items, item => Assert.Null(item.Icon));

		Click(items[1]);
		Assert.Empty(chosen); // the texts of the whole IDE are not read again for nothing
		Click(items[2]);
		Assert.Equal(["de"], chosen);
	}
}
