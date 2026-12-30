#nullable enable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ICSharpCode.SharpDevelop;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;
using OpenDevelop.Extensibility;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	/// <summary>
	/// Properties-pad row for an <c>ItemsCollection</c> descriptor: the item count plus a "…" button
	/// that runs the shared <see cref="CollectionItemsEditing"/> flow and commits the whole edited list
	/// in one <c>design/set-items</c> mutation (the in-process designer's CollectionEditor role).
	/// </summary>
	public sealed class WpfItemsCollectionEditor : ITypeEditor
	{
		internal const string EditButtonName = "EditItemsCollectionButton";

		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
		{
			var panel = new DockPanel { LastChildFill = true };
			var button = new Button {
				Name = EditButtonName,
				Content = "…",
				ToolTip = DesignerText.Get("Designer.Edit.Items", "Edit Items"),
				MinWidth = 22,
				Padding = new Thickness(3, 0, 3, 0)
			};
			// The row's own Instance is the selected object it was generated for: no visual-tree
			// walk, so the editor also works while its row is not (or no longer) realized.
			button.Click += (_, _) => CollectionItemsEditing.Edit(propertyItem.Instance, propertyItem.PropertyDescriptor,
				Window.GetWindow(button), exception => {
					AddInLog.Log.Error(exception.Message, exception);
					SD.MessageService.ShowError(exception.Message);
				});
			DockPanel.SetDock(button, Dock.Right);
			panel.Children.Add(button);
			var value = new TextBlock {
				Margin = new Thickness(5, 0, 2, 0),
				TextTrimming = TextTrimming.CharacterEllipsis,
				VerticalAlignment = VerticalAlignment.Center
			};
			BindingOperations.SetBinding(value, TextBlock.TextProperty, new Binding("Value") { Source = propertyItem, Mode = BindingMode.OneWay });
			panel.Children.Add(value);
			return panel;
		}
	}
}
