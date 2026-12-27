#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;

using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// The font of the selected elements, as in the Text category of Visual Studio's XAML designers: a line each for the family, the size
/// and the styles. It serves every designer that marks its properties with <see cref="TextPartAttribute"/>, whether a
/// font is one value or several.
/// </summary>
public sealed class TextCategoryEditor : CategoryEditor
{
	static readonly string[] sizes = { "8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "36", "48", "72" };
	static readonly (TextPart Part, string Letter, Action<TextBlock> Write)[] styles = {
		(TextPart.Bold, "B", text => text.FontWeight = FontWeights.Bold),
		(TextPart.Italic, "I", text => text.FontStyle = FontStyles.Italic),
		(TextPart.Underline, "U", text => text.TextDecorations = TextDecorations.Underline),
		(TextPart.Strikeout, "S", text => text.TextDecorations = TextDecorations.Strikethrough)
	};

	/// <summary>Null when these rows make no font.</summary>
	public static TextCategoryEditor? TryCreate(IReadOnlyList<PropertyItem> rows)
	{
		var parts = new Dictionary<TextPart, (PropertyItem Item, TextPartAttribute Mark)>();
		foreach (var row in rows)
			if (row.PropertyDescriptor?.Attributes.OfType<TextPartAttribute>().FirstOrDefault() is { } mark)
				parts.TryAdd(mark.Part, (row, mark));
		return parts.ContainsKey(TextPart.Font) || parts.ContainsKey(TextPart.Family) && parts.ContainsKey(TextPart.Size) ? new TextCategoryEditor(parts) : null;
	}

	TextCategoryEditor(Dictionary<TextPart, (PropertyItem Item, TextPartAttribute Mark)> parts)
		: base(parts.TryGetValue(TextPart.Font, out var whole) ? new[] { whole.Item } : parts.Values.Select(part => part.Item).ToArray())
	{
		if (parts.TryGetValue(TextPart.Font, out var font)) {
			var item = font.Item;
			var editor = new FontValueEditor(() => item.Value as string, text => item.Value = text);
			editor.DataContext = item;
			editor.IsEnabled = !item.IsReadOnly;
			(FamilyEditor, SizeBox, StyleButtons) = (editor.Family, editor.Size, editor.Styles);
			// The font is one value, so its lines stand in the panel that commits them.
			AddLines(editor.Lines, item.DisplayName, new[] { item }, Array.Empty<PropertyItem>(), Array.Empty<PropertyItem>());
			Children.Add(editor);
		} else {
			var (family, size) = (parts[TextPart.Family].Item, parts[TextPart.Size].Item);
			FamilyEditor = EditorOf(family);
			Prepare(FamilyEditor, family);
			SizeBox = new ComboBox { IsEditable = true, IsTextSearchEnabled = false, ItemsSource = sizes };
			Prepare(SizeBox, size);
			AutomationProperties.SetName(SizeBox, size.DisplayName);
			// Every designer's sizes are numbers above 0.
			var rules = ((size.PropertyDescriptor.Attributes[typeof(LengthTextAttribute)] as LengthTextAttribute)?.Rules ?? new LengthRules()) with { Minimum = 0, AboveMinimum = true, Auto = false, Expressions = false };
			if (double.IsInfinity(rules.Maximum)) rules = rules with { Maximum = double.MaxValue };
			// The box also shows values that are no size, such as a binding.
			SizeMark = new WrongValueMark(SizeBox, () => SizeBox.Text == SizeText(size) ? null : rules.WhyNot(SizeBox.Text));
			sizeCell = new Grid { Children = { SizeBox, SizeMark } };
			ShowSize(size);
			SizeBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => SizeMark.Typed()));
			SizeBox.DropDownClosed += (_, _) => { if (SizeBox.SelectedItem is string) CommitSize(size, leaving: true); };
			SizeBox.LostKeyboardFocus += (_, _) => { if (!SizeBox.IsKeyboardFocusWithin && !SizeBox.IsDropDownOpen) CommitSize(size, leaving: true); };
			// The list has the place of the arrows, but their keys and the wheel change the number by one, as in a LengthBox. Without this the
			// box would go to another entry of its list.
			SizeBox.PreviewKeyDown += (_, e) => {
				if (e.Key is Key.Up or Key.Down && Keyboard.Modifiers == ModifierKeys.None && !SizeBox.IsDropDownOpen) {
					Step(e.Key == Key.Up ? 1 : -1);
					e.Handled = true;
				}
			};
			SizeBox.PreviewMouseWheel += (_, e) => {
				if (!SizeBox.IsKeyboardFocusWithin || SizeBox.IsDropDownOpen || e.Delta == 0) return;
				Step(e.Delta > 0 ? 1 : -1);
				e.Handled = true;
			};
			SizeBox.KeyDown += (_, e) => {
				if (e.Key == Key.Enter) CommitSize(size, leaving: false);
				else if (e.Key == Key.Escape) ShowSize(size);
				else return;
				e.Handled = true;
			};
			StyleButtons = styles.Where(style => parts.ContainsKey(style.Part)).Select(style => StyleButton(style.Letter, parts[style.Part], style.Write)).ToArray();
			AddLines(this, family.DisplayName, new[] { family }, new[] { size }, styles.Where(style => parts.ContainsKey(style.Part)).Select(style => parts[style.Part].Item).ToArray());

			void Step(int by)
			{
				var text = SizeBox.Text?.Trim() ?? "";
				if (size.IsReadOnly || rules.Step(text.EndsWith("px", StringComparison.OrdinalIgnoreCase) ? text[..^2] : text, by) is not { } next) return;
				SizeBox.Text = next + " px";
				SizeBox.RaiseEvent(new RoutedEventArgs(LengthBox.SteppedEvent));
				CommitSize(size, leaving: false);
			}
		}
	}

	// The row of a font that is one value would show the same font again.
	protected override bool HasRowsButton => Items[0].PropertyDescriptor?.Attributes.OfType<TextPartAttribute>().FirstOrDefault()?.Part != TextPart.Font;

	void AddLines(Panel panel, string family, IReadOnlyList<PropertyItem> font, IReadOnlyList<PropertyItem> size, IReadOnlyList<PropertyItem> style)
	{
		var buttons = new StackPanel { Orientation = Orientation.Horizontal };
		foreach (var button in StyleButtons) buttons.Children.Add(button);
		AddLine(panel, family, FamilyEditor, font);
		AddLine(panel, DesignerText.Get("Designer.Properties.Size", "Size"), sizeCell ?? SizeBox, size);
		AddLine(panel, DesignerText.Get("Designer.Properties.Style", "Style"), buttons, style, HasRowsButton);
	}

	public FrameworkElement FamilyEditor { get; }
	public ComboBox SizeBox { get; }
	/// <summary>The mark of a wrong size; null for a font that is one value.</summary>
	public WrongValueMark? SizeMark { get; }
	readonly FrameworkElement? sizeCell;
	/// <summary>The styles that the font has, each with its letter in a text block.</summary>
	public IReadOnlyList<ToggleButton> StyleButtons { get; }

	/// <summary>A second editor of the kind that the row has.</summary>
	static FrameworkElement EditorOf(PropertyItem item)
	{
		var name = item.PropertyDescriptor.Attributes.OfType<EditorAttribute>().Select(attribute => attribute.EditorTypeName).FirstOrDefault();
		var editor = name != null && Type.GetType(name) is { } type ? Activator.CreateInstance(type) as ITypeEditor : null;
		return (editor ?? new TextBoxEditor()).ResolveEditor(item);
	}

	// The pad finds the menu of a property by the data context.
	static void Prepare(FrameworkElement element, PropertyItem item)
	{
		element.DataContext = item;
		element.ToolTip = item.DisplayName;
		element.IsEnabled = !item.IsReadOnly;
		element.VerticalAlignment = VerticalAlignment.Center;
	}

	static ToggleButton StyleButton(string letter, (PropertyItem Item, TextPartAttribute Mark) part, Action<TextBlock> write)
	{
		var text = new TextBlock { Text = letter, HorizontalAlignment = HorizontalAlignment.Center };
		write(text);
		var button = new ToggleButton {
			Content = text, MinWidth = 22, Margin = new Thickness(1, 0, 0, 0),
			IsChecked = string.Equals(TextOf(part.Item), part.Mark.On, StringComparison.OrdinalIgnoreCase)
		};
		Prepare(button, part.Item);
		button.Click += (_, _) => part.Item.Value = button.IsChecked == true ? part.Mark.On : part.Mark.Off;
		return button;
	}

	static string TextOf(PropertyItem item) => Convert.ToString(item.Value, CultureInfo.InvariantCulture) ?? "";

	// Empty when the selected elements differ or have no size of their own.
	static string SizeText(PropertyItem item) => LayoutLength.HasPhysicalUnit(TextOf(item)) ? TextOf(item) : ParseSize(TextOf(item)) is { } size ? size.ToString(CultureInfo.InvariantCulture) + " px" : TextOf(item);

	void ShowSize(PropertyItem item)
	{
		SizeBox.Text = SizeText(item);
		SizeMark?.Check();
	}

	void CommitSize(PropertyItem item, bool leaving)
	{
		if (SizeMark?.Check() is { } reason) {
			SizeBox.RaiseEvent(new ValueRefusedEventArgs(item.DisplayName, SizeBox.Text, reason));
			// After Enter the text stays to be corrected.
			if (leaving) ShowSize(item);
			return;
		}
		// Some designers keep the text of the source.
		var asTyped = item.PropertyDescriptor.Attributes[typeof(LengthTextAttribute)] != null;
		if (ParseSize(SizeBox.Text) is { } size && (ParseSize(TextOf(item)) != size || asTyped && LayoutLength.ChangesUnit(SizeBox.Text, TextOf(item))))
			item.Value = LayoutLength.HasPhysicalUnit(SizeBox.Text) && asTyped ? SizeBox.Text.Trim()
				: item.PropertyType == typeof(string) ? size.ToString(CultureInfo.InvariantCulture) : size;
		ShowSize(item);
	}

	/// <summary>Reads a size with any unit that XAML takes; null for other text.</summary>
	public static double? ParseSize(string? text)
	{
		try {
			return new LengthConverter().ConvertFromInvariantString((text ?? "").Trim()) is double size && double.IsFinite(size) && size > 0 ? size : null;
		} catch (Exception exception) when (exception is FormatException or ArgumentException or NotSupportedException) {
			return null;
		}
	}
}
