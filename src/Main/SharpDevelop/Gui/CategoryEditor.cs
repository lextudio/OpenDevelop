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
/// An editor for several properties of one category at once, in lines of the same columns as the rows of the Properties pad. It reads and writes the values
/// of the grid's own rows, so several selected elements, undo and refused edits behave as in those. <see cref="PropertyCategoryPanel"/>
/// shows it in place of the first of its rows, and makes a new one whenever the grid has built its rows anew.
/// </summary>
public abstract class CategoryEditor : StackPanel
{
	// The kinds of editors whose rows the user wants to see. A commit builds the rows, and with them the editor, anew.
	static readonly HashSet<Type> rowsShown = new();

	protected CategoryEditor(IReadOnlyList<PropertyItem> items)
	{
		if (items.Count == 0) throw new ArgumentException("An editor stands for at least one row.", nameof(items));
		Items = items;
		RowsButton = new ToggleButton {
			Content = "…", Width = 18, ToolTip = DesignerText.Get("Designer.Properties.ShowEachProperty", "Show each property"), IsChecked = RowsShown,
			Margin = new Thickness(1, 2, 0, 2), VerticalAlignment = VerticalAlignment.Top
		};
		RowsButton.Click += (_, _) => {
			RowsShown = RowsButton.IsChecked == true;
			RowsShownChanged?.Invoke(this, EventArgs.Empty);
		};
	}

	/// <summary>The rows this editor stands for.</summary>
	public IReadOnlyList<PropertyItem> Items { get; }

	/// <summary>Whether it stands above all rows of the category, and not where the first of its own rows was.</summary>
	public virtual bool ComesFirst => false;

	/// <summary>Shows the rows too, for what the editor leaves out. It stands at the end of the line that the editor chooses.</summary>
	public ToggleButton RowsButton { get; }

	/// <summary>Whether the rows show anything that the editor leaves out. Without it they stay hidden.</summary>
	protected virtual bool HasRowsButton => true;

	/// <summary>Whether the user sees the rows as well, for every editor of this kind.</summary>
	public bool RowsShown {
		get => HasRowsButton && rowsShown.Contains(GetType());
		protected set {
			if (value) rowsShown.Add(GetType());
			else rowsShown.Remove(GetType());
		}
	}

	public event EventHandler? RowsShownChanged;

	/// <summary>Adds a line.</summary>
	/// <param name="items">The properties that the line edits. Its mark shows whether one of them has a value of its own, and a click on it takes those away.</param>
	protected void AddLine(string name, FrameworkElement content, IReadOnlyList<PropertyItem> items, bool withRowsButton = false)
		=> AddLine(this, name, content, items, withRowsButton);

	protected void AddLine(Panel panel, string name, FrameworkElement content, IReadOnlyList<PropertyItem> items, bool withRowsButton = false)
	{
		if (withRowsButton) {
			var both = new DockPanel();
			DockPanel.SetDock(RowsButton, Dock.Right);
			both.Children.Add(RowsButton);
			both.Children.Add(content);
			content = both;
		}
		panel.Children.Add(new PropertyLine(name, content, items));
	}
}
