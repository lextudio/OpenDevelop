#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// The keys that every editor of the Properties pad has in common, whichever designer or toolkit made it: Escape takes back what
/// is typed, after Enter the user goes on in the same box, though the designer's answer builds the rows anew, and the arrows go
/// from a check box to the next row.
/// </summary>
sealed class PropertyPadKeys
{
	readonly PropertyGrid grid;
	TextBox? box;
	string before = "";
	// What the user has typed since, perhaps while the answer to the edit before it is on its way.
	string typing = "";
	(Func<DependencyObject?> Find, TextBox Old, DateTime Until, bool Again)? resume;

	PropertyPadKeys(PropertyGrid grid)
	{
		this.grid = grid;
		place = new ScrollPlace(grid, () => grid.Template?.FindName("PART_PropertyItemsControl", grid) is ItemsControl rows ? Descendants<ScrollViewer>(rows).FirstOrDefault() : null);
	}

	public static PropertyPadKeys Attach(PropertyGrid grid)
	{
		var keys = new PropertyPadKeys(grid);
		grid.GotKeyboardFocus += (_, e) => {
			keys.worksInGrid = true;
			keys.box = e.NewFocus as TextBox;
			keys.before = keys.typing = keys.box?.Text ?? "";
		};
		grid.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) => {
			if (e.OriginalSource is TextBox { IsKeyboardFocused: true } changed && changed == keys.box) keys.typing = changed.Text;
		}), handledEventsToo: true);
		grid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(keys.OnKeyDown), handledEventsToo: true);
		grid.PreviewMouseWheel += (_, _) => keys.place.Release();
		grid.PreviewTouchDown += (_, _) => keys.place.Release();
		grid.PreviewKeyDown += (_, e) => {
			keys.worksInGrid = true;
			// These go to another row, which is scrolled into view.
			if (e.Key is Key.Tab or Key.Up or Key.Down or Key.PageUp or Key.PageDown) keys.place.Release();
		};
		// A click tells where the user works: a design surface need not take the keyboard focus from the grid.
		EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, e) => {
			// A dialog that a row has opened belongs to the work in the grid.
			if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) return;
			keys.worksInGrid = e.OriginalSource is Visual clicked && grid.IsAncestorOf(clicked);
			if (keys.worksInGrid && Ancestor<ScrollBar>(e.OriginalSource as DependencyObject) != null) keys.place.Release();
		}), handledEventsToo: true);
		// The next step can come before the designer has answered the first one, and each answer builds the rows anew.
		grid.AddHandler(LengthBox.SteppedEvent, new RoutedEventHandler((_, _) => { if (Keyboard.FocusedElement is TextBox stepped) keys.GoOnIn(stepped, again: true); }));
		grid.AddHandler(LengthBox.RefusedEvent, new RoutedEventHandler((_, e) => { if (e is ValueRefusedEventArgs refused) PropertyPadRefusal.Value(refused.Text, refused.Property, refused.Reason); }));
		return keys;
	}

	bool worksInGrid;
	readonly ScrollPlace place;

	/// <summary>Shows an object in the grid, which scrolls to its top then. While the user works in the grid, it is the answer to an edit
	/// made there, and the rows stay where they are.</summary>
	public void Show(Action show)
	{
		// The button or box that was used goes with the old rows, and the focus to what contains the grid.
		worksInGrid = worksInGrid && (grid.IsKeyboardFocusWithin
			|| Keyboard.FocusedElement is var focused && (focused is null or Window || focused is Visual visual && visual.IsAncestorOf(grid)));
		if (!worksInGrid) {
			place.StartAtTop();
			show();
			return;
		}
		place.Keep();
		grid.IsScrollingToTopAfterRefresh = false;
		try { show(); }
		finally { grid.IsScrollingToTopAfterRefresh = true; }
	}

	void GoOnIn(TextBox typed, bool again = false)
	{
		before = typing = typed.Text;
		if (FindAgain(typed) is not { } find) return;
		if (resume == null) grid.LayoutUpdated += OnLayoutUpdated;
		// The answer of a designer in a process of its own takes a moment.
		resume = (find, typed, DateTime.UtcNow.AddSeconds(5), again);
	}

	void OnKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter && e.OriginalSource is TextBox { AcceptsReturn: false } typed) {
			GoOnIn(typed);
		} else if (e.Key == Key.Escape && !e.Handled && e.OriginalSource == box && box is { IsReadOnly: false } && box.Text != before) {
			box.Text = before;
			// Nothing is left to commit when the focus goes.
			box.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
			box.SelectAll();
			e.Handled = true;
		} else if (e.Key is Key.Up or Key.Down && !e.Handled && e.OriginalSource is CheckBox check && Ancestor<PropertyItem>(check) is { } item) {
			e.Handled = FocusNeighbor(item, e.Key == Key.Down);
		}
	}

	/// <summary>What finds the element that has the box after the rows are built anew; null for a box that takes care of itself.</summary>
	Func<DependencyObject?>? FindAgain(TextBox box)
	{
		if (box.DataContext is EventItem { Name: var name }) return () => PropertyPadViewModel.FindEventRowElement(grid, name);
		if (Ancestor<TextCategoryEditor>(box) is { } font && font.SizeBox.IsAncestorOf(box)) return () => Descendants<TextCategoryEditor>(grid).FirstOrDefault()?.SizeBox;
		if (Ancestor<LayoutCategoryEditor>(box) is { } layout && layout.PlaceOf(box) is { } at) return () => Descendants<LayoutCategoryEditor>(grid).FirstOrDefault()?.BoxAt(at);
		// The names of the rows that contain it, the outermost first.
		var path = new List<string>();
		// Which box of the row, as the one for the height of a Grid's second row.
		var index = 0;
		for (DependencyObject? parent = box; parent != null; parent = VisualTreeHelper.GetParent(parent))
			if (parent is PropertyItem item) {
				if (path.Count == 0 && item.Editor is { } editor) index = Math.Max(0, Descendants<TextBox>(editor).ToList().IndexOf(box));
				path.Insert(0, item.PropertyName);
			}
		if (path.Count == 0) return null;
		return () => {
			PropertyItem? row = null;
			foreach (var property in path) {
				row = (row == null ? grid.Properties : row.Properties)?.OfType<PropertyItem>().FirstOrDefault(item => item.PropertyName == property);
				if (row == null) return null;
			}
			return row!.Editor is { } found ? Descendants<TextBox>(found).ElementAtOrDefault(index) ?? found : null;
		};
	}

	void OnLayoutUpdated(object? sender, EventArgs e)
	{
		if (resume is not { } last) return;
		var focused = Keyboard.FocusedElement as DependencyObject;
		var isFree = focused is null or Window || focused == last.Old || focused is Visual visual && visual.IsAncestorOf(grid);
		if (!isFree || DateTime.UtcNow > last.Until) {
			// The user has gone on to something else, or no new row came.
			Stop();
			return;
		}
		if (last.Find() is not { } row || Descendants<TextBox>(row).FirstOrDefault() is not { IsVisible: true } next || next == last.Old || PresentationSource.FromVisual(next) == null) return;
		if (last.Again) resume = last with { Old = next };
		else Stop();
		// The new box has the value of the answer. What was typed into the old one meanwhile goes on in it.
		var unfinished = typing != before ? typing : null;
		if (next.Focus()) {
			if (unfinished == null) next.SelectAll();
			else {
				next.Text = unfinished;
				next.CaretIndex = unfinished.Length;
			}
		}

		void Stop()
		{
			resume = null;
			grid.LayoutUpdated -= OnLayoutUpdated;
		}
	}

	bool FocusNeighbor(PropertyItem item, bool down)
	{
		double Top(PropertyItem row) => row.TranslatePoint(default, grid).Y;
		var own = Top(item);
		var rows = Descendants<PropertyItem>(grid).Where(row => row.IsVisible && row != item && (down ? Top(row) > own : Top(row) < own));
		foreach (var row in down ? rows.OrderBy(Top) : rows.OrderByDescending(Top)) {
			if (Descendants<Control>(row).FirstOrDefault(control => control is TextBoxBase or CheckBox or ComboBox or Button && control.Focusable && control.IsEnabled && control.IsVisible) is not { } editor) continue;
			row.BringIntoView();
			return editor.Focus();
		}
		return false;
	}

	static T? Ancestor<T>(DependencyObject? element) where T : DependencyObject
	{
		while (element != null && element is not T) element = VisualTreeHelper.GetParent(element);
		return element as T;
	}

	internal static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
	{
		if (parent is T self) yield return self;
		for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
			foreach (var deeper in Descendants<T>(VisualTreeHelper.GetChild(parent, i))) yield return deeper;
	}
}
