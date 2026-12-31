using System.Windows;

namespace ICSharpCode.Core.Presentation;

/// <summary>What the arrow at the end of a tool bar shows besides the items that do not fit.</summary>
public static class ToolBarOverflow
{
	/// <summary>
	/// An element below the hidden items. A tool bar that has one always shows its arrow; one without shows it only when items are hidden. The
	/// templates of the themes read it.
	/// </summary>
	public static readonly DependencyProperty FooterProperty = DependencyProperty.RegisterAttached("Footer", typeof(object), typeof(ToolBarOverflow));

	public static object GetFooter(DependencyObject toolBar) => toolBar.GetValue(FooterProperty);

	public static void SetFooter(DependencyObject toolBar, object value) => toolBar.SetValue(FooterProperty, value);
}
