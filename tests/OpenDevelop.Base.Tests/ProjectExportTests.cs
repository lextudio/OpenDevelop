using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Decompiler;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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

	/// <summary>A library for another framework, which uses an assembly of the .NET that runs this test.</summary>
	internal static void WriteLibrary(string file, string framework)
	{
		var library = new PersistedAssemblyBuilder(new AssemblyName("Library"), typeof(object).Assembly,
			[new CustomAttributeBuilder(typeof(TargetFrameworkAttribute).GetConstructor([typeof(string)])!, [framework])]);
		var type = library.DefineDynamicModule("Library").DefineType("Library.Holder", TypeAttributes.Public);
		type.DefineField("Client", typeof(System.Net.Http.Json.JsonContent), FieldAttributes.Public);
		type.CreateType();
		library.Save(file);
	}

	[Theory]
	[InlineData(".NETStandard,Version=v2.0", "netstandard2.0", false)]
	[InlineData(".NETStandard,Version=v2.0", "netstandard2.0", true)]
	[InlineData(".NETFramework,Version=v4.7.2", "net472", true)]
	public async Task ALibraryForAnotherFramework_ReferencesPackages(string framework, string folder, bool isInPackage)
	{
		string package = Path.Combine(directory, "package"), file = Path.Combine(Directory.CreateDirectory(Path.Combine(package, "lib", folder)).FullName, "Library.dll");
		WriteLibrary(file, framework);
		if (isInPackage) {
			File.WriteAllText(Path.Combine(package, "Library.nuspec"), "<package><metadata><id>Library</id><version>1.0.0</version><dependencies><dependency id='System.Net.Http.Json' version='8.0.1' /></dependencies></metadata></package>");
			File.WriteAllText(Path.Combine(package, "Library.1.0.0.nupkg.sha512"), "");
		}
		var result = await ProjectExport.SaveAsync(file, Path.Combine(directory, "saved"), new DecompilerSettings { ThrowOnAssemblyResolveErrors = false }, ["Decompiled from here"], null, TestContext.Current.CancellationToken);
		var project = System.Xml.Linq.XDocument.Load(result.ProjectFile);
		Assert.Contains("Decompiled from here", Assert.IsType<System.Xml.Linq.XComment>(project.FirstNode).Value);
		Assert.Equal(folder, project.Descendants("TargetFramework").Single().Value);
		string version = isInPackage ? "8.0.1" : typeof(System.Net.Http.Json.JsonContent).Assembly.GetName().Version!.ToString(3);
		Assert.Equal(version, (string?)project.Descendants("PackageReference").Single(e => (string?)e.Attribute("Include") == "System.Net.Http.Json").Attribute("Version"));
		Assert.DoesNotContain(project.Descendants("Reference"), e => (string?)e.Attribute("Include") == "System.Net.Http.Json");
		Assert.DoesNotContain(project.Descendants("HintPath"), e => e.Value.Contains("Microsoft.NETCore.App"));
	}

	[Fact]
	public async Task ANetStandardLibrary_GetsNoCodeThatItsFrameworkCannotCompile()
	{
		string packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } set ? set
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
		string standard = Path.Combine(packages, "netstandard.library", "2.0.3", "build", "netstandard2.0", "ref", "netstandard.dll");
		Assert.SkipUnless(File.Exists(standard), "NETStandard.Library 2.0.3 is not in the package folder.");
		var compilation = CSharpCompilation.Create("Library",
			[CSharpSyntaxTree.ParseText("[assembly: System.Runtime.Versioning.TargetFramework(\".NETStandard,Version=v2.0\")]\n#nullable enable\npublic class Holder { public static void Last(string?[] a) { a[a.Length - 1] = a[0]; } }",
				CSharpParseOptions.Default.WithFeatures([new KeyValuePair<string, string>("nullablePublicOnly", "true")]), cancellationToken: TestContext.Current.CancellationToken)],
			[MetadataReference.CreateFromFile(standard)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
		string file = Path.Combine(directory, "Library.dll");
		Assert.True(compilation.Emit(file, cancellationToken: TestContext.Current.CancellationToken).Success);

		var result = await ProjectExport.SaveAsync(file, Path.Combine(directory, "saved"), new DecompilerSettings { ThrowOnAssemblyResolveErrors = false }, ["Decompiled from here"], null, TestContext.Current.CancellationToken);
		string code = string.Concat(Directory.EnumerateFiles(Path.GetDirectoryName(result.ProjectFile)!, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
		Assert.DoesNotContain("[^1]", code);
		Assert.DoesNotContain("module: NullablePublicOnly", code);
		// What was written compiles again.
		var again = CSharpCompilation.Create("Again",
			Directory.EnumerateFiles(Path.GetDirectoryName(result.ProjectFile)!, "*.cs", SearchOption.AllDirectories).Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), cancellationToken: TestContext.Current.CancellationToken)),
			[MetadataReference.CreateFromFile(standard)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
		Assert.Empty(again.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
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
