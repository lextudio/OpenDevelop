#nullable enable
using System.Windows;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Presentation;

using OpenDevelop.Extensibility;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>Properties-pad row for a <c>System.Drawing.Font</c>: its text, and the font's parts to choose from.</summary>
	public sealed class FormsFontEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
			=> new FontValueEditor(propertyItem.PropertyName, new TextBoxEditor().ResolveEditor(propertyItem), () => propertyItem.Value as string, text => propertyItem.Value = text);
	}

	/// <summary>Properties-pad row for a <c>System.Windows.Forms.Padding</c> (Padding, Margin): its text, and a box per side.</summary>
	public sealed class FormsPaddingEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
			=> new BoxValueEditor(propertyItem.PropertyName, corners: false, new TextBoxEditor().ResolveEditor(propertyItem), () => propertyItem.Value as string,
				// The host reads one number or all four, and shows all four.
				text => propertyItem.Value = string.Join(", ", BoxValueText.Parse(text, corners: false)!), wholeNumbers: true);
	}

	/// <summary>The row of a color: the shared <see cref="BrushRowEditor"/>.</summary>
	public sealed class FormsColorEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
			=> new BrushRowEditor(() => propertyItem.Instance, propertyItem.PropertyDescriptor, propertyItem.Value as string, exception => {
				AddInLog.Log.Error("Forms designer: the edit of a color failed", exception);
				SD.MessageService.ShowError(exception.Message);
			});
	}
}
