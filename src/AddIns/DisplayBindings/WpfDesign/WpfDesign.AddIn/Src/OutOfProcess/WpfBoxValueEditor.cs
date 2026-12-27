#nullable enable
using System.ComponentModel;
using System.Windows;

using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	/// <summary>Properties-pad row for a <c>Thickness</c> (Margin, Padding, BorderThickness): its text, and a box per side that a button unfolds.</summary>
	public sealed class WpfThicknessEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem) => Create(propertyItem, corners: false);

		internal static FrameworkElement Create(PropertyItem item, bool corners)
			=> new BoxValueEditor(item.PropertyName, corners ? null : LayoutPart.Margin, new TextBoxEditor().ResolveEditor(item), () => {
				var value = item.Value;
				return value is Thickness ? TypeDescriptor.GetConverter(typeof(Thickness)).ConvertToInvariantString(value) : value as string;
			}, text => item.Value = item.PropertyType == typeof(Thickness)
				? TypeDescriptor.GetConverter(typeof(Thickness)).ConvertFromInvariantString(text) : text);
	}

	/// <summary>Properties-pad row for a <c>CornerRadius</c>: its text, and a box per corner that a button unfolds.</summary>
	public sealed class WpfCornerRadiusEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem) => WpfThicknessEditor.Create(propertyItem, corners: true);
	}
}
