using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class NuGetPackageTests : IDisposable
{
	readonly string root = Directory.CreateTempSubdirectory("NuGetPackage-").FullName;

	public void Dispose()
	{
		foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
			File.SetAttributes(file, FileAttributes.Normal);
		Directory.Delete(root, recursive: true);
	}

	string Package(params string[] entries)
	{
		string file = Path.Combine(root, Guid.NewGuid().ToString("N") + ".nupkg");
		using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
		foreach (string name in entries) {
			using var stream = zip.CreateEntry(name).Open();
			stream.Write(Encoding.UTF8.GetBytes("content of " + name));
		}
		return file;
	}

	[Fact]
	public void ThePackagesOwnLibraryForTheNewestDotNet_IsFirst()
	{
		string file = Package("My.Library.nuspec", "ref/net9.0/My.Library.dll", "lib/net48/My.Library.dll", "lib/net472/My.Library.dll", "lib/netstandard2.0/My.Library.dll",
			"lib/net8.0/Another.dll", "lib/net8.0/My.Library.dll", "lib/net10.0-windows7.0/My.Library.dll", "lib/netcoreapp3.1/My.Library.dll", "tools/tool.exe",
			"runtimes/win/lib/net8.0/My.Library.dll", "lib/net8.0/de/My.Library.resources.dll", "lib/net8.0/My.Library.xml", "readme.md");
		Assert.Equal(["lib/net10.0-windows7.0/My.Library.dll", "lib/net8.0/My.Library.dll", "lib/net8.0/Another.dll", "lib/netcoreapp3.1/My.Library.dll", "lib/netstandard2.0/My.Library.dll",
			"lib/net48/My.Library.dll", "lib/net472/My.Library.dll", "runtimes/win/lib/net8.0/My.Library.dll", "tools/tool.exe", "ref/net9.0/My.Library.dll"],
			NuGetPackage.FindAssemblies(file).Select(item => item.Path));
	}

	[Fact]
	public void TheNeighboursAreUnpackedToo_AndNothingElse()
	{
		string file = Package("My.A.nuspec", "lib/net8.0/other.nuspec", "lib/net8.0/A.dll", "lib/net8.0/A.xml", "lib/net8.0/B.dll", "lib/net8.0/run.ps1", "lib/net48/A.dll", "tools/install.ps1");
		string target = Path.Combine(root, "out");
		var unpacked = NuGetPackage.Unpack(file, [new PackageAssembly("lib/net8.0/A.dll")], target, TestContext.Current.CancellationToken);
		Assert.Equal([Path.Combine(target, "lib", "net8.0", "A.dll")], unpacked);
		Assert.Equal("content of lib/net8.0/A.dll", File.ReadAllText(unpacked[0]));
		Assert.Equal(["A.dll", "A.xml", "B.dll", "My.A.nuspec"], Directory.GetFiles(target, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
	}

	[Theory]
	[InlineData("lib/../../../outside.dll")]
	[InlineData("lib/%2e%2e/%2e%2e/outside.dll")]
	[InlineData("/outside.dll")]
	[InlineData("lib\\..\\outside.dll")]
	[InlineData("C:/outside.dll")]
	[InlineData("lib/net8.0/NUL.dll")]
	public void ANameThatLeadsElsewhere_IsNotTaken(string name)
	{
		string file = Package(name, "lib/net8.0/A.dll");
		Assert.Equal(["lib/net8.0/A.dll"], NuGetPackage.FindAssemblies(file).Select(item => item.Path));
		Assert.Empty(NuGetPackage.Unpack(file, [new PackageAssembly(name)], Path.Combine(root, "out"), TestContext.Current.CancellationToken));
		Assert.Empty(Directory.GetFiles(root, "*outside*", SearchOption.AllDirectories));
	}

	[Fact]
	public void AnEscapedName_IsReadAsNuGetReadsIt()
		=> Assert.Equal(["lib/portable-net45+win8/A.dll"], NuGetPackage.FindAssemblies(Package("lib/portable-net45%2Bwin8/A.dll")).Select(item => item.Path));

	[Fact]
	public void WhatIsLargerThanAllowed_IsNotWrittenToTheEnd()
	{
		using var target = new MemoryStream();
		Assert.Throws<InvalidDataException>(() => NuGetPackage.Copy(new MemoryStream(new byte[300_000]), target, 100_000, "A.dll", TestContext.Current.CancellationToken));
		Assert.True(target.Length <= 100_000);
	}

	[Fact]
	public void TheFolderDependsOnTheContent_NotOnThePlace()
	{
		string one = Package("lib/net8.0/A.dll"), other = Package("lib/net8.0/B.dll"), copy = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "copy")).FullName, Path.GetFileName(one));
		File.Copy(one, copy);
		Assert.Equal(NuGetPackage.FolderNameFor(one), NuGetPackage.FolderNameFor(copy));
		Assert.NotEqual(NuGetPackage.FolderNameFor(one)[^16..], NuGetPackage.FolderNameFor(other)[^16..]);
	}

	[Fact]
	public async Task AnAssemblyOfAPackage_NamesItAndKeepsItInTheCache()
	{
		string sample = typeof(NuGetPackage).Assembly.Location, file = Path.Combine(root, "my.nupkg");
		using (var zip = ZipFile.Open(file, ZipArchiveMode.Create)) {
			zip.CreateEntryFromFile(sample, "lib/net11.0/A.dll");
			using var writer = new StreamWriter(zip.CreateEntry("My.nuspec").Open());
			writer.Write("<package><metadata><id>My.Package</id><version>1.2.3-beta</version></metadata></package>");
		}
		var cache = new DecompiledCache(Path.Combine(root, "cache"));
		var (folder, use) = cache.UseFolder(NuGetPackage.FolderNameFor(file), file);
		string assemblyFile = Assert.Single(NuGetPackage.Unpack(file, NuGetPackage.FindAssemblies(file), folder, TestContext.Current.CancellationToken));
		string decompiled;
		Task released;
		using (var assembly = new DecompiledAssembly(assemblyFile, cache)) {
			use.Dispose();
			string source = await assembly.EnsureFileAsync(assembly.Files[0], TestContext.Current.CancellationToken);
			Assert.Equal("// Package: My.Package 1.2.3-beta, lib/net11.0/A.dll", File.ReadLines(source).ElementAt(1));
			Assert.Equal(assemblyFile, cache.FindOrigin(source)!.AssemblyFile);
			Assert.Null(cache.FindOrigin(assemblyFile));
			cache.Trim(0);
			Assert.True(File.Exists(assemblyFile));
			decompiled = assembly.Folder;
			assembly.Dispose();
			released = assembly.Released;
		}
		await released;
		cache.Trim(0);
		Assert.False(Directory.Exists(folder) || Directory.Exists(decompiled));
	}

	[Fact]
	public void AFileThatIsNoPackage_IsRefused()
	{
		string file = Path.Combine(root, "text.nupkg");
		File.WriteAllText(file, "not a zip file");
		Assert.Throws<InvalidDataException>(() => NuGetPackage.FindAssemblies(file));
	}
}
