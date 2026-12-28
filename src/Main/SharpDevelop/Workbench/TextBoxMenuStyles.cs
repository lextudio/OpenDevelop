using System.Windows;
using System.Windows.Controls;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// The menu that a text box shows by itself (Cut, Copy, Paste) and its items are private subclasses of WPF. An implicit
	/// style is looked up by the exact type, so without entries for these that menu keeps the framework's light look.
	/// </summary>
	static class TextBoxMenuStyles
	{
		/// <returns>The same dictionary.</returns>
		public static ResourceDictionary AddTo(ResourceDictionary theme)
		{
			var assembly = typeof(TextBox).Assembly;
			foreach (var (name, control) in new[] {
				("EditorContextMenu", typeof(ContextMenu)),
				("EditorMenuItem", typeof(MenuItem)),
				("ReconversionMenuItem", typeof(MenuItem)),
			}) {
				if (assembly.GetType("System.Windows.Documents.TextEditorContextMenu+" + name) is { } type && theme[control] is Style style)
					theme[type] = style;
			}
			return theme;
		}
	}
}
