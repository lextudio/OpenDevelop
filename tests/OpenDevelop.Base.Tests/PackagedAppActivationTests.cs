using Debugger.AddIn.PackagedApp;
using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// For a packaged app under the debugger, Windows creates the process suspended and runs the debugger command line with
/// "-p pid -tid tid" appended (observed on Rebound.Shell). The IDE reads that line from a file written by a batch helper.
/// </summary>
public sealed class PackagedAppActivationTests
{
	[Theory]
	[InlineData("-p 14816 -tid 14320 \r\n", 14816, 14320)]
	[InlineData("-p 1 -tid 2", 1, 2)]
	[InlineData("-P 7   -TID 9", 7, 9)]
	public void TheProcessAndThreadAreReadFromTheAppendedArguments(string text, int pid, int tid) =>
		Assert.Equal((pid, tid), PackagedAppActivation.ParseDebuggerArguments(text));

	[Theory]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData(null)]
	[InlineData("-p abc -tid 3")]
	[InlineData("-tid 3 -p 4")]
	public void Anything_ElseIsNotAnAnswer(string text) => Assert.Null(PackagedAppActivation.ParseDebuggerArguments(text));

	[Fact]
	public void TheHelperScriptWritesItsArgumentsAtomically()
	{
		string script = PackagedAppActivation.BuildHelperScript(@"C:\t\arguments.txt");
		Assert.Contains("echo %* > \"C:\\t\\arguments.txt.tmp\"", script);
		// The reader polls for the final name: it must appear only when the content is complete.
		Assert.Contains("move /y \"C:\\t\\arguments.txt.tmp\" \"C:\\t\\arguments.txt\"", script);
	}

	[Theory]
	[InlineData("Rebound.Shell_rcz2tbwv5qzb8!App", "Rebound.Shell_rcz2tbwv5qzb8")]
	[InlineData("A_b!C!D", "A_b")]
	[InlineData("NoBang", null)]
	[InlineData("!App", null)]
	[InlineData(null, null)]
	public void TheFamilyNameIsTheAppUserModelIdBeforeTheBang(string aumid, string expected) =>
		Assert.Equal(expected, PackagedAppActivation.GetPackageFamilyName(aumid));

	[Fact]
	public void UnderTheDebugger_WinappOnlyBuildsAndRegisters()
	{
		var launch = WinAppCli.BuildRunArguments(@"C:\p\A.csproj", "Debug", "x64");
		var register = WinAppCli.BuildRunArguments(@"C:\p\A.csproj", "Debug", "x64", launch: false);

		Assert.Contains("--detach", launch);
		Assert.DoesNotContain("--no-launch", launch);
		Assert.Contains("--no-launch", register);
		Assert.DoesNotContain("--detach", register);
		Assert.Contains("--json", register);
	}
}
