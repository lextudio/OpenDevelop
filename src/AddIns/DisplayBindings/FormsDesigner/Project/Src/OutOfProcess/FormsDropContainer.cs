using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.OutOfProcess
{
	/// <summary>Finds the component that takes what is dropped on the surface of the Forms designer.</summary>
	public static class FormsDropContainer
	{
		/// <summary>Whether the name is that of a panel that belongs to another control, such as "splitContainer1.Panel1". It cannot be moved,
		/// renamed or deleted alone.</summary>
		public static bool IsPanelOfAnother(string name) => name?.Contains('.') == true;

		/// <summary>Whether the component is one of the parts of another control that take controls: such a panel, or a page.</summary>
		public static bool IsPart(DesignerComponentInfo component)
			=> component.Type == "System.Windows.Forms.TabPage" || IsPanelOfAnother(component.Name) && IsContainer(component);

		/// <summary>The innermost container at or around the component <paramref name="hitName"/>, or the form when there is none.</summary>
		/// <param name="moved">Components that are being moved: neither they nor what lies in them can take anything.</param>
		public static DesignerComponentInfo Find(IReadOnlyList<DesignerComponentInfo> components, string hitName, IReadOnlyCollection<string> moved = null)
		{
			DesignerComponentInfo target = null;
			// Each step goes to a parent; the count keeps a broken answer from going round for ever.
			var component = Named(components, hitName);
			for (var steps = components.Count; component != null && steps > 0; steps--) {
				if (moved?.Contains(component.Name) == true) target = null;
				else if (target == null && IsContainer(component)) target = component;
				component = Named(components, component.Parent);
			}
			return target ?? components.FirstOrDefault(item => String.IsNullOrEmpty(item.Parent) && item.IsControl && !item.IsTrayComponent);
		}

		/// <summary>The part of the surface that a control takes when it is let go at a point: the container, or in a table the cell there
		/// when it is free. For a taken cell the table looks for another one, so the whole table is the answer.</summary>
		/// <param name="tracks">The rows and columns of a table.</param>
		public static (double X, double Y, double Width, double Height) Area(IReadOnlyList<DesignerComponentInfo> components, DesignerComponentInfo container,
			DesignerGridGuides tracks, double x, double y)
		{
			var whole = ((double)container.SurfaceX, (double)container.SurfaceY, (double)container.Width, (double)container.Height);
			// The host counts the cells from inside the padding, and from the right for a language that is written that way.
			string Value(string property) => container.Properties.FirstOrDefault(item => item.Name == property)?.Value ?? "";
			if (tracks is not { Accepted: true } || Value("RightToLeft") == "Yes" || Value("Padding").Any(character => character is >= '1' and <= '9')
				|| At(tracks.ColumnTracks, x - container.SurfaceX) is not { } column || At(tracks.RowTracks, y - container.SurfaceY) is not { } row)
				return whole;
			var (left, top) = (container.SurfaceX + column.Offset, container.SurfaceY + row.Offset);
			var taken = components.Any(item => item.Parent == container.Name && item.SurfaceX < left + column.Size && item.SurfaceX + item.Width > left
				&& item.SurfaceY < top + row.Size && item.SurfaceY + item.Height > top);
			return taken ? whole : (left, top, column.Size, row.Size);

			static DesignerGridTrackInfo At(List<DesignerGridTrackInfo> all, double position)
				=> all.FirstOrDefault(track => position >= track.Offset && position < track.Offset + track.Size);
		}

		static DesignerComponentInfo Named(IReadOnlyList<DesignerComponentInfo> components, string name)
			=> String.IsNullOrEmpty(name) ? null : components.FirstOrDefault(item => item.Name == name);

		static bool IsContainer(DesignerComponentInfo component) => component.IsContainer
			// An older host does not say it.
			?? component.Type is "System.Windows.Forms.Form" or "System.Windows.Forms.Panel" or "System.Windows.Forms.GroupBox"
				or "System.Windows.Forms.TabPage" or "System.Windows.Forms.UserControl";
	}
}
