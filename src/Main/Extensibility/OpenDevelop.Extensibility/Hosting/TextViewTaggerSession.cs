using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Hosting
{
	using OpenDevelop.Extensibility.Editor;

	/// <summary>Tags a tagger gave for ranges of the text of one version.</summary>
	/// <param name="Version">The version, as numbered by <see cref="ITextViewTaggerSession.Change"/>; 0 is the text the session was opened with.</param>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed record TextViewTagsUpdate(int Version, IReadOnlyList<TextRange> Ranges, IReadOnlyList<TextMarkerTag> Tags);

	/// <summary>The IDE's connection to the <see cref="TextViewTagger"/> of one editor, in process or in an add-in host. Disposing it disposes the tagger.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public interface ITextViewTaggerSession : IDisposable
	{
		/// <summary>The text became <paramref name="version"/> through <paramref name="edits"/>, each an edit of the text the one before it left.</summary>
		void Change(int version, IReadOnlyList<TextEdit> edits, TextRange selection, int caretOffset);

		/// <summary>Completes when the tagger serves no longer: it could not be created (the task's exception), its process ended, or the session was disposed.</summary>
		Task Completion { get; }
	}

	/// <summary>Runs one <see cref="TextViewTagger"/> where its extension runs: keeps its text up to date and calls it, one call at a time.</summary>
	[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class TextViewTaggerSession : ITextViewTaggerSession
	{
		readonly Action<TextViewTagsUpdate> update;
		readonly Action<Exception> reportError;
		readonly CancellationTokenSource disposed = new();
		readonly SemaphoreSlim signal = new(0);
		readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
		// The version of each snapshot the tagger was given, for as long as something holds the snapshot.
		readonly ConditionalWeakTable<TextDocumentSnapshot, object> versions = new();
		readonly object gate = new();
		readonly List<TextEdit> pendingEdits = new();
		(int Version, TextRange Selection, int CaretOffset) pending;
		bool invalidated;
		volatile TextViewSnapshot view;
		volatile NormalizedTextRangeCollection requestedRanges;

		/// <param name="provider">Gets the provider, created and initialized.</param>
		/// <param name="update">Receives the tagger's updates, on any thread.</param>
		public TextViewTaggerSession(Func<Task<TextViewTaggerProvider>> provider, TextViewSnapshot view, Action<TextViewTagsUpdate> update, Action<Exception> reportError)
		{
			if (provider == null)
				throw new ArgumentNullException(nameof(provider));
			this.view = view ?? throw new ArgumentNullException(nameof(view));
			this.update = update ?? throw new ArgumentNullException(nameof(update));
			this.reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
			requestedRanges = new NormalizedTextRangeCollection(view.Document, new[] { new TextRange(0, view.Document.Length) });
			versions.Add(view.Document, 0);
			Completion = Task.Run(() => RunAsync(provider), CancellationToken.None);
		}

		/// <summary>True when <paramref name="type"/> keeps a tagger per text view (it overrides CreateTaggerAsync) instead of giving all tags each time.</summary>
		public static bool CreatesTaggers(Type type)
			=> type != null && type.GetMethod(nameof(TextViewTaggerProvider.CreateTaggerAsync), new[] { typeof(TextViewSnapshot), typeof(CancellationToken) })?.DeclaringType is { } declaring
				&& declaring != typeof(TextViewTaggerProvider);

		/// <summary>Completes when the tagger was created, or with the exception that prevented it.</summary>
		public Task Opened => opened.Task;

		public Task Completion { get; }

		internal TextViewSnapshot View => view;

		internal NormalizedTextRangeCollection RequestedRanges => requestedRanges;

		public void Change(int version, IReadOnlyList<TextEdit> edits, TextRange selection, int caretOffset)
		{
			if (edits == null)
				throw new ArgumentNullException(nameof(edits));
			lock (gate) {
				pendingEdits.AddRange(edits);
				pending = (version, selection, caretOffset);
			}
			signal.Release();
		}

		internal void Invalidate()
		{
			lock (gate)
				invalidated = true;
			signal.Release();
		}

		async Task RunAsync(Func<Task<TextViewTaggerProvider>> getProvider)
		{
			CancellationToken token = disposed.Token;
			TextViewTagger tagger;
			try {
				TextViewTaggerProvider provider = await getProvider().ConfigureAwait(false);
				tagger = await provider.CreateTaggerAsync(view, token).ConfigureAwait(false)
					?? throw new InvalidOperationException(provider.GetType() + ".CreateTaggerAsync returned no tagger.");
				tagger.Attach(this);
				opened.TrySetResult();
			} catch (Exception ex) {
				opened.TrySetException(ex);
				throw;
			}
			try {
				await GuardAsync(() => tagger.OnRequestTagsAsync(requestedRanges, false, token)).ConfigureAwait(false);
				while (!token.IsCancellationRequested) {
					await signal.WaitAsync(token).ConfigureAwait(false);
					TextEdit[] edits;
					(int Version, TextRange Selection, int CaretOffset) change;
					bool recalculate;
					lock (gate) {
						edits = pendingEdits.ToArray();
						pendingEdits.Clear();
						change = pending;
						recalculate = invalidated;
						invalidated = false;
					}
					if (edits.Length > 0) {
						TextViewSnapshot before = view;
						var document = new TextDocumentSnapshot(before.FilePath, TextEdit.Apply(before.Document.Text, edits));
						var after = new TextViewSnapshot(document, change.Selection, change.CaretOffset);
						versions.Add(document, change.Version);
						view = after;
						requestedRanges = requestedRanges.TranslateTo(document, TextRangeTrackingMode.EdgeInclusive);
						var args = new TextViewChangedArgs(before.FilePath, after) { Before = before, Edits = TextEdit.Compose(edits, before.Document, document) };
						// Everything is looked at again below when the tags were invalidated as well.
						await GuardAsync(() => tagger.OnTextViewChangedAsync(args, token)).ConfigureAwait(false);
					}
					if (recalculate)
						await GuardAsync(() => tagger.OnRequestTagsAsync(requestedRanges, true, token)).ConfigureAwait(false);
				}
			} catch (OperationCanceledException) when (token.IsCancellationRequested) {
			} finally {
				try {
					tagger.Dispose();
				} catch (Exception ex) {
					reportError(ex);
				}
			}
		}

		// A tagger that fails once is told about the next edit all the same.
		async Task GuardAsync(Func<Task> call)
		{
			try {
				await call().ConfigureAwait(false);
			} catch (OperationCanceledException) when (disposed.IsCancellationRequested) {
				throw;
			} catch (Exception ex) {
				reportError(ex);
			}
		}

		internal void Update(IReadOnlyCollection<TextRange> ranges, IEnumerable<TextMarkerTag> tags)
		{
			if (disposed.IsCancellationRequested)
				return;
			TextMarkerTag[] given = tags.ToArray();
			TextDocumentSnapshot document = ranges.Select(r => r.Document).Concat(given.Select(t => t.Range.Document)).FirstOrDefault(d => d != null) ?? view.Document;
			if (!versions.TryGetValue(document, out object? version))
				throw new ArgumentException("The tags are of a document snapshot this tagger was not given.", nameof(ranges));
			TextRange In(TextRange range, TextRangeTrackingMode mode)
			{
				if (range.Document != null && !ReferenceEquals(range.Document, document))
					return range.TranslateTo(document, mode);
				if (range.End > document.Length)
					throw new ArgumentOutOfRangeException(nameof(ranges), range, "A range is outside the document.");
				return range;
			}
			var normalized = new NormalizedTextRangeCollection(document, ranges.Select(r => In(r, TextRangeTrackingMode.EdgeInclusive)));
			update(new TextViewTagsUpdate((int)version, normalized.ToArray(), given.Select(t => t with { Range = In(t.Range, t.TrackingMode) }).ToArray()));
		}

		public void Dispose() => disposed.Cancel();
	}
}
