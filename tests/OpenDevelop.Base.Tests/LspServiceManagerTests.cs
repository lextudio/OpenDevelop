using System.Reflection;
using System.Text.Json;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class LspServiceManagerTests
{
	[Fact]
	public async Task DisposingLanguageServiceStopsItsProcessAndRejectsLateRequests()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		var spec = new LspServerLaunchSpec("html", node!, null, Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js"));
		await using var service = new LspLanguageService(spec, new Uri(Path.GetTempPath()).AbsoluteUri);
		var document = new DocumentId(Path.Combine(Path.GetTempPath(), "index.html"));
		var request = JsonSerializer.SerializeToElement(new { });
		var reply = await service.RequestDocumentAsync(document, "", "test/echo", request, CancellationToken.None);
		Assert.NotNull(reply);
		using var process = System.Diagnostics.Process.GetProcessById(reply.Value.GetProperty("pid").GetInt32());
		await service.DisposeAsync();
		Assert.True(process.HasExited);
		Assert.Null(await service.RequestDocumentAsync(document, "", "test/echo", request, CancellationToken.None));
	}

	[Fact]
	public async Task TheServerGetsTheEnvironmentOfItsSpec()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		var inherited = new[] { "OD_LSP_REMOVED", "OD_LSP_REPLACED" };
		foreach (var name in inherited)
			Environment.SetEnvironmentVariable(name, "inherited");
		try {
			var spec = new LspServerLaunchSpec("pascal", node!, null, Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js")) {
				EnvironmentVariablesToRemove = inherited,
				Environment = new Dictionary<string, string> { ["OD_LSP_ADDED"] = "/opt/fpc src", ["OD_LSP_REPLACED"] = "own" },
			};
			await using var service = new LspLanguageService(spec, new Uri(Path.GetTempPath()).AbsoluteUri);
			var reply = await service.RequestDocumentAsync(new DocumentId(Path.Combine(Path.GetTempPath(), "unit1.pas")), "", "test/echo",
				JsonSerializer.SerializeToElement(new { }), TestContext.Current.CancellationToken);
			var environment = reply!.Value.GetProperty("environment");
			Assert.Equal("/opt/fpc src", environment.GetProperty("added").GetString());
			Assert.Equal("own", environment.GetProperty("replaced").GetString());
			Assert.False(environment.TryGetProperty("removed", out _));
			// A server that answers null has answered: callers tell that from no server.
			var none = await service.RequestDocumentAsync(new DocumentId(Path.Combine(Path.GetTempPath(), "unit1.pas")), "", "textDocument/completion",
				JsonSerializer.SerializeToElement(new { }), TestContext.Current.CancellationToken);
			Assert.Equal("null", none!.Value.GetRawText());
		} finally {
			foreach (var name in inherited)
				Environment.SetEnvironmentVariable(name, null);
		}
	}

	[Fact]
	public async Task DefaultDiagnosticsNotificationRaisesServerNotification()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
		var spec = new LspServerLaunchSpec("html", node!, null, Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js"));
		var service = new LspLanguageService(spec, new Uri(Path.GetTempPath()).AbsoluteUri);
		service.ServerNotification += (method, parameters) => { if (method == "textDocument/publishDiagnostics") received.TrySetResult(parameters.Clone()); };
		try { await service.UpsertDocumentAsync(new DocumentId(Path.Combine(Path.GetTempPath(), "index.html")), "<p>test</p>", CancellationToken.None); Assert.Equal("file:///Counter.razor", (await received.Task.WaitAsync(TimeSpan.FromSeconds(10))).GetProperty("uri").GetString()); }
		finally { await service.DisposeAsync(); }
	}

	[Fact]
	public async Task ADiagnosticTaggedUnnecessaryIsMarkedSo()
	{
		await using var service = new LspLanguageService(new LspServerLaunchSpec("rust", "unused"), new Uri(Path.GetTempPath()).AbsoluteUri);
		var file = Path.Combine(Path.GetTempPath(), "inactive.rs");
		var range = new { start = new { line = 0, character = 0 }, end = new { line = 2, character = 1 } };
		service.PublishDiagnostics(JsonSerializer.SerializeToElement(new {
			uri = new Uri(file).AbsoluteUri,
			diagnostics = new object[] {
				new { range, severity = 4, code = "inactive-code", message = "code is inactive due to #[cfg] directives", tags = new[] { 1 } },
				new { range, severity = 2, message = "deprecated", tags = new[] { 2 } },
				new { range, severity = 1, message = "plain" },
			},
		}));
		var diagnostics = await service.GetDiagnosticsAsync(new DocumentId(file), CancellationToken.None);
		Assert.Equal(new[] { true, false, false }, diagnostics.Select(d => d.IsUnnecessary));
		Assert.Equal(DiagnosticSeverity.Hidden, diagnostics[0].Severity);
	}

	// The XAML server publishes the syntax errors first and the rest later: an editor that asked in between must hear of it.
	[Fact]
	public async Task DiagnosticsPublishedAfterTheyWereReadAreAnnouncedOnce()
	{
		await using var service = new LspLanguageService(new LspServerLaunchSpec("xaml", "unused"), new Uri(Path.GetTempPath()).AbsoluteUri);
		var file = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "late-" + Guid.NewGuid().ToString("N") + ".xaml"));
		var announced = new System.Collections.Concurrent.ConcurrentQueue<bool>();
		using var subscription = ICSharpCode.ILSpy.Util.MessageBus<LanguageDiagnosticsChangedMessageEventArgs>.Subscribe((_, e) => { if (e.FileName == file) announced.Enqueue(e.ResultsAreReady); });
		void Publish(params string[] messages) => service.PublishDiagnostics(JsonSerializer.SerializeToElement(new {
			uri = new Uri(file).AbsoluteUri,
			diagnostics = messages.Select(message => new { range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 3 } }, severity = 1, message }).ToArray(),
		}));
		Publish("one");
		Assert.Empty(announced); // nobody has asked

		Assert.Single(await service.GetDiagnosticsAsync(new DocumentId(file), CancellationToken.None));
		Publish("one");
		Assert.Empty(announced); // the same again

		Publish();
		Assert.Empty(await service.GetDiagnosticsAsync(new DocumentId(file), CancellationToken.None));
		Publish("one", "two");
		Assert.Equal(new[] { true, true }, announced);
		Assert.Equal(2, (await service.GetDiagnosticsAsync(new DocumentId(file), CancellationToken.None)).Count);
	}

	// clangd reports the code its preprocessor leaves out as textDocument/inactiveRegions, after its own analysis and only to
	// a client that asks for it; the editor gets it as excluded code, over the tokens inside, and is told to ask again.
	[Fact]
	public async Task InactiveRegionsBecomeExcludedCode()
	{
		var token = TestContext.Current.CancellationToken;
		var changed = new System.Collections.Concurrent.ConcurrentQueue<string>();
		using var subscription = ICSharpCode.ILSpy.Util.MessageBus<LanguageClassificationsChangedMessageEventArgs>.Subscribe((_, e) => changed.Enqueue(e.FileName));
		await using var service = StartFixture("inactive");
		var file = Path.Combine(Path.GetTempPath(), "inactive-" + Guid.NewGuid().ToString("N") + ".cpp");
		var document = new DocumentId(file);
		await service.UpsertDocumentAsync(document, "#if 0\nint x;\n#endif\nint y;\n", token);
		for (int i = 0; i < 100 && !changed.Contains(Path.GetFullPath(file)); i++)
			await Task.Delay(50, token);
		Assert.Contains(Path.GetFullPath(file), changed);

		var tokens = await service.GetSemanticTokensAsync(document, token);
		Assert.Equal(new[] { "keyword", "excludedCode" }, tokens.Select(t => t.Type));
		// The whole of line 2 (1-based) and no further, although the server gave an end past it.
		var excluded = tokens[1].Span;
		Assert.Equal((2, 1, 2, 7), (excluded.Start.Line, excluded.Start.Column, excluded.End.Line, excluded.End.Column));

		// The same regions again change nothing; none at all take the excluded code away.
		int sent = changed.Count;
		var uri = new Uri(file).AbsoluteUri;
		service.PublishInactiveRegions(JsonSerializer.SerializeToElement(new {
			textDocument = new { uri }, regions = new[] { new { start = new { line = 1, character = 0 }, end = new { line = 1, character = 999 } } } }));
		Assert.Equal(sent, changed.Count);
		service.PublishInactiveRegions(JsonSerializer.SerializeToElement(new { textDocument = new { uri }, regions = Array.Empty<object>() }));
		Assert.Equal(sent + 1, changed.Count);
		Assert.Equal(new[] { "keyword" }, (await service.GetSemanticTokensAsync(document, token)).Select(t => t.Type));
	}

	// pasls has no semantic tokens, but it reports what {$IFDEF} leaves out.
	[Fact]
	public async Task InactiveRegionsNeedNoSemanticTokens()
	{
		var token = TestContext.Current.CancellationToken;
		await using var service = StartFixture("edits");
		var document = new DocumentId(Path.Combine(Path.GetTempPath(), "inactive-" + Guid.NewGuid().ToString("N") + ".pas"));
		await service.UpsertDocumentAsync(document, "{$IFDEF X}\nA;\n{$ENDIF}\n", token);
		Assert.Empty(await service.GetSemanticTokensAsync(document, token));
		service.PublishInactiveRegions(JsonSerializer.SerializeToElement(new {
			textDocument = new { uri = new Uri(document.FileName).AbsoluteUri },
			regions = new[] { new { start = new { line = 0, character = 10 }, end = new { line = 2, character = 0 } } } }));
		var excluded = Assert.Single(await service.GetSemanticTokensAsync(document, token));
		Assert.Equal(("excludedCode", 1, 11, 3, 1), (excluded.Type, excluded.Span.Start.Line, excluded.Span.Start.Column, excluded.Span.End.Line, excluded.Span.End.Column));
	}

	// Roslyn's and Razor's servers give diagnostics only when asked (LSP 3.17 pull diagnostics) and ask the client to
	// fetch them and the semantic tokens again once the project has loaded.
	[Fact]
	public async Task DiagnosticsArePulledAndRefreshedWhenTheServerAsks()
	{
		var token = TestContext.Current.CancellationToken;
		var file = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "pull-" + Guid.NewGuid().ToString("N") + ".razor"));
		var diagnosticsChanged = new System.Collections.Concurrent.ConcurrentQueue<string>();
		var classificationsChanged = new System.Collections.Concurrent.ConcurrentQueue<string>();
		using var diagnosticsSubscription = ICSharpCode.ILSpy.Util.MessageBus<LanguageDiagnosticsChangedMessageEventArgs>.Subscribe((_, e) => diagnosticsChanged.Enqueue(e.FileName));
		using var classificationsSubscription = ICSharpCode.ILSpy.Util.MessageBus<LanguageClassificationsChangedMessageEventArgs>.Subscribe((_, e) => classificationsChanged.Enqueue(e.FileName));
		await using var service = StartFixture("pull");
		var document = new DocumentId(file);
		await service.UpsertDocumentAsync(document, "using System;\n", token);
		for (int i = 0; i < 100 && !(diagnosticsChanged.Contains(file) && classificationsChanged.Contains(file)); i++)
			await Task.Delay(50, token);
		Assert.Contains(file, diagnosticsChanged);
		Assert.Contains(file, classificationsChanged);

		var diagnostic = Assert.Single(await service.GetDiagnosticsAsync(document, token));
		Assert.Equal("unused", diagnostic.Message);
		Assert.True(diagnostic.IsUnnecessary);
		var first = await PullParametersAsync();
		Assert.Equal("fixture", first.GetProperty("identifier").GetString());
		Assert.False(first.TryGetProperty("previousResultId", out _));

		// Asked again with the result's id, the server says "unchanged": the diagnostics stay.
		Assert.Equal("unused", Assert.Single(await service.GetDiagnosticsAsync(document, token)).Message);
		Assert.Equal("r1", (await PullParametersAsync()).GetProperty("previousResultId").GetString());

		async Task<JsonElement> PullParametersAsync()
		{
			var reply = await service.RequestDocumentAsync(document, "using System;\n", "test/echo", JsonSerializer.SerializeToElement(new { }), token);
			Assert.NotNull(reply);
			return reply!.Value.GetProperty("lastPull").Clone();
		}
	}

	[Fact]
	public async Task CompletionRequestCarriesItsContext()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		var service = new LspLanguageService(new LspServerLaunchSpec("razor", node!, null, Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js")),
			new Uri(Path.GetTempPath()).AbsoluteUri);
		try {
			var document = new DocumentId(Path.Combine(Path.GetTempPath(), "Completion.razor"));
			await service.UpsertDocumentAsync(document, "@cur", CancellationToken.None);
			var completion = await service.GetCompletionsAsync(document, 4, CancellationToken.None);
			Assert.Equal("currentCount", Assert.Single(completion.Items).DisplayText);
		} finally { await service.DisposeAsync(); }
	}

	static LspLanguageService StartFixture(string mode)
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		return new LspLanguageService(new LspServerLaunchSpec("dockerfile", node!, null, Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js"), mode),
			new Uri(Path.GetTempPath()).AbsoluteUri);
	}

	static readonly DocumentId EditedDocument = new(Path.Combine(Path.GetTempPath(), "Dockerfile"));

	[Fact]
	public async Task RenameTakesTheNameTheServerPrepares()
	{
		var token = TestContext.Current.CancellationToken;
		await using var service = StartFixture("edits");
		await service.UpsertDocumentAsync(EditedDocument, "FROM build-env\nFROM scratch\n", token);

		Assert.Equal("build-env", await service.GetSymbolNameAsync(EditedDocument, 7, token));
		Assert.Null(await service.GetSymbolNameAsync(EditedDocument, 20, token));
		var edit = Assert.Single((await service.RenameSymbolAsync(EditedDocument, 7, "stage", token)).Single().Value);
		Assert.Equal("stage", edit.NewText);
		Assert.Equal((1, 6, 15), (edit.Span.Start.Line, edit.Span.Start.Column, edit.Span.End.Column));
	}

	[Fact]
	public async Task RenameNeedsAServerThatRenames()
	{
		var token = TestContext.Current.CancellationToken;
		await using (var service = StartFixture("rename")) {
			await service.UpsertDocumentAsync(EditedDocument, "let count = 1", token);
			Assert.Equal("count", await service.GetSymbolNameAsync(EditedDocument, 5, token));
			Assert.Null(await service.GetSymbolNameAsync(EditedDocument, 11, token));
		}
		await using (var service = StartFixture("incremental")) {
			await service.UpsertDocumentAsync(EditedDocument, "let count = 1", token);
			Assert.Null(await service.GetSymbolNameAsync(EditedDocument, 5, token));
		}
	}

	[Fact]
	public async Task CodeActionsCarryTheirDiagnosticsAndApplyInEveryForm()
	{
		var token = TestContext.Current.CancellationToken;
		await using var service = StartFixture("edits");
		await service.UpsertDocumentAsync(EditedDocument, "FROM build-env\nFROM build-env\n", token);
		for (int i = 0; i < 100 && (await service.GetDiagnosticsAsync(EditedDocument, token)).Count < 2; i++)
			await Task.Delay(50, token);

		var caret = new TextPosition(1, 8);
		var actions = await service.GetCodeActionsAsync(EditedDocument, new TextSpan(caret, caret), token);
		// Only the caret's diagnostic, with its data; not the command the server does not run, nor the disabled action.
		Assert.Equal(new[] { "literal first", "lazy", "command", "bare" }, actions.Select(a => a.Title));
		Assert.True(actions[0].IsPreferred);

		var applied = new List<string>();
		foreach (var action in actions)
			applied.Add(Assert.Single((await service.ApplyCodeActionAsync(EditedDocument, action.Id, token)).Single().Value).NewText);
		Assert.Equal(new[] { "literal", "resolved lazy", "fixed", "bare" }, applied);
		Assert.Empty(await service.ApplyCodeActionAsync(EditedDocument, "unknown", token));
	}

	[Theory]
	[InlineData("count2", "count", true)]
	[InlineData("build-env", "count", false)]
	[InlineData("build-prod", "build-env", true)]
	[InlineData("-prod", "build-env", false)]
	[InlineData("a b", "build-env", false)]
	[InlineData("", "count", false)]
	public void RenameDialogAllowsDashesOnlyWhereTheOldNameHasThem(string name, string oldName, bool valid)
		=> Assert.Equal(valid, ICSharpCode.SharpDevelop.Editor.Commands.RenameSymbolCommand.IsIdentifierShaped(name, oldName));

	[Fact]
	public async Task ServerRequestReachesTheConfiguredHandler()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
		var diagnostics = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
		var serverNotification = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
		var spec = new LspServerLaunchSpec("razor", node!, null, Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js")) {
			ClientRequestHandlers = new Dictionary<string, Func<JsonElement, CancellationToken, Task<JsonElement?>>> {
				["razor/updateHtml"] = (p, _) => { received.TrySetResult(p.Clone()); return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { accepted = true })); }
			},
			ClientNotificationHandlers = new Dictionary<string, Action<JsonElement>> { ["textDocument/publishDiagnostics"] = p => diagnostics.TrySetResult(p.Clone()) }
		};
		var service = new LspLanguageService(spec, new Uri(Path.GetTempPath()).AbsoluteUri);
		service.ServerNotification += (method, p) => { if (method == "textDocument/publishDiagnostics") serverNotification.TrySetResult(p.Clone()); };
		try {
			await service.UpsertDocumentAsync(new DocumentId(Path.Combine(Path.GetTempPath(), "Counter.razor")), "<p>test</p>", CancellationToken.None);
			var result = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
			Assert.Equal("abc", result.GetProperty("checksum").GetString());
			Assert.Equal("<p>test</p>", result.GetProperty("text").GetString());
			var published = await diagnostics.Task.WaitAsync(TimeSpan.FromSeconds(10));
			Assert.Equal("file:///Counter.razor", published.GetProperty("uri").GetString());
			Assert.Equal("file:///Counter.razor", (await serverNotification.Task.WaitAsync(TimeSpan.FromSeconds(10))).GetProperty("uri").GetString());
			var document = new DocumentId(Path.Combine(Path.GetTempPath(), "Counter.razor"));
			var reply = await service.RequestDocumentAsync(document, "updated", "test/echo",
				JsonSerializer.SerializeToElement(new { nested = new { value = 42 } }), CancellationToken.None);
			Assert.NotNull(reply);
			Assert.Equal("updated", reply.Value.GetProperty("text").GetString());
			Assert.Equal(42, reply.Value.GetProperty("request").GetProperty("nested").GetProperty("value").GetInt32());
		} finally { await service.DisposeAsync(); }
	}

	[Fact]
	public async Task CloseDocumentClearsExternalDiagnosticsWithoutRunningServer()
	{
		var service = new LspLanguageService(new LspServerLaunchSpec("razor", "missing"), new Uri(Path.GetTempPath()).AbsoluteUri);
		var uri = new Uri(Path.Combine(Path.GetTempPath(), "External.razor")).AbsoluteUri;
		service.PublishExternalDiagnostics(JsonSerializer.SerializeToElement(new { uri, diagnostics = new[] { new { range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 1 } }, message = "html" } } }));
		var before = await service.GetDiagnosticsAsync(new DocumentId(new Uri(uri).LocalPath), CancellationToken.None);
		Assert.Single(before);
		await service.CloseDocumentAsync(new Uri(uri).LocalPath);
		var after = await service.GetDiagnosticsAsync(new DocumentId(new Uri(uri).LocalPath), CancellationToken.None);
		Assert.Empty(after);
		await service.DisposeAsync();
	}

	[Fact]
	public async Task ExternalDiagnosticsUseCanonicalFileUriForPublishAndClear()
	{
		var fileName = Path.Combine(Path.GetTempPath(), "External Diagnostics.razor");
		var canonicalUri = new Uri(fileName).AbsoluteUri;
		var alternateUri = "FILE" + canonicalUri[4..];
		var service = new LspLanguageService(new LspServerLaunchSpec("razor", "missing"), new Uri(Path.GetTempPath()).AbsoluteUri);
		service.PublishExternalDiagnostics(JsonSerializer.SerializeToElement(new {
			uri = alternateUri, diagnostics = new[] { new { range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 1 } }, message = "html" } }
		}));
		Assert.Single(await service.GetDiagnosticsAsync(new DocumentId(fileName), CancellationToken.None));
		service.ClearExternalDiagnostics(alternateUri);
		Assert.Empty(await service.GetDiagnosticsAsync(new DocumentId(fileName), CancellationToken.None));
		await service.DisposeAsync();
	}

	[Fact]
	public async Task LensReferenceCountUsesTheZeroBasedOutlineAnchorPosition()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		var fileName = Path.Combine(Path.GetTempPath(), "LensFixture.razor");
		var service = new LspLanguageService(new LspServerLaunchSpec("razor", node!, null, Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js")), new Uri(Path.GetTempPath()).AbsoluteUri);
		try {
			await service.UpsertDocumentAsync(new DocumentId(fileName), "first line\n  Widget", CancellationToken.None);
			var result = await service.GetLensDocumentAsync(new DocumentId(fileName), CancellationToken.None);
			Assert.Equal(17, result.Anchors.Count);
			var anchor = result.Anchors[0];
			Assert.Equal("Widget0", anchor.DisplayName);
			// The fixture lists the declaration too, as F#'s server does.
			Assert.Equal(1, anchor.ReferenceCount);
		} finally { await service.DisposeAsync(); }
	}

	[Fact]
	public async Task DocumentVersionTrackingFollowsOpenChangeAndClose()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		var fileName = Path.Combine(Path.GetTempPath(), "VersionFixture.razor");
		var service = new LspLanguageService(new LspServerLaunchSpec("razor", node!, null, Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js")), new Uri(Path.GetTempPath()).AbsoluteUri);
		try {
			await service.UpsertDocumentAsync(new DocumentId(fileName), "first", CancellationToken.None);
			Assert.True(service.IsDocumentVersionCurrent(fileName, 1));
			await service.UpsertDocumentAsync(new DocumentId(fileName), "second", CancellationToken.None);
			Assert.False(service.IsDocumentVersionCurrent(fileName, 1));
			Assert.True(service.IsDocumentVersionCurrent(new Uri(fileName).AbsoluteUri, 2));
			await service.CloseDocumentAsync(fileName);
			Assert.False(service.IsDocumentVersionCurrent(fileName, 2));
		} finally { await service.DisposeAsync(); }
	}

	// Each step replaces the document; the fixture rebuilds its copy from the changes it is sent.
	// The number is how many of them must be ranged: a text with a lone "\r" before the end of
	// the changed range is replaced in full, because servers disagree on whether it ends a line.
	public static TheoryData<string[], int> IncrementalSyncEdits => new() {
		{ new[] { "first\nsecond\nthird", "first\nsec0nd\nthird", "first\nthird", "first\nthird" }, 3 },
		{ new[] { "", "a", "a\nb\n", "", "x" }, 4 },
		{ new[] { "a\r\nb\r\nc", "a\r\nb\r\nc\r\n", "a\r\n\r\nb\r\nc\r\n", "a\rb\r\nc\r\n", "a\r\rb\nc", "a\r\nb" }, 3 },
		{ new[] { "a\rb", "a\r\nb", "a\nb", "a\r\nb", "a\rb", "ab" }, 3 },
		{ new[] { "one\ntwo\rthree", "0ne\ntwo\rthree", "0ne\ntwo\rthr33", "0ne\ntwo\nthr33" }, 1 },
		{ new[] { "x \U0001F600 y", "x \U0001F601 y", "x \U0001F601\U0001F600 y", "x  y", "\U0001F600" }, 4 },
		{ new[] { "aaaa", "aaa", "aaaaa", "abab", "baba", "ab\nab", "ab\nb" }, 6 },
	};

	[Theory]
	[MemberData(nameof(IncrementalSyncEdits))]
	public async Task IncrementalSyncSendsChangesThatReproduceEveryEdit(string[] texts, int expectedRangedChanges)
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		var spec = new LspServerLaunchSpec("html", node!, null, Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js"), "incremental");
		var service = new LspLanguageService(spec, new Uri(Path.GetTempPath()).AbsoluteUri);
		var document = new DocumentId(Path.Combine(Path.GetTempPath(), "IncrementalFixture.html"));
		var request = JsonSerializer.SerializeToElement(new { });
		try {
			int rangedChanges = 0;
			for (int i = 0; i < texts.Length; i++) {
				var reply = await service.RequestDocumentAsync(document, texts[i], "test/echo", request, CancellationToken.None);
				Assert.NotNull(reply);
				Assert.Equal(texts[i], reply.Value.GetProperty("text").GetString());
				rangedChanges = reply.Value.GetProperty("rangedChanges").GetInt32();
				Assert.True(service.IsDocumentVersionCurrent(document.FileName, i + 1));
			}
			Assert.Equal(expectedRangedChanges, rangedChanges);
		} finally { await service.DisposeAsync(); }
	}

	[Fact]
	public async Task ServerWithoutIncrementalSyncStillReceivesFullText()
	{
		var node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		var spec = new LspServerLaunchSpec("html", node!, null, Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js"));
		var service = new LspLanguageService(spec, new Uri(Path.GetTempPath()).AbsoluteUri);
		var document = new DocumentId(Path.Combine(Path.GetTempPath(), "FullSyncFixture.html"));
		var request = JsonSerializer.SerializeToElement(new { });
		try {
			await service.RequestDocumentAsync(document, "one\ntwo", "test/echo", request, CancellationToken.None);
			var reply = await service.RequestDocumentAsync(document, "one\n2", "test/echo", request, CancellationToken.None);
			Assert.NotNull(reply);
			Assert.Equal("one\n2", reply.Value.GetProperty("text").GetString());
			Assert.Equal(0, reply.Value.GetProperty("rangedChanges").GetInt32());
		} finally { await service.DisposeAsync(); }
	}

	[Fact]
	public void FindWorkspaceRoot_WhenTemporaryWorkspaceWasDeleted_DoesNotThrow()
	{
		var temporaryDirectory = Path.Combine(Path.GetTempPath(), "LspWorkspace-" + Guid.NewGuid().ToString("N"));
		var fileName = Path.Combine(temporaryDirectory, "Page.xaml");
		Directory.CreateDirectory(temporaryDirectory);
		Directory.Delete(temporaryDirectory);

		var method = typeof(LspServiceManager).GetMethod("FindWorkspaceRoot", BindingFlags.Static | BindingFlags.NonPublic);
		Assert.NotNull(method);
		var root = (string)method.Invoke(null, new object[] { fileName })!;

		Assert.Equal(temporaryDirectory, root);
	}

	[Theory]
	[InlineData("App.csproj", true)]
	[InlineData("Lib.fsproj", true)]
	[InlineData("All.sln", true)]
	[InlineData("All.slnx", true)]
	[InlineData(".com.openai.codex.L2pRoJ", false)]
	[InlineData("notes.proj.bak", false)]
	[InlineData("Readme.md", false)]
	public void IsWorkspaceFile_OnlyAcceptsSolutionAndProjectFiles(string fileName, bool expected)
	{
		var method = typeof(LspServiceManager).GetMethod("IsWorkspaceFile", BindingFlags.Static | BindingFlags.NonPublic);
		Assert.NotNull(method);
		Assert.Equal(expected, (bool)method.Invoke(null, new object[] { Path.Combine(Path.GetTempPath(), fileName) })!);
	}

	[Fact]
	public void GetService_WithASpec_ShareOneServerPerLaunch_AndSplitOnArguments()
	{
		// The XAML server is started per framework: a MAUI page and a WPF page in one workspace must
		// never share a process, while two pages of the same framework must.
		var workspace = Path.Combine(Path.GetTempPath(), "LspSpecWorkspace-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(workspace);
		try {
			File.WriteAllText(Path.Combine(workspace, "App.csproj"), "<Project />");
			var first = Path.Combine(workspace, "First.xaml");
			var second = Path.Combine(workspace, "Second.xaml");
			var wpf = new LspServerLaunchSpec("xaml", "dotnet", "exec", "ls.dll", "--workspace", workspace);
			var wpfAgain = new LspServerLaunchSpec("xaml", "dotnet", "exec", "ls.dll", "--workspace", workspace);
			var maui = new LspServerLaunchSpec("xaml", "dotnet", "exec", "ls.dll", "--workspace", workspace, "--framework", "MAUI");

			var a = LspServiceManager.GetService(first, wpf);
			Assert.Same(a, LspServiceManager.GetService(second, wpfAgain));
			Assert.NotSame(a, LspServiceManager.GetService(first, maui));
			Assert.Same(LspServiceManager.GetService(first, maui), LspServiceManager.GetService(second, maui));

			// Nor do servers that were given different environments.
			LspServerLaunchSpec Pascal(string sources) => new("pascal", "pasls") { Environment = new Dictionary<string, string> { ["FPCDIR"] = sources } };
			var unit = Path.Combine(workspace, "unit1.pas");
			Assert.Same(LspServiceManager.GetService(unit, Pascal("/a")), LspServiceManager.GetService(unit, Pascal("/a")));
			Assert.NotSame(LspServiceManager.GetService(unit, Pascal("/a")), LspServiceManager.GetService(unit, Pascal("/b")));
		} finally {
			Directory.Delete(workspace, recursive: true);
		}
	}

	[Fact]
	public void GetService_ForAFileWithoutAProject_UsesItsFolder_AlsoForTheRelativeNameOfAnUnsavedOne()
	{
		var folder = Path.Combine(Path.GetTempPath(), "LspUnsaved-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(folder);
		try {
			var root = typeof(LspServiceManager).GetMethod("FindWorkspaceRoot", BindingFlags.Static | BindingFlags.NonPublic)!;
			Assert.Equal(folder, root.Invoke(null, new object[] { Path.Combine(folder, "Page.xaml") }));
			// Relative to the current directory, which stays as it is: other tests run beside this one.
			var unsaved = Path.GetRelativePath(Environment.CurrentDirectory, Path.Combine(folder, "Page (unsaved).xaml"));
			Assert.Equal(folder, root.Invoke(null, new object[] { unsaved }));

			var spec = new LspServerLaunchSpec("xaml", "dotnet", "exec", "ls.dll", "--unsaved");
			Assert.NotNull(LspServiceManager.GetService(unsaved, spec));
			Assert.Same(LspServiceManager.GetService(unsaved, spec), LspServiceManager.GetService(Path.GetFullPath(unsaved), spec));
		} finally {
			Directory.Delete(folder, recursive: true);
		}
	}

	[Fact]
	public void GetService_WithDifferentClientHandlers_DoesNotShareService()
	{
		var workspace = Path.Combine(Path.GetTempPath(), "LspHandlerWorkspace-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(workspace);
		try {
			File.WriteAllText(Path.Combine(workspace, "App.csproj"), "<Project />");
			var first = new LspServerLaunchSpec("razor", "node", Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js"));
			var second = new LspServerLaunchSpec("razor", "node", Path.Combine(AppContext.BaseDirectory, "LspRequestFixture.js")) {
				ClientRequestHandlers = new Dictionary<string, Func<JsonElement, CancellationToken, Task<JsonElement?>>> { ["razor/updateHtml"] = (_, _) => Task.FromResult<JsonElement?>(null) }
			};
			Assert.NotSame(LspServiceManager.GetService(Path.Combine(workspace, "a.razor"), first), LspServiceManager.GetService(Path.Combine(workspace, "b.razor"), second));
		} finally { Directory.Delete(workspace, recursive: true); }
	}
}
