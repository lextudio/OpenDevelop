using System;
using System.Collections.Generic;
using ICSharpCode.SharpDevelop.Widgets;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The shared toolbar's live-bindings toggle. The body runs in a child process: the full suite
/// creates WPF application/theme state on other threads, and <see cref="DesignerCanvas"/> touches
/// it. Each parent test keeps its name and asserts the child exit code.
/// </summary>
public sealed class DesignerCanvasLiveBindingsTests
{
	[Fact]
	public void The_toggle_is_absent_until_the_backend_opts_in()
		=> WpfTestChild.Run("-method", "*DesignerCanvasLiveBindingsChildTests.The_toggle_is_absent_until_the_backend_opts_in");

	[Fact]
	public void A_press_asks_the_backend_and_a_backend_change_does_not_echo_it()
		=> WpfTestChild.Run("-method", "*DesignerCanvasLiveBindingsChildTests.A_press_asks_the_backend_and_a_backend_change_does_not_echo_it");

	[Fact]
	public void Reflecting_a_change_made_elsewhere_does_not_ask_the_backend()
		=> WpfTestChild.Run("-method", "*DesignerCanvasLiveBindingsChildTests.Reflecting_a_change_made_elsewhere_does_not_ask_the_backend");
}

public sealed class DesignerCanvasLiveBindingsChildTests
{
	[UIFact]
	public void The_toggle_is_absent_until_the_backend_opts_in()
	{
		SkipUnlessChild();
		var canvas = new DesignerCanvas();

		Assert.DoesNotContain("Live Bindings", canvas.VisibleToolbarItems);
		Assert.False(canvas.RequestLiveBindings(true));

		canvas.ShowLiveBindings = true;

		Assert.Contains("Live Bindings", canvas.VisibleToolbarItems);
	}

	[UIFact]
	public void A_press_asks_the_backend_and_a_backend_change_does_not_echo_it()
	{
		SkipUnlessChild();
		var canvas = new DesignerCanvas { ShowLiveBindings = true };
		var requests = new List<bool>();
		canvas.LiveBindingsRequested += (_, on) => requests.Add(on);

		// The toggle starts off; pressing it asks the backend and shows the attempt.
		Assert.True(canvas.RequestLiveBindings(true));
		Assert.True(canvas.IsLiveBindings);
		Assert.Equal(new[] { true }, requests);

		// The renderer could not change mode and reports so: the button returns without asking again.
		canvas.SetLiveBindings(false);
		Assert.False(canvas.IsLiveBindings);
		Assert.Equal(new[] { true }, requests);

		// A real press the other way asks again.
		Assert.True(canvas.RequestLiveBindings(true));
		Assert.Equal(new[] { true, true }, requests);
	}

	[UIFact]
	public void Reflecting_a_change_made_elsewhere_does_not_ask_the_backend()
	{
		SkipUnlessChild();
		var canvas = new DesignerCanvas { ShowLiveBindings = true };
		var requests = new List<bool>();
		canvas.LiveBindingsRequested += (_, on) => requests.Add(on);

		// The default mode is on, and the view reflects it when it wires the toggle.
		canvas.SetLiveBindings(true);
		Assert.True(canvas.IsLiveBindings);

		// A DevFlow action turned it off.
		canvas.SetLiveBindings(false);
		Assert.False(canvas.IsLiveBindings);
		Assert.Empty(requests);
	}

	static void SkipUnlessChild()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by DesignerCanvasLiveBindingsTests in a fresh process.");
	}
}
