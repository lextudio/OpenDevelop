using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

using ICSharpCode.SharpDevelop.Designer.Shell;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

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

/// <summary>The drop-down of a <see cref="ContributedSuggestionEditor"/> row.</summary>
sealed class SuggestionComboBox : PropertyGridEditorComboBox
{
	readonly PropertyItem item;
	readonly ContributedDesignerPropertyDescriptor? descriptor;

	public SuggestionComboBox(PropertyItem item)
	{
		this.item = item;
		descriptor = DescriptorOf(item);
		IsEditable = true;
		// Completing what is typed would commit a listed name instead of the text the user meant.
		IsTextSearchEnabled = false;
		MaxDropDownHeight = 320;
		// An icon theme has thousands of names.
		ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
		VirtualizingPanel.SetIsVirtualizing(this, true);
		ScrollViewer.SetCanContentScroll(this, true);
		SetBinding(TextProperty, new Binding("Value") { Source = item, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.Explicit });
	}

	/// <summary>The latest list request, which automation awaits.</summary>
	public Task Loading { get; private set; } = Task.CompletedTask;

	string Committed => item.Value as string ?? "";

	// A multi-selection shows the first element's suggestions; the value goes to all of them.
	static ContributedDesignerPropertyDescriptor? DescriptorOf(PropertyItem item)
		=> item.PropertyDescriptor as ContributedDesignerPropertyDescriptor
			?? ((item.Instance as DesignerMultiPropertyAdapter)?.Targets.FirstOrDefault() as ContributedDesignerPropertyAdapter)
				?.GetProperties().Find(item.PropertyDescriptor.Name, false) as ContributedDesignerPropertyDescriptor;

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
		var text = Text;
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
		} else if (!IsDropDownOpen && e.Key == Key.Escape && Text != Committed) {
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
		if (Text == Committed) return;
		GetBindingExpression(TextProperty)?.UpdateSource();
		// A value the host refused leaves the old one.
		if (Text != Committed) Revert();
	}

	void Revert() => GetBindingExpression(TextProperty)?.UpdateTarget();
}
