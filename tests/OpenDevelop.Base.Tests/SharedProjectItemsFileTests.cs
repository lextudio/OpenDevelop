using System;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class SharedProjectItemsFileTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("od-shproj-").FullName;

	public void Dispose() => Directory.Delete(folder, true);

	string Write(string name, string text)
	{
		string path = Path.Combine(folder, name);
		Directory.CreateDirectory(Path.GetDirectoryName(path));
		File.WriteAllText(path, text);
		return path;
	}

	string Items(string body) => Write("Shared.projitems",
		"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
		+ "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n"
		+ "  <PropertyGroup><Import_RootNamespace>Sample.Shared</Import_RootNamespace></PropertyGroup>\n"
		+ "  <ItemGroup>\n" + body + "  </ItemGroup>\n</Project>\n");

	const string Logo = "    <Content Include=\"$(MSBuildThisFileDirectory)Assets\\logo.png\">\n"
		+ "      <Link>Assets\\logo.png</Link>\n    </Content>\n";

	[Fact]
	public void LocatesTheItemsFileTheShprojImports()
	{
		// The CodeSharing imports exist only with Visual Studio and must not matter.
		string shproj = Write("App.shproj",
			"<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n"
			+ "  <Import Project=\"$(MSBuildExtensionsPath32)\\CodeSharing\\Microsoft.CodeSharing.Common.props\" />\n"
			+ "  <Import Project=\"Other.projitems\" Label=\"Shared\" />\n</Project>\n");

		Assert.Equal(Path.Combine(folder, "Other.projitems"), SharedProjectItemsFile.Locate(shproj));
	}

	[Fact]
	public void ListsFilesWithTheirMetadata()
	{
		using var file = new SharedProjectItemsFile(Items(Logo));

		var entry = Assert.Single(file.Entries);
		Assert.Equal("Content", entry.ItemType);
		Assert.Equal(Path.Combine(folder, "Assets", "logo.png"), entry.FullPath);
		Assert.Equal("Assets\\logo.png", entry.GetMetadata("Link"));
		Assert.Equal("Sample.Shared", file.RootNamespace);
	}

	[Fact]
	public void AddsRenamesRetypesAndRemovesFiles()
	{
		string path = Items(Logo);
		using (var file = new SharedProjectItemsFile(path)) {
			var added = file.Add("Compile", Path.Combine(folder, "Code.cs"));
			file.SetFullPath(added, Path.Combine(folder, "Renamed.cs"));
			file.SetItemType(added, "None");
			file.SetMetadata(added, "CopyToOutputDirectory", "Always");
			file.Remove(file.Entries.First(e => e.ItemType == "Content"));
			file.Save();
		}

		Assert.Contains("$(MSBuildThisFileDirectory)Renamed.cs", File.ReadAllText(path));
		using var reloaded = new SharedProjectItemsFile(path);
		var entry = Assert.Single(reloaded.Entries);
		Assert.Equal("None", entry.ItemType);
		Assert.Equal("Always", entry.GetMetadata("CopyToOutputDirectory"));
	}

	[Fact]
	public void DoesNotOverwriteAFileThatChangedAndCannotBeRead()
	{
		string path = Items(Logo);
		using var file = new SharedProjectItemsFile(path);
		File.WriteAllText(path, "<<<<<<< merge conflict");
		File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

		Assert.True(file.ChangedOnDisk);
		Assert.ThrowsAny<Exception>(file.Reload);
		Assert.False(file.ChangedOnDisk);
		Assert.Single(file.Entries);

		file.Add("Compile", Path.Combine(folder, "Code.cs"));
		Assert.Throws<IOException>(file.Save);
		Assert.Equal("<<<<<<< merge conflict", File.ReadAllText(path));
	}

	[Fact]
	public void RenamesAFileNamedInAList()
	{
		string path = Items("    <Compile Include=\"$(MSBuildThisFileDirectory)A.cs;$(MSBuildThisFileDirectory)B.cs\" />\n");
		using (var file = new SharedProjectItemsFile(path)) {
			file.SetFullPath(file.Entries.First(e => e.FullPath.EndsWith("A.cs", StringComparison.Ordinal)), Path.Combine(folder, "C.cs"));
			file.Save();
		}

		using var reloaded = new SharedProjectItemsFile(path);
		Assert.Equal(new[] { "B.cs", "C.cs" }, reloaded.Entries.Select(e => Path.GetFileName(e.FullPath)).Order());
	}

	[Fact]
	public void RemovingAWildcardFileExcludesItAndKeepsTheOthers()
	{
		Write("Code/A.cs", "");
		Write("Code/B.cs", "");
		string path = Items("    <Compile Include=\"$(MSBuildThisFileDirectory)Code\\*.cs\" />\n");
		using (var file = new SharedProjectItemsFile(path)) {
			Assert.Equal(2, file.Entries.Count);
			file.Remove(file.Entries.First(e => e.FullPath.EndsWith("A.cs", StringComparison.Ordinal)));
			file.Save();
		}

		using var reloaded = new SharedProjectItemsFile(path);
		Assert.Equal(Path.Combine(folder, "Code", "B.cs"), Assert.Single(reloaded.Entries).FullPath);
	}
}
