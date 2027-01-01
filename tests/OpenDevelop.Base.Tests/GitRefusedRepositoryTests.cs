using System.Reflection;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A solution whose repository git refuses, opened after one with a good repository, in the real add-in, which is loaded by its path.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class GitRefusedRepositoryTests : IDisposable
{
	readonly TemporaryRepository good = new();
	readonly string refused = Path.Combine(Path.GetTempPath(), "git-refused-" + Guid.NewGuid().ToString("N"));
	readonly string plain = Path.Combine(Path.GetTempPath(), "git-none-" + Guid.NewGuid().ToString("N"));
	readonly object session;

	public GitRefusedRepositoryTests()
	{
		good.Commit("a.txt", "a");
		// Git finds the folder and says that it is no repository.
		Directory.CreateDirectory(Path.Combine(refused, ".git"));
		File.WriteAllText(Path.Combine(refused, "b.txt"), "b");
		Directory.CreateDirectory(plain);

		AddInTestSupport.InitializeServices();
		SD.Services.AddService(typeof(IProjectService), DispatchProxy.Create<IProjectService, Solutions>());
		SD.Services.AddService(typeof(IMessageLoop), DispatchProxy.Create<IMessageLoop, GitTrustMessageTests.AtOnce>());
		string addIn = Path.Combine(ExtensionProcessHostTests.RepositoryRoot(), "AddIns", "VersionControl", "GitAddIn.dll");
		session = Activator.CreateInstance(Assembly.LoadFrom(addIn).GetType("ICSharpCode.GitAddIn.Workbench.RepositorySession", throwOnError: true)!, nonPublic: true)!;
	}

	public void Dispose()
	{
		session.GetType().GetMethod("CloseRepository", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(session, null);
		Solutions.Folder = null;
		SD.TearDownForUnitTests();
		good.Dispose();
		Directory.Delete(refused, recursive: true);
		Directory.Delete(plain);
	}

	object? Get(string name) => session.GetType().GetProperty(name)!.GetValue(session);

	Task Start(string? path) => (Task)session.GetType().GetMethod("StartAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(session, [path])!;

	[Theory]
	[InlineData(null)]
	[InlineData("b.txt")]
	public async Task TheRepositoryBeforeIsNotShownAnyMore(string? file)
	{
		Solutions.Folder = good.Folder;
		await Start(null);
		Assert.NotNull(Get("Repository"));
		Assert.NotNull(Get("Snapshot"));

		Solutions.Folder = refused;
		await Assert.ThrowsAnyAsync<Exception>(() => Start(file == null ? null : Path.Combine(refused, file)));
		Assert.Null(Get("Repository"));
		Assert.Null(Get("Snapshot"));
		Assert.Equal("", Get("Notice"));
	}

	[Fact]
	public async Task ARefusedFileElsewhereLeavesTheSolutionsRepository()
	{
		Solutions.Folder = good.Folder;
		await Start(null);
		await Assert.ThrowsAnyAsync<Exception>(() => Start(Path.Combine(refused, "b.txt")));
		Assert.NotNull(Get("Repository"));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task TheErrorGoesWithItsSolution(bool another)
	{
		Solutions.Folder = refused;
		var error = await Assert.ThrowsAnyAsync<Exception>(() => Start(null));
		session.GetType().GetMethod("ShowProblem")!.Invoke(session, [error.Message]);
		Assert.NotEqual("", Get("Problem"));

		Solutions.Folder = another ? plain : null;
		session.GetType().GetMethod("WorkspaceChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(session, null);
		if (another)
			await Start(null);
		Assert.Equal("", Get("Problem"));
		Assert.NotEqual("", Get("Notice"));
		Assert.Equal(another ? plain : null, Get("FolderWithoutRepository"));
	}

	public class Solutions : DispatchProxy
	{
		internal static string? Folder;

		protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch {
			"get_CurrentSolution" => Folder == null ? null : DispatchProxy.Create<ISolution, Solutions>(),
			"get_Directory" => DirectoryName.Create(Folder!),
			_ => method.ReturnType is { IsValueType: true } type && type != typeof(void) ? Activator.CreateInstance(type) : null
		};
	}
}
