#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using ICSharpCode.Core;

using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// The panel in which the Properties pad stacks the rows of one category. A category can have an editor of its own for several
/// properties at once (<see cref="CategoryEditor"/>), or more than one, as the Text category of Visual Studio's XAML designers has;
/// this panel shows each in place of the first row it stands for and hides those rows. The grid's own templates stay as they are, since the
/// rows of a category take their panel from <see cref="ItemsControl.ItemsPanel"/>, and the designers say what belongs into the editor. While the user searches, only the rows show.
/// </summary>
sealed class PropertyCategoryPanel : Panel
{
	/// <summary>Makes a grid, whose template is applied, use this panel for the rows of its categories.</summary>
	public static void Attach(PropertyGrid grid)
	{
		if (grid.Template?.FindName("PART_PropertyItemsControl", grid) is not ItemsControl rows || rows.ItemsPanel?.VisualTree?.Type == typeof(PropertyCategoryPanel))
			return;
		var original = rows.ItemsPanel;
		var categories = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(PropertyCategoryPanel)));
		// Without categories the same template would make the one panel of all rows.
		void Choose() => rows.ItemsPanel = grid.IsCategorized ? categories : original;
		// The grid lives as long as the pad.
		DependencyPropertyDescriptor.FromProperty(PropertyGrid.IsCategorizedProperty, typeof(PropertyGrid)).AddValueChanged(grid, (_, _) => Choose());
		Choose();
	}

	/// <summary>Each makes its editor from the rows of a category, or null when they are not what it is for.</summary>
	static readonly Func<IReadOnlyList<PropertyItem>, CategoryEditor?>[] kinds = { TextCategoryEditor.TryCreate, LayoutCategoryEditor.TryCreate };

	CategoryEditor[] editors = Array.Empty<CategoryEditor>();
	PropertyGrid? grid;
	PropertyItem[] known = Array.Empty<PropertyItem>();

	public PropertyCategoryPanel()
	{
		Loaded += (_, _) => {
			grid = FindGrid();
			if (grid != null) grid.PropertyChanged += OnGridPropertyChanged;
			Update();
		};
		Unloaded += (_, _) => {
			if (grid != null) grid.PropertyChanged -= OnGridPropertyChanged;
			grid = null;
			// The grid shows the same rows without categories, in the order of the alphabet.
			foreach (var editor in editors) ShowRows(editor, true);
			known = Array.Empty<PropertyItem>();
		};
	}

	PropertyGrid? FindGrid()
	{
		for (DependencyObject? parent = this; parent != null; parent = VisualTreeHelper.GetParent(parent))
			if (parent is PropertyGrid found) return found;
		return null;
	}

	void OnGridPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(PropertyGrid.Filter)) Update();
	}

	void Update()
	{
		if (grid == null) return;
		var items = InternalChildren.OfType<PropertyItem>().ToArray();
		if (!items.SequenceEqual(known)) {
			known = items;
			foreach (var editor in editors) {
				ShowRows(editor, true);
				RemoveVisualChild(editor);
				RemoveLogicalChild(editor);
			}
			editors = kinds.Select(create => create(items)).OfType<CategoryEditor>().ToArray();
			foreach (var editor in editors) {
				editor.RowsShownChanged += (_, _) => Update();
				AddVisualChild(editor);
				AddLogicalChild(editor);
			}
		}
		if (editors.Length == 0) return;
		var searching = !string.IsNullOrEmpty(grid.Filter);
		foreach (var editor in editors) {
			editor.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
			ShowRows(editor, searching || editor.RowsShown);
		}
		InvalidateMeasure();
	}

	void ShowRows(CategoryEditor editor, bool show)
	{
		foreach (var item in editor.Items)
			// A row can have gone to the panel of another arrangement, which decides then.
			if (VisualTreeHelper.GetParent(item) is not PropertyCategoryPanel panel || panel == this)
				item.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
	}

	IEnumerable<UIElement> Stacked()
	{
		foreach (UIElement child in InternalChildren) {
			foreach (var editor in editors)
				if (child == editor.Items[0]) yield return editor;
			yield return child;
		}
	}

	protected override int VisualChildrenCount => base.VisualChildrenCount + editors.Length;

	protected override Visual GetVisualChild(int index)
		=> index < editors.Length ? editors[index] : base.GetVisualChild(index - editors.Length);

	protected override Size MeasureOverride(Size availableSize)
	{
		// The rows can come after the panel.
		if (InternalChildren.Count != known.Length) Update();
		double width = 0, height = 0;
		foreach (var child in Stacked()) {
			child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
			width = Math.Max(width, child.DesiredSize.Width);
			height += child.DesiredSize.Height;
		}
		return new Size(width, height);
	}

	protected override Size ArrangeOverride(Size finalSize)
	{
		double top = 0;
		foreach (var child in Stacked()) {
			child.Arrange(new Rect(0, top, finalSize.Width, child.DesiredSize.Height));
			top += child.DesiredSize.Height;
		}
		return finalSize;
	}
}
