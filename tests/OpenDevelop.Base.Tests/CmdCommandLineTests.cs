using OpenDevelop.Terminal;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class CmdCommandLineTests
{
	[Theory]
	[InlineData("/d|/c|npm run start", "/d /s /c \"npm run start\"")]
	[InlineData("/c|\"C:\\Program Files\\x.cmd\" a", "/s /c \"\"C:\\Program Files\\x.cmd\" a\"")]
	[InlineData("/c|C:\\Program Files\\npm.cmd|run|my script", "/s /c \"\"C:\\Program Files\\npm.cmd\" run \"my script\"\"")]
	[InlineData("/k", "/s /k")]
	public void ACommandStandsInOnePairOfQuotes(string arguments, string expected)
	{
		var list = arguments.Split('|');
		Assert.True(CmdCommandLine.Applies(@"C:\Windows\System32\cmd.exe", list));
		Assert.Equal(expected, string.Join(" ", CmdCommandLine.Write(list)));
	}

	[Fact]
	public void OtherProgramsAndAPlainPromptKeepTheirArguments()
	{
		Assert.False(CmdCommandLine.Applies("pwsh.exe", ["/c", "x"]));
		Assert.False(CmdCommandLine.Applies("cmd.exe", ["/d"]));
		Assert.False(CmdCommandLine.Applies("cmd.exe", null));
	}
}
