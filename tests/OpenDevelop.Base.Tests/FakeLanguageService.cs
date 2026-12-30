using ICSharpCode.SharpDevelop.LanguageServices;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// A configurable <see cref="ILanguageService"/> double for testing code that only needs
/// <see cref="GetDocumentOutlineAsync"/>/<see cref="FindReferencesAsync"/>/
/// <see cref="GetDerivedSymbolsAsync"/> - the three members <c>LanguageOpenLensAnchorProvider</c>/
/// <c>LanguageOpenLensProvider</c> call. Every other member throws
/// <see cref="NotSupportedException"/> so an accidental dependency on unconfigured behavior fails
/// loudly instead of silently returning an empty/null default.
/// </summary>
sealed class FakeLanguageService : ILanguageService, ILanguageServiceDocumentLifecycle
{
	public List<string> ClosedFiles { get; } = new();
	public Task CloseDocumentAsync(string fileName)
	{
		ClosedFiles.Add(fileName);
		return Task.CompletedTask;
	}

        /// <inheritdoc/>
        public WorkspaceDocumentInfo? GetWorkspaceDocumentInfo(DocumentId documentId) => null;

        /// <inheritdoc/>
        public LensDocumentResult LensResult { get; set; } = new(DocumentReadiness.Ready, Array.Empty<LensAnchorResult>());
        public int LensCalls { get; private set; }
        /// <summary>When set, the answer comes with it.</summary>
        public TaskCompletionSource<LensDocumentResult>? LensAnswer { get; set; }
        public CancellationToken LensToken { get; private set; }
        public Task<LensDocumentResult> GetLensDocumentAsync(DocumentId documentId, CancellationToken cancellationToken)
        {
            LensCalls++;
            LensToken = cancellationToken;
            return LensAnswer?.Task ?? Task.FromResult(LensResult);
        }

        public DocumentReadiness GetDocumentReadiness(DocumentId documentId) => Readiness;
        public DocumentReadiness Readiness { get; set; } = DocumentReadiness.Ready;
        public long WorkspaceRevision { get; set; }
        public long GetWorkspaceRevision() => WorkspaceRevision;

	public IReadOnlyList<DocumentOutlineNode> Outline { get; set; } = Array.Empty<DocumentOutlineNode>();
	public SymbolReferencesResult? References { get; set; }
	public SymbolHierarchyResult? DerivedSymbols { get; set; }
	public Task<SymbolKindInfo?>? SymbolKind { get; set; }
	public int UpsertDocumentCallCount { get; private set; }
	public DocumentId? RefreshedDocument { get; private set; }

	public Task UpsertDocumentAsync(DocumentId documentId, string text, CancellationToken cancellationToken)
	{
		UpsertDocumentCallCount++;
		return Task.CompletedTask;
	}

	/// <summary>Runs before the outline is answered, such as an edit that makes the answer old.</summary>
	public Action? BeforeOutline { get; set; }

	public Task<IReadOnlyList<DocumentOutlineNode>> GetDocumentOutlineAsync(DocumentId documentId, CancellationToken cancellationToken)
	{
		BeforeOutline?.Invoke();
		return Task.FromResult(Outline);
	}

	public Task<SymbolReferencesResult?> FindReferencesAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) =>
		Task.FromResult(References);

	public Task<SymbolHierarchyResult?> GetDerivedSymbolsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) =>
		Task.FromResult(DerivedSymbols);

	public Task<CompletionResult> GetCompletionsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<QuickInfo?> GetQuickInfoAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<IReadOnlyList<LanguageDiagnostic>> GetDiagnosticsAsync(DocumentId documentId, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<IReadOnlyList<NavigationTarget>> GoToDefinitionAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<IReadOnlyList<TextEdit>> FormatAsync(DocumentId documentId, TextSpan? span, CancellationToken cancellationToken) => throw new NotSupportedException();
	public void OnTextChanged(DocumentId documentId, TextChange change) => throw new NotSupportedException();
	public Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> RenameSymbolAsync(DocumentId documentId, int offset, string newName, CancellationToken cancellationToken, bool renameOverloads = false, bool renameInStrings = false, bool renameInComments = false) => throw new NotSupportedException();
	public Task<string?> GetSymbolNameAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<bool> IsValidIdentifierAsync(DocumentId documentId, string name, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<IReadOnlyList<NavigationTarget>> FindMemberAsync(string typeFullName, string methodName, int? parameterCount, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<IReadOnlyList<CodeActionInfo>> GetCodeActionsAsync(DocumentId documentId, TextSpan span, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> ApplyCodeActionAsync(DocumentId documentId, string actionId, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<ExtractInterfaceInfo?> GetExtractInterfaceInfoAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<ExtractInterfaceResult?> ExtractInterfaceAsync(DocumentId documentId, int offset, string interfaceName, IReadOnlyList<string> memberIds, bool addInterfaceToClass, bool includeComments, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<SymbolKindInfo?> GetSymbolKindAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) => SymbolKind ?? throw new NotSupportedException();
	public Task<IReadOnlyList<SemanticToken>> GetSemanticTokensAsync(DocumentId documentId, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<SymbolHierarchyResult?> GetBaseSymbolsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<string?> GetHelpKeywordAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task<string?> GetContainingTypeNameAsync(DocumentId documentId, int offset, CancellationToken cancellationToken) => throw new NotSupportedException();
	public Task RefreshProjectAsync(DocumentId documentId, CancellationToken cancellationToken)
	{
		RefreshedDocument = documentId;
		return Task.CompletedTask;
	}
}
