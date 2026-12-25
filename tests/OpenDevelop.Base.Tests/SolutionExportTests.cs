using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.Decompiler;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using OpenDevelop.AssemblyProjects;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Saving several decompiled assemblies as the projects of one solution.</summary>
public sealed class SolutionExportTests : IDisposable
{
	readonly string directory = Directory.CreateTempSubdirectory("od-solution-").FullName, assemblies = Directory.CreateTempSubdirectory("od-assemblies-").FullName;
	readonly string library, program;

	public SolutionExportTests()
	{
		library = Compile("OdLibrary", "public class Given { public string Text => \"text\"; }");
		program = Compile("OdProgram", "public class Uses { public string Text => new Given().Text; }", library);
	}

	string Compile(string name, string code, params string[] references)
	{
		string file = Path.Combine(assemblies, name + ".dll");
		var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(code)],
			[.. references.Append(typeof(object).Assembly.Location).Select(reference => MetadataReference.CreateFromFile(reference))], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		Assert.True(compilation.Emit(file).Success);
		return file;
	}

	public void Dispose()
	{
		Directory.Delete(directory, true);
		Directory.Delete(assemblies, true);
	}

	string Solution => Path.Combine(directory, "Both.sln");

	static SolutionExport.Source Source(string file, string? name = null)
		=> new(file, name ?? Path.GetFileNameWithoutExtension(file), new DecompilerSettings { ThrowOnAssemblyResolveErrors = false }, ["Decompiled from here"]);

	[Fact]
	public async Task TheSolution_HasAProjectForEachAssembly_AndTheyReferEachOther()
	{
		var result = await SolutionExport.SaveAsync([Source(library), Source(program)], Solution, null, TestContext.Current.CancellationToken);
		Assert.Empty(result.Failed);
		string[] names = ["OdLibrary", "OdProgram"];
		Assert.Equal(names.Select(name => Path.Combine(directory, name, name + ".csproj")), result.Projects);
		var solution = Microsoft.Build.Construction.SolutionFile.Parse(Solution);
		Assert.Equal(names.Order(), solution.ProjectsInOrder.Select(item => item.ProjectName).Order());
		Assert.All(solution.ProjectsInOrder, item => Assert.True(File.Exists(item.AbsolutePath), item.AbsolutePath));
		// The one that uses the other refers to its project, not to the file it was decompiled from.
		var project = XDocument.Load(result.Projects[1]);
		Assert.Equal("../OdLibrary/OdLibrary.csproj", (string)Assert.Single(project.Descendants("ProjectReference")).Attribute("Include")!);
		Assert.DoesNotContain(project.Descendants("Reference"), item => (string)item.Attribute("Include")! == "OdLibrary");
		Assert.Contains("Decompiled from here", Assert.IsType<XComment>(project.FirstNode).Value);
	}

	[Fact]
	public async Task AnAssemblyThatFails_DoesNotStopTheOthers()
	{
		string taken = Directory.CreateDirectory(Path.Combine(directory, "OdLibrary")).FullName;
		File.WriteAllText(Path.Combine(taken, "mine.txt"), "mine");
		var result = await SolutionExport.SaveAsync([Source(library), Source(program)], Solution, null, TestContext.Current.CancellationToken);
		Assert.StartsWith("OdLibrary: ", Assert.Single(result.Failed), StringComparison.Ordinal);
		Assert.Equal("OdProgram", Assert.Single(Microsoft.Build.Construction.SolutionFile.Parse(Solution).ProjectsInOrder).ProjectName);
		Assert.Equal("mine.txt", Path.GetFileName(Assert.Single(Directory.EnumerateFileSystemEntries(taken))));
	}

	[Fact]
	public async Task ACanceledExport_LeavesNoProjectBehind()
	{
		using var cancel = new CancellationTokenSource();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SolutionExport.SaveAsync([Source(library), Source(program)], Solution, new CancelAtSecond(cancel), cancel.Token));
		Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
	}

	[Fact]
	public void AssembliesWhoseProjectsWouldShareAFolder_AreFound()
	{
		Assert.Null(SolutionExport.FindSameName([Source(library), Source(program)]));
		Assert.Equal("One", SolutionExport.FindSameName([Source(program), Source(library, "One"), Source(library, "one")]));
	}

	sealed class CancelAtSecond(CancellationTokenSource source) : IProgress<(int Index, DecompilationProgress Value)>
	{
		public void Report((int Index, DecompilationProgress Value) value)
		{
			if (value.Index == 1)
				source.Cancel();
		}
	}
}
