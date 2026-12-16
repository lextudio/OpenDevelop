using System;
using System.IO;

using Debugger.AddIn.PackagedApp;
using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// winapp stages a packaged app's assemblies in an AppX folder without their PDBs, and the debugger runs the modules from
/// there. Rebound.Shell showed "Cannot find or open the PDB file." until its PDBs were put beside the assemblies.
/// </summary>
public sealed class LooseLayoutSymbolsTests : IDisposable
{
	readonly string _output = Path.Combine(Path.GetTempPath(), "od-looselayout-" + Guid.NewGuid().ToString("N"));
	string Layout => Path.Combine(_output, "AppX");

	public LooseLayoutSymbolsTests()
	{
		Directory.CreateDirectory(Layout);
	}

	public void Dispose()
	{
		try { Directory.Delete(_output, recursive: true); } catch { }
	}

	void Write(string path, string content = "x", DateTime? time = null)
	{
		File.WriteAllText(path, content);
		if (time is DateTime t)
			File.SetLastWriteTimeUtc(path, t);
	}

	[Fact]
	public void CopiesThePdbOfEveryStagedAssembly()
	{
		Write(Path.Combine(Layout, "Rebound.Shell.dll"));
		Write(Path.Combine(Layout, "Tool.exe"));
		Write(Path.Combine(_output, "Rebound.Shell.pdb"), "shell");
		Write(Path.Combine(_output, "Tool.pdb"), "tool");

		Assert.Equal(2, LooseLayoutSymbols.StagePdbs(_output, Layout));
		Assert.Equal("shell", File.ReadAllText(Path.Combine(Layout, "Rebound.Shell.pdb")));
		Assert.Equal("tool", File.ReadAllText(Path.Combine(Layout, "Tool.pdb")));
	}

	[Fact]
	public void SkipsAPdbWhoseAssemblyIsNotStaged()
	{
		Write(Path.Combine(_output, "Other.pdb"));

		Assert.Equal(0, LooseLayoutSymbols.StagePdbs(_output, Layout));
		Assert.False(File.Exists(Path.Combine(Layout, "Other.pdb")));
	}

	[Fact]
	public void KeepsAStagedPdbThatIsAsNewAsTheBuildOutput_AndReplacesAnOlderOne()
	{
		var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		var now = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
		Write(Path.Combine(Layout, "A.dll"));
		Write(Path.Combine(Layout, "B.dll"));
		Write(Path.Combine(_output, "A.pdb"), "new", now);
		Write(Path.Combine(_output, "B.pdb"), "new", now);
		Write(Path.Combine(Layout, "A.pdb"), "same-age", now);
		Write(Path.Combine(Layout, "B.pdb"), "stale", old);

		Assert.Equal(1, LooseLayoutSymbols.StagePdbs(_output, Layout));
		Assert.Equal("same-age", File.ReadAllText(Path.Combine(Layout, "A.pdb")));
		Assert.Equal("new", File.ReadAllText(Path.Combine(Layout, "B.pdb")));
	}

	[Fact]
	public void APdbThatIsInUse_IsSkippedNotFatal()
	{
		Write(Path.Combine(Layout, "A.dll"));
		Write(Path.Combine(_output, "A.pdb"), "new", new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc));
		Write(Path.Combine(Layout, "A.pdb"), "held", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

		using (new FileStream(Path.Combine(Layout, "A.pdb"), FileMode.Open, FileAccess.Read, FileShare.Read)) {
			Assert.Equal(0, LooseLayoutSymbols.StagePdbs(_output, Layout));
		}
	}

	[Theory]
	[InlineData(null, null)]
	[InlineData("", "")]
	[InlineData(@"C:\does\not\exist", @"C:\does\not\exist\AppX")]
	public void MissingFolders_CopyNothing(string? output, string? layout)
	{
		Assert.Equal(0, LooseLayoutSymbols.StagePdbs(output!, layout!));
	}

	[Fact]
	public void GetLayoutFolder_IsTheAppXFolderBesideTheBuildOutput()
	{
		Assert.Equal(Layout, LooseLayoutSymbols.GetLayoutFolder(_output));
		Assert.Null(LooseLayoutSymbols.GetLayoutFolder(Path.Combine(_output, "nothing")));
		Assert.Null(LooseLayoutSymbols.GetLayoutFolder(null!));
	}
}
