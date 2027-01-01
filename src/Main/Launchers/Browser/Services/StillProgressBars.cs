using System.Windows;
using System.Windows.Controls;

namespace OpenDevelop.Launchers.Browser;

/// <summary>
/// Keeps a progress bar without a value still. Its endless animation stops the page's one thread from getting on with what a call
/// waits for, so that the search for a NuGet package never ended.
/// </summary>
static class StillProgressBars
{
	// Not Loaded: a class handler of that event runs only for an element that has handlers of its own.
	public static void Connect() => EventManager.RegisterClassHandler(typeof(ProgressBar), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, e) => {
		var bar = (ProgressBar)sender;
		if (bar.Template == null || System.Windows.Media.VisualTreeHelper.GetChildrenCount(bar) == 0
			|| System.Windows.Media.VisualTreeHelper.GetChild(bar, 0) is not FrameworkElement root || VisualStateManager.GetCustomVisualStateManager(root) is NoAnimation)
			return;
		VisualStateManager.SetCustomVisualStateManager(root, new NoAnimation());
		VisualStateManager.GoToState(bar, "Determinate", false); // Ends an animation that runs already.
		if (bar.Template.FindName("Animation", bar) is UIElement block) // The IDE's theme: a block that shows in the middle.
			block.RenderTransformOrigin = new Point(0.5, 0.5);
	}));

	sealed class NoAnimation : VisualStateManager
	{
		// A manager of its own is also asked for states that the template does not have, and the base class takes none of those.
		protected override bool GoToStateCore(FrameworkElement control, FrameworkElement stateGroupsRoot, string stateName, VisualStateGroup group, VisualState state, bool useTransitions)
			=> state != null && stateName != "Indeterminate" && base.GoToStateCore(control, stateGroupsRoot, stateName, group, state, useTransitions);
	}
}
