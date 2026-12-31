using System.Windows;
using ICSharpCode.SharpDevelop.Gui;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// FormLocationHelper.Validate must hand back bounds that lie inside the work area. A window
/// that only overhangs it used to be returned unchanged, and macOS then reshaped the native window (menu bar, Dock) so
/// that the position and size WPF reported no longer matched the screen. The work area is passed in explicitly:
/// SystemParameters.WorkArea would initialise GLFW, which blocks off the main thread on macOS.
/// </summary>
public sealed class FormLocationHelperTests
{
	// The hosted macOS runner: a 1024x768 screen whose menu bar (25) and Dock (62) leave 1024x681.
	static readonly Rect WorkArea = new(0, 25, 1024, 681);

	static void AssertInside(Rect bounds)
	{
		Assert.True(bounds.Left >= WorkArea.Left && bounds.Top >= WorkArea.Top
			&& bounds.Right <= WorkArea.Right && bounds.Bottom <= WorkArea.Bottom,
			$"{bounds} is not inside the work area {WorkArea}");
	}

	[Fact]
	public void Validate_FitsTheWorkbenchOfTheHostedMacOSRunnerToItsWorkArea()
	{
		// What the workbench asks for: 1024x768 at (10,10).
		var result = FormLocationHelper.Validate(new Rect(10, 10, 1024, 768), WorkArea);
		Assert.Equal(WorkArea, result);
	}

	[Fact]
	public void Validate_SlidesAnOverhangingWindowInsideWithoutResizingIt()
	{
		var result = FormLocationHelper.Validate(new Rect(900, 600, 400, 300), WorkArea);
		AssertInside(result);
		Assert.Equal(400, result.Width);
		Assert.Equal(300, result.Height);
		Assert.Equal(new Rect(624, 406, 400, 300), result);
	}

	[Fact]
	public void Validate_LeavesAWindowThatAlreadyFitsAlone()
	{
		var bounds = new Rect(100, 120, 500, 400);
		Assert.Equal(bounds, FormLocationHelper.Validate(bounds, WorkArea));
	}

	[Fact]
	public void Validate_MovesAWindowAboveTheWorkAreaBelowTheMenuBar()
	{
		var result = FormLocationHelper.Validate(new Rect(50, 0, 300, 200), WorkArea);
		Assert.Equal(new Rect(50, 25, 300, 200), result);
	}

	[Fact]
	public void Validate_CentersAWindowThatIsOffTheScreenEntirely()
	{
		var result = FormLocationHelper.Validate(new Rect(5000, 5000, 200, 100), WorkArea);
		AssertInside(result);
		Assert.Equal(new Rect(412, 315.5, 200, 100), result);
	}

	// A second screen at each side of the primary one, with other sizes, so that there are gaps between them.
	static readonly Rect Right = new(1920, 200, 1280, 700), Left = new(-2560, -300, 2560, 1400), Above = new(300, -1080, 1400, 1050), Primary = new(0, 0, 1920, 1040);

	static Rect OnAll(Rect bounds) => FormLocationHelper.Validate(bounds, new[] { Primary, Right, Left, Above });

	[Theory]
	[InlineData(2000, 300, 400, 300)]
	[InlineData(-2500, -250, 1200, 900)]
	[InlineData(400, -900, 800, 600)]
	[InlineData(100, 100, 800, 600)]
	public void Validate_LeavesAWindowOnAnyScreenAlone(double left, double top, double width, double height)
	{
		var bounds = new Rect(left, top, width, height);
		Assert.Equal(bounds, OnAll(bounds));
	}

	[Fact]
	public void Validate_LeavesAWindowOverTwoScreensThatShowAllOfIt()
	{
		var bounds = new Rect(1700, 300, 500, 400);
		Assert.Equal(bounds, OnAll(bounds));
		// Without the second screen it comes inside the first.
		Assert.Equal(new Rect(1420, 300, 500, 400), FormLocationHelper.Validate(bounds, Primary));
	}

	[Fact]
	public void Validate_KeepsAWindowOnTheScreenWithItsTitleBar()
	{
		// Its lower part is larger and on the primary screen.
		Assert.Equal(new Rect(500, -430, 600, 400), OnAll(new Rect(500, -100, 600, 400)));
		// In the gap above the right screen, where only its lower part shows.
		Assert.Equal(new Rect(2200, 200, 600, 400), OnAll(new Rect(2200, 100, 600, 400)));
		// Larger than its screen.
		Assert.Equal(Right, OnAll(new Rect(1950, 250, 3000, 2000)));
	}

	[Fact]
	public void Validate_CentersAWindowOfAScreenThatIsGoneOnThePrimaryOne()
	{
		var screens = new[] { Primary, Right };
		Assert.Equal(new Rect(760, 370, 400, 300), FormLocationHelper.Validate(new Rect(-2000, 100, 400, 300), screens));
		// In the gap between the screens.
		Assert.Equal(new Rect(760, 370, 400, 300), FormLocationHelper.Validate(new Rect(2000, 950, 400, 300), screens));
		// Larger than the primary screen: its title bar would be above it.
		Assert.Equal(Primary, FormLocationHelper.Validate(new Rect(-2560, -300, 2560, 1400), new[] { Primary }));
	}
}
