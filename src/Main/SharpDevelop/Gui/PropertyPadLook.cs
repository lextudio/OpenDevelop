#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Commands;
using Xceed.Wpf.Toolkit.PropertyGrid.Converters;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// The one look of the Properties pad, for the rows of every designer and for the editors of whole categories: a row is 24 pixels
/// high, its boxes 20, and the names, the values and the marks of set values stand in the same three columns.
/// </summary>
public static class PropertyPadLook
{
	public const double RowHeight = 24, CellHeight = 20;

	public static void Prepare(PropertyGrid grid)
	{
		grid.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenDevelop;component/Gui/PropertyPadStyles.xaml", UriKind.Relative) });
		grid.NameColumnWidth = 120 - NameColumn.More;
		grid.PropertyNameLeftPadding = 16;
		grid.PreparePropertyItem += (_, e) => {
			if (e.PropertyItem is not PropertyItem item) return;
			FitCells(item.Editor);
			StayOpen(item);
			// Some rows get their editor later.
			item.Loaded += (_, _) => {
				FitCells(item.Editor);
				MarkWhatAnEditorSet(item);
			};
		};
	}

	static readonly Dictionary<string, OpenRow> openRows = new(StringComparer.Ordinal);

	/// <summary>A row that opens stays open when the designer's answer builds the rows anew, and for the next control that has it.</summary>
	static void StayOpen(PropertyItem item)
	{
		if (!item.IsExpandable) return;
		if (!openRows.TryGetValue(item.PropertyName, out var row)) openRows.Add(item.PropertyName, row = new OpenRow());
		item.SetBinding(PropertyItemBase.IsExpandedProperty, new Binding(nameof(OpenRow.IsOpen)) { Source = row, Mode = BindingMode.TwoWay });
	}

	sealed class OpenRow : INotifyPropertyChanged
	{
		bool isOpen;

		public event PropertyChangedEventHandler? PropertyChanged;

