using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AvalonDock.Properties;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The menus of pads and documents come from AvalonDock and kept the language they were made in.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class DockMenuTextsTests
{
	[UITheory]
	[InlineData("AvalonDockThemeVs2013AnchorableContextMenu", "Anchorable")]
	[InlineData("AvalonDockThemeVs2013DocumentContextMenu", "Document")]
	public void EveryItemOfAvalonDocksMenu_FollowsTheLanguage(string key, string kind)
	{
		var chosenBefore = CultureInfo.DefaultThreadCurrentUICulture;
		var before = Resources.Culture;
		try {
			CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en");
			DockMenuTexts.UseLanguage();
			var theme = new ResourceDictionary { Source = new Uri("/AvalonDock.Themes.VS2013;component/Themes/Generic.xaml", UriKind.Relative) };
			var menu = (ContextMenu)theme[key];
			var items = menu.Items.OfType<MenuItem>().ToList();
			var english = items.Select(item => (string)item.Header).ToList();
			var own = new MenuItem { Header = "Own" };
			menu.Items.Insert(0, own);

			// With other texts in all of them, each gets back the one that AvalonDock gives it.
			foreach (var item in items)
				item.Header = "?";
			DockMenuTexts.Update(menu, kind);
			Assert.Equal(english, items.Select(item => (string)item.Header));

			CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("zh-Hans");
			DockMenuTexts.UseLanguage();
			DockMenuTexts.Update(menu, kind);
			Assert.Equal("\u6d6e\u52a8", items.Single(item => BindingOperations.GetBinding(item, MenuItem.CommandProperty).Path.Path == "FloatCommand").Header);
			Assert.Equal("Own", own.Header);
		} finally {
			CultureInfo.DefaultThreadCurrentUICulture = chosenBefore;
			Resources.Culture = before;
		}
	}
}
