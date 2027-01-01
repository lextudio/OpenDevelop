using System.Text.Json;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The editor features of <see cref="LspLanguageService"/> against a server with one fixed answer for each.</summary>
public sealed class LspFeatureTests : IAsyncLifetime
{
	static readonly DocumentId Document = new(Path.Combine(Path.GetTempPath(), "Feature.test"));
	const string Text = "call(one, two)\nsecond line\nthird\n";
	readonly CancellationToken token = TestContext.Current.CancellationToken;
	readonly RecordingUserInterface ui = new();
	LspLanguageService service = null!;
	string node = null!;

	public async ValueTask InitializeAsync()
	{
		node = NodeRuntimeLocator.TryFindNode()!;
		Assert.SkipUnless(node != null, "Node is required for the LSP protocol fixture.");
		LspLanguageService.UserInterface = ui;
		service = await StartAsync(null);
	}

	async Task<LspLanguageService> StartAsync(JsonElement? settings, LspServerLaunchSpec? spec = null)
	{
		var started = new LspLanguageService(spec ?? new LspServerLaunchSpec("test", node, null, Path.Combine(AppContext.BaseDirectory, "LspFeatureFixture.js")) {
			Settings = settings,
		}, new Uri(Path.GetTempPath()).AbsoluteUri);
		await started.UpsertDocumentAsync(Document, Text, token);
		return started;
	}

	/// <summary>What the server asked the editor once it opened the document, and what it was told.</summary>
	async Task<JsonElement> AskedAsync(LspLanguageService server)
	{
		JsonElement asked = default;
		for (int i = 0; i < 100; i++) {
			asked = (await server.RequestDocumentAsync(Document, Text, "test/asked", JsonSerializer.SerializeToElement(new { }), token))!.Value;
			if (asked.TryGetProperty("done", out _))
				break;
			await Task.Delay(50, token);
		}
		Assert.True(asked.GetProperty("done").GetBoolean());
		return asked;
	}

	public async ValueTask DisposeAsync()
	{
		LspLanguageService.UserInterface = null;
		if (service != null)
			await service.DisposeAsync();
	}

	[Fact]
	public void ListOpensAtTheWordMostItemsReplace()
	{
		var word = new TextSpan(new TextPosition(1, 6), new TextPosition(1, 7));
		var withPoint = new TextSpan(new TextPosition(1, 5), new TextPosition(1, 7));
		CompletionItem plain = new("push"), symbol = new("Symbol") { ReplacementSpan = withPoint }, other = new("map") { ReplacementSpan = word };

		Assert.Null(LspLanguageService.CommonSpan([plain, plain, symbol]));
		Assert.Null(LspLanguageService.CommonSpan([other, symbol]));
		Assert.Null(LspLanguageService.CommonSpan([]));
		Assert.Equal(word, LspLanguageService.CommonSpan([other, other, plain]));
	}

	[Fact]
	public async Task CompletionItemsKeepWhatTheServerSays()
	{
		Assert.Equal(new[] { '$' }, service.CompletionTriggerCharacters);
		var list = await service.GetCompletionsAsync(Document, 4, '$', token);

		Assert.True(list.IsIncomplete);
		Assert.Equal(new TextSpan(new TextPosition(1, 1), new TextPosition(1, 5)), list.ReplacementSpan);
		var second = list.Items[0];
		var first = list.Items[1];
		Assert.Equal(("second", "second-item", "second", "Method", false), (second.DisplayText, second.InsertionText, second.FilterText, second.Glyph, second.IsSnippet));
		Assert.Equal(("first", "first(${1:x})$0", "$call", "Keyword", true), (first.DisplayText, first.InsertionText, first.FilterText, first.Glyph, first.IsSnippet));
		Assert.Equal(("kind 2", true, "a\\*b"), (first.Description, first.Preselect, first.Documentation));
		Assert.Equal("kind 1", (await service.GetCompletionsAsync(Document, 4, 'x', token)).Items[1].Description);

		Assert.Equal(("(x)", "mod", true), (second.LabelDetail, second.LabelDescription, second.IsDeprecated));
		Assert.Equal((null, "kind 2", false), (first.LabelDetail, first.LabelDescription, first.IsDeprecated));
		Assert.Equal((".", null, "(;"), (second.CommitCharacters, first.CommitCharacters, list.CommitCharacters));
		Assert.Equal(new TextSpan(new TextPosition(1, 1), new TextPosition(1, 10)), second.TabReplacementSpan);
		Assert.Null(first.TabReplacementSpan);
		var whole = await service.ResolveCompletionAsync(second, token);
		Assert.Equal((second.CommitCharacters, second.TabReplacementSpan), (whole.CommitCharacters, whole.TabReplacementSpan));
		Assert.Equal(("(x)", "mod", true), (whole.LabelDetail, whole.LabelDescription, whole.IsDeprecated));

		var resolved = await service.ResolveCompletionAsync(first, token);
		Assert.Equal("**resolved**", resolved.Documentation);
		Assert.Equal("import\n", Assert.Single(resolved.AdditionalEdits!).NewText);
		Assert.Equal(first.InsertionText, resolved.InsertionText);
	}

