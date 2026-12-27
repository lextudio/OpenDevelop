#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>Where copied components go: into the selected control if it is a container, else into the container of the selected
	/// control, else on the form, as in Visual Studio.</summary>
	static class PastePlace
	{
		/// <summary>The components that take nothing: the originals of the copies, so that a copy lands beside its original and not in it, and
		/// those of the base form, which only that form changes.</summary>
		public static HashSet<string> Closed(DesignerSessionState state, CopiedComponents copied)
			=> state.Components.Where(component => copied.Items.Any(item => (item.Name, item.Type, item.Parent) == (component.Name, component.Type, component.Parent)))
				.Select(component => component.Name)
				.Concat(state.Tree == null ? [] : DesignerStandardCommands.Flatten(state.Tree).Where(node => node.IsDesignTimeLocked == true).Select(node => node.Id))
				.ToHashSet(StringComparer.Ordinal);

		/// <summary>The container for a component whose own container was not copied, or null for the form.</summary>
		public static string? Container(DesignerSessionState state, CopiedComponent item, string? selected, HashSet<string> closed)
		{
			if (item.Parent.Length == 0) return null;
			var components = state.Components;
			if (item.IsControl && item.Type != "System.Windows.Forms.TabPage")
				// A SplitContainer gives it to its first panel, a ToolStripContainer to the one in the middle.
				return FormsDropContainer.Find(components, components.FirstOrDefault(one => one.Parent == selected
					&& (one.Name == selected + ".Panel1" || one.Name == selected + ".ContentPanel"))?.Name ?? selected, closed)?.Name;
			// A page goes into a TabControl, and an item into a strip or beside the selected item: whatever else is selected, it goes where
			// it came from.
			var component = components.FirstOrDefault(one => one.Name == selected);
			for (var steps = components.Count; component != null && steps > 0; steps--) {
				if (item.IsControl ? component.Type == "System.Windows.Forms.TabControl" : component.ItemInsertionStyle is { Length: > 0 } && component.IsControl)
					return component.Name;
				if (!item.IsControl && !component.IsControl && component.Parent.Length > 0) return component.Parent;
				component = components.FirstOrDefault(one => one.Name == component.Parent);
			}
			return components.Any(one => one.Name == item.Parent) ? item.Parent : null;
		}

		/// <summary>Whether a new control is brought to the front of its container. In a panel that arranges its controls the order is their
		/// place, pages come one after the other, and a ContextMenuStrip is a control in no container.</summary>
		public static bool ComesInFront(DesignerSessionState state, string name)
			=> state.Components.FirstOrDefault(component => component.Name == name) is { IsControl: true, Parent: { Length: > 0 } parent }
				&& !FormsDropContainer.IsPanelOfAnother(name)
				&& state.Components.FirstOrDefault(component => component.Name == parent)?.Type
					is not (null or "System.Windows.Forms.FlowLayoutPanel" or "System.Windows.Forms.TableLayoutPanel" or "System.Windows.Forms.TabControl");

		/// <summary>The place in the tab order of the components pasted beside others: their own one when it is free in their container, else
		/// the next, in the order that they had.</summary>
		/// <param name="pasted">The copies with the names that they have in <paramref name="state"/>.</param>
		public static IReadOnlyList<(string Name, string TabIndex)> TabIndexes(DesignerSessionState state, IReadOnlyList<(CopiedComponent Item, string Name)> pasted)
		{
			var names = pasted.Select(one => one.Name).ToHashSet(StringComparer.Ordinal);
			var taken = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
			var result = new List<(string, string)>();
			foreach (var (name, index) in pasted.Select(one => (one.Name, Index: Number(one.Item.Properties.FirstOrDefault(property => property.Name == "TabIndex")?.Value)))
				.Where(one => one.Index >= 0).OrderBy(one => one.Index)) {
				if (state.Components.FirstOrDefault(component => component.Name == name) is not { } component) continue;
				if (!taken.TryGetValue(component.Parent, out var used))
					taken[component.Parent] = used = state.Components.Where(other => other.Parent == component.Parent && !names.Contains(other.Name))
						.Select(other => Number(other.Properties.FirstOrDefault(property => property.Name == "TabIndex")?.Value)).Where(number => number >= 0).ToHashSet();
				var place = used.Contains(index) ? used.Max() + 1 : index;
				used.Add(place);
				result.Add((name, place.ToString(System.Globalization.CultureInfo.InvariantCulture)));
			}
			return result;

			static int Number(string? value) => int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number < int.MaxValue ? number : -1;
		}

		/// <summary>How far the copied controls move together: into the room of the container, and a little further while another control
		/// has the same place.</summary>
		public static (int X, int Y) Offset(DesignerSessionState state, IReadOnlyList<CopiedComponent> controls, string container)
		{
			if (controls.Count == 0 || state.Components.FirstOrDefault(component => component.Name == container) is not { } room) return (0, 0);
			var (left, top) = (controls.Min(control => control.X), controls.Min(control => control.Y));
			var (right, bottom) = (controls.Max(control => control.X + control.Width), controls.Max(control => control.Y + control.Height));
			var (x, y) = (Inside(0, left, right, room.Width), Inside(0, top, bottom, room.Height));
			var taken = state.Components.Where(component => component.Parent == container && component.IsControl).Select(component => (component.X, component.Y)).ToHashSet();
			while (controls.Any(control => taken.Contains((control.X + x, control.Y + y))))
				(x, y) = (x + 10, y + 10);
			return (x, y);

			// What is larger than the container begins at its edge.
			static int Inside(int offset, int from, int to, int size) => Math.Max(-from, Math.Min(offset, size - to));
		}
	}
}
