#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;

using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// The font of the selected elements on two lines, as in the Text category of Visual Studio's XAML designers: the family and the
/// size, then the styles. It serves every designer that marks its properties with <see cref="TextPartAttribute"/>, whether a
/// font is one value or several. It reads and writes the values of the grid's own rows, so several selected elements, undo and
/// refused edits behave as in those. The last button shows the rows too, for what the two lines leave out.
/// </summary>
public sealed class TextCategoryEditor : Grid
{
	static readonly string[] sizes = { "8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "36", "48", "72" };
	static readonly (TextPart Part, string Letter, Action<TextBlock> Write)[] styles = {
		(TextPart.Bold, "B", text => text.FontWeight = FontWeights.Bold),
		(TextPart.Italic, "I", text => text.FontStyle = FontStyles.Italic),
		(TextPart.Underline, "U", text => text.TextDecorations = TextDecorations.Underline),
		(TextPart.Strikeout, "S", text => text.TextDecorations = TextDecorations.Strikethrough)
	};
	// A commit builds the rows anew.
	static bool rowsShown;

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
	{
		Margin = new Thickness(0, 2, 4, 4);
		if (parts.TryGetValue(TextPart.Font, out var font)) {
			var item = font.Item;
			Items = new[] { item };
			var editor = new FontValueEditor(item.PropertyName, null, () => item.Value as string, text => item.Value = text);
			Prepare(editor, item);
			editor.ToolTip = null;
			(FamilyEditor, SizeBox, StyleButtons) = (editor.Family, editor.Size, editor.Styles);
			Children.Add(editor);
		} else {
			Items = parts.Values.Select(part => part.Item).ToArray();
			var (family, size) = (parts[TextPart.Family].Item, parts[TextPart.Size].Item);
			FamilyEditor = EditorOf(family);
			Prepare(FamilyEditor, family);
			SizeBox = new ComboBox { IsEditable = true, IsTextSearchEnabled = false, ItemsSource = sizes };
			Prepare(SizeBox, size);
			ShowSize(size);
			SizeBox.DropDownClosed += (_, _) => { if (SizeBox.SelectedItem is string) CommitSize(size); };
			SizeBox.LostKeyboardFocus += (_, _) => { if (!SizeBox.IsKeyboardFocusWithin && !SizeBox.IsDropDownOpen) CommitSize(size); };
			SizeBox.KeyDown += (_, e) => {
				if (e.Key == Key.Enter) CommitSize(size);
				else if (e.Key == Key.Escape) ShowSize(size);
				else return;
				e.Handled = true;
			};
			StyleButtons = styles.Where(style => parts.ContainsKey(style.Part)).Select(style => StyleButton(style.Letter, parts[style.Part], style.Write)).ToArray();
			var buttons = new StackPanel { Orientation = Orientation.Horizontal };
			foreach (var button in StyleButtons) buttons.Children.Add(button);
			Children.Add(new WideTextLayout(FamilyEditor, SizeBox, buttons));
		}
		RowsButton = new ToggleButton {
			Content = "…", MinWidth = 24, ToolTip = DesignerText.Get("Designer.Properties.ShowEachProperty", "Show each property"), IsChecked = rowsShown,
			HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
		};
		RowsButton.Click += (_, _) => {
			rowsShown = RowsButton.IsChecked == true;
			RowsShownChanged?.Invoke(this, EventArgs.Empty);
		};
		Children.Add(RowsButton);
	}

	/// <summary>The rows this editor stands for, in the order of the pad.</summary>
	public IReadOnlyList<PropertyItem> Items { get; }
	public FrameworkElement FamilyEditor { get; }
	public ComboBox SizeBox { get; }
	/// <summary>The styles that the font has, each with its letter in a text block.</summary>
	public IReadOnlyList<ToggleButton> StyleButtons { get; }
	public ToggleButton RowsButton { get; }
	public bool RowsShown => rowsShown;
	public event EventHandler? RowsShownChanged;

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
	void ShowSize(PropertyItem item) => SizeBox.Text = ParseSize(TextOf(item)) is { } size ? size.ToString(CultureInfo.InvariantCulture) + " px" : TextOf(item);

	void CommitSize(PropertyItem item)
	{
		if (ParseSize(SizeBox.Text) is { } size && ParseSize(TextOf(item)) != size)
			// Some designers keep the text of the source.
			item.Value = item.PropertyType == typeof(string) ? size.ToString(CultureInfo.InvariantCulture) : size;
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
