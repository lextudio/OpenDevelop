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