	/// <summary>StreamJsonRpc has another exception for the code -32602 than for a failure of the method.</summary>
	[Fact]
	public async Task ARequestThatTheServerRefuses_HasNoResult()
		=> Assert.Empty(await service.FormatAsync(Document, null, token));

	[Fact]
	public async Task SignatureHelpFindsTheActiveParameter()
	{
		Assert.Equal(new[] { '(', ',' }, service.SignatureTriggerCharacters.Order());
		var help = await service.GetSignatureHelpAsync(Document, 5, token);

		Assert.Equal(1, help!.ActiveSignature);
		Assert.Equal(0, help.Signatures[0].ParameterLength);
		var named = help.Signatures[1];
		Assert.Equal(("one", "Calls.", "The one\\."), (named.Label.Substring(named.ParameterStart, named.ParameterLength), named.Documentation, named.ParameterDocumentation));
		Assert.Equal((5, 1), (help.Signatures[2].ParameterStart, help.Signatures[2].ParameterLength));
	}

	[Fact]
	public async Task TextDecorations()
	{
		Assert.Equal(new[] { 1, 2 }, (await service.GetDocumentHighlightsAsync(Document, 1, token)).Select(s => s.Start.Line));

		var foldings = await service.GetFoldingRangesAsync(Document, token);
		Assert.Equal(new TextSpan(new TextPosition(1, int.MaxValue), new TextPosition(3, int.MaxValue)), foldings![0]);
		Assert.Equal(new TextSpan(new TextPosition(2, 4), new TextPosition(3, 3)), foldings[1]);

		var hints = await service.GetInlayHintsAsync(Document, token);
		Assert.Equal(new[] { ("first:", true, 6), ("second:", false, 11) }, hints.Select(h => (h.Text, h.PaddingRight, h.Position.Column)));

		var links = await service.GetDocumentLinksAsync(Document, token);
		Assert.Equal("https://example.com/", await service.ResolveDocumentLinkAsync(links[0], token));
		Assert.Null(links[1].Target);
		Assert.Equal(new Uri(Document.FileName).AbsoluteUri, await service.ResolveDocumentLinkAsync(links[1], token));
	}

	[Fact]
	public async Task Navigation()
	{
		Assert.Equal((Document.FileName, 2), Place(Assert.Single(await service.GoToImplementationAsync(Document, 1, token))));
		Assert.Equal((Document.FileName, 3), Place(Assert.Single(await service.GoToTypeDefinitionAsync(Document, 1, token))));

		// A caller stands once for each of its calls, at the call.
		var callers = await service.GetCallHierarchyAsync(Document, 1, incoming: true, token);
		Assert.Equal("call", callers!.Subject);
		Assert.Equal(new[] { ("caller of call", 2, 3), ("caller of call", 3, 1) }, callers.Nodes.Select(n => (n.Name, n.Target.Position.Line, n.Target.Position.Column)));
		Assert.Equal("callee", Assert.Single((await service.GetCallHierarchyAsync(Document, 1, incoming: false, token))!.Nodes).Name);
		Assert.Equal("Base", Assert.Single((await service.GetBaseSymbolsAsync(Document, 1, token))!.Nodes).Name);
		Assert.Equal("Derived", Assert.Single((await service.GetDerivedSymbolsAsync(Document, 1, token))!.Nodes).Name);

		var symbol = Assert.Single(await service.FindWorkspaceSymbolsAsync("my", token));
		Assert.Equal(("mySymbol", "box", 2), (symbol.Name, symbol.Container, symbol.Target.Position.Line));

		static (string, int) Place(NavigationTarget target) => (target.FileName, target.Position.Line);
	}

