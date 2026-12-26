// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System.Windows;
using System.Windows.Data;

using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>Properties-pad row for a length, for every designer: a <see cref="LengthBox"/> with the rules of the property's <see cref="LengthTextAttribute"/>.
/// The property is a string.</summary>
public sealed class LengthEditor : ITypeEditor
{
	public FrameworkElement ResolveEditor(PropertyItem item)
	{
		var descriptor = item.PropertyDescriptor;
		// The row can ask for its editor before it has its own name.
		var length = new LengthBox(descriptor.DisplayName, (descriptor.Attributes[typeof(LengthTextAttribute)] as LengthTextAttribute)?.Rules ?? new LengthRules());
		length.Box.IsReadOnly = item.IsReadOnly || descriptor.IsReadOnly;
		length.Box.GotKeyboardFocus += (_, _) => length.Box.SelectAll();
		length.SetBinding(LengthBox.ValueProperty, new Binding(nameof(PropertyItem.Value)) { Source = item, Mode = BindingMode.OneWay });
		length.Update();
		length.CommitWhenDone(() => {
			var text = length.Box.Text.Trim();
			if (text != (item.Value as string ?? "")) {
				if (text.Length > 0) item.Value = text;
				// An empty box has no length of its own.
				else if (descriptor.CanResetValue(item.Instance)) descriptor.ResetValue(item.Instance);
			}
			length.Revert();
		});
		return length;
	}
}
