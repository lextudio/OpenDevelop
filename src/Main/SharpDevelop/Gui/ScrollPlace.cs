// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// Keeps the place of a list whose rows are built anew. The new rows get their height in several steps: until then the list is too
/// short to be scrolled as far as before, and its panel moves the place by itself when a row above gets another height. So the place is given
/// again for a moment, whenever the list is not there.
/// </summary>
public sealed class ScrollPlace
{
	readonly FrameworkElement list;
	readonly Func<ScrollViewer?> findViewer;
	// Ends the moment. It waits until nothing else is to do: a slow computer can take longer than that to get to the new rows at all.
	readonly DispatcherTimer end;
	double? place;
	// The viewer and the height for which the place was given last, and how often: a panel that insists on another one gets it.
	(ScrollViewer? Viewer, double Height, int Times) given;

	/// <param name="findViewer">The viewer can be another one after the rows are built.</param>
	public ScrollPlace(FrameworkElement list, Func<ScrollViewer?> findViewer)
	{
		(this.list, this.findViewer) = (list, findViewer);
		end = new DispatcherTimer(DispatcherPriority.ApplicationIdle, list.Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
		end.Tick += (_, _) => Release();
	}

	/// <summary>Call this before the rows change. During the moment after a change, the place is still the one before that change.</summary>
	public void Keep() => Hold(() => findViewer()?.VerticalOffset ?? 0);

	/// <summary>Call this before other rows come, which show from their top.</summary>
	public void StartAtTop()
	{
		Release();
		Hold(() => 0);
	}

	void Hold(Func<double> from)
	{
		if (place == null) {
			place = from();
			list.LayoutUpdated += OnLayoutUpdated;
		}
		end.Stop();
		end.Start();
		given = default;
	}

	/// <summary>The user scrolls, or something else is shown.</summary>
	public void Release()
	{
		if (place == null) return;
		end.Stop();
		place = null;
		list.LayoutUpdated -= OnLayoutUpdated;
	}

	void OnLayoutUpdated(object? sender, EventArgs e)
	{
		if (place is not { } offset) return;
		if (findViewer() is not { } viewer) return;
		var isSame = given.Viewer == viewer && given.Height == viewer.ScrollableHeight;
		if (isSame && (given.Times == 5 || Math.Abs(viewer.VerticalOffset - Math.Min(offset, viewer.ScrollableHeight)) < 1)) return;
		given = (viewer, viewer.ScrollableHeight, isSame ? given.Times + 1 : 1);
		viewer.ScrollToVerticalOffset(offset);
	}
}
