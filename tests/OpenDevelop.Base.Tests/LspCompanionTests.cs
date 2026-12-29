using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Companion language servers (a linter or formatter beside a file's main server), through <see cref="LspServiceManager"/>
/// as the editor reaches them: the main server's service passes documents on and merges what the companion contributes.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class LspCompanionTests : IDisposable
{
	readonly string workspace = Directory.CreateTempSubdirectory("LspCompanion-").FullName;
	readonly CancellationToken token = TestContext.Current.CancellationToken;

	public LspCompanionTests() => File.WriteAllText(Path.Combine(workspace, "App.csproj"), "<Project />");

	public void Dispose()
	{
		LspServiceManager.ReleaseServicesUnder(new[] { workspace });
		try { Directory.Delete(workspace, true); } catch (IOException) { }
	}

	static string Node()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		return node!;
	}

	static LspServerLaunchSpec Fixture(string node, string name, LspCompanionFeatures? companion = null)
		=> new("companiontest", node, null, Path.Combine(AppContext.BaseDirectory, "LspCompanionFixture.js"), name) { CompanionFeatures = companion };

	static async Task<IReadOnlyList<LanguageDiagnostic>> WaitForDiagnosticsAsync(LspLanguageService service, DocumentId document, int count, CancellationToken token)
	{
		IReadOnlyList<LanguageDiagnostic> diagnostics = Array.Empty<LanguageDiagnostic>();
		for (int i = 0; i < 100 && diagnostics.Count < count; i++) {
			await Task.Delay(100, token);
			diagnostics = await service.GetDiagnosticsAsync(document, token);
		}
		return diagnostics;
	}

	[Fact]
	public async Task Companion_GetsTheDocument_AndAddsDiagnosticsActionsAndFormatting()
	{
		string node = Node();
		string extension = ".c" + Guid.NewGuid().ToString("N")[..8];
		LspServiceManager.RegisterExtension(extension, Fixture(node, "lint", LspCompanionFeatures.Diagnostics | LspCompanionFeatures.CodeActions | LspCompanionFeatures.Formatting));
		LspServiceManager.RegisterExtension(extension, Fixture(node, "main"));
		var document = new DocumentId(Path.Combine(workspace, "a" + extension));
		var service = LspServiceManager.GetService(document.FileName);
		Assert.NotNull(service);

		await service.UpsertDocumentAsync(document, "abc", token);
		var diagnostics = await WaitForDiagnosticsAsync(service, document, 2, token);
		Assert.Equal(new[] { "lint sees 3 characters", "main sees 3 characters" }, diagnostics.Select(d => d.Message).Order());

		// An edit reaches both.
		await service.UpsertDocumentAsync(document, "abcdef", token);
		for (int i = 0; i < 100 && (await service.GetDiagnosticsAsync(document, token)).Count(d => d.Message.Contains("6 characters")) < 2; i++)
			await Task.Delay(100, token);
		Assert.Equal(2, (await service.GetDiagnosticsAsync(document, token)).Count(d => d.Message.Contains("6 characters")));

		// The companion formats instead of the main server.
		Assert.Equal("lint:", Assert.Single(await service.FormatAsync(document, null, token)).NewText);

		// Both servers' fixes are offered, and each applies its own.
		var actions = await service.GetCodeActionsAsync(document, new TextSpan(new TextPosition(1, 1), new TextPosition(1, 2)), token);
		Assert.Equal(new[] { "lint fix", "main fix" }, actions.Select(a => a.Title).Order());
		foreach (var action in actions) {
			var edits = await service.ApplyCodeActionAsync(document, action.Id, token);
			string expected = action.Title.Split(' ')[0] + ":";
			Assert.Equal(expected, Assert.Single(Assert.Single(edits).Value).NewText);
		}
		await service.CloseDocumentAsync(document.FileName);
	}

	[Fact]
	public async Task CompanionWithoutTheFeatures_OnlyGetsTheDocument()
	{
		string node = Node();
		string extension = ".c" + Guid.NewGuid().ToString("N")[..8];
		LspServiceManager.RegisterExtension(extension, Fixture(node, "main"));
		LspServiceManager.RegisterExtension(extension, Fixture(node, "lint", LspCompanionFeatures.None));
		var document = new DocumentId(Path.Combine(workspace, "a" + extension));
		var service = LspServiceManager.GetService(document.FileName)!;
		await service.UpsertDocumentAsync(document, "abc", token);
		var diagnostics = await WaitForDiagnosticsAsync(service, document, 1, token);
		await Task.Delay(500, token);
		Assert.Equal("main sees 3 characters", Assert.Single(await service.GetDiagnosticsAsync(document, token)).Message);
		Assert.Equal("main:", Assert.Single(await service.FormatAsync(document, null, token)).NewText);
		Assert.Equal("main fix", Assert.Single(await service.GetCodeActionsAsync(document, new TextSpan(new TextPosition(1, 1), new TextPosition(1, 2)), token)).Title);
		// The companion did receive the document.
		var companion = Assert.Single(LspServiceManager.GetCompanions(document.FileName, null).Where(c => !ReferenceEquals(c.Service, service)));
		Assert.Single(await WaitForDiagnosticsAsync(companion.Service, document, 1, token));
	}

	[Fact]
	public void Registry_ACompanionServesAlone_AndALaterOneOfTheSameServerReplacesIt()
	{
		var registry = new LspServerRegistry();
		var ruff = new LspServerLaunchSpec("python", "/bin/ruff", "server") { CompanionFeatures = LspCompanionFeatures.Formatting };
		registry.Register(".py", ruff);
		Assert.True(registry.TryGetLaunchSpecForFile("/w/a.py", out var alone));
		Assert.Same(ruff, alone);
		Assert.Empty(registry.GetCompanionsForFile("/w/a.py", ruff));

		var ty = new LspServerLaunchSpec("python", "/bin/ty", "server");
		registry.Register(".py", ty);
		Assert.True(registry.TryGetLaunchSpecForFile("/w/a.py", out var main));
		Assert.Same(ty, main);
		Assert.Same(ruff, Assert.Single(registry.GetCompanionsForFile("/w/a.py", ty)));

		var ruffAgain = new LspServerLaunchSpec("python", "/bin/ruff", "server") { CompanionFeatures = LspCompanionFeatures.All };
		registry.Register(".PY", ruffAgain);
		Assert.Same(ruffAgain, Assert.Single(registry.GetCompanionsForFile("/w/b.py", ty)));
		Assert.Empty(registry.GetCompanionsForFile("/w/b.pyi", ty));

		var pattern = new LspServerLaunchSpec("docker", "/bin/hadolint") { CompanionFeatures = LspCompanionFeatures.Diagnostics };
		registry.RegisterFileNamePattern(@"/Dockerfile$", pattern);
		Assert.Same(pattern, Assert.Single(registry.GetCompanionsForFile("/w/Dockerfile", null)));
	}
}
