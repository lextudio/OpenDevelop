using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Decompiler;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Saving a decompiled assembly as a project. Its name can come from a package somebody opened only to look at it.</summary>
public sealed class ProjectExportTests : IDisposable
{
	static readonly string Sample = typeof(ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceProjectSnapshot).Assembly.Location;
	readonly string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "od-export-" + Guid.NewGuid().ToString("N"))).FullName;

	public void Dispose() => Directory.Delete(directory, true);

	Task<ProjectExport.Result> Save(CancellationToken? token = null, IProgress<DecompilationProgress>? progress = null)
		=> ProjectExport.SaveAsync(Sample, directory, new DecompilerSettings { ThrowOnAssemblyResolveErrors = false }, ["Decompiled from here", "With -- hyphens"], progress, token ?? TestContext.Current.CancellationToken);

	[Theory]
	[InlineData("..")]
	[InlineData("../outside")]
	[InlineData("..\\outside")]
	[InlineData("/outside")]
	public void TheProject_StaysBelowTheChosenFolder(string assemblyName)
	{
		string project = Path.GetFullPath(ProjectExport.ProjectFileFor(directory, assemblyName));
		Assert.Equal(directory, Path.GetDirectoryName(Path.GetDirectoryName(project)));
		Assert.EndsWith(".csproj", project, StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheProject_HasTheNameOfItsAssemblyAndItsCode()
	{
		var result = await Save();
		string name = Path.GetFileNameWithoutExtension(Sample);
		Assert.Equal(Path.Combine(directory, name, name + ".csproj"), result.ProjectFile);
		Assert.True(File.Exists(result.ProjectFile));
		Assert.Empty(result.Errors);
		Assert.All(Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories), file => Assert.Equal("// Decompiled from here", File.ReadLines(file).First()));
		var project = System.Xml.Linq.XDocument.Load(result.ProjectFile);
		Assert.Contains("Decompiled from here", Assert.IsType<System.Xml.Linq.XComment>(project.FirstNode).Value);
		Assert.Equal("Project", project.Root!.Name.LocalName);
		Assert.Contains(Directory.EnumerateFiles(directory, "LanguageServiceProjectSnapshot.cs", SearchOption.AllDirectories), file => File.ReadAllText(file).Contains("class LanguageServiceProjectSnapshot"));
	}

	[Fact]
	public async Task AFolderWithSomethingInIt_IsLeftAlone()
	{
		string folder = Path.GetDirectoryName(ProjectExport.ProjectFileFor(directory, Path.GetFileNameWithoutExtension(Sample)))!;
		Directory.CreateDirectory(folder);
		File.WriteAllText(Path.Combine(folder, "mine.txt"), "mine");
		await Assert.ThrowsAsync<FolderNotEmptyException>(() => Save());
		Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "mine.txt")));
		Assert.Single(Directory.EnumerateFileSystemEntries(folder));
	}

	[Fact]
	public async Task ALink_IsNotFollowed()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a privilege there.");
		string outside = Directory.CreateDirectory(Path.Combine(directory, "outside")).FullName;
		Directory.CreateSymbolicLink(Path.GetDirectoryName(ProjectExport.ProjectFileFor(directory, Path.GetFileNameWithoutExtension(Sample)))!, outside);
		await Assert.ThrowsAsync<IOException>(() => Save());
		Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
	}

	[Fact]
	public async Task ACanceledExport_LeavesNothingBehind()
	{
		using var cancel = new CancellationTokenSource();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Save(cancel.Token, new CancelAtFirst(cancel)));
		Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
	}

	sealed class CancelAtFirst(CancellationTokenSource source) : IProgress<DecompilationProgress>
	{
		public void Report(DecompilationProgress value) => source.Cancel();
	}
}