	/// <summary>The editor's context menu shows Go to Definition, Rename and Find References for it.</summary>
	[Fact]
	public async Task ANameWithADefinitionIsASymbol()
	{
		int second = Text.IndexOf("second", StringComparison.Ordinal);
		var kind = await service.GetSymbolKindAsync(Document, second + 2, token);
		Assert.Equal((true, false, false, true), (kind!.IsLocal, kind.IsMember, kind.IsType, kind.HasSourceLocation));
		Assert.Null(await service.GetSymbolKindAsync(Document, 1, token));
		// Between "," and the space: no word.
		Assert.Null(await service.GetSymbolKindAsync(Document, Text.IndexOf(", ", StringComparison.Ordinal) + 1, token));
	}

	/// <summary>Optional in the protocol, but there are servers that fail without it.</summary>
	[Fact]
	public async Task TheServerIsToldWhoItsClientIs()
	{
		var client = (await AskedAsync(service)).GetProperty("client");
		Assert.Equal("OpenDevelop", client.GetProperty("name").GetString());
		Assert.NotEmpty(client.GetProperty("version").GetString()!);
	}

	[Fact]
	public async Task EditsAndHover()
	{
		Assert.Equal("}4", Assert.Single(await service.FormatOnTypeAsync(Document, 1, '}', token)).NewText);
		Assert.Empty(await service.FormatOnTypeAsync(Document, 1, 'x', token));
		// A server that formats on Enter is asked for that too.
		var options = new TypingOptions(InsertBlockEnd: true, UseTabs: false, IndentationSize: 4);
		Assert.Equal(['\n'], service.TypingCharacters);
		Assert.Equal("\n4", Assert.Single((await service.CompleteTypingAsync(Document, 1, '\n', options, token))!.Edits).NewText);

		// Two entries for one document, then one with a file operation, which is refused as a whole.
		Assert.Equal(2, Assert.Single(await service.RenameSymbolAsync(Document, 1, "name", token)).Value.Count);
		Assert.Empty(await service.RenameSymbolAsync(Document, 1, "move", token));

		var plain = await service.GetQuickInfoAsync(Document, 1, token);
		Assert.Equal(("a*b*", false), (plain!.Text, plain.IsMarkdown));
		var marked = await service.GetQuickInfoAsync(Document, 16, token);
		Assert.Equal(("```js\nlet a\n```\n\ntext", true), (marked!.Text, marked.IsMarkdown));
	}

	[Fact]
	public async Task ServerRequestsAreAnswered()
	{
		JsonElement asked = await AskedAsync(service);
		// Without settings: none are sent, and every section is "not set".
		Assert.False(asked.TryGetProperty("settings", out _));
		Assert.Equal("[null,null,null,null]", asked.GetProperty("configuration").GetRawText());
		Assert.Equal("Two", asked.GetProperty("choice").GetProperty("title").GetString());
		Assert.True(asked.GetProperty("shown").GetProperty("success").GetBoolean());
		Assert.Equal(JsonValueKind.Null, asked.GetProperty("create").ValueKind);
		Assert.Equal(new[] { "message test: broken True", "begin Loading", "report  0.1", "report half 0.5", "end",
			"choose Which? One,Two", "show " + Document.FileName + " 2" }, ui.Log);

		await service.NotifySavedAsync(Document.FileName);
		asked = (await service.RequestDocumentAsync(Document, Text, "test/asked", JsonSerializer.SerializeToElement(new { }), token))!.Value;
		Assert.Equal(Text, asked.GetProperty("saved").GetString());
	}

	[Fact]
	public async Task SettingsAreSentAndAnswerTheServersQuestions()
	{
		var settings = JsonSerializer.SerializeToElement(new { a = new { x = 1, y = "two" }, c = true });
		await using var server = await StartAsync(settings);

		JsonElement asked = await AskedAsync(server);
		Assert.Equal(settings.GetRawText(), asked.GetProperty("settings").GetRawText());
		// a, a.x (a dotted section is a nested one), b (missing) and no section (all of them).
		Assert.Equal("[{\"x\":1,\"y\":\"two\"},1,null," + settings.GetRawText() + "]", asked.GetProperty("configuration").GetRawText());
	}

