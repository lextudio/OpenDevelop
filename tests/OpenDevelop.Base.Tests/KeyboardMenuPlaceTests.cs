using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ICSharpCode.Core.Presentation;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Shift+F10 and the menu key opened the menu of a tree or a list in the middle of it.</summary>
public sealed class KeyboardMenuPlaceTests
{
	static bool registered;

	static void Open(FrameworkElement source, double x, double y)
		=> source.RaiseEvent((ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs), BindingFlags.Instance | BindingFlags.NonPublic, null, [source, true, x, y], null)!);

	static T InWindow<T>(T control) where T : FrameworkElement
	{
		if (!registered)
			KeyboardMenuPlace.Register();
		registered = true;
		_ = new Window { Content = control };
		control.Measure(new Size(200, 300));
		control.Arrange(new Rect(0, 0, 200, 300));
		control.UpdateLayout();
		return control;
	}

	[UIFact]
	public void AList_HasItsMenuBelowTheRowWithTheFocus_AndAClickAtThePointer()
	{
		var list = InWindow(new ListBox { ContextMenu = new ContextMenu(), ItemsSource = Enumerable.Range(0, 5).Select(i => "row " + i).ToArray() });
		var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(2);

		Open(row, -1, -1);
		Assert.Equal(PlacementMode.Bottom, ContextMenuService.GetPlacement(list));
		var place = ContextMenuService.GetPlacementRectangle(list);
		Assert.Equal(row.TranslatePoint(new Point(0, row.ActualHeight), list).Y, place.Bottom, 1);
		Assert.InRange(place.Height, 5, 60);

		// The list has the focus, and a row is selected.
		list.SelectedIndex = 1;
		Open(list, -1, -1);
		Assert.Equal(place.Top, ContextMenuService.GetPlacementRectangle(list).Bottom, 1);

		Open(row, 10, 10);
		Assert.Equal(DependencyProperty.UnsetValue, list.ReadLocalValue(ContextMenuService.PlacementProperty));
		Assert.Equal(DependencyProperty.UnsetValue, list.ReadLocalValue(ContextMenuService.PlacementRectangleProperty));
	}

	[UITheory]
	[InlineData(false)]
	[InlineData(true)] // As in the outline
	public void ATree_HasItsMenuBelowTheNode_NotBelowItsChildren(bool menuOfTheNode)
	{
		var node = new TreeViewItem { Header = "node", IsExpanded = true, ItemsSource = Enumerable.Range(0, 5).Select(i => "child " + i).ToArray() };
		var tree = new TreeView { Items = { new TreeViewItem { Header = "first" }, node } };
		FrameworkElement owner = menuOfTheNode ? node : tree;
		owner.ContextMenu = new ContextMenu();
		InWindow(tree);

		Open(node, -1, -1);
		var place = ContextMenuService.GetPlacementRectangle(owner);
		Assert.True(node.ActualHeight > 60);
		Assert.InRange(place.Bottom - node.TranslatePoint(new Point(), owner).Y, 5, 40);
	}

	/// <summary>A handler that opens its own menu, or a menu of something else, is left alone.</summary>
	[UIFact]
	public void OtherMenus_StayWhereTheyAre()
	{
		var list = InWindow(new ListBox { ContextMenu = new ContextMenu(), ItemsSource = new[] { "row" } });
		var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
		list.ContextMenuOpening += (_, e) => e.Handled = true;
		Open(row, -1, -1);
		Assert.Equal(DependencyProperty.UnsetValue, list.ReadLocalValue(ContextMenuService.PlacementProperty));

		var button = InWindow(new Button { ContextMenu = new ContextMenu(), Content = "text" });
		Open(button, -1, -1);
		Assert.Equal(DependencyProperty.UnsetValue, button.ReadLocalValue(ContextMenuService.PlacementProperty));
	}
}
