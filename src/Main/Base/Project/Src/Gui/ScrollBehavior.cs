using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// Scrolling that XAML states as data, so views without code-behind (Remote UI from out-of-process extensions included)
/// can use it as <c>core:ScrollBehavior.StickToEnd</c> and <c>core:ScrollBehavior.ItemIndex</c>.
/// </summary>
public static class ScrollBehavior
{
	static ScrollBehavior()
	{
		EventManager.RegisterClassHandler(typeof(FlowDocumentScrollViewer), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(PassWheelOn));
	}

	/// <summary>
	/// A FlowDocumentScrollViewer takes every turn of the wheel, also when its vertical scrolling is disabled because a
	/// list around it scrolls (the messages of a chat). Such a viewer passes the wheel on to what contains it.
	/// </summary>
	static void PassWheelOn(object sender, MouseWheelEventArgs e)
	{
		var viewer = (FlowDocumentScrollViewer)sender;
		if (e.Handled || viewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled || (Keyboard.Modifiers & ModifierKeys.Control) != 0
		    || VisualTreeHelper.GetParent(viewer) is not UIElement parent)
			return;
		e.Handled = true;
		parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = viewer });
	}

	/// <summary>
	/// On a <see cref="TextBoxBase"/> or <see cref="ScrollViewer"/>: scroll to the end whenever the text or the scrolled
	/// content grows, as a live log or a streaming response does.
	/// </summary>
	public static readonly DependencyProperty StickToEndProperty = DependencyProperty.RegisterAttached(
		"StickToEnd", typeof(bool), typeof(ScrollBehavior), new PropertyMetadata(false, OnStickToEndChanged));

	public static bool GetStickToEnd(DependencyObject element) => (bool)element.GetValue(StickToEndProperty);
	public static void SetStickToEnd(DependencyObject element, bool value) => element.SetValue(StickToEndProperty, value);

	/// <summary>
	/// On a <see cref="ListBox"/>: the index of the item to bring into view, applied when it changes and whenever the
	/// items change. -1 (the default) scrolls nothing. The data context decides it: the newest item, the first of a
	/// filtered list, or the previous first item after earlier ones were prepended.
	/// </summary>
	public static readonly DependencyProperty ItemIndexProperty = DependencyProperty.RegisterAttached(
		"ItemIndex", typeof(int), typeof(ScrollBehavior), new PropertyMetadata(-1, OnItemIndexChanged));

	public static int GetItemIndex(DependencyObject element) => (int)element.GetValue(ItemIndexProperty);
	public static void SetItemIndex(DependencyObject element, int value) => element.SetValue(ItemIndexProperty, value);

	static void OnStickToEndChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
	{
		bool on = (bool)e.NewValue;
		switch (d) {
			case TextBoxBase text:
				text.TextChanged -= OnTextChanged;
				if (on)
					text.TextChanged += OnTextChanged;
				break;
			case ScrollViewer scroll:
				scroll.ScrollChanged -= OnScrollChanged;
				if (on)
					scroll.ScrollChanged += OnScrollChanged;
				break;
		}
	}

	static void OnTextChanged(object sender, TextChangedEventArgs e)
	{
		var text = (TextBoxBase)sender;
		text.Dispatcher.BeginInvoke(() => {
			if (text.IsVisible)
				text.ScrollToEnd();
		}, DispatcherPriority.Background);
	}

	static void OnScrollChanged(object sender, ScrollChangedEventArgs e)
	{
		if (e.ExtentHeightChange > 0)
			((ScrollViewer)sender).ScrollToEnd();
	}

	static void OnItemIndexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
	{
		if (d is not ListBox list)
			return;
		// Follow item changes once per list: the handler reads the current ItemIndex.
		if ((int)e.OldValue == -1 && (int)e.NewValue != -1 && !Followed(list)) {
			((INotifyCollectionChanged)list.Items).CollectionChanged += (_, _) => ScheduleScroll(list);
			list.SetValue(FollowedProperty, true);
		}
		ScheduleScroll(list);
	}

	static readonly DependencyProperty FollowedProperty = DependencyProperty.RegisterAttached(
		"Followed", typeof(bool), typeof(ScrollBehavior), new PropertyMetadata(false));

	static bool Followed(ListBox list) => (bool)list.GetValue(FollowedProperty);

	static void ScheduleScroll(ListBox list)
	{
		list.Dispatcher.BeginInvoke(() => {
			int index = GetItemIndex(list);
			if (index >= 0 && index < list.Items.Count)
				list.ScrollIntoView(list.Items[index]);
		}, DispatcherPriority.Background);
	}
}