		public bool IsOpen {
			get => isOpen;
			set {
				if (isOpen == value) return;
				isOpen = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOpen)));
			}
		}
	}

	/// <summary>A gradient or a reference to a resource has no text to type, so its row is read-only, and for the grid such a row has no value of its own.</summary>
	public static void MarkWhatAnEditorSet(PropertyItem item)
	{
		if (item.PropertyDescriptor is not { IsReadOnly: true } property || !property.CanResetValue(item.Instance)) return;
		item.IsDefaultValue = false;
		// The grid gives each row a command of its own, which refuses a read-only one.
		foreach (var refusing in item.CommandBindings.Cast<CommandBinding>().Where(binding => binding.Command == PropertyItemCommands.ResetValue).ToArray())
			item.CommandBindings.Remove(refusing);
		item.CommandBindings.Add(new CommandBinding(PropertyItemCommands.ResetValue, (_, _) => property.ResetValue(item.Instance), (_, e) => e.CanExecute = true));
	}

	/// <summary>The headers of the categories, for the items control of a grid whose template is applied.</summary>
	public static void PrepareCategories(PropertyGrid grid, ItemsControl rows)
	{
		rows.GroupStyle.Clear();
		rows.GroupStyle.Add(new GroupStyle { ContainerStyleSelector = (StyleSelector)grid.FindResource("CategoryStyles") });
	}

	/// <summary>What the pad shows, for a grid whose template is applied: the name and then the class without its namespace, in one text,
	/// so that the name is the last to be cut off. The grid's own head gives half of the width to the full name of the class. The tip has both in full.</summary>
	public static void PrepareHead(PropertyGrid grid)
	{
		if (grid.Template.FindName("selectObjectNamePanel", grid) is not FrameworkElement { Parent: Grid parent } own) return;
		own.Visibility = Visibility.Collapsed;
		var (name, type) = (new Run { FontWeight = FontWeights.Bold }, new Run());
		var head = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 2, 6, 4), VerticalAlignment = VerticalAlignment.Center, Inlines = { name, type } };
		head.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");
		Grid.SetRow(head, Grid.GetRow(own));
		parent.Children.Add(head);
		// The grid lives as long as the pad.
		foreach (var property in new[] { PropertyGrid.SelectedObjectNameProperty, PropertyGrid.SelectedObjectTypeNameProperty })
			DependencyPropertyDescriptor.FromProperty(property, typeof(PropertyGrid)).AddValueChanged(grid, (_, _) => Show());
		Show();

		void Show()
		{
			var (shownName, shownType) = HeadOf(grid.SelectedObjectName, grid.SelectedObjectTypeName);
			name.Text = shownName;
			type.Text = shownName.Length > 0 && shownType.Length > 0 ? "  " + shownType : shownType;
			var full = string.Join(Environment.NewLine, new[] { shownName, grid.SelectedObjectTypeName }.Where(text => !string.IsNullOrEmpty(text)));
			head.ToolTip = full.Length > 0 ? full : null;
		}
	}

	/// <summary>The name without the place in the tree ("0,2,@header") that stands for an element without one, and the class without its
	/// namespace and type arguments.</summary>
	public static (string Name, string Type) HeadOf(string? name, string? type)
	{
		name ??= "";
		type ??= "";
		if (Regex.IsMatch(name, @"^(\d+|@[a-z-]+)(,(\d+|@[a-z-]+))*$")) name = "";
		var arguments = type.IndexOfAny(['`', '[', '<']);
		if (arguments > 0) type = type[..arguments];
		return (name, type[(type.LastIndexOfAny(['.', '+']) + 1)..]);
	}

	/// <summary>The search box, for a grid whose template is applied: the grid's own look of the button has fixed colors of a light theme,
	/// and a text that is too long for a narrow pad ends in dots and is whole in the tip.</summary>
	public static void PrepareSearchBox(PropertyGrid grid)
	{
		if (grid.Template.FindName("_txtFilter", grid) is not WatermarkTextBox { Parent: Panel panel } box)
			return;
		foreach (var button in panel.Children.OfType<Button>()) button.Style = (Style)grid.FindResource("FlatButton");
		var text = new FrameworkElementFactory(typeof(TextBlock));
		text.SetBinding(TextBlock.TextProperty, new Binding());
		text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
		text.SetValue(TextBlock.ForegroundProperty, Brushes.Gray);
		box.WatermarkTemplate = new DataTemplate { VisualTree = text };
		box.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(PropertyGrid.FilterWatermark)) { Source = grid });
	}

	/// <summary>The grip between names and values, for a grid whose template is applied. The grid places it for rows with a margin, which these do not have.</summary>
	public static void PrepareGrip(PropertyGrid grid)
	{
		if (grid.Template.FindName("PART_DragThumb", grid) is not Thumb grip) return;
		void Place() => grip.Margin = new Thickness(grid.NameColumnWidth + NameColumn.More - grip.Width / 2, 0, 0, 0);
		// The grid lives as long as the pad.
		DependencyPropertyDescriptor.FromProperty(PropertyGrid.NameColumnWidthProperty, typeof(PropertyGrid)).AddValueChanged(grid, (_, _) => Place());
		Place();
	}

	/// <summary>The Events view, for the items control of a grid whose template is applied: rows and headers like those of the
	/// properties, and by category or by name as the buttons of the grid say. The grid gives every selected object's events to the control one by
	/// one, also while the properties show, and each one arranges a grouped list again. So the control has them only while they show, and all at once.</summary>
	public static void PrepareEvents(PropertyGrid grid, ItemsControl events)
	{
		var row = (DataTemplate)grid.FindResource("EventRow");
		if (events.ItemTemplate == row)
			return;
		events.ItemTemplate = row;
		events.SetResourceReference(Control.BackgroundProperty, "ToolWindowBackground");
		PrepareCategories(grid, events);
		// The grid commits a box on Enter only while one of its properties is selected.
		events.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) => {
			// As in a combo box.
			if ((e.Key == Key.F4 || e.Key == Key.System && e.SystemKey == Key.Down) && EventHandlersButton.Beside(e.OriginalSource) is { IsVisible: true } list) {
				list.Open();
				e.Handled = true;
				return;
			}
			if (e.Key != Key.Enter || e.OriginalSource is not TextBox box || box.DataContext is not EventItem)
				return;
			box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
			e.Handled = true;
		}));
		// The box keeps a name that is refused; the row says why, too.
		events.AddHandler(Binding.SourceUpdatedEvent, new EventHandler<DataTransferEventArgs>((_, e) => {
			if (e.OriginalSource is TextBox { DataContext: EventItem { HasError: true } }) PropertyPadRefusal.HandlerName();
		}));
		var isFilled = false;
		void Fill()
		{
			if (isFilled) return;
			if (grid.ViewMode != PropertyGridMode.Events) {
				events.ItemsSource = null;
				return;
			}
			isFilled = true;
			const string category = nameof(EventItem.Descriptor) + "." + nameof(PropertyGridEventDescriptor.Descriptor) + "." + nameof(EventDescriptor.Category);
			var view = new ListCollectionView(grid.Events.Cast<EventItem>().ToList());
			using (view.DeferRefresh()) {
				if (grid.IsCategorized) {
					view.GroupDescriptions.Add(new PropertyGroupDescription(category));
					view.SortDescriptions.Add(new SortDescription(category, ListSortDirection.Ascending));
				}
				view.SortDescriptions.Add(new SortDescription(nameof(EventItem.DisplayName), ListSortDirection.Ascending));
			}
			events.ItemsSource = view;
		}
		void Refill()
		{
			isFilled = false;
			Fill();
		}
		// The grid lives as long as the pad. What finds a row right after a change needs the new list at once.
		foreach (var property in new[] { PropertyGrid.IsCategorizedProperty, PropertyGrid.ViewModeProperty, PropertyGrid.FilterProperty })
			DependencyPropertyDescriptor.FromProperty(property, typeof(PropertyGrid)).AddValueChanged(grid, (_, _) => Refill());
		grid.SelectedObjectChanged += (_, _) => Refill();
		// Any other change, when it is complete.
		((INotifyCollectionChanged)grid.Events).CollectionChanged += (_, _) => {
			if (!isFilled) return;
			isFilled = false;
			grid.Dispatcher.BeginInvoke(DispatcherPriority.DataBind, Fill);
		};
		Fill();
	}

	/// <summary>Gives the boxes and buttons of an editor, whichever designer made it, one height, a border that always shows and the colors of the theme.</summary>
	public static void FitCells(DependencyObject? editor)
	{
		if (editor is LengthBox length) {
			FitCells(length.Box);
			// The arrows have a look and a place of their own.
			length.Update();
			return;
		}
		// The theme styles these controls. A class derived from one, as the toolkit's editors are, does not find that style by itself.
		if (editor is ComboBox or Button or CheckBox)
			((Control)editor).SetResourceReference(FrameworkElement.StyleProperty, editor is ComboBox ? typeof(ComboBox) : editor is Button ? typeof(Button) : typeof(CheckBox));
		if (editor is CheckBox check) {
			check.Margin = new Thickness(4, 0, 0, 0);
			check.VerticalContentAlignment = VerticalAlignment.Center;
			return;
		}
		if (editor is TextBoxBase or ComboBox or ButtonBase and not RadioButton or Xceed.Wpf.Toolkit.Primitives.InputBase) {
			var cell = (Control)editor;
			if (cell is not TextBox { AcceptsReturn: true }) {
				cell.MinHeight = 0;
				cell.Height = CellHeight;
			}
			cell.VerticalContentAlignment = VerticalAlignment.Center;
			// Set here because the grid's own styles hide the border until the pointer is over the cell.
			cell.BorderThickness = new Thickness(1);
			cell.SetResourceReference(Control.BorderBrushProperty, "Border");
			cell.SetResourceReference(Control.BackgroundProperty, "ControlBackground");
			cell.SetResourceReference(Control.ForegroundProperty, "Foreground");
			if (cell is TextBoxBase or ButtonBase) cell.Padding = new Thickness(2, 0, 2, 0);
			// The space at the sides is the theme's. Its space above and below leaves no room for a whole line in a cell.
			else if (cell is ComboBox) cell.Padding = new Thickness(6, 0, 5, 0);
			return;
		}
		if (editor is Panel or Decorator)
			foreach (var child in LogicalTreeHelper.GetChildren(editor).OfType<DependencyObject>()) FitCells(child);
	}
}

