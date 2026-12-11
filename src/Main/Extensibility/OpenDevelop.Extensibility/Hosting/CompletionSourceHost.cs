using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Hosting
{
	using OpenDevelop.Extensibility.Editor;

	/// <summary>An item of a <see cref="CompletionListResult"/>.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record CompletionItemResult(string DisplayText, string InsertText, int? CaretOffset, string? Description, string? Image, bool ResolvesInsertText);

	/// <summary>A completion source's list, in the form that crosses processes; its range lies in the document and holds the position.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record CompletionListResult(int ListId, CompletionItemResult[] Items, int Start, int Length, string WordCharacters);

	/// <summary>
	/// Asks one <see cref="CompletionSource"/> for the IDE (in process or in the extension's process), and keeps its latest
	/// list, so that the item the user chooses is the source's own object.
	/// </summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class CompletionSourceHost
	{
		readonly CompletionSource source;
		readonly object gate = new();
		IReadOnlyList<CompletionItem> latest = Array.Empty<CompletionItem>();
		int latestId;

		public CompletionSourceHost(CompletionSource source)
		{
			this.source = source ?? throw new ArgumentNullException(nameof(source));
		}

		/// <summary>The source's list; null when it has none.</summary>
		public async Task<CompletionListResult?> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken)
		{
			if (request == null)
				throw new ArgumentNullException(nameof(request));
			CompletionList? list = await source.GetCompletionsAsync(request, cancellationToken).ConfigureAwait(false);
			if (list == null || list.Items.Count == 0)
				return null;
			TextRange range = list.ApplicableTo ?? new TextRange(request.Position, 0);
			if (range.Start < 0 || range.Length < 0 || range.Start > request.Position || range.End < request.Position || range.End > request.Document.Length)
				throw new InvalidOperationException($"{source.GetType().FullName} applies its completions to {range.Start}..{range.End}, which does not hold the position {request.Position}.");
			CompletionItem[] items = list.Items.ToArray();
			int id;
			lock (gate) {
				id = ++latestId;
				latest = items;
			}
			return new CompletionListResult(id, Array.ConvertAll(items, item => {
				string insert = item.InsertText ?? item.DisplayText;
				return new CompletionItemResult(item.DisplayText, insert,
					item.CaretOffset is int caret ? Math.Clamp(caret, 0, insert.Length) : null, item.Description,
					item.Image is { Name.Length: > 0 } image ? image.Name : null, item.ResolvesInsertText);
			}), range.Start, range.Length, list.WordCharacters ?? string.Empty);
		}

		/// <summary>The text to insert for an item of the list <paramref name="listId"/>; null for nothing, or when a newer list replaced it.</summary>
		public Task<string?> GetInsertTextAsync(int listId, int index, CancellationToken cancellationToken)
		{
			CompletionItem item;
			lock (gate) {
				if (listId != latestId || index < 0 || index >= latest.Count)
					return Task.FromResult<string?>(null);
				item = latest[index];
			}
			return source.GetInsertTextAsync(item, cancellationToken);
		}
	}
}
