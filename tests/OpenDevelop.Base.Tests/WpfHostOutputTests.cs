using ICSharpCode.WpfDesign.AddIn.OutOfProcess;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The Output pad filled with lines about how the WPF design host draws.</summary>
public sealed class WpfHostOutputTests
{
	[Theory]
	[InlineData("WpfDesign.SurfaceHost: GPU composition starting (640x480); if this is the last line of the host, composition is blocking.", false)]
	[InlineData("WpfDesign.SurfaceHost: ready on 50123", false)]
	[InlineData("WpfDesign.SurfaceHost: fatal host error: System.Exception: x", true)]
	[InlineData("design-host: could not load project assembly '/p/A.dll': x", true)]
	[InlineData("written by a control of the user", true)]
	public void Only_what_is_about_the_users_project_is_shown(string line, bool shown)
		=> Assert.Equal(shown, new WpfHostOutput().IsForUser(line));

	[Fact]
	public void A_stack_trace_goes_where_its_first_line_went()
	{
		var output = new WpfHostOutput();
		Assert.False(output.IsForUser("WpfDesign.SurfaceHost: native WPF render failed: System.Exception: x"));
		Assert.False(output.IsForUser("   at A.B()"));
		Assert.False(output.IsForUser("--- End of stack trace from previous location ---"));
		Assert.True(output.IsForUser("design-host: the document does not open: System.Exception: x"));
		Assert.True(output.IsForUser("   at A.B()"));
	}
}
