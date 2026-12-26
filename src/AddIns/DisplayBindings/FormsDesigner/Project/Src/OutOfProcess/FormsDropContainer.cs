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

		static DesignerComponentInfo Named(IReadOnlyList<DesignerComponentInfo> components, string name)
			=> String.IsNullOrEmpty(name) ? null : components.FirstOrDefault(item => item.Name == name);

		static bool IsContainer(DesignerComponentInfo component) => component.IsContainer
			// An older host does not say it.
			?? component.Type is "System.Windows.Forms.Form" or "System.Windows.Forms.Panel" or "System.Windows.Forms.GroupBox"
				or "System.Windows.Forms.TabPage" or "System.Windows.Forms.UserControl";
	}
}
