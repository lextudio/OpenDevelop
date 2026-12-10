using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Nerdbank.Streams;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Remoting;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Taggers that live with their editor (VS's TextViewTagger): only edits reach them, and their updates name the version
// and the ranges they are for. Also what they are built from: normalized ranges, composed edits, joined changes.
public class IncrementalTaggerTests
{
	static CancellationToken Ct => TestContext.Current.CancellationToken;

	static TextDocumentSnapshot Doc(string text) => new("/a.txt", text);

	static TextViewSnapshot View(string text) => new(Doc(text), new TextRange(0, 0), 0);

	[Fact]
	public void NormalizedRanges_AreSorted_Joined_AndIntersected()
	{
		TextDocumentSnapshot document = Doc("0123456789");
		var ranges = new NormalizedTextRangeCollection(document, new[] { new TextRange(6, 2), new TextRange(0, 2), new TextRange(2, 1), new TextRange(1, 1) });
		Assert.Equal(new[] { new TextRange(0, 3), new TextRange(6, 2) }, ranges);
		Assert.Same(document, ranges[0].Document);
		// Ranges that only touch share nothing; an empty one is kept where it touches.
		Assert.Equal(new[] { new TextRange(2, 1), new TextRange(6, 1) }, ranges.Intersect(new[] { new TextRange(2, 5) }));
		Assert.Empty(ranges.Intersect(new[] { new TextRange(3, 3) }));
		Assert.Equal(new[] { new TextRange(3, 0) }, ranges.Intersect(new[] { new TextRange(3, 0) }));
		Assert.Equal(new[] { new TextRange(0, 3), new TextRange(8, 2) }, ranges.TranslateTo(Doc("0123xx456789"), TextRangeTrackingMode.EdgeInclusive));
		Assert.Throws<ArgumentException>(() => ranges.Intersect(new[] { new TextRange(Doc("other"), 0, 1) }));
	}

	// Random edits one after another, composed, are separate edits of the first text that give the same last text.
	[Fact]
	public void EditsMadeTogether_ReachTheTagger_AsEditsOfTheTextItKnew()
	{
		var changes = new BlockingCollection<TextViewChangedArgs>();
		var random = new Random(7);
		for (int round = 0; round < 500; round++) {
			string text = new string(Enumerable.Range(0, random.Next(0, 30)).Select(i => (char)('a' + i)).ToArray());
			TextDocumentSnapshot before = Doc(text);
			var sequence = new List<TextEdit>();
			for (int i = random.Next(1, 6); i > 0; i--) {
				int start = random.Next(0, text.Length + 1);
				var edit = new TextEdit(new TextRange(start, random.Next(0, Math.Min(5, text.Length - start) + 1)), new string((char)('A' + i), random.Next(0, 4)));
				sequence.Add(edit);
				text = Apply(text, edit);
			}
			using var session = new TextViewTaggerSession(() => Task.FromResult<TextViewTaggerProvider>(new Recorder(changes)), new TextViewSnapshot(before, new TextRange(0, 0), 0), _ => { }, _ => { });
			session.Change(1, sequence, new TextRange(0, 0), 0);
			Assert.True(changes.TryTake(out var change, TimeSpan.FromSeconds(10)));
			Assert.Equal((before.Text, text), (change!.Before!.Document.Text, change.After!.Document.Text));
			var composed = change.Edits;
			Assert.Equal(text, composed.Reverse().Aggregate(before.Text, Apply));
			for (int i = 0; i < composed.Count; i++) {
				Assert.Equal(composed[i].Text, composed[i].RangeAfterEdit.CopyToString());
				Assert.True(i == 0 || composed[i - 1].Range.End < composed[i].Range.Start);
			}
		}
	}

	static string Apply(string text, TextEdit edit) => text.Remove(edit.Range.Start, edit.Range.Length).Insert(edit.Range.Start, edit.Text);

	sealed class Recorder(BlockingCollection<TextViewChangedArgs> changes) : TextViewTaggerProvider
	{
		public override Task<TextViewTagger> CreateTaggerAsync(TextViewSnapshot textView, CancellationToken cancellationToken) => Task.FromResult<TextViewTagger>(new Tagger(changes));

		sealed class Tagger(BlockingCollection<TextViewChangedArgs> changes) : TextViewTagger
		{
			protected override Task OnRequestTagsAsync(NormalizedTextRangeCollection requestedRanges, bool recalculateAll, CancellationToken cancellationToken) => Task.CompletedTask;

			protected override Task OnTextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken)
			{
				changes.Add(e, CancellationToken.None);
				return Task.CompletedTask;
			}
		}
	}

	[Contribution]
	public sealed class DigitTagger : TextViewTaggerProvider
	{
		public static readonly ConcurrentQueue<string> Log = new();
		public static TextViewTagger? Last;

		public override TextViewTaggerProviderConfiguration TextViewTaggerProviderConfiguration => new() {
			AppliesTo = [DocumentFilter.FromGlobPattern("**/*.digits")],
		};

		public override Task<TextViewTagger> CreateTaggerAsync(TextViewSnapshot textView, CancellationToken cancellationToken)
			=> textView.Document.Text == "refuse" ? throw new InvalidOperationException("refused") : Task.FromResult(Last = new Tagger());

		// Tags every digit of the ranges it looks at.
		sealed class Tagger : TextViewTagger
		{
			protected override Task OnRequestTagsAsync(NormalizedTextRangeCollection requestedRanges, bool recalculateAll, CancellationToken cancellationToken)
			{
				Log.Enqueue((recalculateAll ? "all again " : "request ") + string.Join(",", requestedRanges.Select(r => r.CopyToString())));
				return LookAsync(requestedRanges, cancellationToken);
			}

			protected override Task OnTextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken)
			{
				Log.Enqueue("change " + string.Join(",", e.Edits.Select(edit => edit.Range.Start + ":" + edit.RangeAfterEdit.CopyToString())));
				if (e.After!.Document.Text.Contains('!'))
					throw new InvalidOperationException("cannot read this");
				return LookAsync(new NormalizedTextRangeCollection(e.After.Document, e.Edits.Select(edit => edit.RangeAfterEdit)), cancellationToken);
			}

			Task LookAsync(NormalizedTextRangeCollection ranges, CancellationToken cancellationToken)
				=> UpdateTagsAsync(ranges, ranges.SelectMany(r => Enumerable.Range(0, r.Length).Where(i => char.IsDigit(r[i]))
					.Select(i => new TextMarkerTag(r.Slice(i, 1), TextMarkerKind.Highlight))), cancellationToken);

			protected override void Dispose(bool disposing) => Log.Enqueue("disposed " + FilePath);
		}
	}

	static string Describe(TextViewTagsUpdate update)
		=> update.Version + " [" + string.Join(",", update.Ranges.Select(r => r.Start + "+" + r.Length)) + "] " + string.Join(",", update.Tags.Select(t => t.Range.Start));

	// The same conversation with the tagger in process and behind the RPC an add-in host speaks.
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ATagger_LooksAtWhatWasEdited_AndLivesWithItsEditor(bool remote)
	{
		DigitTagger.Log.Clear();
		var updates = new BlockingCollection<TextViewTagsUpdate>();
		string Next()
		{
			Assert.True(updates.TryTake(out var update, TimeSpan.FromSeconds(10)), "No update; log: " + string.Join(" | ", DigitTagger.Log));
			return Describe(update!);
		}
		ITextViewTaggerSession session;
		ExtensibilityHostServer? server = null;
		var host = new ExtensionToolWindowTests.NullHost();
		Assert.True(TextViewTaggerSession.CreatesTaggers(typeof(DigitTagger)));
		Assert.False(TextViewTaggerSession.CreatesTaggers(typeof(ExtensionToolWindowTests.WordTagger)));
		if (remote) {
			var (ide, extension) = FullDuplexStream.CreatePair();
			_ = ExtensionProcess.RunAsync(extension, typeof(DigitTagger).Assembly);
			server = ExtensibilityHostServer.Start(host, ide);
			session = server.OpenTextViewTagger(typeof(DigitTagger).FullName!, View("a1b2"), updates.Add);
		} else {
			session = await new ExtensionCommandFactory(host, _ => null!, work => Task.Run(work), _ => { }).OpenTextViewTaggerAsync(typeof(DigitTagger), View("a1b2"), updates.Add);
		}
		Assert.Equal("0 [0+4] 1,3", Next());
		// Two places edited at once: 3 inserted at the start, then the last digit replaced.
		session.Change(1, new[] { new TextEdit(new TextRange(0, 0), "3"), new TextEdit(new TextRange(4, 1), "xy4") }, new TextRange(0, 0), 0);
		Assert.Equal("1 [0+1,4+3] 0,6", Next());
		// A tagger that fails is told about the next edit all the same.
		session.Change(2, new[] { new TextEdit(new TextRange(0, 1), "!") }, new TextRange(0, 0), 0);
		for (int i = 0; i < 500 && !DigitTagger.Log.Contains("change 0:!"); i++)
			await Task.Delay(20, Ct);
		session.Change(3, new[] { new TextEdit(new TextRange(0, 1), "9") }, new TextRange(0, 0), 0);
		Assert.Equal("3 [0+1] 0", Next());
		await DigitTagger.Last!.InvalidateTagsCacheAsync(Ct);
		Assert.Equal("3 [0+7] 0,2,6", Next());
		Assert.False(session.Completion.IsCompleted);
		session.Dispose();
		await session.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct);
		for (int i = 0; i < 500 && !DigitTagger.Log.Contains("disposed /a.txt"); i++)
			await Task.Delay(20, Ct);
		Assert.Equal(new[] { "request a1b2", "change 0:3,3:xy4", "change 0:!", "change 0:9", "all again 9a1bxy4", "disposed /a.txt" }, DigitTagger.Log);

		// One that cannot be created ends its session with the reason.
		session = server != null ? server.OpenTextViewTagger(typeof(DigitTagger).FullName!, View("refuse"), updates.Add)
			: await new ExtensionCommandFactory(host, _ => null!, work => Task.Run(work), _ => { }).OpenTextViewTaggerAsync(typeof(DigitTagger), View("refuse"), updates.Add);
		Assert.Equal("refused", (await Assert.ThrowsAnyAsync<Exception>(() => session.Completion.WaitAsync(TimeSpan.FromSeconds(10), Ct))).Message);
		server?.Dispose();
	}

	[Fact]
	public void AnUpdate_ReplacesTheTagsItSharesTextWith()
	{
		Assert.True(ExtensionTextViewTagger.Replaces(new TextRange(0, 5), new TextRange(4, 3)));
		Assert.False(ExtensionTextViewTagger.Replaces(new TextRange(0, 5), new TextRange(5, 3)));
		Assert.True(ExtensionTextViewTagger.Replaces(new TextRange(0, 5), new TextRange(5, 0))); // its text was deleted
		Assert.True(ExtensionTextViewTagger.Replaces(new TextRange(5, 0), new TextRange(3, 4)));
	}

	static TextViewChangedArgs Change(TextViewSnapshot before, TextViewSnapshot after) => new("/a.txt", after) {
		Before = before, Edits = TextEdit.Difference(before.Document.Text, after.Document.Text),
	};

	[Fact]
	public async Task TheAggregator_JoinsTheChangesMadeWhileItsCallbackRuns()
	{
		TextViewSnapshot[] views = { View("one"), View("one two"), View("ONE two"), View("ONE two three") };
		var calls = new BlockingCollection<TextViewChangedArgs>();
		var release = new SemaphoreSlim(0);
		using var aggregator = new TextViewChangesAggregator(new AggregateTextViewChangedSimpleCallback(async (e, cancellationToken) => {
			calls.Add(e, cancellationToken);
			await release.WaitAsync(cancellationToken);
		}));
		TextViewChangedArgs Next() => calls.TryTake(out var e, TimeSpan.FromSeconds(10)) ? e : throw new TimeoutException();
		await aggregator.TextViewChangedAsync(Change(views[0], views[1]), Ct);
		Assert.Same(views[1], Next().After);
		await aggregator.TextViewChangedAsync(Change(views[1], views[2]), Ct);
		await aggregator.TextViewChangedAsync(Change(views[2], views[3]), Ct);
		release.Release();
		TextViewChangedArgs joined = Next();
		Assert.Equal((views[1], views[3]), (joined.Before, joined.After));
		Assert.Equal(new[] { (0, "ONE"), (7, " three") }, joined.Edits.Select(e => (e.Range.Start, e.Text)));
	}

	[Fact]
	public async Task TheAggregator_KeepsWhatItsCallbackDoesNotHandle_AndReportsItsFailure()
	{
		TextViewSnapshot[] views = { View("1"), View("12"), View("123"), View("1234") };
		var calls = new BlockingCollection<TextViewChangedArgs>();
		int count = 0;
		using var aggregator = new TextViewChangesAggregator(new AggregateTextViewChangedCallback((e, cancellationToken) => {
			calls.Add(e, cancellationToken);
			return ++count switch { 1 => Task.FromResult(false), 2 => throw new InvalidOperationException("failed"), _ => Task.FromResult(true) };
		}));
		TextViewChangedArgs Next() => calls.TryTake(out var e, TimeSpan.FromSeconds(10)) ? e : throw new TimeoutException();
		await aggregator.TextViewChangedAsync(Change(views[0], views[1]), Ct);
		Assert.Same(views[0], Next().Before);
		await Task.Delay(100, Ct);
		Assert.Empty(calls); // kept, not asked again before the next change
		await aggregator.TextViewChangedAsync(Change(views[1], views[2]), Ct);
		TextViewChangedArgs second = Next();
		Assert.Equal((views[0], views[2]), (second.Before, second.After));
		await Task.Delay(100, Ct);
		var failure = await Assert.ThrowsAsync<AggregateException>(() => aggregator.TextViewChangedAsync(Change(views[2], views[3]), Ct));
		Assert.Equal("failed", failure.InnerException!.Message);
		Assert.Same(views[3], Next().After); // handed on all the same

		var pairs = new BlockingCollection<(TextViewSnapshot, TextViewSnapshot)>();
		using var noEdits = new TextViewChangesAggregator(new AggregateTextViewChangedNoEditsCallback((before, after, _) => {
			pairs.Add((before, after));
			return Task.CompletedTask;
		}));
		await noEdits.TextViewChangedAsync(new TextViewChangedArgs("/b.txt", null), Ct); // closed
		await noEdits.TextViewChangedAsync(new TextViewChangedArgs("/a.txt", views[0]), Ct); // the view before it is unknown
		Assert.True(pairs.TryTake(out var pair, TimeSpan.FromSeconds(10)));
		Assert.Equal((views[0], views[0]), pair);
		await noEdits.TextViewChangedAsync(Change(views[0], views[1]), Ct);
		Assert.True(pairs.TryTake(out pair, TimeSpan.FromSeconds(10)));
		Assert.Equal((views[0], views[1]), pair);
	}
}