	[Fact]
	public async Task FolderSettingsAreWorkspaceFoldersAndAnswerTheirScopes()
	{
		string root = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
		string project = Path.Combine(root, "od-project"), inner = Path.Combine(project, "inner");
		var settings = JsonSerializer.SerializeToElement(new Dictionary<string, object> {
			["a"] = 1,
			["$folders"] = new Dictionary<string, object> { [project] = new { a = 2 }, [inner] = new { a = 3 } },
		});
		await using var server = await StartAsync(settings);

		JsonElement asked = await AskedAsync(server);
		// $folders is the IDE's own: the server is told the rest.
		Assert.Equal("{\"a\":1}", asked.GetProperty("settings").GetRawText());
		Assert.Equal("[1,null,null,{\"a\":1}]", asked.GetProperty("configuration").GetRawText());
		var folders = asked.GetProperty("folders").EnumerateArray().Select(f => new Uri(f.GetString()!).LocalPath).ToArray();
		Assert.Equal(new[] { project, inner }, folders.Skip(1).Select(Path.TrimEndingDirectorySeparator));
		// The root has the settings for no folder; each folder, and a file in it, its innermost folder's.
		Assert.Equal("[1,2,3,3]", asked.GetProperty("scoped").GetRawText());
	}

	[Fact]
	public async Task ChangedSettingsAreToldToTheRunningServer()
	{
		var spec = new LspServerLaunchSpec("test", node, null, Path.Combine(AppContext.BaseDirectory, "LspFeatureFixture.js")) {
			Settings = JsonSerializer.SerializeToElement(new { a = 1 }),
		};
		await using var server = await StartAsync(null, spec);
		await AskedAsync(server);

		// LspServiceManager.SetSettings replaces the shared spec's settings, then tells each running server.
		var changed = JsonSerializer.SerializeToElement(new { a = 2 });
		spec.Settings = changed;
		await server.NotifySettingsChangedAsync();
		string? told = null;
		for (int i = 0; i < 100 && told != changed.GetRawText(); i++) {
			told = (await AskedAsync(server)).GetProperty("settings").GetRawText();
			if (told != changed.GetRawText())
				await Task.Delay(50, token);
		}
		Assert.Equal(changed.GetRawText(), told);
	}

	[Theory]
	[InlineData("plain", "plain:-1")]
	[InlineData("a(${1:x}, $2)$0", "a(:-1|x:1|, :-1|:2|):-1|:0")]
	[InlineData("${1|red,green|} \\$5 ${NAME:def} $", "red:1| $5 :-1|def:-1| $:-1")]
	[InlineData("${1:outer ${2:inner} \\} end}", "outer inner } end:1")]
	[InlineData("${NAME/(.*)/x/}z", ":-1|z:-1")]
	public void SnippetsAreParsed(string snippet, string expected)
		=> Assert.Equal(expected, string.Join("|", LspSnippet.Parse(snippet).Select(part => part.Text + ":" + part.TabStop)));

	sealed class RecordingUserInterface : ILspUserInterface, ILspProgress
	{
		public readonly List<string> Log = new();

		void Add(string entry) { lock (Log) Log.Add(entry); }
		public void ShowMessage(string languageId, string message, bool isProblem) => Add($"message {languageId}: {message} {isProblem}");
		public Task<int> ChooseAsync(string languageId, string message, IReadOnlyList<string> actions) { Add($"choose {message} {string.Join(",", actions)}"); return Task.FromResult(1); }
		public Task<bool> ShowDocumentAsync(string fileNameOrUri, bool external, TextPosition? position) { Add($"show {fileNameOrUri} {position?.Line}"); return Task.FromResult(true); }
		public ILspProgress BeginProgress(string title) { Add("begin " + title); return this; }
		public void Report(string? message, double? fraction) => Add(FormattableString.Invariant($"report {message} {fraction}"));
		public void Dispose() => Add("end");
	}
}
