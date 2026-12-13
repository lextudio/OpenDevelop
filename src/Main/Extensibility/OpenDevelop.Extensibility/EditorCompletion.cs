using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>Which documents a <see cref="CompletionSource"/> completes, and which typed characters ask it.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class CompletionSourceConfiguration
	{
		/// <summary>The documents it completes, as a text view extension's; none for every document.</summary>
		public IReadOnlyList<DocumentFilter> AppliesTo { get; init; } = Array.Empty<DocumentFilter>();

		/// <summary>The characters that ask for completions when they are typed; the user can ask anywhere with Ctrl+Space.</summary>
		public string TriggerCharacters { get; init; } = string.Empty;

		/// <summary>Whether the first character of a word (a letter, a digit or '_') asks for completions too.</summary>
		public bool TriggersOnWords { get; init; }
	}

	/// <summary>What a <see cref="CompletionSource"/> is asked: to complete <see cref="Document"/> at <see cref="Position"/>.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class CompletionRequest
	{
		public CompletionRequest(TextDocumentSnapshot document, int position, char? typedCharacter = null)
		{
			Document = document ?? throw new ArgumentNullException(nameof(document));
			if (position < 0 || position > document.Length)
				throw new ArgumentOutOfRangeException(nameof(position));
			Position = position;
			TypedCharacter = typedCharacter;
		}

		public TextDocumentSnapshot Document { get; }

		/// <summary>The caret's offset, behind <see cref="TypedCharacter"/>.</summary>
		public int Position { get; }

		/// <summary>The character just typed; null when the user asked with Ctrl+Space.</summary>
		public char? TypedCharacter { get; }
	}

	/// <summary>An entry of a <see cref="CompletionList"/>.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public class CompletionItem
	{
		public CompletionItem(string displayText)
		{
			if (string.IsNullOrEmpty(displayText))
				throw new ArgumentException("A completion item needs a text.", nameof(displayText));
			DisplayText = displayText;
		}

		/// <summary>The text shown, which what the user types is matched against.</summary>
		public string DisplayText { get; }

		/// <summary>The text that replaces the typed one; null for <see cref="DisplayText"/>.</summary>
		public string? InsertText { get; init; }

		/// <summary>Where the caret goes, as an offset in the inserted text; null for its end.</summary>
		public int? CaretOffset { get; init; }

		/// <summary>Shown beside the selected item.</summary>
		public string? Description { get; init; }

		public ImageMoniker? Image { get; init; }

		/// <summary>
		/// Whether <see cref="CompletionSource.GetInsertTextAsync"/> is asked for the text when the user chooses the item,
		/// as for an item that first asks the user something.
		/// </summary>
		public bool ResolvesInsertText { get; init; }
	}

	/// <summary>A <see cref="CompletionSource"/>'s answer.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class CompletionList
	{
		public CompletionList(IReadOnlyList<CompletionItem> items)
		{
			Items = items ?? throw new ArgumentNullException(nameof(items));
		}

		public IReadOnlyList<CompletionItem> Items { get; }

		/// <summary>
		/// The range the chosen item replaces, which holds the request's position; its text before that position is what the
		/// user typed so far. Null for an empty range at the position.
		/// </summary>
		public TextRange? ApplicableTo { get; init; }

		/// <summary>The characters, besides letters, digits and '_', that continue the typed word instead of ending the list.</summary>
		public string WordCharacters { get; init; } = string.Empty;
	}

	/// <summary>
	/// Completes text in the documents it applies to ([Contribution]), beside what their language offers. This is
	/// OpenDevelop's own: VisualStudio.Extensibility has only language servers for it (<see cref="LanguageServer"/>, which
	/// is the better choice for a language of the extension's own), while Visual Studio's editor has
	/// <c>IAsyncCompletionSource</c>, after which it is named. The IDE shows the list when the caret has not left the word
	/// meanwhile and no other list is open. It runs in process or in the extension's add-in host.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public abstract class CompletionSource : ExtensionPart
	{
		public virtual CompletionSourceConfiguration CompletionSourceConfiguration => new();

		/// <summary>The completions at the request's position; null or an empty list for none.</summary>
		public abstract Task<CompletionList?> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken);

		/// <summary>
		/// The text to insert for <paramref name="item"/>, one that <see cref="CompletionItem.ResolvesInsertText"/> and the user
		/// chose; null to insert nothing.
		/// </summary>
		public virtual Task<string?> GetInsertTextAsync(CompletionItem item, CancellationToken cancellationToken)
			=> Task.FromResult<string?>(item.InsertText ?? item.DisplayText);
	}

	/// <summary>The documents a <see cref="QuickInfoSource"/> describes.</summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class QuickInfoSourceConfiguration
	{
		/// <summary>The documents it describes, as a text view extension's; none for every document.</summary>
		public IReadOnlyList<DocumentFilter> AppliesTo { get; init; } = Array.Empty<DocumentFilter>();
	}

	/// <summary>
	/// Gives the text of the tooltip at the mouse in the documents it applies to ([Contribution]). As
	/// <see cref="CompletionSource"/>, it is named after Visual Studio's editor (<c>IAsyncQuickInfoSource</c>). It is asked
	/// before the document's language, and the first text wins. It runs in process or in the extension's add-in host.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public abstract class QuickInfoSource : ExtensionPart
	{
		public virtual QuickInfoSourceConfiguration QuickInfoSourceConfiguration => new();

		/// <summary>The tooltip for the text at <paramref name="position"/>; null for none.</summary>
		public abstract Task<string?> GetQuickInfoAsync(TextDocumentSnapshot document, int position, CancellationToken cancellationToken);
	}

	/// <summary>The documents an <see cref="InlineCompletionSource"/> completes, and its name in Tools &gt; Options.</summary>
	public sealed class InlineCompletionSourceConfiguration
	{
		public InlineCompletionSourceConfiguration(string displayName)
		{
			DisplayName = string.IsNullOrWhiteSpace(displayName) ? throw new ArgumentException("A display name is required.", nameof(displayName)) : displayName;
		}

		/// <summary>The name the user picks the source by when several are installed.</summary>
		public string DisplayName { get; }

		/// <summary>The documents it completes, as a text view extension's; none for every document.</summary>
		public IReadOnlyList<DocumentFilter> AppliesTo { get; init; } = Array.Empty<DocumentFilter>();
	}

	/// <summary>
	/// Suggests the text that follows the caret, which the editor shows as grey "ghost text" that Tab inserts
	/// ([Contribution]; an OpenDevelop addition, after Visual Studio's inline suggestions and VS Code's
	/// <c>InlineCompletionItemProvider</c>). The editor asks one source at a time and cancels the request when the
	/// document or caret changes. It runs in process or in the extension's add-in host.
	/// </summary>
	public abstract class InlineCompletionSource : ExtensionPart
	{
		/// <summary>Read at build time from an uninitialized instance: return a new object, using no fields.</summary>
		public abstract InlineCompletionSourceConfiguration InlineCompletionSourceConfiguration { get; }

		/// <summary>The text to insert at <paramref name="position"/>; null or empty for none.</summary>
		public abstract Task<string?> GetInlineCompletionAsync(TextDocumentSnapshot document, int position, CancellationToken cancellationToken);
	}
}
