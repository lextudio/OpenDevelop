#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// Editor features a language server or Roslyn offers beyond <see cref="ILanguageService"/>. A service implements it next to
	/// that contract; each member answers "nothing" when the server does not have the feature, without asking it. As for
	/// the other contract, the caller hands over the current text with <see cref="ILanguageService.UpsertDocumentAsync"/> first.
	/// </summary>
	public interface ILanguageServerFeatures
	{
		/// <summary>The characters that open completion, as the server declares them; empty before it runs.</summary>
		IReadOnlyCollection<char> CompletionTriggerCharacters { get; }

		/// <summary>The characters that open parameter help, as the server declares them.</summary>
		IReadOnlyCollection<char> SignatureTriggerCharacters { get; }

		/// <summary>The characters after which the server formats what was typed.</summary>
		IReadOnlyCollection<char> FormattingTriggerCharacters { get; }

		/// <summary><see cref="ILanguageService.GetCompletionsAsync"/> after typing <paramref name="typedCharacter"/>.</summary>
		Task<CompletionResult> GetCompletionsAsync(DocumentId documentId, int offset, char typedCharacter, CancellationToken cancellationToken);

		/// <summary>The item with the parts the server leaves out of the list: documentation and additional edits.</summary>
		Task<CompletionItem> ResolveCompletionAsync(CompletionItem item, CancellationToken cancellationToken);

		Task<SignatureHelpResult?> GetSignatureHelpAsync(DocumentId documentId, int offset, CancellationToken cancellationToken);

		/// <summary>Every occurrence in the document of the symbol at <paramref name="offset"/>.</summary>
		Task<IReadOnlyList<TextSpan>> GetDocumentHighlightsAsync(DocumentId documentId, int offset, CancellationToken cancellationToken);

		/// <summary>The regions that fold; null when the server does not compute them.</summary>
		Task<IReadOnlyList<TextSpan>?> GetFoldingRangesAsync(DocumentId documentId, CancellationToken cancellationToken);

		/// <summary>Type and parameter names the editor shows between the characters of the text.</summary>
		Task<IReadOnlyList<InlayHint>> GetInlayHintsAsync(DocumentId documentId, CancellationToken cancellationToken);

		/// <summary>Links in the text to other files or pages, such as an include or an image name.</summary>
		Task<IReadOnlyList<DocumentLink>> GetDocumentLinksAsync(DocumentId documentId, CancellationToken cancellationToken);

		/// <summary>The target of a link whose <see cref="DocumentLink.Target"/> is null; null when there is none.</summary>
		Task<string?> ResolveDocumentLinkAsync(DocumentLink link, CancellationToken cancellationToken);

		Task<IReadOnlyList<NavigationTarget>> GoToImplementationAsync(DocumentId documentId, int offset, CancellationToken cancellationToken);
		Task<IReadOnlyList<NavigationTarget>> GoToTypeDefinitionAsync(DocumentId documentId, int offset, CancellationToken cancellationToken);

		/// <summary>The callers of the function at <paramref name="offset"/>, or what it calls; null when there is no function there.</summary>
		Task<SymbolHierarchyResult?> GetCallHierarchyAsync(DocumentId documentId, int offset, bool incoming, CancellationToken cancellationToken);

		/// <summary>The symbols of the whole workspace that match <paramref name="query"/>.</summary>
		Task<IReadOnlyList<SymbolNavigationNode>> FindWorkspaceSymbolsAsync(string query, CancellationToken cancellationToken);

		/// <summary>The edits that format what was typed up to <paramref name="offset"/>, just after <paramref name="typedCharacter"/>.</summary>
		Task<IReadOnlyList<TextEdit>> FormatOnTypeAsync(DocumentId documentId, int offset, char typedCharacter, CancellationToken cancellationToken);

		/// <summary>The same with the editor's settings, for a service that does not know them and a file without an .editorconfig.</summary>
		Task<IReadOnlyList<TextEdit>> FormatOnTypeAsync(DocumentId documentId, int offset, char typedCharacter, TypingOptions? editor, CancellationToken cancellationToken)
			=> FormatOnTypeAsync(documentId, offset, typedCharacter, cancellationToken);

		/// <summary>The typed characters after which <see cref="CompleteTypingAsync"/> has something to add. Enter is a line feed.</summary>
		IReadOnlyCollection<char> TypingCharacters => Array.Empty<char>();

		/// <summary>What the editor adds after <paramref name="typedCharacter"/>, just before <paramref name="offset"/>: the indentation of a
		/// new line, the end of a block, the template of a documentation comment. Null when nothing.</summary>
		Task<TypingResult?> CompleteTypingAsync(DocumentId documentId, int offset, char typedCharacter, TypingOptions options, CancellationToken cancellationToken)
			=> Task.FromResult<TypingResult?>(null);

		/// <summary>Tells the server that the file was saved.</summary>
		Task NotifySavedAsync(string fileName);
	}

	/// <param name="InsertBlockEnd">Whether a new block gets its end.</param>
	/// <param name="UseTabs">The editor's setting, for a file that does not show its own yet.</param>
	public sealed record TypingOptions(bool InsertBlockEnd, bool UseTabs, int IndentationSize);

	/// <param name="CaretOffset">Where the caret goes in the text with the edits; null where it stays behind what was typed.</param>
	public sealed record TypingResult(IReadOnlyList<TextEdit> Edits, int? CaretOffset);

	public sealed record SignatureHelpResult(IReadOnlyList<SignatureInfo> Signatures, int ActiveSignature);

	/// <summary>One overload. The active parameter is <see cref="ParameterLength"/> characters of <see cref="Label"/> from
	/// <see cref="ParameterStart"/>; the length is 0 when none is active.</summary>
	public sealed record SignatureInfo(string Label, string? Documentation, int ParameterStart, int ParameterLength, string? ParameterDocumentation);

	public sealed record InlayHint(TextPosition Position, string Text, bool PaddingLeft, bool PaddingRight, string? ToolTip);

	/// <param name="Target">A URI, or null when <see cref="ILanguageServerFeatures.ResolveDocumentLinkAsync"/> has to find it.</param>
	/// <param name="Data">The server's own link, for that request.</param>
	public sealed record DocumentLink(TextSpan Span, string? Target, string? ToolTip, object? Data);
}
