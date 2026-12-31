using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.OutOfProcess
{
	/// <summary>What is selected in the Forms designer: components on the form and in the tray together.</summary>
	public static class FormsSelection
	{
		/// <summary>The form or user control that is designed.</summary>
		public static DesignerComponentInfo Form(IReadOnlyList<DesignerComponentInfo> components)
			=> components?.FirstOrDefault(item => String.IsNullOrEmpty(item.Parent) && item.IsControl && !item.IsTrayComponent);

		/// <summary>Everything except the form. What is on the form comes first, so that the first one has an outline there.</summary>
		public static string[] All(IReadOnlyList<DesignerComponentInfo> components)
		{
			var form = Form(components);
			return components.Where(item => item != form && !String.IsNullOrEmpty(item.Name) && (item.IsTrayComponent || !String.IsNullOrEmpty(item.Parent)))
				.OrderBy(IsOnlyInTray).Select(item => item.Name).ToArray();
		}

		/// <summary>The selection after a click or a rectangle on the form, which knows nothing of the tray. With Ctrl or Shift the
		/// components there stay selected.</summary>
		/// <param name="before">The names that were selected, the first one first.</param>
		/// <param name="onForm">The names that are selected on the form now.</param>
		public static IReadOnlyList<string> AfterCanvas(IReadOnlyList<DesignerComponentInfo> components, IReadOnlyList<string> before,
			IReadOnlyList<string> onForm, bool adds)
		{
			if (!adds || components == null) return onForm;
			return onForm.Concat(before.Where(name => components.Any(item => item.Name == name && IsOnlyInTray(item)))).Distinct().ToArray();
		}

		/// <summary>The components that Undo or Redo has brought back, without those inside them.</summary>
		public static string[] Restored(IReadOnlyList<DesignerComponentInfo> before, IReadOnlyList<DesignerComponentInfo> now)
		{
			if (before == null || now == null) return Array.Empty<string>();
			var back = now.Select(item => item.Name).Except(before.Select(item => item.Name)).ToHashSet(StringComparer.Ordinal);
			return now.Where(item => back.Contains(item.Name) && !back.Contains(item.Parent ?? "")).Select(item => item.Name).ToArray();
		}

		/// <summary>A Timer or an ImageList. A MenuStrip is in the tray too, but also on the form.</summary>
		static bool IsOnlyInTray(DesignerComponentInfo component) => component.IsTrayComponent && String.IsNullOrEmpty(component.Parent);
	}
}
