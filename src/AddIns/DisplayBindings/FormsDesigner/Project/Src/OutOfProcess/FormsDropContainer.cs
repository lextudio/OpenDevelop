using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.OutOfProcess
{
	/// <summary>Finds the component that takes what is dropped on the surface of the Forms designer.</summary>
	public static class FormsDropContainer
	{
		/// <summary>The innermost container at or around the component <paramref name="hitName"/>, or the form when there is none.</summary>
		public static DesignerComponentInfo Find(IReadOnlyList<DesignerComponentInfo> components, string hitName)
		{
			// Each step goes to a parent; the count keeps a broken answer from going round for ever.
			var component = Named(components, hitName);
			for (var steps = components.Count; component != null && steps > 0; steps--) {
				if (IsContainer(component)) return component;
				component = Named(components, component.Parent);
			}
			return components.FirstOrDefault(item => String.IsNullOrEmpty(item.Parent) && item.IsControl && !item.IsTrayComponent);
		}

		static DesignerComponentInfo Named(IReadOnlyList<DesignerComponentInfo> components, string name)
			=> String.IsNullOrEmpty(name) ? null : components.FirstOrDefault(item => item.Name == name);

		static bool IsContainer(DesignerComponentInfo component) => component.IsContainer
			// An older host does not say it.
			?? component.Type is "System.Windows.Forms.Form" or "System.Windows.Forms.Panel" or "System.Windows.Forms.GroupBox"
				or "System.Windows.Forms.TabPage" or "System.Windows.Forms.UserControl";
	}
}