/// <summary>
/// The width of the column with the names, from the one the grid keeps. The grid takes a press within 5 pixels of the end of that column for
/// the begin of a resize, and it looks for the end 10 pixels after its own width, as its own rows are indented. Ours are not, so their column
/// is wider by as much. Otherwise the grid takes the presses on a check box, or on the first letters of a text.
/// </summary>
public sealed class NameColumn : IValueConverter
{
	public const double More = 10;

	public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
		=> new GridLength(value is double width ? Math.Max(0, width) + More : More);

	public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A line of a <see cref="CategoryEditor"/>, in the columns of the grid's own rows: a name, the boxes, and the mark of a set value.</summary>
sealed class PropertyLine : Grid
{
	public PropertyLine(string name, FrameworkElement content, IReadOnlyList<PropertyItem> items)
	{
		MinHeight = PropertyPadLook.RowHeight;
		var names = new ColumnDefinition();
		names.SetBinding(ColumnDefinition.WidthProperty, new Binding(nameof(PropertyGrid.NameColumnWidth)) { Converter = new NameColumn(), RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(PropertyGrid), 1) });
		ColumnDefinitions.Add(names);
		ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });

		// The pad finds the menu of a property by the data context.
		var label = new TextBlock { Text = name, ToolTip = string.Join(", ", items.Select(item => item.DisplayName)), Margin = new Thickness(16, 0, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, DataContext = items.FirstOrDefault() };
		label.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");
		// Beside the first line of an editor that unfolds.
		Children.Add(new Border { Child = label, Height = PropertyPadLook.RowHeight, VerticalAlignment = VerticalAlignment.Top });
		PropertyPadLook.FitCells(content);
		content.VerticalAlignment = VerticalAlignment.Center;
		SetColumn(content, 1);
		Children.Add(content);

		if (items.Count == 0) return;
		var set = items.Where(item => !item.IsDefaultValue).ToArray();
		var mark = new Border {
			Background = Brushes.Transparent, Cursor = Cursors.Hand,
			Child = new Rectangle {
				Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, StrokeThickness = 1,
				Margin = new Thickness(0, (PropertyPadLook.RowHeight - 8) / 2, 0, 0),
				Stroke = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)),
				Fill = (Brush)new DefaultValueToBrushConverter().Convert(set.Length == 0, typeof(Brush), null, System.Globalization.CultureInfo.InvariantCulture)
			}
		};
		mark.MouseLeftButtonUp += (_, e) => {
			e.Handled = true;
			foreach (var item in set)
				if (item.PropertyDescriptor.CanResetValue(item.Instance)) item.PropertyDescriptor.ResetValue(item.Instance);
		};
		SetColumn(mark, 2);
		Children.Add(mark);
	}
}
