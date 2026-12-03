using System;
using System.Collections.Generic;
using ICSharpCode.SharpDevelop.Widgets;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The shared toolbar's native-live toggle. The body runs in a child process: the full suite
/// creates WPF application/theme state on other threads, and <see cref="DesignerCanvas"/> touches
/// it. Each parent test keeps its name and asserts the child exit code.
/// </summary>
public sealed class DesignerCanvasNativeLiveTests
{
	[Fact]
	public void The_toggle_is_absent_until_the_backend_opts_in()
		=> WpfTestChild.Run("-method", "*DesignerCanvasNativeLiveChildTests.The_toggle_is_absent_until_the_backend_opts_in");

	[Fact]
	public void A_press_asks_the_backend_and_a_backend_change_does_not_echo_it()
		=> WpfTestChild.Run("-method", "*DesignerCanvasNativeLiveChildTests.A_press_asks_the_backend_and_a_backend_change_does_not_echo_it");

	[Fact]
	public void Reflecting_a_change_made_elsewhere_does_not_ask_the_backend()
		=> WpfTestChild.Run("-method", "*DesignerCanvasNativeLiveChildTests.Reflecting_a_change_made_elsewhere_does_not_ask_the_backend");
}

public sealed class DesignerCanvasNativeLiveChildTests
{
	[UIFact]
	public void The_toggle_is_absent_until_the_backend_opts_in()
	{
		SkipUnlessChild();
		var canvas = new DesignerCanvas();

		Assert.DoesNotContain("Native Live", canvas.VisibleToolbarItems);
		Assert.False(canvas.RequestNativeLive(true));

		canvas.ShowNativeLive = true;

		Assert.Contains("Native Live", canvas.VisibleToolbarItems);
	}

	[UIFact]
	public void A_press_asks_the_backend_and_a_backend_change_does_not_echo_it()
	{
		SkipUnlessChild();
		var canvas = new DesignerCanvas { ShowNativeLive = true };
		var requests = new List<bool>();
		canvas.NativeLiveRequested += (_, on) => requests.Add(on);

		// The user presses the toggle: the backend is asked, and the button shows the attempt.
		Assert.True(canvas.RequestNativeLive(true));
		Assert.True(canvas.IsNativeLive);
		Assert.Equal(new[] { true }, requests);

		// The backend could not start the mode and reports so: the button unchecks without asking again.
		canvas.SetNativeLive(false);
		Assert.False(canvas.IsNativeLive);
		Assert.Equal(new[] { true }, requests);

		// Pressing again asks again.
		Assert.True(canvas.RequestNativeLive(true));
		Assert.Equal(new[] { true, true }, requests);
	}

	[UIFact]
	public void Reflecting_a_change_made_elsewhere_does_not_ask_the_backend()
	{
		SkipUnlessChild();
		var canvas = new DesignerCanvas { ShowNativeLive = true };
		var requests = new List<bool>();
		canvas.NativeLiveRequested += (_, on) => requests.Add(on);

		// A DevFlow action or the backend itself entered native mode.
		canvas.SetNativeLive(true);

		Assert.True(canvas.IsNativeLive);
		Assert.Empty(requests);

		canvas.SetNativeLive(false);
		Assert.False(canvas.IsNativeLive);
		Assert.Empty(requests);
	}

	static void SkipUnlessChild()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by DesignerCanvasNativeLiveTests in a fresh process.");
	}
}
