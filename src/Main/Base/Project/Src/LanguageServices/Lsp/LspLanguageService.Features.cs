#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using StreamJsonRpc;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
	// ILanguageServerFeatures: the editor features beyond ILanguageService. Each asks the server only when its
	// initialize answer declares the provider.
	partial class LspLanguageService
	{
		JsonElement _capabilities;
		string? _allCommitCharacters;
		IReadOnlyCollection<char> _completionTriggers = Array.Empty<char>(), _signatureTriggers = Array.Empty<char>(), _formattingTriggers = Array.Empty<char>();
		bool _resolvesCompletions, _resolvesLinks, _wantsSaves, _wantsSavedText;

		public IReadOnlyCollection<char> CompletionTriggerCharacters => _completionTriggers;
		public IReadOnlyCollection<char> SignatureTriggerCharacters => _signatureTriggers;
		public IReadOnlyCollection<char> FormattingTriggerCharacters => _formattingTriggers;
		/// <summary>Enter, for a server that formats on it. The other characters it names go through <see cref="FormatOnTypeAsync"/> already.</summary>
		public IReadOnlyCollection<char> TypingCharacters => _formattingTriggers.Contains('\n') ? new[] { '\n' } : Array.Empty<char>();

		void ReadFeatureCapabilities(JsonElement initializeResult)
		{
			_capabilities = initializeResult.ValueKind == JsonValueKind.Object && initializeResult.TryGetProperty("capabilities", out var capabilities)
				? capabilities.Clone() : default;
			var completion = Provider("completionProvider");
			_completionTriggers = Characters(completion, "triggerCharacters");
			_allCommitCharacters = CommitCharacters(completion, "allCommitCharacters");
			_resolvesCompletions = GetBool(completion, "resolveProvider");
			var signature = Provider("signatureHelpProvider");
			_signatureTriggers = Characters(signature, "triggerCharacters").Concat(Characters(signature, "retriggerCharacters")).ToHashSet();
			_resolvesLinks = GetBool(Provider("documentLinkProvider"), "resolveProvider");
			var typing = Provider("documentOnTypeFormattingProvider");
			_formattingTriggers = Characters(typing, "moreTriggerCharacter")
				.Concat(GetString(typing, "firstTriggerCharacter") is { Length: 1 } first ? first : string.Empty).ToHashSet();
			// "save" is a boolean or { includeText }. A plain TextDocumentSyncKind number says nothing about it: no notification.
			var sync = Provider("textDocumentSync");
			var save = sync.ValueKind == JsonValueKind.Object && sync.TryGetProperty("save", out var value) ? value : default;
			_wantsSaves = save.ValueKind is JsonValueKind.True or JsonValueKind.Object;
			_wantsSavedText = GetBool(save, "includeText");

			static HashSet<char> Characters(JsonElement provider, string name)
				=> Items(provider, name).Where(c => c.ValueKind == JsonValueKind.String && c.GetString()!.Length == 1).Select(c => c.GetString()![0]).ToHashSet();
		}

		JsonElement Provider(string name)
			=> _capabilities.ValueKind == JsonValueKind.Object && _capabilities.TryGetProperty(name, out var value) ? value : default;

		/// <summary>A provider is <c>true</c> or an object of options.</summary>
		bool Has(string provider) => Provider(provider).ValueKind is JsonValueKind.True or JsonValueKind.Object;

		/// <summary>Sends a request; null when the server has no such provider, refuses it, is gone, or answers null.</summary>
		async Task<JsonElement?> AskAsync(string? provider, string method, object parameters, CancellationToken cancellationToken)
		{
			if (_unavailable || _rpc is not { } rpc || provider != null && !Has(provider))
				return null;
			try
			{
				var result = await rpc.InvokeWithParameterObjectAsync<JsonElement>(method, parameters, cancellationToken).ConfigureAwait(false);
				return result.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : result;
			}
			catch (Exception ex) when (ex is RemoteRpcException or ObjectDisposedException)
			{
				return null;
			}
		}

		/// <summary><see cref="AskAsync"/> about a place in an open document.</summary>
		async Task<JsonElement?> AskAtAsync(string provider, string method, DocumentId documentId, int offset, CancellationToken cancellationToken)
			=> TryGetOpenText(documentId, out var uri, out var text)
				? await AskAsync(provider, method, new { textDocument = new { uri }, position = ToLspPosition(text, offset) }, cancellationToken).ConfigureAwait(false)
				: null;

		bool TryGetOpenText(DocumentId documentId, out string uri, out string text)
		{
			uri = ToUri(documentId.FileName);
			bool isOpen = _openDocuments.TryGetValue(uri, out var open);
			text = open?.Text ?? string.Empty;
			return isOpen;
		}

		#region Completion
		public Task<CompletionResult> GetCompletionsAsync(DocumentId documentId, int offset, char typedCharacter, CancellationToken cancellationToken)
			=> RequestCompletionsAsync(documentId, offset, typedCharacter, cancellationToken);

		async Task<CompletionResult> RequestCompletionsAsync(DocumentId documentId, int offset, char? typedCharacter, CancellationToken cancellationToken)
		{
			if (!TryGetOpenText(documentId, out var uri, out var text))
				return CompletionResult.Empty;
			// The Razor server answers nothing without the context, which the protocol makes optional. 1: invoked, 2: by one of
			// the server's own trigger characters.
			object context = typedCharacter is { } typed && _completionTriggers.Contains(typed)
				? new { triggerKind = 2, triggerCharacter = typed.ToString() } : new { triggerKind = 1 };
			// Asked without looking at completionProvider: servers that register it later were always asked.
			var result = await AskAsync(null, "textDocument/completion",
				new { textDocument = new { uri }, position = ToLspPosition(text, offset), context }, cancellationToken).ConfigureAwait(false);
			if (result is not { } list || !TryGetItemsArray(list, out var array))
				return CompletionResult.Empty;

			var items = array.EnumerateArray().Select(ConvertCompletionItem).ToArray();
			return new CompletionResult(items, CommonSpan(items)) {
				IsIncomplete = GetBool(list, "isIncomplete"),
				// Only the server knows which keys end a word of its language: one that names none (F#) has none, and Tab, Enter
				// and the mouse take an item. A space would otherwise turn the new name in "fun r ->" into the best match for it.
				CommitCharacters = _allCommitCharacters ?? string.Empty,
				EnterLeavesFullWord = true
			};
		}

		/// <summary>The word the items replace, at which the list opens; they nearly always agree on it. Null, the word in front of
		/// the caret, when they do not, or when most name no range: for an array the TypeScript server gives one to "[Symbol]"
		/// alone, which also replaces the point.</summary>
		internal static TextSpan? CommonSpan(IReadOnlyCollection<CompletionItem> items)
		{
			var spans = items.Where(item => item.ReplacementSpan != null).Select(item => item.ReplacementSpan!.Value).ToArray();
			return spans.Length * 2 >= items.Count && spans.Distinct().Take(2).Count() == 1 ? spans[0] : null;
		}

		CompletionItem ConvertCompletionItem(JsonElement token)
		{
			var label = GetString(token, "label") ?? string.Empty;
			var insertText = GetString(token, "insertText") ?? label;
			TextSpan? span = null, tabSpan = null;
			if (token.TryGetProperty("textEdit", out var edit) && edit.ValueKind == JsonValueKind.Object)
			{
				insertText = GetString(edit, "newText") ?? insertText;
				if (edit.TryGetProperty("range", out var range) || edit.TryGetProperty("insert", out range))
					span = ConvertRange(range);
				if (edit.TryGetProperty("replace", out var replace))
					tabSpan = ConvertRange(replace);
			}
			return new CompletionItem(label, insertText, GetString(token, "detail"), CompletionGlyph(GetInt(token, "kind")))
			{
				FilterText = GetString(token, "filterText") ?? label,
				SortText = GetString(token, "sortText") ?? label,
				Preselect = GetBool(token, "preselect"),
				ReplacementSpan = span,
				IsSnippet = GetInt(token, "insertTextFormat") == 2,
				AdditionalEdits = AdditionalEdits(token),
				Documentation = Markup(token, "documentation"),
				ResolveData = _resolvesCompletions ? token : null,
				LabelDetail = LabelDetails(token, "detail"),
				LabelDescription = LabelDetails(token, "description") ?? FirstLine(GetString(token, "detail")),
				// The tag is the newer form of the property.
				CommitCharacters = CommitCharacters(token, "commitCharacters"),
				TabReplacementSpan = tabSpan,
				NeedsImport = token.TryGetProperty("additionalTextEdits", out var edits) && edits.ValueKind == JsonValueKind.Array && edits.GetArrayLength() > 0,
				IsDeprecated = GetBool(token, "deprecated") || Items(token, "tags").Any(tag => tag.ValueKind == JsonValueKind.Number && tag.GetInt32() == 1),
			};
		}

		static string? CommitCharacters(JsonElement owner, string name)
			=> owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
				? string.Concat(list.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()).Where(c => c!.Length == 1)) : null;

		static string? LabelDetails(JsonElement item, string name)
			=> item.TryGetProperty("labelDetails", out var details) && details.ValueKind == JsonValueKind.Object && GetString(details, name) is { Length: > 0 } text ? text : null;

		static string? FirstLine(string? text)
			=> string.IsNullOrWhiteSpace(text) ? null : text.Trim().Split('\n')[0].TrimEnd();

		static IReadOnlyList<TextEdit>? AdditionalEdits(JsonElement item)
			=> Items(item, "additionalTextEdits").Select(ConvertLspTextEdit).ToArray() is { Length: > 0 } edits ? edits : null;

		public async Task<CompletionItem> ResolveCompletionAsync(CompletionItem item, CancellationToken cancellationToken)
		{
			if (item.ResolveData is not JsonElement token
				|| await AskAsync(null, "completionItem/resolve", token, cancellationToken).ConfigureAwait(false) is not { ValueKind: JsonValueKind.Object } resolved)
				return item;
			// Only what may be filled in later: the protocol forbids a change of the text or its place.
			return new CompletionItem(item.DisplayText, item.InsertionText, GetString(resolved, "detail") ?? item.Description, item.Glyph, item.Tags)
			{
				FilterText = item.FilterText,
				SortText = item.SortText,
				Preselect = item.Preselect,
				ReplacementSpan = item.ReplacementSpan,
				IsSnippet = item.IsSnippet,
				AdditionalEdits = AdditionalEdits(resolved) ?? item.AdditionalEdits,
				Documentation = Markup(resolved, "documentation") ?? item.Documentation,
				LabelDetail = item.LabelDetail,
				LabelDescription = item.LabelDescription,
				IsDeprecated = item.IsDeprecated,
				CommitCharacters = item.CommitCharacters,
				TabReplacementSpan = item.TabReplacementSpan,
				NeedsImport = item.NeedsImport,
			};
		}

		/// <summary>CompletionItemKind as a name <see cref="LanguageServiceCompletionImages"/> has an icon for; null for the kinds without one.</summary>
		static string? CompletionGlyph(int kind) => kind switch
		{
			2 or 3 or 4 => "Method", // method, function, constructor
			5 => "Field",
			6 => "Local",
			7 or 25 => "Class", // type parameter
			8 => "Interface",
			9 => "Namespace", // module
			10 => "Property",
			12 => "Value",
			13 => "Enum",
			14 => "Keyword",
			20 => "EnumMember",
			21 => "Constant",
			22 => "Struct",
			23 => "Event",
			_ => null
		};
		#endregion

		public async Task<SignatureHelpResult?> GetSignatureHelpAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
		{
			if (await AskAtAsync("signatureHelpProvider", "textDocument/signatureHelp", documentId, offset, cancellationToken).ConfigureAwait(false) is not { } help)
				return null;
			var signatures = Items(help, "signatures").Select(signature => {
				var label = GetString(signature, "label") ?? string.Empty;
				var parameters = Items(signature, "parameters").ToArray();
				var active = signature.TryGetProperty("activeParameter", out _) ? GetInt(signature, "activeParameter") : GetInt(help, "activeParameter");
				if (active < 0 || active >= parameters.Length)
					return new SignatureInfo(label, Markup(signature, "documentation"), 0, 0, null);
				var (start, length) = FindParameter(label, parameters, active);
				return new SignatureInfo(label, Markup(signature, "documentation"), start, length, Markup(parameters[active], "documentation"));
			}).ToArray();
			return signatures.Length == 0 ? null : new SignatureHelpResult(signatures, Math.Clamp(GetInt(help, "activeSignature"), 0, signatures.Length - 1));
		}

		/// <summary>Where a parameter stands in its signature: its label is either two offsets or a part of the text, which is
		/// looked for after the parameters before it, since one name can be part of another.</summary>
		static (int Start, int Length) FindParameter(string signature, JsonElement[] parameters, int active)
		{
			int from = Math.Max(0, signature.IndexOf('('));
			for (int i = 0; ; i++)
			{
				if (!parameters[i].TryGetProperty("label", out var label))
					return (0, 0);
				if (label.ValueKind == JsonValueKind.Array)
				{
					if (i < active)
						continue;
					var offsets = label.EnumerateArray().Select(o => o.GetInt32()).ToArray();
					return offsets.Length == 2 && offsets[0] >= 0 && offsets[0] <= offsets[1] && offsets[1] <= signature.Length
						? (offsets[0], offsets[1] - offsets[0]) : (0, 0);
				}
				var name = label.GetString() ?? string.Empty;
				int start = signature.IndexOf(name, from, StringComparison.Ordinal);
				if (start < 0)
					return (0, 0);
				if (i == active)
					return (start, name.Length);
				from = start + name.Length;
			}
		}

		public async Task<IReadOnlyList<TextSpan>> GetDocumentHighlightsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
			=> Ranges(await AskAtAsync("documentHighlightProvider", "textDocument/documentHighlight", documentId, offset, cancellationToken).ConfigureAwait(false));

		public async Task<IReadOnlyList<TextSpan>?> GetFoldingRangesAsync(DocumentId documentId, CancellationToken cancellationToken)
		{
			if (!Has("foldingRangeProvider") || !TryGetOpenText(documentId, out var uri, out _))
				return null;
			var result = await AskAsync("foldingRangeProvider", "textDocument/foldingRange", new { textDocument = new { uri } }, cancellationToken).ConfigureAwait(false);
			if (result is not { ValueKind: JsonValueKind.Array } ranges)
				return null;
			// Without characters, a range goes from the end of its first line to the end of its last one.
			return ranges.EnumerateArray().Select(range => new TextSpan(
				new TextPosition(GetInt(range, "startLine") + 1, range.TryGetProperty("startCharacter", out _) ? GetInt(range, "startCharacter") + 1 : int.MaxValue),
				new TextPosition(GetInt(range, "endLine") + 1, range.TryGetProperty("endCharacter", out _) ? GetInt(range, "endCharacter") + 1 : int.MaxValue))).ToArray();
		}

		public async Task<IReadOnlyList<InlayHint>> GetInlayHintsAsync(DocumentId documentId, CancellationToken cancellationToken)
		{
			if (!TryGetOpenText(documentId, out var uri, out var text))
				return Array.Empty<InlayHint>();
			var result = await AskAsync("inlayHintProvider", "textDocument/inlayHint", new {
				textDocument = new { uri },
				range = new { start = new { line = 0, character = 0 }, end = ToLspPosition(text, text.Length) }
			}, cancellationToken).ConfigureAwait(false);
			return Elements(result).Where(hint => hint.TryGetProperty("position", out _)).Select(hint => new InlayHint(
				ConvertPosition(hint.GetProperty("position")),
				// The label is the text or a list of parts, each with its "value".
				GetString(hint, "label") ?? string.Concat(Items(hint, "label").Select(part => GetString(part, "value"))),
				GetBool(hint, "paddingLeft"), GetBool(hint, "paddingRight"), Markup(hint, "tooltip"))).Where(hint => hint.Text.Length > 0).ToArray();
		}

		public async Task<IReadOnlyList<DocumentLink>> GetDocumentLinksAsync(DocumentId documentId, CancellationToken cancellationToken)
		{
			if (!TryGetOpenText(documentId, out var uri, out _))
				return Array.Empty<DocumentLink>();
			var result = await AskAsync("documentLinkProvider", "textDocument/documentLink", new { textDocument = new { uri } }, cancellationToken).ConfigureAwait(false);
			return Elements(result)
				.Where(link => link.TryGetProperty("range", out _) && (_resolvesLinks || GetString(link, "target") != null))
				.Select(link => new DocumentLink(ConvertRange(link.GetProperty("range")), GetString(link, "target"), GetString(link, "tooltip"), link)).ToArray();
		}

		public async Task<string?> ResolveDocumentLinkAsync(DocumentLink link, CancellationToken cancellationToken)
		{
			if (link.Target != null || !_resolvesLinks || link.Data is not JsonElement data)
				return link.Target;
			return await AskAsync(null, "documentLink/resolve", data, cancellationToken).ConfigureAwait(false) is { } resolved ? GetString(resolved, "target") : null;
		}

		#region Navigation
		public async Task<IReadOnlyList<NavigationTarget>> GoToImplementationAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
			=> Targets(await AskAtAsync("implementationProvider", "textDocument/implementation", documentId, offset, cancellationToken).ConfigureAwait(false));

		public async Task<IReadOnlyList<NavigationTarget>> GoToTypeDefinitionAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
			=> await InProjectSourceAsync(Targets(await AskAtAsync("typeDefinitionProvider", "textDocument/typeDefinition", documentId, offset, cancellationToken).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);

		Task<IReadOnlyList<NavigationTarget>> InProjectSourceAsync(IReadOnlyList<NavigationTarget> targets, CancellationToken cancellationToken)
			=> _spec.LanguageId == "fsharp" ? FSharpDecompiledTargets.ToProjectSourceAsync(targets, cancellationToken) : Task.FromResult(targets);

		static IReadOnlyList<NavigationTarget> Targets(JsonElement? result)
			=> result is { ValueKind: JsonValueKind.Object } single ? new[] { ConvertDefinitionResult(single) } : Elements(result).Select(ConvertDefinitionResult).ToArray();

		public Task<SymbolHierarchyResult?> GetCallHierarchyAsync(DocumentId documentId, int offset, bool incoming, CancellationToken cancellationToken)
			=> GetHierarchyAsync(documentId, offset, "callHierarchyProvider", "textDocument/prepareCallHierarchy",
				incoming ? "callHierarchy/incomingCalls" : "callHierarchy/outgoingCalls", incoming ? "from" : "to", cancellationToken);

		Task<SymbolHierarchyResult?> GetTypeHierarchyAsync(DocumentId documentId, int offset, string method, CancellationToken cancellationToken)
			=> GetHierarchyAsync(documentId, offset, "typeHierarchyProvider", "textDocument/prepareTypeHierarchy", method, null, cancellationToken);

		/// <summary>The item at the caret, then the items one step away from it. A call is wrapped in an object that also has its
		/// ranges: an incoming one leads to where the call stands, not to the start of the calling function.</summary>
		async Task<SymbolHierarchyResult?> GetHierarchyAsync(DocumentId documentId, int offset, string provider, string prepare, string method, string? wrapper, CancellationToken cancellationToken)
		{
			var prepared = Elements(await AskAtAsync(provider, prepare, documentId, offset, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
			if (prepared.ValueKind != JsonValueKind.Object)
				return null;
			var related = await AskAsync(provider, method, new { item = prepared }, cancellationToken).ConfigureAwait(false);
			var nodes = new List<SymbolNavigationNode>();
			foreach (var entry in Elements(related))
			{
				var item = entry;
				if (wrapper != null && !entry.TryGetProperty(wrapper, out item))
					continue;
				var target = ConvertHierarchyTarget(item);
				var calls = wrapper == "from" ? Items(entry, "fromRanges").Select(ConvertRange).ToArray() : Array.Empty<TextSpan>();
				if (calls.Length == 0)
					nodes.Add(Node(item, target));
				foreach (var call in calls)
					nodes.Add(Node(item, new NavigationTarget(target.FileName, call.Start, call)));
			}
			return new SymbolHierarchyResult(GetString(prepared, "name") ?? string.Empty, nodes);

			static SymbolNavigationNode Node(JsonElement item, NavigationTarget target)
				=> new(GetString(item, "name") ?? string.Empty, ConvertSymbolKind(GetInt(item, "kind")), target, container: GetString(item, "detail"));
		}

		static NavigationTarget ConvertHierarchyTarget(JsonElement item)
		{
			var span = item.TryGetProperty("selectionRange", out var range) || item.TryGetProperty("range", out range) ? ConvertRange(range) : default;
			return new NavigationTarget(FromUri(GetString(item, "uri") ?? string.Empty), span.Start, span);
		}

		public async Task<IReadOnlyList<SymbolNavigationNode>> FindWorkspaceSymbolsAsync(string query, CancellationToken cancellationToken)
		{
			var result = await AskAsync("workspaceSymbolProvider", "workspace/symbol", new { query }, cancellationToken).ConfigureAwait(false);
			return Elements(result).Where(symbol => symbol.TryGetProperty("location", out _)).Select(symbol => new SymbolNavigationNode(
				GetString(symbol, "name") ?? string.Empty, ConvertSymbolKind(GetInt(symbol, "kind")),
				ConvertDefinitionResult(symbol.GetProperty("location")), container: GetString(symbol, "containerName"))).ToArray();
		}
		#endregion

		public async Task<IReadOnlyList<TextEdit>> FormatOnTypeAsync(DocumentId documentId, int offset, char typedCharacter, CancellationToken cancellationToken)
		{
			if (!_formattingTriggers.Contains(typedCharacter) || !TryGetOpenText(documentId, out var uri, out var text))
				return Array.Empty<TextEdit>();
			var result = await AskAsync(null, "textDocument/onTypeFormatting", new {
				textDocument = new { uri }, position = ToLspPosition(text, offset), ch = typedCharacter.ToString(), options = GetFormattingOptions()
			}, cancellationToken).ConfigureAwait(false);
			return Elements(result).Select(ConvertLspTextEdit).ToArray();
		}

		public async Task<TypingResult?> CompleteTypingAsync(DocumentId documentId, int offset, char typedCharacter, TypingOptions options, CancellationToken cancellationToken)
			=> typedCharacter == '\n' && await FormatOnTypeAsync(documentId, offset, typedCharacter, cancellationToken).ConfigureAwait(false) is { Count: > 0 } edits ? new TypingResult(edits, null) : null;

		/// <summary>The editor's indentation, as set in the options.</summary>
		static object GetFormattingOptions()
		{
			var options = SD.GetService<Editor.IEditorControlService>()?.GlobalOptions;
			return new { tabSize = options?.IndentationSize ?? 4, insertSpaces = options?.ConvertTabsToSpaces ?? true };
		}

		/// <summary>The language id of the server's spec.</summary>
		public string LanguageId => _spec.LanguageId;

		/// <summary>
		/// Sends the spec's current settings in <c>workspace/didChangeConfiguration</c>. A server that is not running yet needs
		/// nothing: it gets them right after <c>initialized</c>.
		/// </summary>
		public async Task NotifySettingsChangedAsync()
		{
			if (_unavailable || _rpc is not { } rpc || LspFolderSettings.Global(_spec.Settings) is not { } settings)
				return;
			await rpc.NotifyWithParameterObjectAsync("workspace/didChangeConfiguration", new { settings }).ConfigureAwait(false);
		}

		/// <summary>
		/// The server's workspace folders: its root, then each folder with settings of its own (<see cref="LspFolderSettings"/>), so
		/// that a server that configures each workspace folder alone asks for each folder's settings.
		/// </summary>
		object[] WorkspaceFolders()
		{
			static string Name(string uri) => Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile
				? Path.GetFileName(Path.TrimEndingDirectorySeparator(parsed.LocalPath)) : uri;
			var uris = new List<string> { _rootUri };
			foreach (string folder in LspFolderSettings.Folders(_spec.Settings)) {
				string uri = ToUri(folder);
				if (!uris.Contains(uri, StringComparer.OrdinalIgnoreCase))
					uris.Add(uri);
			}
			return uris.Select(uri => (object)new { uri, name = Name(uri) }).ToArray();
		}

		/// <summary>Whether new settings restart this server (<see cref="LspServerLaunchSpec.RestartOnSettingsChange"/>).</summary>
		public bool RestartsOnSettingsChange => _spec.RestartOnSettingsChange && _spec.ConnectAsync == null;

		/// <summary>
		/// Stops the server process, so that it starts again with the spec's current settings, and has the editors of its open
		/// documents ask again: their next request opens each document in the new process. A server that is not running needs
		/// nothing: it starts with the current settings.
		/// </summary>
		public async Task RestartAsync()
		{
			string[] files;
			await _startGate.WaitAsync().ConfigureAwait(false);
			try {
				if (_unavailable || _rpc is not { } rpc)
					return;
				files = OpenDocumentFileNames();
				LoggingService.Info($"LspServiceManager: restarting '{_spec.LanguageId}' server for its new settings");
				// Forget the connection and what the old process had open, as OnRpcDisconnected does; the next request's
				// EnsureStartedAsync starts a new process (and disposes this one's handle) and opens the documents again.
				_rpc = null;
				rpc.Dispose();
				await _documentGate.WaitAsync().ConfigureAwait(false);
				try {
					_openDocuments.Clear();
					_pullResultIds.Clear();
				} finally {
					_documentGate.Release();
				}
				try {
					if (_process is { HasExited: false } process)
						process.Kill(entireProcessTree: true);
				} catch (InvalidOperationException) {
					// It exited meanwhile.
				}
			} finally {
				_startGate.Release();
			}
			foreach (var fileName in files) {
				ICSharpCode.ILSpy.Util.MessageBus.Send(this, new LanguageDiagnosticsChangedMessageEventArgs(fileName));
				ICSharpCode.ILSpy.Util.MessageBus.Send(this, new LanguageClassificationsChangedMessageEventArgs(fileName));
			}
		}

		public async Task NotifySavedAsync(string fileName)
		{
			if (!_wantsSaves || _unavailable || _rpc is null)
				return;
			await _documentGate.WaitAsync().ConfigureAwait(false);
			try
			{
				var uri = ToUri(fileName);
				if (_rpc is not { } rpc || !_openDocuments.TryGetValue(uri, out var open))
					return;
				await rpc.NotifyWithParameterObjectAsync("textDocument/didSave", _wantsSavedText
					? new { textDocument = new { uri }, text = open.Text } : new { textDocument = new { uri } }).ConfigureAwait(false);
			}
			finally
			{
				_documentGate.Release();
			}
		}

		#region What the server asks of the editor
		/// <summary>Set by the IDE: shows a server's messages, progress and documents. Without one they are only logged.</summary>
		public static ILspUserInterface? UserInterface { get; set; }

		readonly System.Collections.Concurrent.ConcurrentDictionary<string, ILspProgress> _progress = new(StringComparer.Ordinal);

		/// <summary>The protocol's client side that is the same for every language; a spec's own handler for a method wins.</summary>
		void AddServerRequests(JsonRpc rpc)
		{
			// Servers (TypeScript, HTML) register watchers right after 'initialized' and fail without an answer. Nothing is
			// registered: the client declares no dynamic registration.
			AddRequest("client/registerCapability", _ => Task.FromResult<object?>(null));
			AddRequest("client/unregisterCapability", _ => Task.FromResult<object?>(null));
			AddRequest("window/workDoneProgress/create", _ => Task.FromResult<object?>(null));
			// The server's results changed without an edit (Roslyn's after loading the project): the editors of its open
			// documents ask again.
			AddVoidRequest("workspace/semanticTokens/refresh", nameof(OnSemanticTokensRefresh));
			AddVoidRequest("workspace/diagnostic/refresh", nameof(OnDiagnosticRefresh));
			// One answer for each item asked, from the spec's settings (those of the item's folder, see LspFolderSettings); null,
			// "not set", for a section they lack, so the server uses its defaults.
			AddRequest("workspace/configuration", parameters => Task.FromResult<object?>(
				Items(parameters, "items").Select(item => (object?)ConfigurationSection(LspFolderSettings.ForScope(_spec.Settings, GetString(item, "scopeUri")), GetString(item, "section"))).ToArray()));
			AddRequest("window/showMessageRequest", async parameters => {
				var actions = Items(parameters, "actions").ToArray();
				var message = GetString(parameters, "message") ?? string.Empty;
				if (UserInterface is not { } ui || actions.Length == 0)
				{
					ShowServerMessage(parameters);
					return null;
				}
				var chosen = await ui.ChooseAsync(_spec.LanguageId, message, actions.Select(action => GetString(action, "title") ?? string.Empty).ToArray()).ConfigureAwait(false);
				return chosen >= 0 && chosen < actions.Length ? actions[chosen] : null;
			});
			AddRequest("window/showDocument", async parameters => {
				var uri = GetString(parameters, "uri");
				if (uri == null || UserInterface is not { } ui)
					return new { success = false };
				TextPosition? position = parameters.TryGetProperty("selection", out var selection) && selection.ValueKind == JsonValueKind.Object ? ConvertRange(selection).Start : null;
				return new { success = await ui.ShowDocumentAsync(FromUri(uri), GetBool(parameters, "external"), position).ConfigureAwait(false) };
			});
			AddNotification("window/showMessage", ShowServerMessage);
			AddNotification("$/progress", OnProgress);

			void AddRequest(string method, Func<JsonElement, Task<object?>> handler)
			{
				if (_spec.ClientRequestHandlers?.ContainsKey(method) != true)
					rpc.AddLocalRpcMethod(handler.Method, handler.Target, new JsonRpcMethodAttribute(method) { UseSingleObjectParameterDeserialization = true });
			}
			// These requests have no params: the handler's one parameter is optional, so the request binds without them.
			void AddVoidRequest(string method, string handlerName)
			{
				if (_spec.ClientRequestHandlers?.ContainsKey(method) != true)
					rpc.AddLocalRpcMethod(typeof(LspLanguageService).GetMethod(handlerName, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!,
						this, new JsonRpcMethodAttribute(method) { UseSingleObjectParameterDeserialization = true });
			}
			void AddNotification(string method, Action<JsonElement> handler)
			{
				if (_spec.ClientNotificationHandlers?.ContainsKey(method) != true)
					AddObjectNotification(rpc, method, handler);
			}
		}

		object? OnSemanticTokensRefresh(JsonElement? parameters = null)
		{
			foreach (var fileName in OpenDocumentFileNames())
				ICSharpCode.ILSpy.Util.MessageBus.Send(this, new LanguageClassificationsChangedMessageEventArgs(fileName));
			return null;
		}

		object? OnDiagnosticRefresh(JsonElement? parameters = null)
		{
			foreach (var fileName in OpenDocumentFileNames())
				ICSharpCode.ILSpy.Util.MessageBus.Send(this, new LanguageDiagnosticsChangedMessageEventArgs(fileName));
			return null;
		}

		/// <summary>The documents the server has open now; read from any thread.</summary>
		string[] OpenDocumentFileNames() => _documentVersions.Keys.Select(FromUri).ToArray();

		void ShowServerMessage(JsonElement parameters)
		{
			var message = GetString(parameters, "message") ?? string.Empty;
			var type = GetInt(parameters, "type"); // 1: error, 2: warning, 3: info, 4: log
			var logged = $"LSP server ({_spec.LanguageId}): {message}";
			if (type is 1 or 2)
				LoggingService.Warn(logged);
			else
				LoggingService.Info(logged);
			if (type is >= 1 and <= 3)
				UserInterface?.ShowMessage(_spec.LanguageId, message, type <= 2);
		}

		void OnProgress(JsonElement parameters)
		{
			if (!parameters.TryGetProperty("token", out var token) || !parameters.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object)
				return;
			var key = token.ToString();
			double? percentage = value.TryGetProperty("percentage", out var percent) && percent.ValueKind == JsonValueKind.Number ? percent.GetDouble() / 100 : null;
			switch (GetString(value, "kind"))
			{
				case "begin" when UserInterface?.BeginProgress(GetString(value, "title") ?? _spec.LanguageId) is { } begun:
					if (!_progress.TryAdd(key, begun))
						begun.Dispose();
					else
						begun.Report(GetString(value, "message"), percentage);
					break;
				case "report" when _progress.TryGetValue(key, out var running):
					running.Report(GetString(value, "message"), percentage);
					break;
				case "end" when _progress.TryRemove(key, out var ended):
					ended.Dispose();
					break;
			}
		}

		/// <summary>A server that is gone ends nothing itself.</summary>
		void EndProgress()
		{
			foreach (var key in _progress.Keys)
				if (_progress.TryRemove(key, out var progress))
					progress.Dispose();
		}
		#endregion

		#region JSON
		static string? GetString(JsonElement element, string name)
			=> element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

		static int GetInt(JsonElement element, string name)
			=> element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : 0;

		static bool GetBool(JsonElement element, string name)
			=> element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

		/// <summary>
		/// The part of <paramref name="settings"/> a <c>workspace/configuration</c> item names: all of them for no section, the
		/// nested object a dotted section such as <c>powershell.rename</c> leads to, or null when there is none.
		/// </summary>
		internal static JsonElement? ConfigurationSection(JsonElement? settings, string? section)
		{
			if (settings is not { } current)
				return null;
			if (string.IsNullOrEmpty(section))
				return current;
			foreach (string name in section.Split('.'))
			{
				if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out current))
					return null;
			}
			return current;
		}

		static IEnumerable<JsonElement> Items(JsonElement element, string name)
			=> element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? Elements(value) : Array.Empty<JsonElement>();

		static IEnumerable<JsonElement> Elements(JsonElement? array)
			=> array is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : Array.Empty<JsonElement>();

		static IReadOnlyList<TextSpan> Ranges(JsonElement? array)
			=> Elements(array).Where(item => item.TryGetProperty("range", out _)).Select(item => ConvertRange(item.GetProperty("range"))).ToArray();

		/// <summary>Documentation as Markdown: plain text has its special characters escaped. Null when there is none.</summary>
		static string? Markup(JsonElement element, string name)
		{
			if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
				return null;
			var text = value.ValueKind == JsonValueKind.String ? value.GetString() : GetString(value, "value");
			if (string.IsNullOrWhiteSpace(text))
				return null;
			return GetString(value, "kind") == "markdown" ? text : LspMarkup.Escape(text);
		}

		/// <summary>Hover text is Markdown unless the server says it is plain text: the older forms, a string or a list, are Markdown too.</summary>
		static bool IsMarkdown(JsonElement contents) => GetString(contents, "kind") != "plaintext";
		#endregion
	}

	/// <summary>What a language server may show the user. Called on any thread.</summary>
	public interface ILspUserInterface
	{
		void ShowMessage(string languageId, string message, bool isProblem);
		/// <summary>Asks the user; the index of the chosen action, or -1.</summary>
		Task<int> ChooseAsync(string languageId, string message, IReadOnlyList<string> actions);
		Task<bool> ShowDocumentAsync(string fileNameOrUri, bool external, TextPosition? position);
		ILspProgress BeginProgress(string title);
	}

	public interface ILspProgress : IDisposable
	{
		/// <param name="fraction">From 0 to 1; null when the server does not say.</param>
		void Report(string? message, double? fraction);
	}

	static class LspMarkup
	{
		/// <summary>Plain text as Markdown that shows the same characters and line breaks.</summary>
		public static string Escape(string text)
		{
			var result = new System.Text.StringBuilder(text.Length + 16);
			foreach (var c in text.Replace("\r\n", "\n"))
			{
				if (c == '\n')
					result.Append("  ");
				else if (c < 128 && char.IsPunctuation(c) || c is '<' or '>' or '`' or '+' or '=' or '|' or '~' or '$' or '^')
					result.Append('\\');
				result.Append(c);
			}
			return result.ToString();
		}
	}
}
