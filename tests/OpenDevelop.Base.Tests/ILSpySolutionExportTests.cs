using ICSharpCode.ILSpy;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Each project of an exported solution is named after its assembly, and that name can come from a package somebody opened to look
/// at. doc/technotes/ilspy-upstream-tracking.md.
/// </summary>
public sealed class ILSpySolutionExportTests : IDisposable
{
	readonly string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "od-ilspy-export-" + Guid.NewGuid().ToString("N"))).FullName;

	public void Dispose() => Directory.Delete(directory, true);

	[Theory]
	[InlineData("..")]
	[InlineData("../outside")]
	[InlineData("..\\outside")]
	[InlineData("/outside")]
	public void AProjectOfASolution_StaysBelowTheSolution(string assemblyName)
	{
		var solutionDirectory = Path.Combine(directory, "solution");

		var projectFile = Path.GetFullPath(SolutionWriter.GetProjectFileName(solutionDirectory, assemblyName, ".csproj"));

		var projectDirectory = Path.GetDirectoryName(projectFile)!;
		Assert.Equal(solutionDirectory, Path.GetDirectoryName(projectDirectory));
		Assert.EndsWith(".csproj", projectFile, StringComparison.Ordinal);
	}

	[Fact]
	public void AProjectOfASolution_KeepsTheNameOfItsAssembly()
	{
		Assert.Equal(Path.Combine(directory, "My.Library", "My.Library.csproj"),
			SolutionWriter.GetProjectFileName(directory, "My.Library", ".csproj"));
	}
}
