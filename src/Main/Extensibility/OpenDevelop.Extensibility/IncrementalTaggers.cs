using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Editor
{
	/// <summary>
	/// Ranges of one document in order, none touching another (VS's NormalizedTextRangeCollection): ranges that share
	/// characters or touch are joined.
	/// </summary>
	public sealed class NormalizedTextRangeCollection : IReadOnlyList<TextRange>
	{
		readonly TextRange[] ranges;

		/// <param name="document">The document of every range.</param>
		/// <param name="ranges">Ranges in any order, of <paramref name="document"/> or plain offsets in it.</param>
		public NormalizedTextRangeCollection(TextDocumentSnapshot document, IEnumerable<TextRange> ranges)
		{
			TextDocumentSnapshot = document ?? throw new ArgumentNullException(nameof(document));
			var result = new List<TextRange>();
			foreach (TextRange range in Checked(ranges).OrderBy(r => r.Start).ThenBy(r => r.End)) {
				if (result.Count > 0 && result[^1].End >= range.Start)
					result[^1] = new TextRange(document, result[^1].Start, Math.Max(result[^1].End, range.End) - result[^1].Start);
				else
					result.Add(new TextRange(document, range.Start, range.Length));
			}
			this.ranges = result.ToArray();
		}

		/// <summary>The document the ranges are in.</summary>
		public TextDocumentSnapshot TextDocumentSnapshot { get; }

		public int Count => ranges.Length;

		public TextRange this[int index] => ranges[index];

		public IEnumerator<TextRange> GetEnumerator() => ((IEnumerable<TextRange>)ranges).GetEnumerator();

		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

		/// <summary>
		/// The text both these ranges and <paramref name="other"/> cover, which is of the same document. An empty range (an
		/// edit that only deleted, say) is kept where these ranges contain or touch its position.
		/// </summary>
		public NormalizedTextRangeCollection Intersect(IEnumerable<TextRange> other)
		{
			var result = new List<TextRange>();
			foreach (TextRange range in Checked(other)) {
				foreach (TextRange own in ranges) {
					if (own.OverlapsWith(range) || (own.IsEmpty || range.IsEmpty) && own.IntersectsWith(range))
						result.Add(own.Intersection(range)!.Value);
				}
			}
			return new NormalizedTextRangeCollection(TextDocumentSnapshot, result);
		}

		/// <inheritdoc cref="Intersect(IEnumerable{TextRange})"/>
		public NormalizedTextRangeCollection Intersect(NormalizedTextRangeCollection other) => Intersect((IEnumerable<TextRange>)other);

		/// <summary>These ranges in the later (or earlier) snapshot <paramref name="document"/>.</summary>
		public NormalizedTextRangeCollection TranslateTo(TextDocumentSnapshot document, TextRangeTrackingMode trackingMode)
		{
			if (document == null)
				throw new ArgumentNullException(nameof(document));
			return ReferenceEquals(document, TextDocumentSnapshot) ? this
				: new NormalizedTextRangeCollection(document, ranges.Select(r => r.TranslateTo(document, trackingMode)));
		}

		IEnumerable<TextRange> Checked(IEnumerable<TextRange> given)
		{
			foreach (TextRange range in given ?? throw new ArgumentNullException(nameof(given))) {
				if (range.Document != null && !ReferenceEquals(range.Document, TextDocumentSnapshot))
					throw new ArgumentException("A range is of another document snapshot; translate it first (TextRange.TranslateTo).", nameof(given));
				yield return range;
			}
		}
	}

	/// <summary>
	/// Keeps the tags of one text view up to date, as VisualStudio.Extensibility's TextViewTagger: created when the editor
	/// opens (<see cref="TextViewTaggerProvider.CreateTaggerAsync"/>) and disposed when it closes. It is asked for the tags
	/// of ranges once and told about every edit after that, and gives the IDE only the tags of the ranges it has looked at
	/// again (<see cref="UpdateTagsAsync"/>); the other tags stay and follow the text. Only the edits cross the process, not
	/// the text. Its <c>On</c> methods run on a background thread, one at a time; edits made while one runs arrive together.
	/// </summary>
	public abstract class TextViewTagger : IDisposable
	{
		TextViewTaggerSession? session;

		internal void Attach(TextViewTaggerSession session)
		{
			if (Interlocked.CompareExchange(ref this.session, session, null) != null)
				throw new InvalidOperationException(GetType() + " already serves a text view; CreateTaggerAsync returns a new tagger for each.");
		}

		TextViewTaggerSession Session => session ?? throw new InvalidOperationException("The tagger is not connected to its text view before CreateTaggerAsync returns.");

		/// <summary>The document's location.</summary>
		public Uri DocumentUri => Session.View.Uri;

		/// <summary>The document's full path.</summary>
		public string FilePath => Session.View.FilePath;

		/// <summary>The IDE wants the tags of <paramref name="requestedRanges"/>: look at them and call <see cref="UpdateTagsAsync"/>.</summary>
		/// <param name="recalculateAll">True after <see cref="InvalidateTagsCacheAsync"/>: nothing remembered may be used again.</param>
		protected internal abstract Task OnRequestTagsAsync(NormalizedTextRangeCollection requestedRanges, bool recalculateAll, CancellationToken cancellationToken);

		/// <summary>
		/// The text changed. Override it to look only at the ranges the edits touch (<see cref="TextEdit.RangeAfterEdit"/>)
		/// and call <see cref="UpdateTagsAsync"/> with them; unless overridden, all requested ranges are requested again.
		/// </summary>
		protected internal virtual async Task OnTextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken)
			=> await OnRequestTagsAsync(await GetAllRequestedRangesAsync(e.After!.Document, cancellationToken).ConfigureAwait(false), false, cancellationToken).ConfigureAwait(false);

		/// <summary>
		/// Every range requested so far, in <paramref name="document"/>. OpenDevelop requests the whole document when the
		/// editor opens, since its scroll bar shows the tags of all of it.
		/// </summary>
		protected Task<NormalizedTextRangeCollection> GetAllRequestedRangesAsync(TextDocumentSnapshot document, CancellationToken cancellationToken)
			=> Task.FromResult(Session.RequestedRanges.TranslateTo(document, TextRangeTrackingMode.EdgeInclusive));

		/// <summary>
		/// What the tags depend on besides the text changed (a setting, say): <see cref="OnRequestTagsAsync"/> is called again
		/// for every requested range. Returns at once.
		/// </summary>
		public Task InvalidateTagsCacheAsync(CancellationToken cancellationToken)
		{
			Session.Invalidate();
			return Task.CompletedTask;
		}

		/// <summary>
		/// Replaces the tags that overlap <paramref name="updatedRanges"/> by <paramref name="tags"/>. The ranges and tags may be
		/// of any snapshot the tagger was given, the latest when they are plain offsets; the IDE moves them to the current text,
		/// tags as their <see cref="TextMarkerTag.TrackingMode"/> says.
		/// </summary>
		protected Task UpdateTagsAsync(IReadOnlyCollection<TextRange> updatedRanges, IEnumerable<TextMarkerTag> tags, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			Session.Update(updatedRanges ?? throw new ArgumentNullException(nameof(updatedRanges)), tags ?? throw new ArgumentNullException(nameof(tags)));
			return Task.CompletedTask;
		}

		/// <summary>The editor closed.</summary>
		protected virtual void Dispose(bool disposing)
		{
		}

		public void Dispose()
		{
			Dispose(true);
			GC.SuppressFinalize(this);
		}
	}

	/// <summary>Handles changes joined by a <see cref="TextViewChangesAggregator"/>; false keeps them, to be joined with the next ones.</summary>
	public delegate Task<bool> AggregateTextViewChangedCallback(TextViewChangedArgs e, CancellationToken cancellationToken);

	/// <summary>Handles changes joined by a <see cref="TextViewChangesAggregator"/>.</summary>
	public delegate Task AggregateTextViewChangedSimpleCallback(TextViewChangedArgs e, CancellationToken cancellationToken);

	/// <summary>Handles changes joined by a <see cref="TextViewChangesAggregator"/>, given the view before and after them.</summary>
	public delegate Task AggregateTextViewChangedNoEditsCallback(TextViewSnapshot before, TextViewSnapshot after, CancellationToken cancellationToken);

	/// <summary>
	/// Joins the changes a slow <see cref="ITextViewChangedListener"/> receives, as VisualStudio.Extensibility's
	/// TextViewChangesAggregator: pass each change on to <see cref="TextViewChangedAsync"/>, which returns at once. The
	/// callback runs in the background, one call at a time; the changes of a file made while it runs reach the next call as one.
	/// </summary>
	public sealed class TextViewChangesAggregator : IDisposable
	{
		readonly AggregateTextViewChangedCallback callback;
		readonly CancellationTokenSource disposed = new();
		readonly object gate = new();
		// At most one change per file, in the order their first change came.
		readonly List<TextViewChangedArgs> pending = new();
		// Those of them the callback kept: they wait for their file's next change, which replaces them.
		readonly HashSet<object> kept = new(ReferenceEqualityComparer.Instance);
		bool running;
		Exception? failure;

		public TextViewChangesAggregator(AggregateTextViewChangedCallback callback)
		{
			this.callback = callback ?? throw new ArgumentNullException(nameof(callback));
		}

		public TextViewChangesAggregator(AggregateTextViewChangedSimpleCallback callback)
		{
			if (callback == null)
				throw new ArgumentNullException(nameof(callback));
			this.callback = async (e, cancellationToken) => {
				await callback(e, cancellationToken).ConfigureAwait(false);
				return true;
			};
		}

		/// <param name="callback">Given the view after the change twice where the view before it is unknown (the first change seen of
		/// a file); not called when the view closed.</param>
		public TextViewChangesAggregator(AggregateTextViewChangedNoEditsCallback callback)
		{
			if (callback == null)
				throw new ArgumentNullException(nameof(callback));
			this.callback = async (e, cancellationToken) => {
				if (e.After != null)
					await callback(e.Before ?? e.After, e.After, cancellationToken).ConfigureAwait(false);
				return true;
			};
		}

		/// <summary>Hands <paramref name="e"/> to the callback, joined with the changes it has not been given yet.</summary>
		/// <exception cref="AggregateException">An earlier call of the callback failed; this change is handed on all the same.</exception>
		public Task TextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken)
		{
			if (e == null)
				throw new ArgumentNullException(nameof(e));
			cancellationToken.ThrowIfCancellationRequested();
			Exception? failed;
			lock (gate) {
				if (disposed.IsCancellationRequested)
					throw new ObjectDisposedException(nameof(TextViewChangesAggregator));
				Join(e, later: true);
				failed = failure;
				failure = null;
				if (!running) {
					running = true;
					_ = Task.Run(RunAsync, CancellationToken.None);
				}
			}
			return failed == null ? Task.CompletedTask : Task.FromException(new AggregateException(failed));
		}

		void Join(TextViewChangedArgs e, bool later)
		{
			int index = pending.FindIndex(p => string.Equals(p.FilePath, e.FilePath, StringComparison.OrdinalIgnoreCase));
			if (index >= 0) {
				kept.Remove(pending[index]);
				pending[index] = later ? TextViewChangedArgs.Join(pending[index], e) : TextViewChangedArgs.Join(e, pending[index]);
			} else if (later)
				pending.Add(e);
			else
				pending.Insert(0, e);
		}

		async Task RunAsync()
		{
			while (true) {
				TextViewChangedArgs next;
				lock (gate) {
					int index = disposed.IsCancellationRequested ? -1 : pending.FindIndex(p => !kept.Contains(p));
					if (index < 0) {
						running = false;
						return;
					}
					next = pending[index];
					pending.RemoveAt(index);
				}
				bool handled;
				try {
					handled = await callback(next, disposed.Token).ConfigureAwait(false);
				} catch (OperationCanceledException) when (disposed.IsCancellationRequested) {
					continue;
				} catch (Exception ex) {
					handled = true;
					lock (gate)
						failure = ex;
				}
				if (!handled) {
					lock (gate) {
						bool changedMeanwhile = pending.Exists(p => string.Equals(p.FilePath, next.FilePath, StringComparison.OrdinalIgnoreCase));
						Join(next, later: false);
						if (!changedMeanwhile)
							kept.Add(next);
					}
				}
			}
		}

		/// <summary>Changes not handed to the callback yet are dropped, and a running call's token is cancelled.</summary>
		public void Dispose()
		{
			lock (gate) {
				pending.Clear();
				kept.Clear();
				disposed.Cancel();
			}
		}
	}
}

namespace OpenDevelop.Extensibility.Hosting
{
	using OpenDevelop.Extensibility.Editor;

	/// <summary>Tags a tagger gave for ranges of the text of one version.</summary>
	/// <param name="Version">The version, as numbered by <see cref="ITextViewTaggerSession.Change"/>; 0 is the text the session was opened with.</param>
	public sealed record TextViewTagsUpdate(int Version, IReadOnlyList<TextRange> Ranges, IReadOnlyList<TextMarkerTag> Tags);

	/// <summary>The IDE's connection to the <see cref="TextViewTagger"/> of one editor, in process or in an add-in host. Disposing it disposes the tagger.</summary>
	public interface ITextViewTaggerSession : IDisposable
	{
		/// <summary>The text became <paramref name="version"/> through <paramref name="edits"/>, each an edit of the text the one before it left.</summary>
		void Change(int version, IReadOnlyList<TextEdit> edits, TextRange selection, int caretOffset);

		/// <summary>Completes when the tagger serves no longer: it could not be created (the task's exception), its process ended, or the session was disposed.</summary>
		Task Completion { get; }
	}

	/// <summary>Runs one <see cref="TextViewTagger"/> where its extension runs: keeps its text up to date and calls it, one call at a time.</summary>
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
