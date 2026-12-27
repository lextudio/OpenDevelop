// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// Keeps the place of a list whose rows are built anew. The new rows get their height in several steps, and until then the list is too
/// short to be scrolled as far as before, so the place is given again whenever the layout changes, for a moment.
/// </summary>
public sealed class ScrollPlace
{
	static readonly TimeSpan moment = TimeSpan.FromSeconds(1);

	readonly FrameworkElement list;
	readonly Func<ScrollViewer?> findViewer;
	double? place;
	DateTime until;
	// The viewer and the height for which the place was given last: it is not given again for the same ones.
	(ScrollViewer? Viewer, double Height) given;

	/// <param name="findViewer">The viewer can be another one after the rows are built.</param>
	public ScrollPlace(FrameworkElement list, Func<ScrollViewer?> findViewer) => (this.list, this.findViewer) = (list, findViewer);

	/// <summary>Call this before the rows change. During the moment after a change, the place is still the one before that change.</summary>
	public void Keep()
	{
		if (place != null && DateTime.UtcNow > until) Release();
		if (place == null) {
			place = findViewer()?.VerticalOffset ?? 0;
			list.LayoutUpdated += OnLayoutUpdated;
		}
		until = DateTime.UtcNow + moment;
		given = default;
	}

	/// <summary>The user scrolls, or something else is shown.</summary>
	public void Release()
	{
		if (place == null) return;
		place = null;
		list.LayoutUpdated -= OnLayoutUpdated;
	}

	void OnLayoutUpdated(object? sender, EventArgs e)
	{
		if (place is not { } offset) return;
		if (DateTime.UtcNow > until) {
			Release();
			return;
		}
		if (findViewer() is not { } viewer || given == (viewer, viewer.ScrollableHeight)) return;
		given = (viewer, viewer.ScrollableHeight);
		viewer.ScrollToVerticalOffset(offset);
	}
}
