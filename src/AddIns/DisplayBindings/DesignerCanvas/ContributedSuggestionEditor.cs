using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Shell;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>A property descriptor whose text has known values, for a <see cref="ContributedSuggestionEditor"/> row.</summary>
public interface ISuggestedValuesProperty
{
	Task<IReadOnlyList<string>> LoadSuggestionsAsync();

	/// <summary>The property an entry shows itself in: <see cref="TextElement.FontWeightProperty"/> writes "Bold" in bold.
	/// Null for plain text.</summary>
	DependencyProperty? PreviewProperty => null;
}

/// <summary>
/// Properties-pad row for a text property with suggestions: a text box with a drop-down, where any other text may still
/// be typed (the grid's own drop-down is only for closed lists). The list is read each time the drop-down opens, so a
/// long one (<c>EditorKind</c> "Suggestions", asked from the host) costs nothing until then. When the typed text differs
/// from the property's value, only the entries containing it are listed. Nothing is committed while typing: Enter, a
/// pick and leaving the row commit.
/// </summary>
public sealed class ContributedSuggestionEditor : ITypeEditor
{
	public FrameworkElement ResolveEditor(PropertyItem propertyItem) => new SuggestionComboBox(propertyItem);
}

/// <summary>The drop-down of a <see cref="ContributedSuggestionEditor"/> row; public for the automation of other designers.</summary>
public sealed class SuggestionComboBox : PropertyGridEditorComboBox
{
	readonly PropertyItem item;
	readonly ISuggestedValuesProperty? descriptor;

	public SuggestionComboBox(PropertyItem item)
	{
		this.item = item;
		descriptor = DescriptorOf(item);
		IsEditable = true;
		// Completing what is typed would commit a listed name instead of the text the user meant.
		IsTextSearchEnabled = false;
		MaxDropDownHeight = 320;
		// An icon theme has thousands of names.
		LongDropDown.Prepare(this);
		if (descriptor?.PreviewProperty is { } preview) {
			ItemTemplate = PreviewTemplate(preview);
			// The closed row shows the committed value in itself too, not what is being typed.
			SetBinding(preview, new Binding("Value") { Source = item, Converter = new PreviewConverter(preview.PropertyType) });
		}
		SetBinding(TextProperty, new Binding("Value") { Source = item, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit });
	}

	public override void OnApplyTemplate()
	{
		base.OnApplyTemplate();
		// The text box inherits a font from the row, but not decorations.
		if (descriptor?.PreviewProperty == TextBlock.TextDecorationsProperty && GetTemplateChild("PART_EditableTextBox") is TextBox box)
			box.SetBinding(TextBox.TextDecorationsProperty, new Binding { Source = this, Path = new PropertyPath(TextBlock.TextDecorationsProperty) });
	}

	// The idea is UnoPropertyGrid's font editors: a list of weights is read faster when each one is written in itself.
	static DataTemplate PreviewTemplate(DependencyProperty preview)
	{
		var text = new FrameworkElementFactory(typeof(TextBlock));
		text.SetBinding(TextBlock.TextProperty, new Binding());
		// A symbol font cannot write its own name.
		text.SetBinding(ToolTipProperty, new Binding());
		text.SetBinding(preview, new Binding { Converter = new PreviewConverter(preview.PropertyType) });
		return new DataTemplate { VisualTree = text };
	}

	internal sealed class PreviewConverter(Type type) : IValueConverter
	{
		public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
		{
			if (value is not string { Length: > 0 }) return DependencyProperty.UnsetValue;
			if (type == typeof(System.Windows.Media.FontFamily)) return FontSamples.NameToFamily.Convert(value, targetType, parameter, culture);
			try {
				return TypeDescriptor.GetConverter(type).ConvertFromInvariantString((string)value);
			} catch (Exception exception) when (exception is FormatException or NotSupportedException or ArgumentException) {
				return DependencyProperty.UnsetValue;
			}
		}

		public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
	}

	/// <summary>The latest list request, which automation awaits.</summary>
	public Task Loading { get; private set; } = Task.CompletedTask;

	string Committed => item.Value as string ?? "";
	// The text of an unset value is null.
	string Typed => Text ?? "";

	// A multi-selection shows the first element's suggestions; the value goes to all of them.
	static ISuggestedValuesProperty? DescriptorOf(PropertyItem item)
		=> item.PropertyDescriptor as ISuggestedValuesProperty
			?? ((item.Instance as DesignerMultiPropertyAdapter)?.Targets.FirstOrDefault() as ICustomTypeDescriptor)
				?.GetProperties().Find(item.PropertyDescriptor.Name, false) as ISuggestedValuesProperty;

	protected override void OnDropDownOpened(EventArgs e)
	{
		base.OnDropDownOpened(e);
		Loading = LoadAsync();
	}

	async Task LoadAsync()
	{
		IReadOnlyList<string> values;
		try {
			values = descriptor == null ? Array.Empty<string>() : await descriptor.LoadSuggestionsAsync();
		} catch (Exception exception) {
			AddInLog.Log.Warn($"No suggestions for {item.PropertyName}: {exception.Message}");
			values = Array.Empty<string>();
		}
		if (!IsDropDownOpen) return;
		var text = Typed;
		var shown = Matching(values, text, Committed);
		// Replacing the list clears the selection, and with it the text.
		ItemsSource = shown;
		SelectedItem = shown.Contains(text) ? text : null;
		SetCurrentValue(TextProperty, text);
	}

	/// <summary>The entries containing <paramref name="text"/> when the user typed it, otherwise (or when none does) all.</summary>
	internal static IReadOnlyList<string> Matching(IReadOnlyList<string> values, string text, string committed)
	{
		if (text.Length == 0 || text == committed) return values;
		var matching = values.Where(value => value.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
		return matching.Count > 0 ? matching : values;
	}

	protected override void OnDropDownClosed(EventArgs e)
	{
		base.OnDropDownClosed(e);
		if (SelectedItem is string picked && picked == Text) Commit();
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		if (!IsDropDownOpen && e.Key == Key.Enter) {
			Commit();
			e.Handled = true;
		} else if (!IsDropDownOpen && e.Key == Key.Escape && Typed != Committed) {
			Revert();
			e.Handled = true;
		}
		base.OnKeyDown(e);
	}

	protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
	{
		base.OnIsKeyboardFocusWithinChanged(e);
		if (e.NewValue is false && !IsDropDownOpen) Commit();
	}

	void Commit()
	{
		if (Typed == Committed) return;
		GetBindingExpression(TextProperty)?.UpdateSource();
		// A value the host refused leaves the old one.
		if (Typed != Committed) Revert();
	}

	void Revert() => GetBindingExpression(TextProperty)?.UpdateTarget();
}
