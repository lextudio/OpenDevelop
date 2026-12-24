using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>Needs no running IDE: which process a hang report describes.</summary>
public sealed class HangReportTests
{
	const string Processes = """
		  PID  PPID     ELAPSED COMMAND
		  100     1       04:20 /usr/local/share/dotnet/dotnet run --project /src/SharpDevelop.csproj -f net11.0-windows --no-build -configdir:/tmp/a
		  101   100       04:15 /src/bin/OpenDevelop -configdir:/tmp/a
		  102   101       04:10 /src/bin/OpenDevelop -configdir:/tmp/b
		""";

	[Theory]
	[InlineData(100, 101)] // dotnet run only waits for the IDE
	[InlineData(101, 101)] // the IDE itself, also when it debugs another one
	[InlineData(999, 999)]
	public void Report_IsAboutTheIde_NotAboutDotnetRun(int started, int expected) => Assert.Equal(expected, HangReport.FindIde(Processes, started));

	[Fact]
	public void Report_FindsTheIde_InTheListOfWindows() => Assert.Equal(11, HangReport.FindIde(
		"""
		     10       1 09:15:00.123 dotnet.exe "C:\Program Files\dotnet\dotnet.exe" run --project C:\src\SharpDevelop.csproj -configdir:C:\a
		     11      10 09:15:02.456 OpenDevelop.exe "C:\src\bin\OpenDevelop.exe" -configdir:C:\a
		""", 10));
}
