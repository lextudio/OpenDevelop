#nullable enable
using System.Windows;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Presentation;

using OpenDevelop.Extensibility;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	/// <summary>The row of a <c>Brush</c> descriptor: the shared <see cref="BrushRowEditor"/>, which commits through <c>design/set-brush</c>.</summary>
	public sealed class WpfBrushEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
			=> new BrushRowEditor(() => propertyItem.Instance, propertyItem.PropertyDescriptor, propertyItem.Value as string, exception => {
				AddInLog.Log.Error(exception.Message, exception);
				SD.MessageService.ShowError(exception.Message);
			});
	}
}
