using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.OutOfProcess
{
	/// <summary>The element tree on which the canvas finds what is under the pointer.</summary>
	public static class FormsCanvasTree
	{
		/// <summary>
		/// The host's flat component list (whose SurfaceX/SurfaceY are already in the rendered frame's space) as an element tree with
		/// absolute bounds, keyed by component name, and the path of each component in it. The host's own Tree carries parent-relative
		/// Location values, which the canvas cannot place; what is in front of what is taken from it, as the list is in the order in
		/// which the components were made. Tray-only components (no parent) have no place on the surface and are left out.
		/// </summary>
		public static (DesignerElementNode Tree, Dictionary<string, string> Paths) Build(DesignerSessionState session)
		{
			var components = session.Components ?? new List<DesignerComponentInfo>();
			var root = components.FirstOrDefault(item => item.Name == session.Tree?.Name)
				?? components.FirstOrDefault(item => String.IsNullOrEmpty(item.Parent) && item.IsControl && !item.IsTrayComponent);
			var children = components.Where(item => !String.IsNullOrEmpty(item.Parent))
				.GroupBy(item => item.Parent, StringComparer.Ordinal)
				.ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
			var order = new Dictionary<string, int?>(StringComparer.Ordinal);
			void ReadOrder(DesignerElementNode node)
			{
				if (!String.IsNullOrEmpty(node.Name)) order[node.Name] = node.ZIndex;
				node.Children.ForEach(ReadOrder);
			}
			if (session.Tree != null) ReadOrder(session.Tree);
			var paths = new Dictionary<string, string>(StringComparer.Ordinal);
			DesignerElementNode Build(DesignerComponentInfo component, string path, int depth, string layoutMode)
			{
				paths[component.Name] = path;
				var node = new DesignerElementNode {
					Id = component.Name,
					Name = component.Name,
					Type = component.Type,
					X = component.SurfaceX,
					Y = component.SurfaceY,
					Width = component.Width,
					Height = component.Height,
					Path = path,
					IsDesignable = true,
					IsVisible = component.IsVisible,
					ZIndex = order.GetValueOrDefault(component.Name),
					LayoutMode = layoutMode
				};
				// TabIndex is all the tab-order badges read; the root has no badge.
				if (depth > 0 && component.Properties.FirstOrDefault(item => item.Name == "TabIndex") is { } tabIndex)
					node.Properties.Add(new DesignerPropertyInfo { Name = "TabIndex", Value = tabIndex.Value });
				if (depth < 64 && children.TryGetValue(component.Name, out var list)) {
					for (var index = 0; index < list.Count; index++)
						node.Children.Add(Build(list[index], path.Length == 0 ? index.ToString(CultureInfo.InvariantCulture)
							: path + "," + index.ToString(CultureInfo.InvariantCulture), depth + 1,
							DesignerLayoutMode.InferFromContainerType(component.Type)));
				}
				return node;
			}
			return (root == null ? null : Build(root, "", 0, DesignerLayoutMode.Unknown), paths);
		}
	}
}
