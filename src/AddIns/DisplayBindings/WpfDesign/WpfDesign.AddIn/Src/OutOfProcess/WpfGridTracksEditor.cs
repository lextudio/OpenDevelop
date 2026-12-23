#nullable enable
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.SharpDevelop.Designer.Presentation;

using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	/// <summary>Properties-pad row for a Grid's RowDefinitions or ColumnDefinitions. With several Grids selected it only shows
	/// the lengths they share, since a track of one is no track of the other.</summary>
	public sealed class WpfGridTracksEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
		{
			if (propertyItem.Instance is not WpfSurfaceElementPropertyAdapter adapter || propertyItem.PropertyDescriptor is not IItemsCollectionProperty property)
				return new TextBlock { Text = propertyItem.Value as string ?? "", Margin = new Thickness(5, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
			var name = propertyItem.PropertyDescriptor.Name;
			var isRow = name == "RowDefinitions";
			return new GridTracksEditor(name, isRow ? "row" : "column", property.CollectionItems, adapter.GridTrackSizes(isRow), edits => adapter.SetGridTracks(isRow, edits));
		}
	}
}
