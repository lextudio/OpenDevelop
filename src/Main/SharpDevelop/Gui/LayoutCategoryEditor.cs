#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// The layout of the selected elements in a few lines, as in the Layout category of Visual Studio's XAML designers: width and
/// height, the alignments as buttons, margin and padding with a box per side. It serves every designer that marks its properties
/// with <see cref="LayoutPartAttribute"/>.
/// </summary>
public sealed class LayoutCategoryEditor : CategoryEditor
{
	static readonly (string Icon, string Name)[] horizontal = { ("AlignLeft", "Left"), ("AlignCenter", "Center"), ("AlignRight", "Right"), ("AlignHorizontalStretch", "Stretch") };
	static readonly (string Icon, string Name)[] vertical = { ("AlignTop", "Top"), ("AlignMiddle", "Middle"), ("AlignBottom", "Bottom"), ("AlignVerticalStretch", "Stretch") };
	// A commit builds the rows anew: the box in which the user goes on typing.
	static (LayoutPart Part, int Index, string? Typed)? resume;

	readonly Dictionary<LayoutPart, TextBox[]> boxes = new();
	readonly Dictionary<LayoutPart, ToggleButton[]> alignments = new();
	(LayoutPart Part, int Index, string Before)? focused;

	/// <summary>Null when these rows hold fewer than two parts of a layout.</summary>
	public static LayoutCategoryEditor? TryCreate(IReadOnlyList<PropertyItem> rows)
	{
		var parts = new Dictionary<LayoutPart, (PropertyItem Item, LayoutPartAttribute Mark)>();
		foreach (var row in rows)
			if (row.PropertyDescriptor?.Attributes.OfType<LayoutPartAttribute>().FirstOrDefault() is { } mark)
				parts.TryAdd(mark.Part, (row, mark));
		return parts.Count < 2 ? null : new LayoutCategoryEditor(parts);
	}

