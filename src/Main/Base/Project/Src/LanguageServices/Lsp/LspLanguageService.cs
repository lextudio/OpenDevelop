#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using StreamJsonRpc;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
    /// <summary>
    /// Generic LSP client backend (externals/OpenDevelop/doc/technotes/language-services.md §3, slices 5-7). One instance
    /// owns one child server process for one project language, launched lazily on first use.
    /// Completion, diagnostics, hover, go-to-definition, and formatting (whole-document via
    /// <c>textDocument/formatting</c>, or ranged via <c>textDocument/rangeFormatting</c> when
    /// a span is requested) are all wired.
    ///
    /// Callers hand over the whole buffer before every feature call. A server that declares
    /// incremental sync (<c>TextDocumentSyncKind.Incremental</c>) is sent only the range that differs
    /// from the text it already has; any other server gets a full-text replace.
    /// </summary>
    public sealed partial class LspLanguageService : ILanguageService, ILanguageServerFeatures, ILanguageServiceDocumentLifecycle, IAsyncDisposable
    {
        const string UnknownDiagnosticId = "LSP";
		static readonly string[] SupportedSemanticTokenTypes = {
			"namespace", "type", "class", "enum", "interface", "struct", "typeParameter",
			"parameter", "variable", "property", "enumMember", "event", "function", "method",
			"macro", "keyword", "modifier", "comment", "string", "number", "regexp", "operator",
			"decorator", "module"
		};

        readonly LspServerLaunchSpec _spec;
        public event Action<string, JsonElement>? ServerNotification;
        readonly string _rootUri;
        readonly SemaphoreSlim _startGate = new(1, 1);
        readonly SemaphoreSlim _documentGate = new(1, 1);
        readonly SemaphoreSlim _lensGate = new(4, 4);
        readonly Dictionary<string, OpenDocument> _openDocuments = new(StringComparer.OrdinalIgnoreCase);
        // Written on StreamJsonRpc's dispatch thread (publishDiagnostics) and read from the editor/DevFlow threads
        // (GetDiagnosticsAsync), so it must be a concurrent map; the stored arrays are never mutated.
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<LanguageDiagnostic>> _diagnosticsByUri =
            new(StringComparer.OrdinalIgnoreCase);
        // What GetOwnDiagnosticsAsync answered last for a document.
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<LanguageDiagnostic>> _readDiagnosticsByUri =
            new(StringComparer.OrdinalIgnoreCase);
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<LanguageDiagnostic>> _externalDiagnosticsByUri =
            new(StringComparer.OrdinalIgnoreCase);
        // The server's own diagnostics as it sent them: textDocument/codeAction hands them back, and many servers compute
        // quick fixes only from their code and data.
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<JsonElement>> _rawDiagnosticsByUri =
            new(StringComparer.OrdinalIgnoreCase);
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _documentVersions =
            new(StringComparer.OrdinalIgnoreCase);
        // The code each document's preprocessor leaves out, as clangd's textDocument/inactiveRegions last reported it (LSP
        // ranges); written on the dispatch thread, read when the editor asks for semantic tokens.
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, LspRange[]> _inactiveRegionsByUri =
            new(StringComparer.OrdinalIgnoreCase);
        // The resultId of each document's last pulled diagnostics (textDocument/diagnostic): the server answers
        // "unchanged" for it when nothing changed.
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _pullResultIds =
            new(StringComparer.OrdinalIgnoreCase);

        // Last computed code-action list per document (externals/OpenDevelop/doc/technotes/language-services.md §8), keyed by
        // the opaque CodeActionInfo.Id GetCodeActionsAsync handed out — a fresh
        // GetCodeActionsAsync call for a document replaces its entry, so an id from a
        // superseded list is simply absent (ApplyCodeActionAsync treats that as "no edits"
        // rather than throwing).
        readonly Dictionary<string, Dictionary<string, JsonElement>> _pendingCodeActionsByUri =
            new(StringComparer.OrdinalIgnoreCase);

        Process? _process;
        // The connection to a server the spec connects to instead of starting (LspServerLaunchSpec.ConnectAsync).
        System.IO.Stream? _connection;
        JsonRpc? _rpc;
        volatile bool _unavailable;
        int _disposed;
        readonly CancellationTokenSource _lifetime = new();

        internal void Retire()
        {
            _unavailable = true;
            _lifetime.Cancel();
        }
		string[] _semanticTokenTypes = Array.Empty<string>();
		bool _incrementalSync;
		bool _supportsRename, _supportsPrepareRename, _resolvesCodeActions;
		HashSet<string> _serverCommands = new(StringComparer.Ordinal);
		// The edits a server sends with workspace/applyEdit while one of its commands runs; null while none does.
		List<JsonElement>? _commandEdits;
		readonly object _commandEditsLock = new();
		readonly SemaphoreSlim _commandGate = new(1, 1);

        public LspLanguageService(LspServerLaunchSpec spec, string rootUri)
        {
            _spec = spec ?? throw new ArgumentNullException(nameof(spec));
            _rootUri = rootUri ?? throw new ArgumentNullException(nameof(rootUri));
        }

        /// <summary>
        /// Stops the server. Safe to call more than once. The instance stays callable afterwards and
        /// simply reports itself unavailable: <see cref="LspServiceManager"/> releases servers on
        /// solution close while a caller may still hold this instance, and that caller must get "no
        /// language service", not an exception.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            Retire();
            await _startGate.WaitAsync().ConfigureAwait(false);
            _startGate.Release();
            var rpc = _rpc;
            if (rpc is not null)
            {
                try
                {
                    // A wedged server must not hold up the solution close that released it.
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await rpc.InvokeWithCancellationAsync("shutdown", null, timeout.Token);
                    await rpc.NotifyAsync("exit");
                }
                catch
                {
                    // Best-effort shutdown; the process is killed below regardless.
                }

                rpc.Dispose();
            }

            if (_process is { HasExited: false })
            {
                try
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit();
                }
                catch
                {
                    // Process may have already exited.
                }
            }

            _process?.Dispose();
            _connection?.Dispose();
            // The gates are deliberately not disposed: a caller still holding this instance may be
            // waiting on one, and SemaphoreSlim needs no disposal unless its wait handle was used.
        }

        async Task UpsertOwnDocumentAsync(DocumentId documentId, string text, CancellationToken cancellationToken)
        {
            if (documentId is null)
                throw new ArgumentNullException(nameof(documentId));
            if (text is null)
                throw new ArgumentNullException(nameof(text));

            if (!await EnsureStartedAsync(cancellationToken))
                return;

            // Semantic-colorizer refreshes and other document triggers can fire concurrently;
            // _openDocuments is a plain Dictionary and the didOpen/didChange handshake must stay
            // ordered, so serialize upserts.
            await _documentGate.WaitAsync(cancellationToken);
            try
            {
                await UpsertDocumentCoreAsync(documentId, text);
            }
            finally
            {
                _documentGate.Release();
            }
        }

        // Caller holds _documentGate, including across any request that depends on this snapshot.
        async Task UpsertDocumentCoreAsync(DocumentId documentId, string text)
        {
                var uri = ToUri(documentId.FileName);
                if (_openDocuments.TryGetValue(uri, out var open))
                {
                    object change = _incrementalSync ? CreateIncrementalChange(open.Text, text) : new { text };
                    open.Version++;
                    open.Text = text;
                    _documentVersions[uri] = open.Version;
                    await _rpc!.NotifyWithParameterObjectAsync("textDocument/didChange", new
                    {
                        textDocument = new { uri, version = open.Version },
                        contentChanges = new[] { change }
                    });
                    return;
                }

                open = new OpenDocument { Version = 1, Text = text };
                _openDocuments[uri] = open;
                _documentVersions[uri] = open.Version;
                await _rpc!.NotifyWithParameterObjectAsync("textDocument/didOpen", new
                {
                    textDocument = new { uri, languageId = _spec.LanguageId, version = open.Version, text }
                });
        }

		public bool IsDocumentVersionCurrent(string fileNameOrUri, int version)
			=> _documentVersions.TryGetValue(CanonicalDocumentUri(fileNameOrUri), out var current) && current == version;

        /// <summary>Forwards a raw LSP request after synchronizing its document. Intended for
        /// language adapters which must preserve protocol fields that the shared DTOs do not model.</summary>
        public async Task<JsonElement?> RequestDocumentAsync(DocumentId documentId, string text,
            string method, JsonElement parameters, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(method)) throw new ArgumentException("A method is required.", nameof(method));
            if (documentId is null) throw new ArgumentNullException(nameof(documentId));
            if (text is null) throw new ArgumentNullException(nameof(text));
            if (!await EnsureStartedAsync(cancellationToken)) return null;
            await _documentGate.WaitAsync(cancellationToken);
            try
            {
                var rpc = _rpc;
                if (_unavailable || rpc is null) return null;
                await UpsertDocumentCoreAsync(documentId, text);
                SyncCompanionsInBackground(documentId, text);
				return await rpc.InvokeWithParameterObjectAsync<JsonElement>(method, parameters, cancellationToken);
            }
            catch (RemoteRpcException)
            {
                return null;
            }
            finally
            {
				_documentGate.Release();
            }
        }

        /// <summary>textDocument/didClose for the file, so the server drops its copy and the cached diagnostics do not
        /// outlive the editor. Does nothing when the file was never opened or the server is not running.</summary>
        async Task CloseOwnDocumentAsync(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return;
            var documentUri = ToUri(fileName);
            _externalDiagnosticsByUri.TryRemove(documentUri, out _);
            _documentVersions.TryRemove(documentUri, out _);
            _pullResultIds.TryRemove(documentUri, out _);
            _readDiagnosticsByUri.TryRemove(documentUri, out _);
            if (_unavailable || _rpc is null) return;
            await _documentGate.WaitAsync();
            try
            {
                var uri = ToUri(fileName);
                _diagnosticsByUri.TryRemove(uri, out _);
                _rawDiagnosticsByUri.TryRemove(uri, out _);
                if (_rpc is null || !_openDocuments.Remove(uri))
                    return;
                await _rpc.NotifyWithParameterObjectAsync("textDocument/didClose", new
                {
                    textDocument = new { uri }
                });
            }
            finally
            {
                _documentGate.Release();
            }
        }

        public Task<CompletionResult> GetCompletionsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
            => RequestCompletionsAsync(documentId, offset, null, cancellationToken);

        public async Task<QuickInfo?> GetQuickInfoAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var uri = ToUri(documentId.FileName);
            if (_unavailable || _rpc is null || !_openDocuments.TryGetValue(uri, out var open))
                return null;

            var position = ToLspPosition(open.Text, offset);
            JsonElement result;
            try
            {
                result = await _rpc.InvokeWithParameterObjectAsync<JsonElement>(
                    "textDocument/hover",
                    new { textDocument = new { uri }, position },
                    cancellationToken);
            }
            catch (RemoteRpcException)
            {
                return null;
            }

            if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("contents", out var contents))
                return null;

            // A link that runs a command of the server's own editor (F#: "Open the documentation") does nothing here.
            var text = System.Text.RegularExpressions.Regex.Replace(ConvertHoverContents(contents), @"<a\s+href=(['""])command:.*?\1\s*>.*?</a>[ \t]*\n?", "", System.Text.RegularExpressions.RegexOptions.Singleline);
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var span = result.TryGetProperty("range", out var rangeProperty) && rangeProperty.ValueKind == JsonValueKind.Object
                ? ConvertRange(rangeProperty)
                : (TextSpan?)null;
            return new QuickInfo(text, span) { IsMarkdown = IsMarkdown(contents) };
        }

        async Task<IReadOnlyList<LanguageDiagnostic>> GetOwnDiagnosticsAsync(DocumentId documentId, CancellationToken cancellationToken)
        {
            var uri = ToUri(documentId.FileName);
            if (Has("diagnosticProvider") && _openDocuments.ContainsKey(uri))
                await PullDiagnosticsAsync(uri, cancellationToken).ConfigureAwait(false);
            // "Nothing yet" is an answer too. Written again when a result came in between, so that none goes unnoticed.
            IReadOnlyList<LanguageDiagnostic> own;
            do {
                own = _diagnosticsByUri.TryGetValue(uri, out var cached) ? cached : Array.Empty<LanguageDiagnostic>();
                _readDiagnosticsByUri[uri] = own;
            } while (_diagnosticsByUri.TryGetValue(uri, out var now) && !ReferenceEquals(now, own));
            var external = _externalDiagnosticsByUri.TryGetValue(uri, out var extra) ? extra : Array.Empty<LanguageDiagnostic>();
            return own.Concat(external).ToArray();
        }

        /// <summary>
        /// Asks a server with a <c>diagnosticProvider</c> for the document's diagnostics (LSP 3.17's pull model, which
        /// Roslyn's and Razor's servers use instead of publishing them) and keeps them as published ones are kept.
        /// </summary>
        async Task PullDiagnosticsAsync(string uri, CancellationToken cancellationToken)
        {
            var parameters = new Dictionary<string, object> { ["textDocument"] = new { uri } };
            if (GetString(Provider("diagnosticProvider"), "identifier") is { } identifier)
                parameters["identifier"] = identifier;
            if (_pullResultIds.TryGetValue(uri, out var previousResultId))
                parameters["previousResultId"] = previousResultId;
            var report = await AskAsync("diagnosticProvider", "textDocument/diagnostic", parameters, cancellationToken).ConfigureAwait(false);
            if (report is not { ValueKind: JsonValueKind.Object } value)
                return;
            if (GetString(value, "resultId") is { } resultId)
                _pullResultIds[uri] = resultId;
            else
                _pullResultIds.TryRemove(uri, out _);
            if (GetString(value, "kind") == "unchanged")
                return;
            StoreDiagnostics(uri, value.TryGetProperty("items", out var items) ? items : default);
        }

		/// <inheritdoc/>
		/// <remarks>
		/// An LSP server owns its own project model and does not expose the loose-vs-adopted
		/// distinction that motivates this state, so a document it tracks is reported Ready.
		/// </remarks>
		/// <inheritdoc/>
		public WorkspaceDocumentInfo? GetWorkspaceDocumentInfo(DocumentId documentId) =>
			new WorkspaceDocumentInfo(GetDocumentReadiness(documentId), null, System.Array.Empty<string>());

		/// <inheritdoc/>
		public async Task<LensDocumentResult> GetLensDocumentAsync(DocumentId documentId, CancellationToken cancellationToken)
		{
			var readiness = GetDocumentReadiness(documentId);
			string textSnapshot;
			await _documentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
			try {
				if (_unavailable || !_openDocuments.TryGetValue(ToUri(documentId.FileName), out var open))
					return new LensDocumentResult(readiness, Array.Empty<LensAnchorResult>());
				textSnapshot = open.Text;
			} finally { _documentGate.Release(); }

			var nodes = FlattenOutline(await GetDocumentOutlineAsync(documentId, cancellationToken).ConfigureAwait(false)).ToArray();
			var anchors = await Task.WhenAll(nodes.Select(async node => {
				await _lensGate.WaitAsync(cancellationToken).ConfigureAwait(false);
				try {
				cancellationToken.ThrowIfCancellationRequested();
				var offset = GetOffset(textSnapshot, node.Span.Start.Line - 1, node.Span.Start.Column - 1);
				var references = await FindReferencesAsync(documentId, offset, textSnapshot, cancellationToken).ConfigureAwait(false);
				return new LensAnchorResult(
					AnchorId: node.Kind + ":" + node.Name + ":" + node.Span.Start,
					Range: node.Span,
					DisplayName: node.Name,
					SymbolKey: node.Name,
					Overridability: node.Overridability,
					ReferenceCount: references == null ? -1
						: OpenLens.LanguageOpenLensProvider.WithoutDeclaration(references.References, documentId.FileName, node.Span.Start).Count(),
					ImplementationCount: -1,
					OverrideCount: -1);
				} finally { _lensGate.Release(); }
			})).ConfigureAwait(false);
			return new LensDocumentResult(readiness, anchors);
		}

		static IEnumerable<DocumentOutlineNode> FlattenOutline(IReadOnlyList<DocumentOutlineNode> nodes)
		{
			foreach (var node in nodes) {
				yield return node;
				foreach (var child in FlattenOutline(node.Children))
					yield return child;
			}
		}

		public DocumentReadiness GetDocumentReadiness(DocumentId documentId) => DocumentReadiness.Ready;
		public long GetWorkspaceRevision() => 0;

		public async Task<IReadOnlyList<SemanticToken>> GetSemanticTokensAsync(DocumentId documentId, CancellationToken cancellationToken)
		{
			var uri = ToUri(documentId.FileName);
			if (_unavailable || _rpc is null || !_openDocuments.TryGetValue(uri, out var open))
				return Array.Empty<SemanticToken>();
			var tokens = new List<SemanticToken>();
			// A server may report inactive regions and have no semantic tokens, as the Pascal one.
			if (_semanticTokenTypes.Length == 0) {
				AddInactiveRegions(tokens, uri, open.Text);
				return tokens;
			}

			JsonElement result;
			try {
				result = await _rpc.InvokeWithParameterObjectAsync<JsonElement>(
					"textDocument/semanticTokens/full", new { textDocument = new { uri } }, cancellationToken);
			} catch (RemoteRpcException) {
				return Array.Empty<SemanticToken>();
			}

			if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("data", out var data)
			    || data.ValueKind != JsonValueKind.Array)
				return Array.Empty<SemanticToken>();

			var values = data.EnumerateArray().Select(value => value.GetInt32()).ToArray();
			var line = 0;
			var character = 0;
			for (var i = 0; i + 4 < values.Length; i += 5) {
				line += values[i];
				character = values[i] == 0 ? character + values[i + 1] : values[i + 1];
				var length = values[i + 2];
				var typeIndex = values[i + 3];
				if (typeIndex < 0 || typeIndex >= _semanticTokenTypes.Length)
					continue;
				var start = GetOffset(open.Text, line, character);
				var end = Math.Min(open.Text.Length, start + length);
				tokens.Add(new SemanticToken(new TextSpan(ToTextPosition(open.Text, start), ToTextPosition(open.Text, end)), _semanticTokenTypes[typeIndex]));
			}
			AddInactiveRegions(tokens, uri, open.Text);
			return tokens;
		}

		// The inactive regions go last, so the editor draws them over the tokens inside them, as it does Roslyn's excluded code.
		void AddInactiveRegions(List<SemanticToken> tokens, string uri, string text)
		{
			if (!_inactiveRegionsByUri.TryGetValue(uri, out var regions))
				return;
			foreach (var region in regions) {
				int start = GetOffsetInLine(text, region.StartLine, region.StartCharacter);
				int end = GetOffsetInLine(text, region.EndLine, region.EndCharacter);
				if (end > start)
					tokens.Add(new SemanticToken(new TextSpan(ToTextPosition(text, start), ToTextPosition(text, end)), ExcludedCodeTokenType));
			}
		}

		// Like GetOffset, but a character past the end of its line stops at the line's end instead of running into the next.
		static int GetOffsetInLine(string text, int line, int character)
		{
			int lineStart = GetOffset(text, line, 0);
			int lineEnd = text.IndexOf('\n', lineStart);
			if (lineEnd < 0)
				lineEnd = text.Length;
			else if (lineEnd > lineStart && text[lineEnd - 1] == '\r')
				lineEnd--;
			return Math.Min(lineStart + character, lineEnd);
		}

		// The token type of code that conditional compilation leaves out, as the C# service names it.
		const string ExcludedCodeTokenType = "excludedCode";

        public async Task<IReadOnlyList<NavigationTarget>> GoToDefinitionAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var uri = ToUri(documentId.FileName);
            if (_unavailable || _rpc is null || !_openDocuments.TryGetValue(uri, out var open))
                return Array.Empty<NavigationTarget>();

            var position = ToLspPosition(open.Text, offset);
            JsonElement result;
            try
            {
                result = await _rpc.InvokeWithParameterObjectAsync<JsonElement>(
                    "textDocument/definition",
                    new { textDocument = new { uri }, position },
                    cancellationToken);
            }
            catch (RemoteRpcException)
            {
                return Array.Empty<NavigationTarget>();
            }

            return await InProjectSourceAsync(Targets(result), cancellationToken).ConfigureAwait(false);
        }

        public async Task<SymbolReferencesResult?> FindReferencesAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var uri = ToUri(documentId.FileName);
            if (_unavailable || _rpc is null || !_openDocuments.TryGetValue(uri, out var open))
                return null;
			return await FindReferencesAsync(documentId, offset, open.Text, cancellationToken).ConfigureAwait(false);
		}

		async Task<SymbolReferencesResult?> FindReferencesAsync(DocumentId documentId, int offset, string text, CancellationToken cancellationToken)
		{
			var uri = ToUri(documentId.FileName);
			if (_unavailable || _rpc is null) return null;

			var position = ToLspPosition(text, offset);
            JsonElement result;
            try
            {
                result = await _rpc.InvokeWithParameterObjectAsync<JsonElement>(
                    "textDocument/references",
                    new { textDocument = new { uri }, position, context = new { includeDeclaration = false } },
                    cancellationToken);
            }
            catch (RemoteRpcException)
            {
                return null;
            }

            if (result.ValueKind != JsonValueKind.Array)
                return null;

            var references = result.EnumerateArray().Select(ConvertDefinitionResult).ToArray();
			return new SymbolReferencesResult(GetIdentifierAt(text, offset), references);
        }

        async Task<IReadOnlyList<TextEdit>> FormatOwnAsync(DocumentId documentId, TextSpan? span, CancellationToken cancellationToken)
        {
            var uri = ToUri(documentId.FileName);
            if (_unavailable || _rpc is null || !_openDocuments.TryGetValue(uri, out var open))
                return Array.Empty<TextEdit>();

            var options = GetFormattingOptions();
            JsonElement result;
            try
            {
                result = span is { } requestedSpan
                    ? await _rpc.InvokeWithParameterObjectAsync<JsonElement>(
                        "textDocument/rangeFormatting",
                        new { textDocument = new { uri }, range = ToLspRange(requestedSpan), options },
                        cancellationToken)
                    : await _rpc.InvokeWithParameterObjectAsync<JsonElement>(
                        "textDocument/formatting",
                        new { textDocument = new { uri }, options },
                        cancellationToken);
            }
            catch (RemoteRpcException)
            {
                return Array.Empty<TextEdit>();
            }

            if (result.ValueKind != JsonValueKind.Array)
                return Array.Empty<TextEdit>();

            return result.EnumerateArray().Select(ConvertLspTextEdit).ToArray();
        }

        public async Task<IReadOnlyList<DocumentOutlineNode>> GetDocumentOutlineAsync(DocumentId documentId, CancellationToken cancellationToken)
        {
            var uri = ToUri(documentId.FileName);
            if (_unavailable || _rpc is null || !_openDocuments.ContainsKey(uri))
                return Array.Empty<DocumentOutlineNode>();

            JsonElement result;
            try
            {
                result = await _rpc.InvokeWithParameterObjectAsync<JsonElement>(
                    "textDocument/documentSymbol",
                    new { textDocument = new { uri } },
                    cancellationToken);
            }
            catch (RemoteRpcException)
            {
                return Array.Empty<DocumentOutlineNode>();
            }

            if (result.ValueKind != JsonValueKind.Array)
                return Array.Empty<DocumentOutlineNode>();

            // Only top-level types get a node here; a DocumentSymbol's own `children` become
            // that node's outline children (namespaces/modules are flattened by recursing).
            var nodes = new List<DocumentOutlineNode>();
            foreach (var token in result.EnumerateArray())
                CollectDocumentSymbols(token, nodes);
            return nodes;
        }

        public Task<SymbolHierarchyResult?> GetBaseSymbolsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) =>
            GetTypeHierarchyAsync(documentId, offset, "typeHierarchy/supertypes", cancellationToken);

        public Task<SymbolHierarchyResult?> GetDerivedSymbolsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) =>
            GetTypeHierarchyAsync(documentId, offset, "typeHierarchy/subtypes", cancellationToken);

        public Task<string?> GetHelpKeywordAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public Task<string?> GetContainingTypeNameAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public Task RefreshProjectAsync(DocumentId documentId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<ExtractInterfaceInfo?> GetExtractInterfaceInfoAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) =>
            Task.FromResult<ExtractInterfaceInfo?>(null);

        public Task<ExtractInterfaceResult?> ExtractInterfaceAsync(
            DocumentId documentId, int offset, string interfaceName, IReadOnlyList<string> memberIds,
            bool addInterfaceToClass, bool includeComments, CancellationToken cancellationToken) =>
            Task.FromResult<ExtractInterfaceResult?>(null);

        /// <summary>
        /// A symbol is a name the server can rename or go to the definition of. LSP does not tell its kind, so it counts as a
        /// local one: the editor's context menu then has Go to Definition, Rename and Find References, and not the commands for
        /// types and members that have no LSP request, such as Extract Interface.
        /// </summary>
        public async Task<SymbolKindInfo?> GetSymbolKindAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            if (!_openDocuments.TryGetValue(ToUri(documentId.FileName), out var open) || GetIdentifierAt(open.Text, offset).Length == 0)
                return null;
            // Without prepareRename, GetSymbolNameAsync takes any word, also a keyword.
            bool named = _supportsPrepareRename && await GetSymbolNameAsync(documentId, offset, cancellationToken).ConfigureAwait(false) != null;
            bool defined = named || (await GoToDefinitionAsync(documentId, offset, cancellationToken).ConfigureAwait(false)).Count > 0;
            return defined ? new SymbolKindInfo(isMember: false, isType: false, isNamespace: false, isLocal: true, hasSourceLocation: true) : null;
        }

        /// <summary>
        /// The name textDocument/rename would replace at <paramref name="offset"/>: what textDocument/prepareRename answers,
        /// or the identifier there when the server renames without that request. Null when the server cannot rename.
        /// </summary>
        public async Task<string?> GetSymbolNameAsync(DocumentId documentId, int offset, CancellationToken cancellationToken)
        {
            var uri = ToUri(documentId.FileName);
            if (_unavailable || !_supportsRename || _rpc is not { } rpc || !_openDocuments.TryGetValue(uri, out var open))
                return null;

            var text = open.Text;
            var identifier = GetIdentifierAt(text, offset);
            if (!_supportsPrepareRename)
                return identifier.Length == 0 ? null : identifier;

            JsonElement result;
            try
            {
                result = await rpc.InvokeWithParameterObjectAsync<JsonElement>(
                    "textDocument/prepareRename",
                    new { textDocument = new { uri }, position = ToLspPosition(text, offset) },
                    cancellationToken);
            }
            catch (RemoteRpcException)
            {
                return null;
            }

            // Range | { range, placeholder } | { defaultBehavior } | null.
            if (result.ValueKind != JsonValueKind.Object)
                return null;
            if (result.TryGetProperty("placeholder", out var placeholder) && placeholder.ValueKind == JsonValueKind.String)
                return placeholder.GetString();
            if (result.TryGetProperty("defaultBehavior", out var defaultBehavior))
                return defaultBehavior.ValueKind == JsonValueKind.True && identifier.Length > 0 ? identifier : null;
            var range = result.TryGetProperty("range", out var nested) ? nested : result;
            if (!range.TryGetProperty("start", out _) || !range.TryGetProperty("end", out _))
                return null;
            var span = ConvertRange(range);
            var start = ToOffset(text, span.Start);
            var end = ToOffset(text, span.End);
            return end > start ? text.Substring(start, end - start) : null;
        }

        /// <summary>
        /// LSP has no `textDocument/*` request that exposes a language's grammar-level identifier
        /// rules, so this falls back to a generic ASCII-identifier shape (leading letter/underscore,
        /// then letters/digits/underscores) rather than always returning true - conservative enough
        /// to reject the obviously-wrong cases (empty, leading digit, embedded whitespace/punctuation)
        /// without claiming knowledge this backend doesn't have. Names may hold "-" and "." after the first character, as in
        /// CSS and Dockerfile stage names; the rename command allows those only where the old name has them.
        /// </summary>
        public Task<bool> IsValidIdentifierAsync(DocumentId documentId, string name, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(name) || !(char.IsLetter(name[0]) || name[0] == '_'))
                return Task.FromResult(false);
            for (int i = 1; i < name.Length; i++)
            {
                if (!(char.IsLetterOrDigit(name[i]) || name[i] is '_' or '-' or '.'))
                    return Task.FromResult(false);
            }
            return Task.FromResult(true);
        }

        public async Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> RenameSymbolAsync(
            DocumentId documentId, int offset, string newName, CancellationToken cancellationToken,
            bool renameOverloads = false, bool renameInStrings = false, bool renameInComments = false)
        {
            var noEdits = new Dictionary<string, IReadOnlyList<TextEdit>>();
            if (string.IsNullOrWhiteSpace(newName))
                return noEdits;

            var uri = ToUri(documentId.FileName);
            if (_unavailable || _rpc is null || !_openDocuments.TryGetValue(uri, out var open))
                return noEdits;

            var position = ToLspPosition(open.Text, offset);
            JsonElement result;
            try
            {
                result = await _rpc.InvokeWithParameterObjectAsync<JsonElement>(
                    "textDocument/rename",
                    new { textDocument = new { uri }, position, newName },
                    cancellationToken);
            }
            catch (RemoteRpcException)
            {
                return noEdits;
            }

            return ParseWorkspaceEditChanges(result);
        }

        /// <summary>
        /// The edits of a WorkspaceEdit by file, from either of its shapes: <c>changes</c> (by URI) or <c>documentChanges</c>
        /// (a list of versioned edits). An edit that also creates, renames or deletes files is refused as a whole, since
        /// applying only its text edits would leave the workspace broken; the client does not declare those operations.
        /// </summary>
        static IReadOnlyDictionary<string, IReadOnlyList<TextEdit>> ParseWorkspaceEditChanges(JsonElement workspaceEdit)
        {
            var editsByFile = new Dictionary<string, IReadOnlyList<TextEdit>>(StringComparer.OrdinalIgnoreCase);
            if (workspaceEdit.ValueKind != JsonValueKind.Object)
                return editsByFile;

            // With both, the protocol prefers documentChanges.
            if (workspaceEdit.TryGetProperty("documentChanges", out var documentChanges) && documentChanges.ValueKind == JsonValueKind.Array)
            {
                foreach (var change in documentChanges.EnumerateArray())
                {
                    if (change.TryGetProperty("kind", out var kind))
                    {
                        LoggingService.Warn($"LSP: a workspace edit was not applied because it also has the file operation '{kind}'.");
                        return new Dictionary<string, IReadOnlyList<TextEdit>>(StringComparer.OrdinalIgnoreCase);
                    }
                    if (change.TryGetProperty("textDocument", out var document) && GetString(document, "uri") is { } uri
                        && change.TryGetProperty("edits", out var edits))
                        Add(uri, edits);
                }
                return editsByFile;
            }

            if (workspaceEdit.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Object)
            {
                foreach (var change in changes.EnumerateObject())
                    Add(change.Name, change.Value);
            }
            return editsByFile;

            void Add(string uri, JsonElement edits)
            {
                if (edits.ValueKind != JsonValueKind.Array)
                    return;
                var textEdits = edits.EnumerateArray().Select(ConvertLspTextEdit).ToArray();
                if (textEdits.Length == 0)
                    return;
                var fileName = FromUri(uri);
                editsByFile[fileName] = editsByFile.TryGetValue(fileName, out var earlier) ? earlier.Concat(textEdits).ToArray() : textEdits;
            }
        }

        async Task<IReadOnlyList<CodeActionInfo>> GetOwnCodeActionsAsync(DocumentId documentId, TextSpan span, CancellationToken cancellationToken)
        {
            var uri = ToUri(documentId.FileName);
            if (_unavailable || _rpc is null || !_openDocuments.ContainsKey(uri))
                return Array.Empty<CodeActionInfo>();

            JsonElement result;
            try
            {
                result = await _rpc.InvokeWithParameterObjectAsync<JsonElement>(
                    "textDocument/codeAction",
                    new
                    {
                        textDocument = new { uri },
                        range = ToLspRange(span),
                        context = new { diagnostics = GetRawDiagnostics(uri, span) },
                    },
                    cancellationToken);
            }
            catch (RemoteRpcException)
            {
                return Array.Empty<CodeActionInfo>();
            }

            if (result.ValueKind != JsonValueKind.Array)
                return Array.Empty<CodeActionInfo>();

            // An action is offered when it can be applied here: it carries its edit, the server completes it with
            // codeAction/resolve, or it names a command the server runs. Commands a server expects its own editor extension
            // to have are left out.
            var pending = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var actions = new List<CodeActionInfo>();
            var index = 0;
            foreach (var item in result.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || item.TryGetProperty("disabled", out _)
                    || !(HasEdit(item) || TryGetServerCommand(item, out _) || _resolvesCodeActions && !item.TryGetProperty("command", out _)))
                    continue;
                if (!item.TryGetProperty("title", out var titleProperty) || titleProperty.ValueKind != JsonValueKind.String)
                    continue;

                var id = index++.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var isPreferred = item.TryGetProperty("isPreferred", out var preferredProperty)
                    && preferredProperty.ValueKind == JsonValueKind.True;

                pending[id] = item;
                actions.Add(new CodeActionInfo(id, titleProperty.GetString() ?? string.Empty, isPreferred));
            }

            _pendingCodeActionsByUri[uri] = pending;
            return actions;
        }

        async Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> ApplyOwnCodeActionAsync(
            DocumentId documentId, string actionId, CancellationToken cancellationToken)
        {
            var uri = ToUri(documentId.FileName);
            var noEdits = new Dictionary<string, IReadOnlyList<TextEdit>>();
            if (_unavailable || _rpc is not { } rpc
                || !_pendingCodeActionsByUri.TryGetValue(uri, out var pending)
                || !pending.TryGetValue(actionId, out var action))
            {
                return noEdits;
            }

            try
            {
                if (!HasEdit(action) && _resolvesCodeActions && !action.TryGetProperty("command", out _))
                {
                    var resolved = await rpc.InvokeWithParameterObjectAsync<JsonElement>("codeAction/resolve", action, cancellationToken);
                    if (resolved.ValueKind == JsonValueKind.Object)
                        action = resolved;
                }
                // With both, the protocol applies the edit and then runs the command; the edits are the caller's to apply, so
                // only the edit is used.
                if (HasEdit(action))
                    return ParseWorkspaceEditChanges(action.GetProperty("edit"));
                return TryGetServerCommand(action, out var command) ? await ExecuteCommandAsync(rpc, command, cancellationToken) : noEdits;
            }
            catch (RemoteRpcException ex)
            {
                LoggingService.Warn($"LSP server '{_spec.Command}' could not apply a code action: {ex.Message}");
                return noEdits;
            }
        }

        /// <summary>
        /// Runs a command on the server and returns the edits it asks for with workspace/applyEdit meanwhile. They are answered
        /// as applied because the caller applies them right after.
        /// </summary>
        async Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> ExecuteCommandAsync(JsonRpc rpc, JsonElement command, CancellationToken cancellationToken)
        {
            await _commandGate.WaitAsync(cancellationToken);
            try
            {
                var edits = new List<JsonElement>();
                lock (_commandEditsLock) _commandEdits = edits;
                try
                {
                    await rpc.InvokeWithParameterObjectAsync<JsonElement>("workspace/executeCommand", new
                    {
                        command = command.GetProperty("command").GetString(),
                        arguments = command.TryGetProperty("arguments", out var arguments) && arguments.ValueKind == JsonValueKind.Array
                            ? arguments.EnumerateArray().ToArray() : Array.Empty<JsonElement>(),
                    }, cancellationToken);
                }
                finally
                {
                    lock (_commandEditsLock) _commandEdits = null;
                }
                // Positions of a second edit count in the text the first one left, which the caller does not have yet.
                return edits.Count == 1 ? ParseWorkspaceEditChanges(edits[0]) : new Dictionary<string, IReadOnlyList<TextEdit>>();
            }
            finally
            {
                _commandGate.Release();
            }
        }

        object OnApplyEdit(JsonElement parameters)
        {
            lock (_commandEditsLock)
            {
                if (_commandEdits is not { Count: 0 } || !parameters.TryGetProperty("edit", out var edit))
                    return new { applied = false, failureReason = "Only one edit, and only from a running command, is supported." };
                _commandEdits.Add(edit.Clone());
                return new { applied = true };
            }
        }

        static bool HasEdit(JsonElement action) => action.TryGetProperty("edit", out var edit) && edit.ValueKind == JsonValueKind.Object;

        /// <summary>A Command in the list instead of a CodeAction: its "command" is the identifier itself.</summary>
        static bool IsBareCommand(JsonElement action) => action.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String;

        bool TryGetServerCommand(JsonElement action, out JsonElement command)
        {
            command = IsBareCommand(action) ? action : action.TryGetProperty("command", out var nested) ? nested : default;
            return command.ValueKind == JsonValueKind.Object
                && command.TryGetProperty("command", out var name) && name.ValueKind == JsonValueKind.String
                && _serverCommands.Contains(name.GetString()!);
        }

        /// <summary>The server's diagnostics that touch <paramref name="span"/>, as it sent them.</summary>
        JsonElement[] GetRawDiagnostics(string uri, TextSpan span)
        {
            if (!_rawDiagnosticsByUri.TryGetValue(uri, out var diagnostics))
                return Array.Empty<JsonElement>();
            return diagnostics.Where(diagnostic => {
                if (!diagnostic.TryGetProperty("range", out var rangeProperty))
                    return false;
                var range = ConvertRange(rangeProperty);
                return Compare(range.Start, span.End) <= 0 && Compare(span.Start, range.End) <= 0;
            }).ToArray();

            static int Compare(TextPosition a, TextPosition b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);
        }

        public void OnTextChanged(DocumentId documentId, TextChange change)
        {
            // No caller currently invokes this on ILanguageService (MainPage re-syncs the
            // whole buffer via UpsertDocumentAsync before every feature call instead).
        }

        public Task<IReadOnlyList<NavigationTarget>> FindMemberAsync(
            string typeFullName, string methodName, int? parameterCount, CancellationToken cancellationToken)
        {
            // Solution-wide symbol-by-name lookup (as opposed to `workspace/symbol`, an LSP
            // request this backend is not asked to fulfil today - it serves the languages the add-ins register,
            // not the C#/VB test-explorer navigation use).
            return Task.FromResult<IReadOnlyList<NavigationTarget>>(Array.Empty<NavigationTarget>());
        }

        async Task<bool> EnsureStartedAsync(CancellationToken cancellationToken)
        {
            if (_unavailable)
                return false;
            if (_rpc is not null)
                return true;

            using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            cancellationToken = startup.Token;
            await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_unavailable)
                    return false;
                if (_rpc is not null)
                    return true;

                // A previous instance may have died (e.g. the TypeScript 7 Go server's
                // documented nil-*Session crash under startup-race document traffic, see
                // doc/technotes/typescript.md "Known problems" #1) - OnRpcDisconnected already
                // cleared _rpc/_process and _openDocuments so this path starts a fresh process
                // and replays didOpen for every still-open document, rather than leaving the
                // service permanently broken until the whole app restarts.
                if (_process is { } dead)
                {
                    try { if (!dead.HasExited) dead.Kill(entireProcessTree: true); } catch { /* best-effort */ }
                    dead.Dispose();
                    _process = null;
                }

                _connection?.Dispose();
                _connection = null;
                HeaderDelimitedMessageHandler handler;
                var formatter = new SystemTextJsonFormatter();
                if (_spec.ConnectAsync is { } connect)
                {
                    System.IO.Stream connection;
                    try
                    {
                        connection = await connect(cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        LoggingService.Warn($"LSP server '{_spec.Command}' unavailable ({ex.Message}); falling back to lexical-only highlighting for {_spec.LanguageId}.");
                        _unavailable = true;
                        return false;
                    }
                    _connection = connection;
                    handler = new HeaderDelimitedMessageHandler(connection, connection, formatter);
                }
                else
                {
                    var startInfo = new ProcessStartInfo(_spec.Command)
                    {
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = false,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    if (_spec.StartsInWorkspace && Uri.TryCreate(_rootUri, UriKind.Absolute, out var workspaceRoot) && workspaceRoot.IsFile)
                        startInfo.WorkingDirectory = Path.TrimEndingDirectorySeparator(workspaceRoot.LocalPath);
                    else if (!string.IsNullOrEmpty(_spec.WorkingDirectory))
                        startInfo.WorkingDirectory = _spec.WorkingDirectory;

                    foreach (var variable in _spec.EnvironmentVariablesToRemove)
                        startInfo.Environment.Remove(variable);
                    foreach (var (name, value) in _spec.Environment)
                        startInfo.Environment[name] = value;

                    foreach (var argument in _spec.Arguments)
                        startInfo.ArgumentList.Add(argument);

                    Process process;
                    try
                    {
                        process = Process.Start(startInfo)
                            ?? throw new InvalidOperationException($"Failed to start '{_spec.Command}'.");
                    }
                    catch (Exception ex)
                    {
                        LoggingService.Warn($"LSP server '{_spec.Command}' unavailable ({ex.Message}); falling back to lexical-only highlighting for {_spec.LanguageId}.");
                        _unavailable = true;
                        return false;
                    }

                    _process = process;
                    handler = new HeaderDelimitedMessageHandler(process.StandardInput.BaseStream, process.StandardOutput.BaseStream, formatter);
                }
                var rpc = new JsonRpc(handler);
                // Notifications whose params are an object (publishDiagnostics, logMessage) must be bound as ONE object: with the
                // default named-parameter binding a handler taking a single JsonElement is never invoked, and every pushed
                // diagnostic was silently dropped (measured with a standalone StreamJsonRpc 2.25 client against a server that
                // publishes diagnostics: 0 handler calls without UseSingleObjectParameterDeserialization, 1 with it).
                if (_spec.ClientNotificationHandlers is null || !_spec.ClientNotificationHandlers.ContainsKey("textDocument/publishDiagnostics"))
                    AddObjectNotification(rpc, "textDocument/publishDiagnostics", parameters => { OnPublishDiagnostics(parameters); ServerNotification?.Invoke("textDocument/publishDiagnostics", parameters); });
                if (_spec.ClientNotificationHandlers is null || !_spec.ClientNotificationHandlers.ContainsKey(InactiveRegionsMethod))
                    AddObjectNotification(rpc, InactiveRegionsMethod, parameters => { OnInactiveRegions(parameters); ServerNotification?.Invoke(InactiveRegionsMethod, parameters); });
                if (_spec.ClientRequestHandlers is null || !_spec.ClientRequestHandlers.ContainsKey("workspace/applyEdit"))
                {
                    Func<JsonElement, object> applyEdit = OnApplyEdit;
                    rpc.AddLocalRpcMethod(applyEdit.Method, applyEdit.Target, new JsonRpcMethodAttribute("workspace/applyEdit") { UseSingleObjectParameterDeserialization = true });
                }
                AddServerRequests(rpc);
                if (_spec.ClientRequestHandlers is not null)
                {
                    foreach (var (method, callback) in _spec.ClientRequestHandlers)
                    {
                        rpc.AddLocalRpcMethod(callback.Method, callback.Target,
                            new JsonRpcMethodAttribute(method) { UseSingleObjectParameterDeserialization = true });
                    }
                }
				if (_spec.ClientNotificationHandlers is not null)
				{
					foreach (var (method, callback) in _spec.ClientNotificationHandlers)
						AddObjectNotification(rpc, method, parameters => { if (method == "textDocument/publishDiagnostics") OnPublishDiagnostics(parameters); if (method == InactiveRegionsMethod) OnInactiveRegions(parameters); if (method == "window/logMessage") OnServerLogMessage(parameters); ServerNotification?.Invoke(method, parameters); callback(parameters); });
				}
	                if (_spec.ClientNotificationHandlers is null || !_spec.ClientNotificationHandlers.ContainsKey("window/logMessage"))
	                    AddObjectNotification(rpc, "window/logMessage", new Action<JsonElement>(OnServerLogMessage));
                rpc.Disconnected += OnRpcDisconnected;
                rpc.StartListening();

                // Deliberately NOT assigning _rpc yet - see the assignment at the end of this
                // method for why. Everything below uses the local `rpc`, never the field.
				var initializeResult = await rpc.InvokeWithParameterObjectAsync<JsonElement>("initialize", new
                {
                    processId = Environment.ProcessId,
                    // Optional in the protocol, but the Pascal language server (pasls) fails without it.
                    clientInfo = new { name = "OpenDevelop", version = RevisionClass.FullVersion },
                    rootUri = _rootUri,
						workspaceFolders = WorkspaceFolders(),
                    // Server-specific initialization options (e.g. fsautocomplete's
                    // AutomaticWorkspaceInit) - omitted entirely when the launch spec has none so
                    // other servers never see an unexpected member.
                    initializationOptions = _spec.InitializationOptions,
                    capabilities = new
                    {
							workspace = new {
								workspaceFolders = true,
								applyEdit = true,
								workspaceEdit = new { documentChanges = true },
								symbol = new { dynamicRegistration = false },
								// The server may ask for these again (a project finished loading): see AddServerRequests.
								semanticTokens = new { refreshSupport = true },
								diagnostics = new { refreshSupport = true },
								// Servers with settings may ask for them (workspace/configuration); some, such as ty, read them only so.
								configuration = _spec.Settings is not null,
							},
							window = new { workDoneProgress = true, showMessage = new { }, showDocument = new { support = true } },
							textDocument = new
						{
							completion = new {
								contextSupport = true,
								completionItem = new {
									snippetSupport = _spec.SupportsCompletionSnippets,
									documentationFormat = new[] { "markdown", "plaintext" },
									preselectSupport = true,
									labelDetailsSupport = true,
									commitCharactersSupport = true,
									insertReplaceSupport = true,
									deprecatedSupport = true,
									tagSupport = new { valueSet = new[] { 1 } },
									resolveSupport = new { properties = new[] { "documentation", "detail", "additionalTextEdits" } },
								},
							},
							synchronization = new { didSave = true },
							signatureHelp = new {
								contextSupport = true,
								signatureInformation = new {
									documentationFormat = new[] { "markdown", "plaintext" },
									parameterInformation = new { labelOffsetSupport = true },
									activeParameterSupport = true,
								},
							},
							foldingRange = new { dynamicRegistration = false },
							inlayHint = new { dynamicRegistration = false },
							documentLink = new { dynamicRegistration = false, tooltipSupport = true },
							implementation = new { linkSupport = true },
							typeDefinition = new { linkSupport = true },
							callHierarchy = new { dynamicRegistration = false },
							typeHierarchy = new { dynamicRegistration = false },
							onTypeFormatting = new { dynamicRegistration = false },
							hover = new { contentFormat = new[] { "markdown", "plaintext" } },
							definition = new { dynamicRegistration = false },
							documentSymbol = new { dynamicRegistration = false, hierarchicalDocumentSymbolSupport = true },
							references = new { dynamicRegistration = false },
							documentHighlight = new { dynamicRegistration = false },
							formatting = new { dynamicRegistration = false },
							rangeFormatting = new { dynamicRegistration = false },
							rename = new { dynamicRegistration = false, prepareSupport = true },
							publishDiagnostics = new { relatedInformation = true, tagSupport = new { valueSet = new[] { UnnecessaryDiagnosticTag } } },
							// Pulled diagnostics have their own tag support: TypeScript's server marks unused and unreachable code
							// as unnecessary only when it is declared here.
							diagnostic = new { dynamicRegistration = false, relatedDocumentSupport = false, tagSupport = new { valueSet = new[] { UnnecessaryDiagnosticTag } } },
							semanticTokens = new { requests = new { full = true }, tokenTypes = SupportedSemanticTokenTypes, tokenModifiers = Array.Empty<string>(), formats = new[] { "relative" } },
							// clangd's extension: it then reports the code the preprocessor leaves out as textDocument/inactiveRegions
							// instead of colouring it as comments.
							inactiveRegionsCapabilities = new { inactiveRegions = true },
                            // Any kind is fine, since GetCodeActionsAsync does not filter by kind, but the set must name them:
                            // servers (docker-langserver) send edits only to a client that lists "quickfix".
                            codeAction = new
                            {
                                codeActionLiteralSupport = new { codeActionKind = new { valueSet = new[] { "", "quickfix", "refactor", "refactor.extract", "refactor.inline", "refactor.rewrite", "source", "source.organizeImports" } } },
                                isPreferredSupport = true,
                                disabledSupport = true,
                                dataSupport = true,
                                resolveSupport = new { properties = new[] { "edit" } },
                            },
                        },
                    },
				}, cancellationToken).ConfigureAwait(false);
				_semanticTokenTypes = ReadSemanticTokenTypes(initializeResult);
				_incrementalSync = ReadIncrementalSync(initializeResult);
				ReadEditCapabilities(initializeResult);
				ReadFeatureCapabilities(initializeResult);
                // ROOT CAUSE of the TypeScript 7 (Go) server's documented nil-*Session crash
                // (doc/technotes/typescript.md "Known problems" #1), found by cloning
                // microsoft/typescript-go at the exact installed commit and adding temporary
                // stderr diagnostics to its own dispatch loop: NotifyAsync("initialized") (no
                // params overload) sends the notification with NO "params" member at all.
                // lsproto.UnmarshalParams rejects that outright - "params must be an object or
                // array" (absent/null is explicitly disallowed) - for any method NOT declared
                // NoParams, and InitializedParams isn't. So `initialized` was being REJECTED
                // with ErrorCodeInvalidParams before handleInitialized ever ran, meaning
                // s.session was NEVER created for the rest of that server's lifetime - not a
                // timing race at all, a deterministic, 100%-reproducible protocol violation.
                // Every later request (semanticTokens/full, hover, etc.) then crashed the
                // server via the separate, also-real upstream gap this file documents
                // (registerLanguageServiceDocumentRequestHandler skips the session-nil guard
                // its sibling registration functions have). Confirmed live: a diagnostic build
                // of tsgo showed `initialized` reaching the dispatch loop but its handler's own
                // "about to assign session" line never printing, while every subsequent
                // message's dispatch trace showed session-nil=true right up to the crash.
                // LSP's own spec allows omitting params on notifications that declare none, but
                // InitializedParams is specified as an (optional-content but present) object -
                // sending a literal `{}` is what every other real LSP client does.
                await rpc.NotifyWithParameterObjectAsync("initialized", new { }).ConfigureAwait(false);
                // Servers that read their settings only when told (PowerShell Editor Services) otherwise run with all of them
                // unset, which is not their documented defaults.
                int settingsVersion = _spec.SettingsVersion;
                if (LspFolderSettings.Global(_spec.Settings) is { } settings)
                    await rpc.NotifyWithParameterObjectAsync("workspace/didChangeConfiguration", new { settings }).ConfigureAwait(false);

                // TypeScript 7 (Go)'s LSP server dispatches `initialized` and all later
                // messages through the SAME sequential queue - a later message genuinely
                // cannot be processed before `initialized` finishes creating the session
                // (confirmed by reading internal/lsp/server.go's dispatchLoop/dynamic_queue.go
                // upstream: single-consumer, strict FIFO). This delay is therefore NOT what
                // was preventing the server's own documented crash (raising it 5x, to 1500 ms,
                // measured live to have zero effect) - the actual race was entirely on OUR
                // side, fixed by the _rpc assignment below. Kept only because removing it is
                // unverified and it's cheap; doc/technotes/typescript.md has the full analysis.
                if (string.Equals(_spec.LanguageId, "typescript", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(_spec.LanguageId, "javascript", StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                }

                // Only now - after the full initialize/initialized handshake has actually
                // completed on the wire - is this connection safe to hand to OTHER concurrent
                // callers via EnsureStartedAsync's fast path (`if (_rpc is not null) return
                // true;`, checked OUTSIDE _startGate). Assigning _rpc right after
                // StartListening() (as this used to) exposed it to that fast path the instant
                // the process could receive bytes, well before initialize/initialized were even
                // sent - a concurrent caller (e.g. the semantic colorizer refreshing while
                // UpsertDocumentAsync's own didOpen was still in flight) could see a non-null
                // _rpc and fire its own request on the same connection, which StreamJsonRpc is
                // free to write to the wire concurrently with (i.e. BEFORE) this method's own
                // still-pending `initialize`/`initialized` traffic. That request would then be
                // the first thing the Go server's dispatch queue sees after a bare `initialize`
                // - hitting a server-side gap where `registerLanguageServiceDocumentRequestHandler`
                // (unlike its sibling `registerRequestHandler`/`registerNotificationHandler`)
                // never checks `session == nil` before dereferencing it, which crashed the
                // server with the exact nil-*Session panic this file documents. Confirmed via a
                // local clone of microsoft/typescript-go at the exact installed commit
                // (session.go:909/976/989, server.go:864 - byte-for-byte matching the crash's
                // own stack trace). Deferring this assignment until here means every concurrent
                // caller genuinely waits on _startGate until the handshake is complete, closing
                // the client-side half of the race outright.
                _rpc = rpc;
                // Settings replaced since they were pushed above found no connection to tell (LspServiceManager.SetSettings).
                if (_spec.SettingsVersion != settingsVersion)
                    await NotifySettingsChangedAsync().ConfigureAwait(false);
                return true;
            }
            finally
            {
                _startGate.Release();
            }
        }

        /// <summary>Registers a notification handler that receives the whole <c>params</c> object as its single argument.</summary>
        static void AddObjectNotification(JsonRpc rpc, string method, Action<JsonElement> handler)
            => rpc.AddLocalRpcMethod(handler.Method, handler.Target,
                new JsonRpcMethodAttribute(method) { UseSingleObjectParameterDeserialization = true });

        void OnServerLogMessage(JsonElement parameters)
        {
            var message = parameters.TryGetProperty("message", out var messageProperty) ? messageProperty.GetString() : null;
            LoggingService.Debug($"LSP server log ({_spec.LanguageId}): {message}");
        }

        /// <summary>Fires when the server process dies or the pipe breaks for any reason -
        /// notably the TypeScript 7 Go server's documented nil-*Session startup-race crash
        /// (doc/technotes/typescript.md). Clears the connection so the next
        /// <see cref="EnsureStartedAsync"/> call restarts the process instead of forever
        /// throwing "connection lost" against a dead <see cref="_rpc"/> - without this, one
        /// early crash permanently disabled the language service until the whole app restarted.
        /// Also clears <see cref="_openDocuments"/> so the fresh process gets a real
        /// textDocument/didOpen (not a didChange against a document it never opened) the next
        /// time a feature call pushes the buffer via <see cref="UpsertDocumentAsync"/>.</summary>
        void OnRpcDisconnected(object? sender, JsonRpcDisconnectedEventArgs e)
        {
            // A connection RestartAsync replaced can report its end after the new one started: that one's state stays.
            if (_rpc is { } current && !ReferenceEquals(sender, current))
                return;
            if (e.Reason != DisconnectedReason.LocallyDisposed)
                LoggingService.Warn($"LSP server '{_spec.Command}' disconnected ({e.Reason}: {e.Description}); will restart on next request.");
            _rpc = null;
            _openDocuments.Clear();
            _inactiveRegionsByUri.Clear();
            _pullResultIds.Clear();
            EndProgress();
        }

        void OnPublishDiagnostics(JsonElement parameters)
        {
            if (!parameters.TryGetProperty("uri", out var uriProperty))
                return;

            var uri = uriProperty.GetString();
            if (string.IsNullOrEmpty(uri))
                return;
            StoreDiagnostics(uri, parameters.TryGetProperty("diagnostics", out var diagnostics) ? diagnostics : default);
            // A server publishes when it is ready, often in two steps (the syntax first): an editor that has asked before that
            // would keep the older result until the next edit.
            if (_readDiagnosticsByUri.TryGetValue(uri, out var read) && !AreSame(read, _diagnosticsByUri[uri]))
                ICSharpCode.ILSpy.Util.MessageBus.Send(this, new LanguageDiagnosticsChangedMessageEventArgs(FromUri(uri), resultsAreReady: true));
        }

        static bool AreSame(IReadOnlyList<LanguageDiagnostic> first, IReadOnlyList<LanguageDiagnostic> second)
            => first.Count == second.Count && first.Zip(second).All(pair => pair.First.Id == pair.Second.Id && pair.First.Message == pair.Second.Message
                && pair.First.Severity == pair.Second.Severity && pair.First.IsUnnecessary == pair.Second.IsUnnecessary && pair.First.Span.Equals(pair.Second.Span));

        /// <summary>A document's diagnostics, published or pulled: an array of LSP Diagnostic; anything else is none.</summary>
        void StoreDiagnostics(string uri, JsonElement diagnosticsProperty)
        {
            var diagnostics = diagnosticsProperty.ValueKind == JsonValueKind.Array
                ? diagnosticsProperty.EnumerateArray().Select(ConvertDiagnostic).ToArray()
                : Array.Empty<LanguageDiagnostic>();
            _diagnosticsByUri[uri] = diagnostics;
            _rawDiagnosticsByUri[uri] = diagnostics.Length == 0 ? Array.Empty<JsonElement>()
                : diagnosticsProperty.EnumerateArray().Select(diagnostic => diagnostic.Clone()).ToArray();
        }

        public void PublishDiagnostics(JsonElement parameters) => OnPublishDiagnostics(parameters);

        const string InactiveRegionsMethod = "textDocument/inactiveRegions";

        /// <summary>
        /// clangd's <c>textDocument/inactiveRegions</c> (<c>{ textDocument: { uri }, regions: Range[] }</c>): the code the
        /// preprocessor leaves out. Kept for <see cref="GetSemanticTokensAsync"/>; when they changed, the document's editors are
        /// told to ask again, since the server sends them after its own analysis, not in answer to a request.
        /// </summary>
        void OnInactiveRegions(JsonElement parameters)
        {
            if (!parameters.TryGetProperty("textDocument", out var document) || document.ValueKind != JsonValueKind.Object
                || !document.TryGetProperty("uri", out var uriProperty) || string.IsNullOrEmpty(uriProperty.GetString()))
                return;
            var uri = CanonicalDocumentUri(uriProperty.GetString()!);
            var regions = parameters.TryGetProperty("regions", out var regionsProperty) && regionsProperty.ValueKind == JsonValueKind.Array
                ? regionsProperty.EnumerateArray().Select(TryConvertRange).Where(range => range != null).Select(range => range!.Value).ToArray()
                : Array.Empty<LspRange>();
            var previous = _inactiveRegionsByUri.TryGetValue(uri, out var known) ? known : Array.Empty<LspRange>();
            _inactiveRegionsByUri[uri] = regions;
            if (!previous.SequenceEqual(regions))
                ICSharpCode.ILSpy.Util.MessageBus.Send(this, new LanguageClassificationsChangedMessageEventArgs(FromUri(uri)));
        }

        public void PublishInactiveRegions(JsonElement parameters) => OnInactiveRegions(parameters);

        static LspRange? TryConvertRange(JsonElement range)
        {
            if (range.ValueKind != JsonValueKind.Object || !range.TryGetProperty("start", out var start) || !range.TryGetProperty("end", out var end)
                || !TryGetPosition(start, out int startLine, out int startCharacter) || !TryGetPosition(end, out int endLine, out int endCharacter))
                return null;
            return new LspRange(startLine, startCharacter, endLine, endCharacter);

            static bool TryGetPosition(JsonElement position, out int line, out int character)
            {
                line = character = 0;
                return position.ValueKind == JsonValueKind.Object
                    && position.TryGetProperty("line", out var lineProperty) && lineProperty.TryGetInt32(out line) && line >= 0
                    && position.TryGetProperty("character", out var characterProperty) && characterProperty.TryGetInt32(out character) && character >= 0;
            }
        }

        readonly record struct LspRange(int StartLine, int StartCharacter, int EndLine, int EndCharacter);
        public void PublishExternalDiagnostics(JsonElement parameters)
        {
            if (!parameters.TryGetProperty("uri", out var uriProperty) || string.IsNullOrEmpty(uriProperty.GetString())) return;
            var uri = CanonicalDocumentUri(uriProperty.GetString()!);
            var diagnostics = parameters.TryGetProperty("diagnostics", out var value) && value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray().Select(ConvertDiagnostic).ToArray() : Array.Empty<LanguageDiagnostic>();
            _externalDiagnosticsByUri[uri] = diagnostics;
        }
        public void ClearExternalDiagnostics(string uri) => _externalDiagnosticsByUri.TryRemove(CanonicalDocumentUri(uri), out _);

        static void CollectDocumentSymbols(JsonElement token, List<DocumentOutlineNode> results)
        {
            var kindNumber = token.TryGetProperty("kind", out var kindProperty) && kindProperty.ValueKind == JsonValueKind.Number
                ? kindProperty.GetInt32()
                : 0;

            if (IsContainerSymbolKind(kindNumber))
            {
                // Namespace/module/package/file: not a symbol worth its own outline entry,
                // recurse to surface what's inside at the same level.
                if (token.TryGetProperty("children", out var childrenToken) && childrenToken.ValueKind == JsonValueKind.Array)
                {
                    foreach (var child in childrenToken.EnumerateArray())
                        CollectDocumentSymbols(child, results);
                }
                return;
            }

            // Generic LSP backends (XAML/HTML/CSS/F#) return plain hierarchical symbols whose
            // kinds carry no C# type/member semantics. Preserve their nesting as-is - the old
            // type/member flattening turned every nested XAML element into a detached top-level
            // entry, so the Outline pad showed a single arbitrary node instead of the document
            // structure. Document order is kept (no name sort): XAML outlines read top-to-bottom.
            ConvertDocumentSymbol(token, results);
        }

        static void ConvertDocumentSymbol(JsonElement token, List<DocumentOutlineNode> results)
        {
            var kindNumber = token.TryGetProperty("kind", out var kindProperty) && kindProperty.ValueKind == JsonValueKind.Number
                ? kindProperty.GetInt32()
                : 0;

            var children = new List<DocumentOutlineNode>();
            if (token.TryGetProperty("children", out var childrenToken) && childrenToken.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in childrenToken.EnumerateArray())
                {
                    var childKind = child.TryGetProperty("kind", out var childKindProperty) && childKindProperty.ValueKind == JsonValueKind.Number
                        ? childKindProperty.GetInt32()
                        : 0;
                    if (IsContainerSymbolKind(childKind))
                    {
                        if (child.TryGetProperty("children", out var grandChildren) && grandChildren.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var grandChild in grandChildren.EnumerateArray())
                                ConvertDocumentSymbol(grandChild, children);
                        }
                        continue;
                    }
                    ConvertDocumentSymbol(child, children);
                }
            }

            var name = token.TryGetProperty("name", out var nameProperty) ? nameProperty.GetString() ?? string.Empty : string.Empty;
            results.Add(new DocumentOutlineNode(
                name, ConvertSymbolKind(kindNumber), GetDocumentSymbolSpan(token),
                children.ToArray(), GetDocumentSymbolExtentSpan(token)));
        }

        static TextSpan GetDocumentSymbolSpan(JsonElement token)
        {
            // DocumentSymbol has selectionRange/range; SymbolInformation has location.range.
            // Prefer selectionRange (just the name token) — this is the "jump to declaration"
            // navigation target, not the full extent (see GetDocumentSymbolExtentSpan for that).
            var range = token.TryGetProperty("selectionRange", out var selectionRange) ? selectionRange
                : token.TryGetProperty("range", out var plainRange) ? plainRange
                : token.TryGetProperty("location", out var location) && location.TryGetProperty("range", out var locationRange) ? locationRange
                : default;
            return range.ValueKind == JsonValueKind.Object ? ConvertRange(range) : default;
        }

        /// <summary>
        /// The full declaration span (DocumentSymbol's own `range`, which spans the whole
        /// type/method body) — for nav-bar caret containment, distinct from the name-only
        /// navigation span <see cref="GetDocumentSymbolSpan"/> returns.
        /// </summary>
        static TextSpan GetDocumentSymbolExtentSpan(JsonElement token)
        {
            var range = token.TryGetProperty("range", out var plainRange) ? plainRange
                : token.TryGetProperty("selectionRange", out var selectionRange) ? selectionRange
                : token.TryGetProperty("location", out var location) && location.TryGetProperty("range", out var locationRange) ? locationRange
                : default;
            return range.ValueKind == JsonValueKind.Object ? ConvertRange(range) : default;
        }

        static bool IsContainerSymbolKind(int kind) => kind is 1 or 2 or 3 or 4; // File, Module, Namespace, Package

        static bool IsTypeSymbolKind(int kind) => kind is 5 or 10 or 11 or 19 or 23; // Class, Enum, Interface, Object, Struct

        static string ConvertSymbolKind(int kind)
        {
            // LSP SymbolKind numeric values (textDocument/documentSymbol).
            return kind switch
            {
                5 => "Class",
                6 => "Method",
                7 => "Property",
                8 => "Field",
                9 => "Constructor",
                10 => "Enum",
                11 => "Interface",
                12 => "Function",
                13 => "Variable",
                14 => "Constant",
                19 => "Object",
                23 => "Struct",
                24 => "Event",
                25 => "Operator",
                _ => "Symbol"
            };
        }

        static bool TryGetItemsArray(JsonElement result, out JsonElement items)
        {
            if (result.ValueKind == JsonValueKind.Array)
            {
                items = result;
                return true;
            }

            if (result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("items", out items)
                && items.ValueKind == JsonValueKind.Array)
            {
                return true;
            }

            items = default;
            return false;
        }

        static LanguageDiagnostic ConvertDiagnostic(JsonElement token)
        {
            var id = token.TryGetProperty("code", out var codeProperty)
                ? codeProperty.ValueKind switch
                {
                    JsonValueKind.String => codeProperty.GetString() ?? UnknownDiagnosticId,
                    JsonValueKind.Number => codeProperty.GetRawText(),
                    _ => UnknownDiagnosticId
                }
                : UnknownDiagnosticId;
            var message = token.TryGetProperty("message", out var messageProperty) ? messageProperty.GetString() ?? string.Empty : string.Empty;
            var severity = token.TryGetProperty("severity", out var severityProperty) && severityProperty.ValueKind == JsonValueKind.Number
                ? severityProperty.GetInt32()
                : (int?)null;

            return new LanguageDiagnostic(
                id,
                message,
                ConvertSeverity(severity),
                ConvertRange(token.GetProperty("range"))) {
                IsUnnecessary = token.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array
                    && tags.EnumerateArray().Any(tag => tag.ValueKind == JsonValueKind.Number && tag.TryGetInt32(out int value) && value == UnnecessaryDiagnosticTag),
            };
        }

        // LSP DiagnosticTag.Unnecessary: unused or switched-off code (rust-analyzer's inactive cfg code, fsautocomplete's
        // unused opens, TypeScript's unused declarations), drawn faded.
        const int UnnecessaryDiagnosticTag = 1;

        static DiagnosticSeverity ConvertSeverity(int? lspSeverity)
        {
            // LSP DiagnosticSeverity: 1=Error, 2=Warning, 3=Information, 4=Hint.
            return lspSeverity switch
            {
                1 => DiagnosticSeverity.Error,
                2 => DiagnosticSeverity.Warning,
                4 => DiagnosticSeverity.Hidden,
                _ => DiagnosticSeverity.Info
            };
        }

        static string ConvertHoverContents(JsonElement contents)
        {
            // LSP hover `contents` is one of: MarkupContent {kind,value}, MarkedString (string
            // or {language,value}), or MarkedString[]. Collapse whichever shape arrives to
            // plain text good enough for a tooltip.
            return contents.ValueKind switch
            {
                JsonValueKind.String => contents.GetString() ?? string.Empty,
                // MarkedString's { language, value } is code; without the fence it would be read as Markdown.
                JsonValueKind.Object when contents.TryGetProperty("language", out var language) && contents.TryGetProperty("value", out var code)
                    => "```" + language.GetString() + "\n" + code.GetString() + "\n```",
                JsonValueKind.Object when contents.TryGetProperty("value", out var value) => value.GetString() ?? string.Empty,
                JsonValueKind.Array => string.Join(
                    "\n\n",
                    contents.EnumerateArray().Select(ConvertHoverContents).Where(text => !string.IsNullOrEmpty(text))),
                _ => string.Empty
            };
        }

        static NavigationTarget ConvertDefinitionResult(JsonElement token)
        {
            // Location {uri,range} and LocationLink {targetUri,targetRange,...} are both valid
            // `textDocument/definition` result shapes; normalize to one.
            var uri = token.TryGetProperty("targetUri", out var targetUri)
                ? targetUri.GetString()
                : token.TryGetProperty("uri", out var plainUri) ? plainUri.GetString() : null;
            var range = token.TryGetProperty("targetSelectionRange", out var targetRange)
                ? targetRange
                : token.TryGetProperty("range", out var plainRange) ? plainRange : default;

            var span = range.ValueKind == JsonValueKind.Object ? ConvertRange(range) : default;
            return new NavigationTarget(uri is null ? string.Empty : FromUri(uri), span.Start, span);
        }

        static TextSpan ConvertRange(JsonElement range)
        {
            return new TextSpan(ConvertPosition(range.GetProperty("start")), ConvertPosition(range.GetProperty("end")));
        }

        static TextEdit ConvertLspTextEdit(JsonElement token)
        {
            var newText = token.TryGetProperty("newText", out var newTextProperty) ? newTextProperty.GetString() ?? string.Empty : string.Empty;
            return new TextEdit(ConvertRange(token.GetProperty("range")), newText);
        }

        static object ToLspRange(TextSpan span)
        {
            return new
            {
                start = new { line = span.Start.Line - 1, character = span.Start.Column - 1 },
                end = new { line = span.End.Line - 1, character = span.End.Column - 1 }
            };
        }

        static TextPosition ConvertPosition(JsonElement position)
        {
            var line = position.TryGetProperty("line", out var lineProperty) ? lineProperty.GetInt32() : 0;
            var character = position.TryGetProperty("character", out var characterProperty) ? characterProperty.GetInt32() : 0;
            return new TextPosition(line + 1, character + 1);
        }

        static object ToLspPosition(string text, int offset)
        {
            offset = Math.Clamp(offset, 0, text.Length);
            var line = 0;
            var lineStart = 0;
            for (var i = 0; i < offset; i++)
            {
                if (text[i] == '\n')
                {
                    line++;
                    lineStart = i + 1;
                }
            }

            return new { line, character = offset - lineStart };
        }

        /// <summary>The offset of a one-based position; past the end of its line, the end of the text at most.</summary>
        static int ToOffset(string text, TextPosition position)
        {
            var offset = 0;
            for (var line = 1; line < position.Line; line++)
            {
                var end = text.IndexOf('\n', offset);
                if (end < 0)
                    return text.Length;
                offset = end + 1;
            }
            return Math.Min(text.Length, offset + position.Column - 1);
        }

        static string GetIdentifierAt(string text, int offset)
        {
            offset = Math.Clamp(offset, 0, text.Length);
            var start = offset;
            var end = offset;
            while (start > 0 && IsIdentifierCharacter(text[start - 1]))
                start--;
            while (end < text.Length && IsIdentifierCharacter(text[end]))
                end++;
            return text.Substring(start, end - start);
        }

        static bool IsIdentifierCharacter(char value) => char.IsLetterOrDigit(value) || value == '_';

		/// <summary>What the server declares for rename and code actions: each is <c>true</c> or an object of options.</summary>
		void ReadEditCapabilities(JsonElement initializeResult)
		{
			JsonElement capabilities = default;
			bool hasCapabilities = initializeResult.ValueKind == JsonValueKind.Object
				&& initializeResult.TryGetProperty("capabilities", out capabilities) && capabilities.ValueKind == JsonValueKind.Object;
			JsonElement Provider(string name) => hasCapabilities && capabilities.TryGetProperty(name, out var value) ? value : default;
			static bool Option(JsonElement provider, string name) => provider.ValueKind == JsonValueKind.Object
				&& provider.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

			var rename = Provider("renameProvider");
			_supportsRename = rename.ValueKind is JsonValueKind.True or JsonValueKind.Object;
			_supportsPrepareRename = Option(rename, "prepareProvider");
			_resolvesCodeActions = Option(Provider("codeActionProvider"), "resolveProvider");
			var execute = Provider("executeCommandProvider");
			_serverCommands = execute.ValueKind == JsonValueKind.Object && execute.TryGetProperty("commands", out var commands) && commands.ValueKind == JsonValueKind.Array
				? commands.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).ToHashSet(StringComparer.Ordinal)
				: new HashSet<string>(StringComparer.Ordinal);
		}

		static string[] ReadSemanticTokenTypes(JsonElement initializeResult)
		{
			if (initializeResult.ValueKind != JsonValueKind.Object
			    || !initializeResult.TryGetProperty("capabilities", out var capabilities)
			    || !capabilities.TryGetProperty("semanticTokensProvider", out var provider)
			    || provider.ValueKind != JsonValueKind.Object
			    || !provider.TryGetProperty("legend", out var legend)
			    || !legend.TryGetProperty("tokenTypes", out var tokenTypes)
			    || tokenTypes.ValueKind != JsonValueKind.Array)
				return Array.Empty<string>();
			return tokenTypes.EnumerateArray().Select(token => token.GetString() ?? string.Empty).ToArray();
		}

		// textDocumentSync is either a TextDocumentSyncKind number or an options object whose
		// "change" member is one; 2 is Incremental.
		static bool ReadIncrementalSync(JsonElement initializeResult)
		{
			if (initializeResult.ValueKind != JsonValueKind.Object
			    || !initializeResult.TryGetProperty("capabilities", out var capabilities)
			    || capabilities.ValueKind != JsonValueKind.Object
			    || !capabilities.TryGetProperty("textDocumentSync", out var sync))
				return false;
			if (sync.ValueKind == JsonValueKind.Object && !sync.TryGetProperty("change", out sync))
				return false;
			return sync.ValueKind == JsonValueKind.Number && sync.TryGetInt32(out var kind) && kind == 2;
		}

		/// <summary>
		/// The one ranged <c>TextDocumentContentChangeEvent</c> that turns <paramref name="oldText"/>
		/// into <paramref name="newText"/>: the text between their common prefix and common suffix.
		/// Positions are zero-based lines and UTF-16 code units, the protocol's default encoding.
		/// A text with a lone "\r" before the end of the range is replaced in full instead: the
		/// protocol counts it as a line ending, but servers disagree (clangd counts only "\n" and
		/// drops the document on the resulting out-of-range edit).
		/// </summary>
		static object CreateIncrementalChange(string oldText, string newText)
		{
			int limit = Math.Min(oldText.Length, newText.Length);
			int prefix = 0;
			while (prefix < limit && oldText[prefix] == newText[prefix])
				prefix++;
			int suffix = 0;
			while (suffix < limit - prefix && oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix])
				suffix++;

			// Neither end of the range may fall inside a "\r\n" line ending of the old text (such an
			// offset has no line/character position) or inside a surrogate pair of either text (half
			// a pair cannot be sent). Widen the range instead: the character given back is common
			// to both texts, so the edit stays correct.
			if (prefix > 0 && (IsInsideLineEndingOrSurrogatePair(oldText, prefix) || IsInsideLineEndingOrSurrogatePair(newText, prefix)))
				prefix--;
			if (suffix > 0 && (IsInsideLineEndingOrSurrogatePair(oldText, oldText.Length - suffix) || IsInsideLineEndingOrSurrogatePair(newText, newText.Length - suffix)))
				suffix--;
			int oldEnd = oldText.Length - suffix;

			// One pass over the old text up to the end of the range, counting line endings.
			int line = 0, lineStart = 0, startLine = 0, startCharacter = 0;
			for (int i = 0; ; i++) {
				if (i == prefix) {
					startLine = line;
					startCharacter = i - lineStart;
				}
				if (i == oldEnd)
					break;
				char c = oldText[i];
				if (c == '\r' && (i + 1 == oldText.Length || oldText[i + 1] != '\n'))
					return new { text = newText };
				if (c == '\n') {
					line++;
					lineStart = i + 1;
				}
			}

			return new {
				range = new {
					start = new { line = startLine, character = startCharacter },
					end = new { line, character = oldEnd - lineStart }
				},
				text = newText.Substring(prefix, newText.Length - suffix - prefix)
			};
		}

		static bool IsInsideLineEndingOrSurrogatePair(string text, int offset)
			=> offset > 0 && offset < text.Length
			   && ((text[offset - 1] == '\r' && text[offset] == '\n')
			       || (char.IsHighSurrogate(text[offset - 1]) && char.IsLowSurrogate(text[offset])));

		static int GetOffset(string text, int requestedLine, int character)
		{
			var line = 0;
			var offset = 0;
			while (offset < text.Length && line < requestedLine) {
				if (text[offset++] == '\n')
					line++;
			}
			return Math.Clamp(offset + character, 0, text.Length);
		}

		static TextPosition ToTextPosition(string text, int offset)
		{
			offset = Math.Clamp(offset, 0, text.Length);
			var line = 0;
			var lineStart = 0;
			for (var index = 0; index < offset; index++) {
				if (text[index] == '\n') {
					line++;
					lineStart = index + 1;
				}
			}
			return new TextPosition(line + 1, offset - lineStart + 1);
		}

        static string ToUri(string fileName)
        {
            return new Uri(Path.GetFullPath(fileName)).AbsoluteUri;
        }

		static string CanonicalDocumentUri(string fileNameOrUri)
			=> Uri.TryCreate(fileNameOrUri, UriKind.Absolute, out var uri) && uri.IsFile ? ToUri(uri.LocalPath) : ToUri(fileNameOrUri);

        static string FromUri(string uri)
        {
            return Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile
                ? parsed.LocalPath
                : uri;
        }

        sealed class OpenDocument
        {
            public int Version { get; set; }
            public string Text { get; set; } = string.Empty;
        }
    }
}
