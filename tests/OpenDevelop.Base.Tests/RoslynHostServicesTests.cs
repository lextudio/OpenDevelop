using System;
using System.Linq;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Roslyn's workspace where its index cannot be kept on the disk, as on iOS.</summary>
public class RoslynHostServicesTests
{
	[Fact]
	public async Task Without_storage_no_folder_is_named_and_a_search_works()
	{
		using var workspace = new AdhocWorkspace(RoslynHostServices.CreateWithoutStorage());
		var configurationType = typeof(Workspace).Assembly.GetType("Microsoft.CodeAnalysis.Host.IPersistentStorageConfiguration", true)!;
		var configuration = typeof(Microsoft.CodeAnalysis.Host.HostWorkspaceServices).GetMethod("GetService")!.MakeGenericMethod(configurationType)
			.Invoke(workspace.Services, null)!;
		Assert.Equal(typeof(RoslynHostServices).Assembly, configuration.GetType().Assembly);
		var locate = configurationType.GetMethod("TryGetStorageLocation")!;
		Assert.Null(locate.Invoke(configuration, [Activator.CreateInstance(locate.GetParameters()[0].ParameterType)]));

		// A solution with a path is one that Roslyn would keep an index of.
		workspace.AddSolution(SolutionInfo.Create(SolutionId.CreateNewId(), VersionStamp.Create(), "/work/App.slnx"));
		var project = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(), "App", "App", LanguageNames.CSharp, "/work/App.csproj",
			metadataReferences: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]));
		workspace.AddDocument(project.Id, "App.cs", Microsoft.CodeAnalysis.Text.SourceText.From("class App { void Target() { } void Caller() { Target(); } }"));
		var token = TestContext.Current.CancellationToken;
		var solution = workspace.CurrentSolution;
		var target = Assert.Single(await SymbolFinder.FindSourceDeclarationsAsync(solution, "Target", ignoreCase: false, token));
		var found = await SymbolFinder.FindReferencesAsync(target, solution, token);
		Assert.Single(found.SelectMany(symbol => symbol.Locations));
	}
}
