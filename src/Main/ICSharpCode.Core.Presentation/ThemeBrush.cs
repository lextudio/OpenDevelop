using System.Windows;
using System.Windows.Media;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>
	/// Reads the IDE theme's brushes from code. The static brushes of <see cref="SystemColors"/> are the operating
	/// system's and stay light in the dark theme: the theme only replaces the resources behind their keys.
	/// </summary>
	public static class ThemeBrush
	{
		/// <summary>
		/// The current theme's brush for a key such as <see cref="SystemColors.WindowBrushKey"/>. An element that stays on
		/// screen while the theme changes should use <see cref="FrameworkElement.SetResourceReference"/> instead.
		/// </summary>
		public static Brush Get(ResourceKey key)
		{
			return Application.Current?.TryFindResource(key) as Brush ?? SystemColors.ControlTextBrush;
		}
	}
}
