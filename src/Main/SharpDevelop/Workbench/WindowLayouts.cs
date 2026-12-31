using System;
using System.IO;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// What the user does with window layouts. A saved layout is a copy of the arrangement at one moment; applying it changes
	/// the arrangement of the current <see cref="LayoutConfiguration"/>, which the IDE goes on keeping up to date.
	/// </summary>
	static class WindowLayouts
	{
		public static WindowLayoutStore Store { get; } = new WindowLayoutStore(Path.Combine(LayoutConfiguration.ConfigLayoutPath, "saved"));

		static IWorkbenchLayout Layout => ((WpfWorkbench)SD.Workbench).WorkbenchLayout;

		/// <summary>Takes over the user-defined layouts of earlier versions.</summary>
		public static void ImportLegacyLayouts()
		{
			try {
				Store.ImportLegacyLayouts(LayoutConfiguration.ConfigLayoutPath, number => StringParser.Format("${res:Dialog.WindowLayouts.RecoveredName}", number));
			} catch (Exception ex) {
				LoggingService.Error("Could not take over the layouts of an earlier version", ex);
			}
		}

		public static void Save(string name) => Store.Save(name, Layout.SaveLayout);

		/// <returns>False when there is no such layout (any more).</returns>
		public static bool Apply(string name)
		{
			if (Store.Find(name) is not { } layout)
				return false;
			Layout.ApplyLayout(Store.GetPath(layout), keepWalkthroughs: true);
			return true;
		}

		public static void ApplyDocumentsOnly() => Layout.ApplyLayout(Path.Combine(LayoutConfiguration.DataLayoutPath, "DocumentsOnly.xml"), keepWalkthroughs: false);

		/// <summary>
		/// What choosing one of the IDE's own layouts does. The one in use gets the arrangement back that a saved layout or
		/// "Documents only" replaced.
		/// </summary>
		public static void Choose(LayoutConfiguration layout)
		{
			if (layout.Name == LayoutConfiguration.CurrentLayoutName)
				Layout.BringBackReplacedLayout();
			else
				LayoutConfiguration.CurrentLayoutName = layout.Name;
		}

		public static void Reset() => Layout.ResetLayout();
	}
}
