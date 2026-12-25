using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.Decompiler;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The code of a .NET Standard library is written for .NET Standard, not for the .NET on this machine, so that it can be compiled again.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class StandardReferencesTests : IDisposable
{
	const string Code = """
		[assembly: System.Runtime.Versioning.TargetFramework(".NETStandard,Version=v2.0")]
		public static class Library
		{
			static int count;
			public static int Read() => System.Threading.Volatile.Read(ref count);
			public static string Text(string text) => text.AsSpan(1).ToString();
			static System.ReadOnlySpan<char> AsSpan(this string text, int start) => System.MemoryExtensions.AsSpan(text, start);
			public static async System.Collections.Generic.IAsyncEnumerable<int> Numbers()
			{
				await System.Threading.Tasks.Task.Yield();
				yield return Read();
			}
		}
		""";

	static readonly string Cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } folder ? folder
		: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
	static readonly string Standard = Path.Combine(Cache, "netstandard.library", "2.0.3", "build", "netstandard2.0", "ref");
	static readonly string Memory = Path.Combine(Cache, "system.memory", "4.5.5", "lib", "netstandard2.0", "System.Memory.dll");
	static readonly string Async = Path.Combine(Cache, "microsoft.bcl.asyncinterfaces", "9.0.1", "lib", "netstandard2.0", "Microsoft.Bcl.AsyncInterfaces.dll");
	static readonly string Tasks = Path.Combine(Cache, "system.threading.tasks.extensions", "4.5.4", "lib", "netstandard2.0", "System.Threading.Tasks.Extensions.dll");

	readonly string root = Directory.CreateTempSubdirectory("Standard-").FullName;
	readonly string? packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES");

	public StandardReferencesTests() => Assert.SkipUnless(Directory.Exists(Standard) && File.Exists(Memory) && File.Exists(Async) && File.Exists(Tasks),
		"The NuGet cache lacks NETStandard.Library 2.0.3, System.Memory 4.5.5, Microsoft.Bcl.AsyncInterfaces 9.0.1 or System.Threading.Tasks.Extensions 4.5.4.");

	public void Dispose()
	{
		Environment.SetEnvironmentVariable("NUGET_PACKAGES", packages);
		Directory.Delete(root, true);
	}

	static CSharpCompilation Compile(params string[] code)
		=> CSharpCompilation.Create("Library", code.Select(text => CSharpSyntaxTree.ParseText(text)),
			Directory.GetFiles(Standard, "*.dll").Concat([Memory, Async, Tasks]).Select(file => MetadataReference.CreateFromFile(file)), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

	string Library()
	{
		string file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "library")).FullName, "Library.dll");
		var result = Compile(Code).Emit(file);
		Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
		return file;
	}

	/// <summary>A NuGet cache with these packages of the real one.</summary>
	void UseCacheWith(params string[] names)
	{
		string cache = Directory.CreateDirectory(Path.Combine(root, "packages")).FullName;
		foreach (string name in names) {
			string source = Path.Combine(Cache, name);
			foreach (string file in Directory.GetFiles(source, "*.dll", SearchOption.AllDirectories).Where(file => file.Contains("netstandard2.0"))) {
				string target = Path.Combine(cache, name, Path.GetRelativePath(source, file));
				Directory.CreateDirectory(Path.GetDirectoryName(target)!);
				File.Copy(file, target);
			}
		}
		Environment.SetEnvironmentVariable("NUGET_PACKAGES", cache);
	}

	async Task<(string Code, XElement Project)> Save(string library)
	{
		var result = await ProjectExport.SaveAsync(library, Path.Combine(root, "saved"), new DecompilerSettings { ThrowOnAssemblyResolveErrors = false }, ["Decompiled"], null, TestContext.Current.CancellationToken);
		Assert.Empty(result.Errors);
		return (File.ReadAllText(Path.Combine(Path.GetDirectoryName(result.ProjectFile)!, "Library.cs")), XElement.Load(result.ProjectFile));
	}

	[Fact]
	public async Task TheSavedCode_CompilesForDotNetStandard()
	{
		var (code, project) = await Save(Library());
		Assert.Contains("Volatile.Read(ref count)", code);
		Assert.Contains("yield return Read()", code);
		Assert.Empty(Compile(code).GetDiagnostics(TestContext.Current.CancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
		// The files of the NuGet cache are not for the project: it names the package.
		Assert.Empty(project.Descendants("HintPath"));
		Assert.Equal("4.5.5", (string?)project.Descendants("PackageReference").Single(e => (string?)e.Attribute("Include") == "System.Memory").Attribute("Version"));
	}

	[Fact]
	public async Task TheProjectOfAnOpenAssembly_HasTheSameCode_AndTheCodeThatRunsBehindIt()
	{
		using var assembly = new DecompiledAssembly(Library(), new DecompiledCache(Path.Combine(root, "cache")));
		var file = assembly.Files.Single(file => file.RelativePath.EndsWith("Library.cs", StringComparison.Ordinal));
		await assembly.EnsureFileAsync(file, TestContext.Current.CancellationToken);
		Assert.Contains("Volatile.Read(ref count)", File.ReadAllText(assembly.FullPath(file)));
		Assert.DoesNotContain(assembly.ResolveReferences(), reference => reference.StartsWith(Standard, StringComparison.OrdinalIgnoreCase));
	}

	[Theory]
	[InlineData]
	[InlineData("system.memory")]
	[InlineData("netstandard.library")]
	[InlineData("netstandard.library", "system.memory", "system.buffers", "system.numerics.vectors", "system.runtime.compilerservices.unsafe", "system.threading.tasks.extensions")]
	public async Task WithoutAllOfThem_TheInstalledDotNetIsUsed(params string[] names)
	{
		string library = Library();
		UseCacheWith(names);
		using (var module = ModuleFile.Open(library))
			Assert.Empty(StandardReferences.Folders(library, module, null));
		// Without System.Memory's types this would be a cast of a span to object, which is no C#.
		Assert.DoesNotContain("(object)", (await Save(library)).Code);
	}

	[Theory]
	[InlineData(".NETStandard,Version=v2.0", true)]
	[InlineData(".NETStandard,Version=v1.3", false)]
	[InlineData(".NETCoreApp,Version=v8.0", false)]
	[InlineData("nonsense", false)]
	public void OnlyALibraryOfDotNetStandard2_HasThem(string framework, bool expected)
	{
		string library = Library();
		using var module = ModuleFile.Open(library);
		Assert.Equal(expected, StandardReferences.Folders(library, module, framework).Count > 0);
	}
}
