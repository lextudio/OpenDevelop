using System.Windows;

using ICSharpCode.Core.Presentation;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	public static class LocalizedText
	{
		/// <summary>Sets a text such as <c>${res:Global.Location}</c> that follows a change of the language, because the debugger windows are made only once.</summary>
		public static T Localized<T>(this T element, DependencyProperty property, string text) where T : DependencyObject
		{
			element.SetValueToExtension(property, new StringParseExtension(text) { UsesAccessors = false });
			return element;
		}
	}
}