	LayoutCategoryEditor(Dictionary<LayoutPart, (PropertyItem Item, LayoutPartAttribute Mark)> parts) : base(parts.Values.Select(part => part.Item).ToArray())
	{
		foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
			ColumnDefinitions.Add(new ColumnDefinition { Width = width });

		if (AddLine(LayoutPart.Width, LayoutPart.Height)) {
			AddLength(LayoutPart.Width, 0);
			AddLength(LayoutPart.Height, 2);
		}
		if (AddLine(LayoutPart.HorizontalAlignment, LayoutPart.VerticalAlignment)) {
			var line = new StackPanel { Orientation = Orientation.Horizontal };
			AddAlignment(LayoutPart.HorizontalAlignment, horizontal);
			AddAlignment(LayoutPart.VerticalAlignment, vertical);
			Place(line, 0, 4);

			void AddAlignment(LayoutPart part, (string Icon, string Name)[] looks)
			{
				if (!parts.TryGetValue(part, out var found)) return;
				var buttons = looks.Select((look, index) => AlignmentButton(found.Item, found.Mark.Choices[index], look)).ToArray();
				if (line.Children.Count > 0) buttons[0].Margin = new Thickness(10, 0, 0, 0);
				foreach (var button in buttons) line.Children.Add(button);
				alignments.Add(part, buttons);
			}
		}
		foreach (var part in new[] { LayoutPart.Margin, LayoutPart.Padding })
			if (AddLine(part)) AddSides(part);

		RowsButton.Margin = new Thickness(4, 0, 0, 0);
		Place(RowsButton, 4, 1);
		Loaded += (_, _) => Resume();
		Unloaded += (_, _) => {
			if (focused is { } box) {
				var text = boxes[box.Part][box.Index].Text;
				resume = (box.Part, box.Index, text == box.Before ? null : text);
			}
			focused = null;
		};

		bool AddLine(params LayoutPart[] any)
		{
			if (!any.Any(parts.ContainsKey)) return false;
			RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			return true;
		}

		void Place(FrameworkElement element, int column, int span)
		{
			SetRow(element, RowDefinitions.Count - 1);
			SetColumn(element, column);
			SetColumnSpan(element, span);
			if (RowDefinitions.Count > 1) element.Margin = new Thickness(element.Margin.Left, 3, element.Margin.Right, 0);
			Children.Add(element);
		}

		void AddLabel(PropertyItem item, int column)
		{
			var label = new TextBlock { Text = item.DisplayName, Margin = new Thickness(column == 0 ? 0 : 6, 0, 4, 0) };
			Prepare(label, item, item.DisplayName);
			Place(label, column, 1);
		}

		void AddLength(LayoutPart part, int column)
		{
			if (!parts.TryGetValue(part, out var found)) return;
			var item = found.Item;
			AddLabel(item, column);
			var box = NewBox(part, 0, item, item.DisplayName);
			boxes.Add(part, new[] { box });
			var auto = new TextBlock { Text = "Auto", Opacity = 0.5, IsHitTestVisible = false, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
			// Several elements that differ leave the box empty, too, but their size is not automatic.
			void ShowAuto() => auto.Visibility = box.Text.Length == 0 && Length(item) is { } length && double.IsNaN(length) ? Visibility.Visible : Visibility.Collapsed;
			void Revert() => box.Text = Length(item) is { } length ? LayoutLength.Format(length) : "";
			box.TextChanged += (_, _) => ShowAuto();
			Revert();
			ShowAuto();
			CommitWhenDone(box, () => {
				if (LayoutLength.Parse(box.Text) is { } typed && !typed.Equals(Length(item)) && !(double.IsNaN(typed) && Length(item) == null)) {
					if (double.IsNaN(typed)) Reset(item);
					else item.Value = item.PropertyType == typeof(string) ? LayoutLength.Format(typed) : typed;
				}
				Revert();
			}, Revert);
			var cell = new Grid();
			cell.Children.Add(box);
			cell.Children.Add(auto);
			Place(cell, column + 1, 1);
		}

		void AddSides(LayoutPart part)
		{
			var item = parts[part].Item;
			AddLabel(item, 0);
			var sides = BoxValueText.Sides.Select((name, index) => NewBox(part, index, item, item.DisplayName + ": " + DesignerText.Menu(name))).ToArray();
			boxes.Add(part, sides);
			var line = new UniformGrid { Rows = 1 };
			foreach (var box in sides) {
				box.TextAlignment = TextAlignment.Center;
				line.Children.Add(box);
			}
			void Revert()
			{
				var values = BoxValueText.Parse(TextOf(item), corners: false);
				for (var i = 0; i < sides.Length; i++) sides[i].Text = values?[i].ToString(CultureInfo.InvariantCulture) ?? "";
			}
			Revert();
			// Together, so that they are one step of the undo.
			CommitWhenDone(line, () => {
				var typed = new double[sides.Length];
				if (sides.Select((box, index) => BoxValueText.TryParseNumber(box.Text, corners: false, out typed[index])).ToArray().All(read => read)
					&& BoxValueText.Parse(TextOf(item), corners: false)?.SequenceEqual(typed) != true) {
					var text = BoxValueText.Format(typed, corners: false);
					item.Value = item.PropertyType == typeof(string) ? text : TypeDescriptor.GetConverter(item.PropertyType).ConvertFromInvariantString(text);
				}
				Revert();
			}, Revert);
			Place(line, 1, 3);
		}
	}

	/// <summary>The boxes of a part: one for a width or height, one per side of a margin or padding.</summary>
	public IReadOnlyList<TextBox> Boxes(LayoutPart part) => boxes.TryGetValue(part, out var found) ? found : Array.Empty<TextBox>();
	/// <summary>The four buttons of an alignment, in the order of its choices.</summary>
	public IReadOnlyList<ToggleButton> Alignment(LayoutPart part) => alignments.TryGetValue(part, out var found) ? found : Array.Empty<ToggleButton>();

	TextBox NewBox(LayoutPart part, int index, PropertyItem item, string toolTip)
	{
		var box = new TextBox { MinWidth = 24 };
		Prepare(box, item, toolTip);
		box.IsReadOnly = item.IsReadOnly;
		box.GotKeyboardFocus += (_, _) => {
			focused = (part, index, box.Text);
			box.SelectAll();
		};
		// A box that is taken away with its row loses the focus as well, and the new one gets it back.
		box.LostKeyboardFocus += (_, _) => { if (PresentationSource.FromVisual(box) != null) focused = null; };
		return box;
	}

	void CommitWhenDone(FrameworkElement line, Action commit, Action revert)
	{
		line.IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is false && PresentationSource.FromVisual(line) != null) commit(); };
		line.KeyDown += (_, e) => {
			if (e.Key == Key.Enter) {
				commit();
				// What is committed is no longer typing to go on with, also when the designer refuses it.
				if (focused is { } box) focused = (box.Part, box.Index, boxes[box.Part][box.Index].Text);
			}
			else if (e.Key == Key.Escape) revert();
			else return;
			e.Handled = true;
		};
	}

	void Resume()
	{
		if (resume is not { } last) return;
		resume = null;
		// The user has gone on to something else meanwhile.
		if (Keyboard.FocusedElement is DependencyObject other && other is not Window && !IsAncestor(other) || !boxes.TryGetValue(last.Part, out var found) || last.Index >= found.Length) return;
		var box = found[last.Index];
		box.Focus();
		if (last.Typed != null) {
			box.Text = last.Typed;
			box.CaretIndex = box.Text.Length;
		}

		bool IsAncestor(DependencyObject element) => element is System.Windows.Media.Visual visual && visual.IsAncestorOf(this);
	}

	static ToggleButton AlignmentButton(PropertyItem item, string value, (string Icon, string Name) look)
	{
		bool IsOn() => string.Equals(Convert.ToString(item.Value, CultureInfo.InvariantCulture), value, StringComparison.OrdinalIgnoreCase);
		var button = new ToggleButton {
			Content = new Image { Source = PresentationResourceService.GetImageSource("Icons.16x16." + look.Icon), Width = 16, Height = 16 },
			Padding = new Thickness(2), IsChecked = IsOn()
		};
		Prepare(button, item, item.DisplayName + ": " + DesignerText.Menu(look.Name));
		button.IsEnabled = !item.IsReadOnly;
		button.Click += (_, _) => {
			// The one that is on goes back to the default, so that no value stays without need.
			if (IsOn()) Reset(item);
			else item.Value = value;
			button.IsChecked = IsOn();
		};
		return button;
	}

	// The pad finds the menu of a property by the data context.
	static void Prepare(FrameworkElement element, PropertyItem item, string toolTip)
	{
		element.DataContext = item;
		element.ToolTip = toolTip;
		element.VerticalAlignment = VerticalAlignment.Center;
	}

	static void Reset(PropertyItem item)
	{
		if (item.PropertyDescriptor.CanResetValue(item.Instance)) item.PropertyDescriptor.ResetValue(item.Instance);
	}

	/// <summary>Null when the selected elements differ.</summary>
	static double? Length(PropertyItem item) => item.Value == null ? null : LayoutLength.Parse(Convert.ToString(item.Value, CultureInfo.InvariantCulture));

	static string? TextOf(PropertyItem item)
		=> item.Value is null or string ? item.Value as string : TypeDescriptor.GetConverter(item.Value).ConvertToInvariantString(item.Value);
}
