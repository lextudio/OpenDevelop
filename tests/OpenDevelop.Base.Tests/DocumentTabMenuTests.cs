using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AvalonDock;
using AvalonDock.Themes;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The menu of a document's tab had Close, Close All and Close All But This twice, from AvalonDock and from the IDE.</summary>
public sealed class DocumentTabMenuTests
{
	static MenuItem Docking(string header, string command)
	{
		var item = new MenuItem { Header = header };
		item.SetBinding(MenuItem.CommandProperty, new Binding { Path = new PropertyPath(command) });
		// As in the themes of AvalonDock.
		if (command == "CloseCommand")
			item.SetBinding(UIElement.VisibilityProperty, new Binding { Path = new PropertyPath("Visibility"), RelativeSource = RelativeSource.Self });
		return item;
	}

	static string[] Shown(ContextMenu menu) => menu.Items.OfType<FrameworkElement>().Where(item => item.Visibility == Visibility.Visible)
		.Select(item => item is MenuItem entry ? (string)entry.Header : "-").ToArray();

	[UIFact]
	public void EachCommandIsThereOnce_AlsoForTheNextTab()
	{
		var menu = new ContextMenu();
		menu.Items.Add(Docking("Close", "CloseCommand"));
		menu.Items.Add(Docking("Close All But This", "CloseAllButThisCommand"));
		menu.Items.Add(Docking("Close All", "CloseAllCommand"));
		menu.Items.Add(Docking("Close All But Pinned", "CloseAllButPinnedCommand"));
		menu.Items.Add(Docking("Float", "FloatCommand"));
		string[] expected = ["Close", "Close All", "Close All But This", "Save", "-", "Close All But Pinned", "Float"];

		for (int tab = 0; tab < 2; tab++) {
			DocumentTabMenu.Join(menu, new[] { "Close", "Close All", "Close All But This", "Save" }.Select(header => new MenuItem { Header = header }).ToList());
			Assert.Equal(expected, Shown(menu));
		}
	}

	[UIFact]
	public void AfterAChangeOfTheTheme_TheMenuOfTheNewThemeIsFollowed()
	{
		var manager = new DockingManager();
		var opened = new List<object>();
		DocumentTabMenu.WhenOpened(manager, (sender, _) => opened.Add(sender));
		manager.BeginInit();
		manager.Theme = new Vs2013LightTheme();
		manager.EndInit();
		var light = manager.DocumentContextMenu;
		Assert.NotNull(light);

		manager.Theme = new Vs2013DarkTheme();
		var dark = manager.DocumentContextMenu;
		// The fault: only the menu of the first theme was known.
		Assert.NotSame(light, dark);

		light.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
		dark.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
		Assert.Equal([dark], opened);
	}

	[UIFact]
	public void WithoutOwnItems_TheMenuStaysAsItIs()
	{
		var menu = new ContextMenu();
		menu.Items.Add(Docking("Close", "CloseCommand"));

		DocumentTabMenu.Join(menu, new List<object>());

		Assert.Equal(["Close"], Shown(menu));
	}
}
