using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop.Logging
{
	/// <summary>
	/// Hides the elements whose layout throws. All windows of a thread share one layout pass, so one element that cannot be
	/// measured, such as an editor with a line the text engine refuses, stops the layout of every window, and no dialog can
	/// be shown either. Without that element the rest works again, commands such as Undo and Save included.
	/// </summary>
	sealed class FailedLayout
	{
		readonly List<(UIElement Element, Visibility Before)> hidden = new List<(UIElement, Visibility)>();

		/// <summary>Whether an element is hidden now.</summary>
		public bool IsHiding => hidden.Count > 0;

		/// <summary>
		/// Hides the element at which the last layout pass failed. Returns false when there is none, or when it is a whole
		/// window.
		/// </summary>
		public bool Hide(Dispatcher dispatcher)
		{
			UIElement element = LayoutInformation.GetLayoutExceptionElement(dispatcher);
			// WPF remembers the element until the next pass; a valid one has nothing to do with the present exception.
			if (element == null || element is Window || (element.IsMeasureValid && element.IsArrangeValid)
				|| element.Visibility == Visibility.Collapsed || VisualTreeHelper.GetParent(element) == null)
				return false;
			hidden.Add((element, element.Visibility));
			element.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);
			return true;
		}

		/// <summary>
		/// Shows the hidden elements again if they can be laid out now, for example after the change was undone. An element
		/// that still fails is hidden again. Returns whether nothing is hidden any more.
		/// </summary>
		public bool TryShowAgain()
		{
			foreach (var item in hidden.ToArray()) {
				hidden.Remove(item);
				// Somebody else has shown it in the meantime.
				if (item.Element.Visibility != Visibility.Collapsed)
					continue;
				item.Element.SetCurrentValue(UIElement.VisibilityProperty, item.Before);
				try {
					item.Element.UpdateLayout();
				} catch (Exception) {
					// Known already: it was reported when the element was hidden.
					if (!Hide(item.Element.Dispatcher)) {
						item.Element.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Collapsed);
						hidden.Add(item);
					}
				}
			}
			return hidden.Count == 0;
		}
	}
}
