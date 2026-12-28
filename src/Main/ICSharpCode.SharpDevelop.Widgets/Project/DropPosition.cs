using System.Windows;

namespace ICSharpCode.SharpDevelop.Widgets
{
	/// <summary>Finds the row of a tree or list that a drag is over.</summary>
	public static class DropPosition
	{
		/// <summary>
		/// The element of <paramref name="tree"/> under the pointer. On Windows that is the event's source. OpenAvalon's own drag and
		/// drop on macOS and Linux names the element that allows drops instead, which is the whole tree.
		/// </summary>
		public static DependencyObject? ElementAt(UIElement tree, DragEventArgs e)
			=> e.OriginalSource == tree ? ElementAt(tree, e.GetPosition(tree)) : e.OriginalSource as DependencyObject;

		internal static DependencyObject? ElementAt(UIElement tree, Point position) => tree.InputHitTest(position) as DependencyObject;
	}
}
