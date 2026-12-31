using System.Linq;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The Error List shows each diagnostic of a build once, although <c>dotnet build</c> prints it again in its summary.</summary>
public class BuildOutputDiagnosticsTests
{
	[Fact]
	public void Diagnostic_RepeatedInTheSummaryOrForAnotherTargetFramework_IsReadOnce()
	{
		const string error = "/src/Program.cs(1,19): error CS0103: The name 'greeting' does not exist in the current context";
		const string warning = "/src/Program.cs(2,5): warning CS0168: The variable 'x' is declared but never used [/src/App.csproj]";
		var diagnostics = BuildOutputDiagnostics.Read(new[] {
			"  Determining projects to restore...",
			error + " [/src/App.csproj::TargetFramework=net10.0]",
			error + " [/src/App.csproj::TargetFramework=net11.0]",
			warning,
			"Build FAILED.",
			"",
			warning,
			"  " + error + " [/src/App.csproj::TargetFramework=net10.0]",
			"    1 Error(s)"
		});

		Assert.Equal(new[] { "CS0103", "CS0168" }, diagnostics.Select(d => d.ErrorCode));
		Assert.Equal(new[] { false, true }, diagnostics.Select(d => d.IsWarning));
		Assert.Equal("The name 'greeting' does not exist in the current context", diagnostics[0].ErrorText);
	}

	[Theory]
	[InlineData("/src/App.csproj : error NU1101: Unable to find package X. No packages exist with this id in source(s): nuget.org", "/src/App.csproj", -1, "NU1101", "Unable to find package X. No packages exist with this id in source(s): nuget.org")]
	[InlineData(@"C:\a b\App.csproj : error NU1101: Unable to find package X [C:\a b\All.slnx]", @"C:\a b\App.csproj", -1, "NU1101", "Unable to find package X")]
	[InlineData("CSC : error CS5001: Program does not contain a static 'Main' method [/src/App.csproj]", "/src/App.csproj", -1, "CS5001", "Program does not contain a static 'Main' method")]
	[InlineData("/src/App.csproj(12,5): error : Wrong version", "/src/App.csproj", 12, "", "Wrong version")]
	[InlineData("/src/a.proto(7): error PB1: Unknown type [/src/App.csproj]", "/src/a.proto", 7, "PB1", "Unknown type")]
	public void ADiagnosticWithoutPositionOrCode_IsRead(string line, string file, int lineNumber, string code, string text)
	{
		var error = Assert.Single(BuildOutputDiagnostics.Read([line, "    1 Error(s)", "Failed to restore /src/App.csproj (in 432 ms)."]));
		Assert.Equal((file, lineNumber, code, text, false), (error.FileName, error.Line, error.ErrorCode, error.ErrorText, error.IsWarning));
	}

	[Fact]
	public void TheStackTraceOfAnInvalidResx_IsNoFurtherError()
	{
		// The output of the .NET SDK 11.
		string[] output = [
			"/src/Bad.resx : error MSB3103: Invalid Resx file. System.Xml.XmlException: Root element is missing. [/src/App.csproj]",
			"/src/Bad.resx : error MSB3103:    at System.Xml.XmlTextReaderImpl.Throw(Exception e) [/src/App.csproj]",
			"/src/Bad.resx : error MSB3103:    at Microsoft.Build.Tasks.ResourceHandling.MSBuildResXReader.ReadResources(Stream s, String filename) [/src/App.csproj]"];

		var error = Assert.Single(BuildOutputDiagnostics.Read([.. output, "Build FAILED.", "", .. output, "    1 Error(s)"]));

		Assert.Equal(("/src/Bad.resx", "MSB3103", "Invalid Resx file. System.Xml.XmlException: Root element is missing."), (error.FileName, error.ErrorCode, error.ErrorText));
	}

	[Theory] // the output of the .NET SDK 11
	[InlineData("The 'value' start tag on line 8 position 6 does not match the end tag of 'valu'. Line 8, position 17.", 8, 17)]
	[InlineData("'B' is an unexpected token. The expected token is '\"' or '''. Line 7, position 14.", 7, 14)]
	[InlineData("Root element is missing.", -1, -1)]
	public void AnInvalidResx_HasThePositionInItsMessage(string message, int line, int column)
	{
		var error = Assert.Single(BuildOutputDiagnostics.Read(["/src/Bad.resx : error MSB3103: Invalid Resx file. System.Xml.XmlException: " + message + " [/src/App.csproj]"]));
		Assert.Equal(("/src/Bad.resx", line, column), (error.FileName, error.Line, error.Column));
		Assert.EndsWith(message, error.ErrorText);
	}

	[Fact]
	public void DifferentDiagnostics_AtOnePosition_AreAllRead()
	{
		var diagnostics = BuildOutputDiagnostics.Read(new[] {
			"/src/A.cs(3,14): error CS0535: 'A' does not implement interface member 'I.First()' [/src/App.csproj]",
			"/src/A.cs(3,14): error CS0535: 'A' does not implement interface member 'I.Second()' [/src/App.csproj]"
		});

		Assert.Equal(2, diagnostics.Count);
	}
}
