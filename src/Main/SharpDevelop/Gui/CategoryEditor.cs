#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// An editor for several properties of one category at once, over the whole width of the Properties pad. It reads and writes the values
/// of the grid's own rows, so several selected elements, undo and refused edits behave as in those. <see cref="PropertyCategoryPanel"/>
/// shows it in place of the first of its rows, and makes a new one whenever the grid has built its rows anew.
/// </summary>
public abstract class CategoryEditor : Grid
{
	// The kinds of editors whose rows the user wants to see. A commit builds the rows, and with them the editor, anew.
	static readonly HashSet<Type> rowsShown = new();

	protected CategoryEditor(IReadOnlyList<PropertyItem> items)
	{
		if (items.Count == 0) throw new ArgumentException("An editor stands for at least one row.", nameof(items));
		Items = items;
		Margin = new Thickness(0, 2, 4, 4);
		RowsButton = new ToggleButton {
			Content = "…", MinWidth = 24, ToolTip = DesignerText.Get("Designer.Properties.ShowEachProperty", "Show each property"), IsChecked = RowsShown,
			HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
		};
		RowsButton.Click += (_, _) => {
			RowsShown = RowsButton.IsChecked == true;
			RowsShownChanged?.Invoke(this, EventArgs.Empty);
		};
	}

	/// <summary>The rows this editor stands for.</summary>
	public IReadOnlyList<PropertyItem> Items { get; }

	/// <summary>Shows the rows too, for what the editor leaves out. The editor puts it where it has room.</summary>
	public ToggleButton RowsButton { get; }

	/// <summary>Whether the user sees the rows as well, for every editor of this kind.</summary>
	public bool RowsShown {
		get => rowsShown.Contains(GetType());
		protected set {
			if (value) rowsShown.Add(GetType());
			else rowsShown.Remove(GetType());
		}
	}

	public event EventHandler? RowsShownChanged;
}
