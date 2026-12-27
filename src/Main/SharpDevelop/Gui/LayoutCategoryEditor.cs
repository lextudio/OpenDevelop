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
/// height side by side, the alignments as buttons, margin and padding with a box per side. It serves every designer that marks its properties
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
		var sizes = new[] { LayoutPart.Width, LayoutPart.Height }.Where(parts.ContainsKey).ToArray();
		var alignmentParts = new[] { LayoutPart.HorizontalAlignment, LayoutPart.VerticalAlignment }.Where(parts.ContainsKey).ToArray();
		var numberParts = new[] { LayoutPart.Location, LayoutPart.Size, LayoutPart.Margin, LayoutPart.Padding }.Where(parts.ContainsKey).ToArray();
		if (sizes.Length > 0) {
			var line = new UniformGrid { Rows = 1 };
			foreach (var part in sizes) line.Children.Add(WithLetter(part == LayoutPart.Width ? "W" : "H", LengthBox(part)));
			AddLine(DesignerText.Get("Designer.Properties.Size", "Size"), line, sizes.Select(part => parts[part].Item).ToArray(), withRowsButton: true);
		}
		foreach (var part in alignmentParts) {
			var (item, mark) = parts[part];
			var looks = part == LayoutPart.HorizontalAlignment ? horizontal : vertical;
			var buttons = looks.Select((look, index) => AlignmentButton(item, mark.Choices[index], look)).ToArray();
			alignments.Add(part, buttons);
			var line = new UniformGrid { Rows = 1 };
			foreach (var button in buttons) line.Children.Add(button);
			AddLine(item.DisplayName, line, new[] { item });
		}
		foreach (var part in numberParts)
			AddLine(parts[part].Item.DisplayName, Numbers(part), new[] { parts[part].Item }, withRowsButton: sizes.Length == 0 && part == numberParts[0]);

		Loaded += (_, _) => Resume();
		Unloaded += (_, _) => {
			if (focused is { } box) {
				var text = boxes[box.Part][box.Index].Text;
				resume = (box.Part, box.Index, text == box.Before ? null : text);
			}
			focused = null;
		};

		static FrameworkElement WithLetter(string letter, FrameworkElement box)
		{
			var text = new TextBlock { Text = letter, Width = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
			DockPanel.SetDock(text, Dock.Left);
			return new DockPanel { Children = { text, box } };
		}

		FrameworkElement LengthBox(LayoutPart part)
		{
			var item = parts[part].Item;
			var asTyped = item.PropertyDescriptor.Attributes[typeof(LengthTextAttribute)] as LengthTextAttribute;
			var rules = asTyped?.Rules ?? new LengthRules();
			var length = new LengthBox(item.DisplayName, rules with { Minimum = Math.Max(0, rules.Minimum), Expressions = false });
			var box = NewBox(part, 0, item, item.DisplayName, length.Box);
			boxes.Add(part, new[] { box });
			var auto = new TextBlock { Text = "Auto", Opacity = 0.5, IsHitTestVisible = false, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
			// Several elements that differ leave the box empty, too, but their size is not automatic.
			void ShowAuto() => auto.Visibility = box.Text.Length == 0 && Length(item) is { } size && double.IsNaN(size) ? Visibility.Visible : Visibility.Collapsed;
			void Revert()
			{
				length.Value = Length(item) is not { } size ? null : asTyped != null && !double.IsNaN(size) ? TextOf(item) : LayoutLength.Format(size);
				length.Revert();
			}
			box.TextChanged += (_, _) => ShowAuto();
			Revert();
			ShowAuto();
			// An empty box can stand for several elements that differ.
			bool WritesAuto() => asTyped != null && box.Text.Trim().Length > 0;
			length.CommitWhenDone(() => {
				if (LayoutLength.Parse(box.Text) is { } typed && (!typed.Equals(Length(item)) || asTyped != null && LayoutLength.ChangesUnit(box.Text, TextOf(item))) && !(double.IsNaN(typed) && Length(item) == null && !WritesAuto())) {
					if (asTyped != null && box.Text.Trim().Length > 0) item.Value = box.Text.Trim();
					else if (double.IsNaN(typed)) Reset(item);
					else item.Value = item.PropertyType == typeof(string) ? LayoutLength.Format(typed) : typed;
				}
				Revert();
				IsCommitted();
			});
			return new Grid { Children = { length, auto } };
		}

		FrameworkElement Numbers(LayoutPart part)
		{
			var (item, mark) = parts[part];
			var names = LayoutNumbers.Names(part);
			var numbers = names.Select((name, index) => NewBox(part, index, item, item.DisplayName + ": " + DesignerText.Menu(name))).ToArray();
			boxes.Add(part, numbers);
			var line = new UniformGrid { Rows = 1 };
			for (var i = 0; i < numbers.Length; i++) {
				numbers[i].TextAlignment = TextAlignment.Center;
				line.Children.Add(numbers.Length == 2 ? WithLetter(names[i][..1], numbers[i]) : numbers[i]);
			}
			void Revert()
			{
				var values = LayoutNumbers.Parse(TextOf(item), part);
				for (var i = 0; i < numbers.Length; i++) numbers[i].Text = values?[i].ToString(CultureInfo.InvariantCulture) ?? "";
			}
			Revert();
			// Together, so that they are one step of the undo.
			CommitWhenDone(line, () => {
				var texts = numbers.Select(box => box.Text).ToArray();
				if (LayoutNumbers.Read(texts, part, mark.WholeNumbers) is not { } typed) {
					// All empty: several elements that differ.
					if (texts.Any(text => text.Length > 0)) PropertyPadRefusal.Value(string.Join(", ", texts), item.DisplayName);
				}
				else if (LayoutNumbers.Parse(TextOf(item), part)?.SequenceEqual(typed) != true) {
					var text = LayoutNumbers.Format(typed, mark.WholeNumbers);
					item.Value = item.PropertyType == typeof(string) ? text : TypeDescriptor.GetConverter(item.PropertyType).ConvertFromInvariantString(text);
				}
				Revert();
			}, Revert);
			return line;
		}
	}

	public override bool ComesFirst => true;

	/// <summary>The boxes of a part: one for a width or height, else one per number of the value.</summary>
	public IReadOnlyList<TextBox> Boxes(LayoutPart part) => boxes.TryGetValue(part, out var found) ? found : Array.Empty<TextBox>();
	/// <summary>The four buttons of an alignment, in the order of its choices.</summary>
	public IReadOnlyList<ToggleButton> Alignment(LayoutPart part) => alignments.TryGetValue(part, out var found) ? found : Array.Empty<ToggleButton>();

	TextBox NewBox(LayoutPart part, int index, PropertyItem item, string toolTip, TextBox? box = null)
	{
		box ??= new TextBox();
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
				IsCommitted();
			}
			else if (e.Key == Key.Escape) revert();
			else return;
			e.Handled = true;
		};
	}

	// What is committed is no longer typing to go on with, also when the designer refuses it.
	void IsCommitted()
	{
		if (focused is { } box) focused = (box.Part, box.Index, boxes[box.Part][box.Index].Text);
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
			IsChecked = IsOn()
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
