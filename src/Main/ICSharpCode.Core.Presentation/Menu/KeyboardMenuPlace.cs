#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>
	/// Shift+F10 and the menu key in a tree, a list or a table: the menu opens below the row with the keyboard focus. WPF puts it in
	/// the middle of the control that has the menu.
	/// </summary>
	public static class KeyboardMenuPlace
	{
		// A window may have a thread of its own.
		[ThreadStatic]
		static Action? takeBack;

		/// <summary>For all windows, once per process.</summary>
		public static void Register()
			// The event comes here last, after the handlers that fill a menu or open another one. WPF opens the menu after it.
			=> EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.ContextMenuOpeningEvent, new ContextMenuEventHandler(OnOpening));

		static void OnOpening(object sender, ContextMenuEventArgs e)
		{
			// A menu that did not open, such as an empty one, was not closed either.
			takeBack?.Invoke();
			if (!MenuService.IsFromKeyboard(e) || e.OriginalSource is not FrameworkElement focused)
				return;
			// The control whose menu WPF will open.
			FrameworkElement? owner = focused;
			while (owner != null && (owner.ContextMenu == null || !owner.IsEnabled && !ContextMenuService.GetShowOnDisabled(owner)))
				owner = ParentOf(owner);
			if (owner is not { ContextMenu: { } menu } || owner.ReadLocalValue(ContextMenuService.PlacementProperty) != DependencyProperty.UnsetValue
				|| PlaceIn(owner, focused) is not { } place)
				return;
			// These count more than the place that WPF gives the menu itself. Only for this time: after a click the menu opens at the pointer.
			ContextMenuService.SetPlacement(owner, PlacementMode.Bottom);
			ContextMenuService.SetPlacementRectangle(owner, place);
			menu.Closed += OnClosed;
			takeBack = () => {
				takeBack = null;
				menu.Closed -= OnClosed;
				owner.ClearValue(ContextMenuService.PlacementProperty);
				owner.ClearValue(ContextMenuService.PlacementRectangleProperty);
			};

			void OnClosed(object closed, RoutedEventArgs args) => takeBack?.Invoke();
		}

		/// <summary>The row with the focus in the coordinates of the control with the menu; null where there is no row.</summary>
		internal static Rect? PlaceIn(FrameworkElement owner, FrameworkElement focused)
		{
			FrameworkElement? row = focused is Selector { SelectedIndex: >= 0 } list
				? list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) as FrameworkElement : focused;
			while (row is not (null or TreeViewItem or ListBoxItem or DataGridCell))
				row = row == owner ? null : ParentOf(row);
			// Without the rows below its node.
			if (row is TreeViewItem item)
				row = item.Template?.FindName("PART_Header", item) as FrameworkElement ?? item;
			if (row == null || row != owner && !owner.IsAncestorOf(row))
				return null;
			var place = Place();
			if (place.Bottom <= 0 || place.Top >= owner.ActualHeight) {
				row.BringIntoView();
				owner.UpdateLayout();
				place = Place();
			}
			// A long row may begin or end outside of the control.
			place.Intersect(new Rect(owner.RenderSize));
			return place.IsEmpty ? null : place;

			Rect Place() => row == owner ? new Rect(owner.RenderSize) : row.TransformToAncestor(owner).TransformBounds(new Rect(row.RenderSize));
		}

		static FrameworkElement? ParentOf(FrameworkElement element)
		{
			for (DependencyObject? parent = VisualTreeHelper.GetParent(element) ?? element.Parent; parent != null;
				parent = parent is Visual ? VisualTreeHelper.GetParent(parent) : LogicalTreeHelper.GetParent(parent))
				if (parent is FrameworkElement found)
					return found;
			return null;
		}
	}
}
