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
