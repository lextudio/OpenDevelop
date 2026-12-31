using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using ICSharpCode.Decompiler.CSharp;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class FileHeaderTests : IDisposable
{
	readonly string root = Directory.CreateTempSubdirectory("FileHeader-").FullName;

	public void Dispose() => Directory.Delete(root, recursive: true);

	/// <summary>On Windows the temporary folder is in the home folder.</summary>
	internal static string Shown(string file) => FileHeader.WithoutHome(file, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

	[Fact]
	public void ItNamesTheAssemblyTheEngineAndOpenDevelop()
	{
		string file = Path.Combine(root, "A.dll");
		var lines = FileHeader.Lines(file, "A", new Version(1, 0, 0, 0), "1.2.3-beta");
		Assert.Equal("Decompiled from A, Version=1.0.0.0 (1.2.3-beta)", lines[0]);
		Assert.Equal("File: " + Shown(file), lines[1]);
		Assert.Equal("Decompiler engine: ICSharpCode.Decompiler " + typeof(CSharpDecompiler).Assembly.GetName().Version, lines[2]);
		Assert.Matches(@"^OpenDevelop: \d+\.\d+\.\d+", lines[3]);
		Assert.Equal("Decompiled from A, Version=1.0.0.0", FileHeader.Lines(file, "A", new Version(1, 0, 0, 0), "1.0.0.0")[0]);
	}

	[Fact]
	public void AnAssemblyInAPackage_IsNamedByThePackage()
	{
		string file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "lib", "net8.0")).FullName, "A.dll");
		File.WriteAllText(Path.Combine(root, "a.nuspec"), "<package xmlns='http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd'><metadata><id>My.A</id><version>1.2.3</version></metadata></package>");
		// A .nuspec alone can be the source of a package that is made here.
		Assert.Equal("File: " + Shown(file), FileHeader.Lines(file, "A", new Version(1, 0), "1.2.3")[1]);
		File.WriteAllText(Path.Combine(root, ".nupkg.metadata"), "{}");
		Assert.Equal("Package: My.A 1.2.3, lib/net8.0/A.dll", FileHeader.Lines(file, "A", new Version(1, 0), "1.2.3")[1]);
		File.WriteAllText(Path.Combine(root, "a.nuspec"), "not XML");
		Assert.Equal("File: " + Shown(file), FileHeader.Lines(file, "A", new Version(1, 0), "1.2.3")[1]);
	}

	[Theory]
	[InlineData("lib/net462", "A 1.2.3 (net462)")]
	[InlineData("lib/netstandard2.0", "A 1.2.3 (netstandard2.0)")]
	[InlineData("ref/net8.0", "A 1.2.3 (ref/net8.0)")]
	[InlineData("runtimes/win/lib/net8.0", "A 1.2.3 (runtimes/win/lib/net8.0)")]
	[InlineData("", "A 1.2.3")]
	public void TheProject_IsNamedByTheFolderInThePackage(string folder, string expected)
	{
		string file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, folder)).FullName, "A.dll");
		Assert.Equal("A 1.2.3", FileHeader.ProjectName(file, "A", "1.2.3"));
		File.WriteAllText(Path.Combine(root, "a.nuspec"), "<package><metadata><id>My.A</id><version>1.2.3</version></metadata></package>");
		File.WriteAllText(Path.Combine(root, ".nupkg.metadata"), "{}");
		Assert.Equal(expected, FileHeader.ProjectName(file, "A", "1.2.3"));
	}

	[Fact]
	public void TheHomeFolderIsNotNamed()
	{
		string home = Path.Combine(root, "somebody");
		Assert.Equal(Path.Combine("~", "code", "A.dll"), FileHeader.WithoutHome(Path.Combine(home, "code", "A.dll"), home));
		Assert.Equal(Path.Combine(root, "somebody.else", "A.dll"), FileHeader.WithoutHome(Path.Combine(root, "somebody.else", "A.dll"), home));
	}

	[Theory]
	[InlineData("\n")]
	[InlineData("\r")]
	[InlineData("\u0085")]
	[InlineData("\u2028")]
	[InlineData("\u2029")]
	[InlineData("\u202e")]
	public void AName_CannotEndTheComment(string lineBreak)
	{
		var lines = FileHeader.Lines(Path.Combine(root, "A.dll"), "A" + lineBreak + "class Evil { }", new Version(1, 0), "1" + lineBreak + "2");
		Assert.Equal(4, lines.Count);
		Assert.DoesNotContain(lineBreak, string.Concat(lines), StringComparison.Ordinal);
	}

	[Fact]
	public void TwoHyphens_DoNotEndTheCommentOfAProjectFile()
	{
		var comment = FileHeader.AsXml(["Decompiled from A--><Target />", "---"]);
		Assert.Single(new XDocument(comment, new XElement("Project")).Nodes().OfType<XComment>());
		Assert.Empty(XDocument.Parse(comment + "<Project />").Descendants("Target"));
	}
}
