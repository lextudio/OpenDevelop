using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop.Gui.Pads;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class CallStackFramesTests
{
	static readonly DapStackFrameInfo user = new() { Id = 3, Name = "Main", FilePath = "Program.cs" };

	static DapStackFrameInfo External(int id, string file = "") => new() { Id = id, Name = "External" + id, IsExternalCode = true, FilePath = file };

	static int[] List(bool showExternal, int? current, params DapStackFrameInfo[] frames)
		=> CallStackItem.FramesToList(frames, showExternal, current).Select(f => f.Id).ToArray();

	[Fact]
	public void ABreakpointInDecompiledCodeIsListed_AlsoWhenACallerIsChosen()
	{
		Assert.Equal([1, 3], List(false, 1, External(1, "JsonConvert.cs"), External(2, "JsonConvert.cs"), user));
		Assert.Equal([1, 3], List(false, 3, External(1, "JsonConvert.cs"), External(2, "JsonConvert.cs"), user));
	}

	[Fact]
	public void FrameworkCodeWithoutSourceStaysHidden_UnlessItIsWhatThePadsShow()
	{
		Assert.Equal([3], List(false, 3, External(1), External(2), user));
		Assert.Equal([2, 3], List(false, 2, External(1), External(2), user));
		Assert.Equal([3], List(false, null, External(1), External(2), user));
	}

	[Fact]
	public void ShowExternalCodeListsAll() => Assert.Equal([1, 2, 3], List(true, 3, External(1), External(2), user));
}
