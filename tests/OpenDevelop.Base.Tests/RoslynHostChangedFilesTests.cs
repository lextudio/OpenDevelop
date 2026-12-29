using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The real Roslyn host process analyses a file that another program changed by the text on disk, unless an editor has it.</summary>
public sealed class RoslynHostChangedFilesTests : IDisposable
{
	readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("RoslynChanged-");
	readonly RemoteLanguageService service;
	readonly CancellationToken token = TestContext.Current.CancellationToken;
	readonly string program, thing;

	public RoslynHostChangedFilesTests()
	{
		var host = Path.Combine(AppContext.BaseDirectory, "RoslynHost", "ICSharpCode.Roslyn.Host.dll");
		Assert.True(File.Exists(host), "The test build did not prepare its RoslynHost dependency: " + host);
		service = new RemoteLanguageService(new RemoteRoslynLanguageProtocol(new RecoveringRoslynTransport(
			() => new RoslynHostProcessTransport(host, TimeSpan.FromSeconds(60)))), (_, _) => Task.CompletedTask);
		program = Path.Combine(directory.FullName, "Program.cs");
		thing = Path.Combine(directory.FullName, "Thing.cs");
		File.WriteAllText(program, "class Program { object two = Thing.Two; }");
		File.WriteAllText(thing, "enum Thing { One }");
	}

	public void Dispose()
	{
		service.Dispose();
		directory.Delete(true);
	}

	async Task LoadAsync()
	{
		await service.LoadProjectAsync(new LanguageServiceProjectSnapshot(Path.Combine(directory.FullName, "App.csproj"), "C#", [program, thing],
			[typeof(object).Assembly.Location], [], [], null, null), token);
		await service.UpsertDocumentAsync(new DocumentId(program), File.ReadAllText(program), token);
	}

	async Task<string[]> ErrorsAsync() => (await service.GetDiagnosticsAsync(new DocumentId(program), token))
		.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.Id).ToArray();

	Task<bool> ReadAgainAsync(params string[] open) => service.ReadFilesAgainAsync([program, thing], open.Contains, token);

	[Fact]
	public async Task AClosedFile_IsReadAgain()
	{
		await LoadAsync();
		Assert.Equal(["CS0117"], await ErrorsAsync());

		File.WriteAllText(thing, "enum Thing { One, Two }");
		Assert.True(await ReadAgainAsync(program));
		Assert.Empty(await ErrorsAsync());
	}

	[Fact]
	public async Task TheSameText_ChangesNothing()
	{
		await LoadAsync();
		await ErrorsAsync();
		long revision = service.GetWorkspaceRevision();

		File.WriteAllText(thing, "enum Thing { One }");
		Assert.False(await ReadAgainAsync(program));
		Assert.Equal(revision, service.GetWorkspaceRevision());
	}

	[Fact]
	public async Task TheTextOfAnOpenEditor_StaysUntilItIsClosed()
	{
		await LoadAsync();
		await service.UpsertDocumentAsync(new DocumentId(thing), "enum Thing { One, Two }", token); // not saved
		File.WriteAllText(thing, "enum Thing { One, Three }");

		Assert.False(await ReadAgainAsync(program, thing));
		Assert.Empty(await ErrorsAsync());
		// A load of the project restores it, too.
		await LoadAsync();
		Assert.Empty(await ErrorsAsync());

		Assert.True(await ReadAgainAsync(program));
		Assert.Equal(["CS0117"], await ErrorsAsync());
		await LoadAsync();
		Assert.Equal(["CS0117"], await ErrorsAsync());
	}

	[Fact]
	public async Task AFileThatCannotBeRead_KeepsItsText()
	{
		File.WriteAllText(thing, "enum Thing { One, Two }");
		await LoadAsync();
		Assert.Empty(await ErrorsAsync());

		File.Delete(thing);
		Assert.False(await ReadAgainAsync(program));
		Assert.Empty(await ErrorsAsync());
	}
}
