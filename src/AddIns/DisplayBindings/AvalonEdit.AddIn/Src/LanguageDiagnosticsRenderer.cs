// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// Bridges backend-neutral ILanguageService diagnostics into AvalonEdit's native marker
// layer.  The VS-compatible tagger surface is useful to extensions, but the visible editor
// owns this marker service: putting the diagnostic here gives every backend the same squiggle,
// scrollbar marker and hover text without making AvalonEdit depend on Roslyn types.

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.LanguageServices;
using LeXtudio.OpenDevelop.VSEditor;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Tagging;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AvalonEdit.AddIn
{
	sealed class LanguageDiagnosticsRenderer : IDisposable
	{
		sealed record MarkerTag(LanguageDiagnostic Diagnostic);

		readonly ITextEditor editor;
		readonly LanguageDiagnosticErrorTagger errorTagger;
		readonly IDisposable taggerRegistration;
		readonly DispatcherTimer timer;
		readonly IDisposable workspaceChangedSubscription;
		readonly IDisposable diagnosticsChangedSubscription;
		readonly IDisposable textTakenSubscription;
		// Longer than TypingDelay: every pause in the typing asks once for each other open file.
		static readonly TimeSpan OtherFileDelay = TimeSpan.FromMilliseconds(1500);
		bool textChanged;
		// The errors of the last build for which code was changed since, in this file or another.
		readonly HashSet<SDTask> outdatedErrors = new();
		static readonly TimeSpan TypingDelay = TimeSpan.FromMilliseconds(450);
		// A server that publishes the syntax errors first sends the rest right after them.
		static readonly TimeSpan ResultsDelay = TimeSpan.FromMilliseconds(250);
		// The waiting request only reads what the service has found on its own; see takenText.
		bool readsResults;
		sealed record TakenText(ICSharpCode.SharpDevelop.LanguageServices.ILanguageService Service, string FileName, string Text);
		// What a service was last given. Written by the requests, off the main thread.
		volatile TakenText? takenText;
		// Workspace recheck: 2 s, 4 s, 8 s ... capped at 60 s. Opening a file gets MaxWorkspaceRefreshes attempts
		// (about 4 minutes in total, enough for a cold NuGet restore); typing restarts the cycle with only
		// TypingWorkspaceRefreshes, because by then the workspace is normally ready and every pause would
		// otherwise cost a series of extra diagnostics requests per open editor.
		static readonly TimeSpan WorkspaceRefreshDelay = TimeSpan.FromSeconds(2);
		static readonly TimeSpan MaxWorkspaceRefreshDelay = TimeSpan.FromSeconds(60);
		const int MaxWorkspaceRefreshes = 8;
		const int TypingWorkspaceRefreshes = 2;
		int workspaceRefreshes;
		int workspaceRefreshLimit = MaxWorkspaceRefreshes;
		readonly SettledDiagnostics settled = new();
		bool isRecheck;
		CancellationTokenSource? refreshCancellation;
		long refreshGeneration;
		bool disposed;

		public LanguageDiagnosticsRenderer(ITextEditor editor, ITextBuffer textBuffer)
		{
			this.editor = editor;
			errorTagger = new LanguageDiagnosticErrorTagger(textBuffer);
			// The compatibility host discovers providers by content type. This provider deliberately
			// returns a tagger only for this editor's buffer, so registering it on the text base type
			// makes all language content types work without leaking diagnostics between documents.
			taggerRegistration = EditorCompositionHost.RegisterTaggerProvider("text", new SingleBufferErrorTaggerProvider(errorTagger));
			timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TypingDelay };
			timer.Tick += OnTimerTick;
			editor.Document.TextChanged += OnTextChanged;
			workspaceChangedSubscription = MessageBus<LanguageWorkspaceChangedMessageEventArgs>.Subscribe(OnWorkspaceChanged);
			diagnosticsChangedSubscription = MessageBus<LanguageDiagnosticsChangedMessageEventArgs>.Subscribe(OnDiagnosticsChanged);
			textTakenSubscription = MessageBus<LanguageDocumentTextTakenMessageEventArgs>.Subscribe(OnTextTaken);
		}

		// The rechecks after opening or typing have usually ended by the time a build finishes, so without this the
		// errors found before the build stay until the next edit. The shown markers stay until the new result replaces them.
		void OnWorkspaceChanged(object? sender, LanguageWorkspaceChangedMessageEventArgs e)
		{
			if (disposed)
				return;
			CancelRefresh();
			workspaceRefreshes = 0;
			workspaceRefreshLimit = TypingWorkspaceRefreshes;
			Schedule(TypingDelay);
		}

		// An edit in one file can cause or mend an error in another (a method added, renamed, removed). Without this the
		// other open files show their old errors until they are edited themselves. The recheck sends no such message.
		void OnTextTaken(object? sender, LanguageDocumentTextTakenMessageEventArgs e)
		{
			if (!timer.Dispatcher.CheckAccess()) {
				_ = timer.Dispatcher.BeginInvoke(new Action(() => OnTextTaken(sender, e)));
				return;
			}
			// A request of this file's own that is waiting comes as soon or sooner and sees the new text too.
			if (disposed || editor.FileName == null || FileUtility.IsEqualFileName(e.FileName, editor.FileName)
				|| timer.IsEnabled && timer.Interval <= OtherFileDelay
				|| SD.GetService<LanguageServiceRegistry>() is not { } registry
				|| !registry.TryGetService(editor.FileName, out var service)
				|| !registry.TryGetService(e.FileName, out var otherService) || !ReferenceEquals(service, otherService))
				return;
			CollectOutdatedErrors();
			CancelRefresh();
			Schedule(OtherFileDelay);
		}

		// The service has new diagnostics for this file without an edit (a language server whose project finished loading).
		void OnDiagnosticsChanged(object? sender, LanguageDiagnosticsChangedMessageEventArgs e)
		{
			void Refresh() {
				if (disposed || editor.FileName == null || !FileUtility.IsEqualFileName(e.FileName, editor.FileName))
					return;
				if (!e.ResultsAreReady)
					OnWorkspaceChanged(sender, new LanguageWorkspaceChangedMessageEventArgs());
				else if (!timer.IsEnabled || isRecheck || readsResults) {
					// Otherwise a request with the new text is waiting: its results are still to come.
					CancelRefresh();
					Schedule(ResultsDelay);
					readsResults = true;
				}
			}
			if (timer.Dispatcher.CheckAccess()) Refresh();
			else _ = timer.Dispatcher.BeginInvoke(new Action(Refresh));
		}

		public void RefreshForFile()
		{
			Clear();
			ListInErrorList(Array.Empty<LanguageDiagnostic>());
			errorTagger.Clear();
			CancelRefresh();
			timer.Stop();
			workspaceRefreshes = 0;
			workspaceRefreshLimit = MaxWorkspaceRefreshes;
			Schedule(TypingDelay);
		}

		void OnTextChanged(object? sender, EventArgs e)
		{
			CollectOutdatedErrors();
			// Cancel immediately, not on the next debounce tick. Otherwise a slow request can
			// finish after text changed and its finally block can replace this 450ms timer with
			// the much slower workspace refresh interval.
			CancelRefresh();
			Clear();
			errorTagger.Clear();
			workspaceRefreshes = 0;
			workspaceRefreshLimit = TypingWorkspaceRefreshes;
			textChanged = true;
			Schedule(TypingDelay);
		}

		void Schedule(TimeSpan delay, bool recheck = false)
		{
			if (disposed || editor.FileName == null || IsDecompiledFile(editor.FileName.ToString()) || LargeFileMode.IsOn(editor.Document))
				return;
			isRecheck = recheck;
			readsResults = false;
			timer.Stop();
			timer.Interval = delay;
			timer.Start();
		}

		void CancelRefresh()
		{
			Interlocked.Increment(ref refreshGeneration);
			Interlocked.Exchange(ref refreshCancellation, null)?.Cancel();
		}

		async void OnTimerTick(object? sender, EventArgs e)
		{
			timer.Stop();
			if (disposed || editor.FileName == null || IsDecompiledFile(editor.FileName.ToString()) || LargeFileMode.IsOn(editor.Document))
				return;
			CancelRefresh();
			var cancellation = new CancellationTokenSource();
			refreshCancellation = cancellation;
			long generation = Interlocked.Increment(ref refreshGeneration);
			var fileName = editor.FileName.ToString();
			var text = editor.Document.Text;
			bool onlyRead = readsResults;
			readsResults = false;
			// Workspace epoch: a result that returns after the workspace (or its trust decision) changed
			// belongs to the previous workspace and is dropped, whatever service instance produced it.
			long trustEpoch = WorkspaceTrust.CaptureEpoch();
			try {
				var registry = SD.GetService<LanguageServiceRegistry>();
				if (registry == null || !registry.TryGetService(editor.FileName, out var service)) {
					settled.Forget();
					Clear();
					ListInErrorList(Array.Empty<LanguageDiagnostic>());
					return;
				}
				if (isRecheck && settled.AreCurrent(service))
					return;
				settled.Forget();
				var (diagnostics, revision, readiness) = await Task.Run(async () => {
					var id = new DocumentId(fileName);
					if (!onlyRead || takenText is not { } taken || !ReferenceEquals(taken.Service, service) || taken.FileName != fileName || taken.Text != text) {
						await service.UpsertDocumentAsync(id, text, cancellation.Token).ConfigureAwait(false);
						takenText = new TakenText(service, fileName, text);
					}
					long revision = service.GetWorkspaceRevision();
					var found = await service.GetDiagnosticsAsync(id, cancellation.Token).ConfigureAwait(false);
					return (found, revision, service.GetDocumentReadiness(id));
				}, cancellation.Token).ConfigureAwait(true);
				if (trustEpoch != WorkspaceTrust.CaptureEpoch()) {
					Clear();
					ListInErrorList(Array.Empty<LanguageDiagnostic>());
					return;
				}
				if (!cancellation.IsCancellationRequested && generation == Interlocked.Read(ref refreshGeneration)
					&& !disposed && editor.FileName?.ToString() == fileName && editor.Document.Text == text) {
					// The language service says when the project's references are there.
					bool waits = UnrestoredProjects.Contains(SD.ProjectService.FindProjectContainingFile(editor.FileName)?.FileName.ToString());
					Apply(waits ? Array.Empty<LanguageDiagnostic>() : diagnostics);
					settled.Set(service, revision, readiness);
					if (textChanged) {
						textChanged = false;
						MessageBus.Send(this, new LanguageDocumentTextTakenMessageEventArgs(fileName));
					}
				}
			} catch (OperationCanceledException) {
			} catch (Exception ex) {
				AddInLog.Log.Warn("Language diagnostics failed for '" + fileName + "'. " + ex.Message);
			} finally {
				// Project restore/reference resolution is asynchronous and does not currently raise an
				// editor-facing diagnostic-changed event. Recheck cheaply while the document remains
				// open so a first, incomplete CS0012 snapshot is replaced by analyzer diagnostics as
				// soon as the workspace is ready. Typing still uses the shorter debounce above.
				bool current = !disposed && generation == Interlocked.Read(ref refreshGeneration)
					&& ReferenceEquals(Interlocked.CompareExchange(ref refreshCancellation, null, cancellation), cancellation);
				cancellation.Dispose();
				if (current && editor.FileName?.ToString() == fileName && workspaceRefreshes < workspaceRefreshLimit) {
					var delay = TimeSpan.FromTicks(Math.Min(MaxWorkspaceRefreshDelay.Ticks, WorkspaceRefreshDelay.Ticks << workspaceRefreshes));
					workspaceRefreshes++;
					Schedule(delay, recheck: true);
				}
			}
		}

		static bool IsDecompiledFile(string fileName) => fileName.StartsWith("ilspy://", StringComparison.OrdinalIgnoreCase)
			|| ICSharpCode.SharpDevelop.LanguageServices.Lsp.FSharpDecompiledTargets.IsDecompiled(fileName);

		void Apply(System.Collections.Generic.IReadOnlyList<LanguageDiagnostic> diagnostics)
		{
			Clear();
			errorTagger.SetDiagnostics(diagnostics, Offset);
			ListInErrorList(diagnostics);
			var markers = editor.GetRequiredService<ITextMarkerService>();
			if (outdatedErrors.Count > 0) {
				markers.RemoveAll(marker => marker.Tag is SDTask task && outdatedErrors.Contains(task));
				outdatedErrors.Clear();
			}
			foreach (var diagnostic in diagnostics.Where(d => d.Severity != DiagnosticSeverity.Hidden)) {
				int start = Offset(diagnostic.Span.Start);
				int end = Offset(diagnostic.Span.End);
				if (end <= start)
					end = Math.Min(editor.Document.TextLength, start + 1);
				if (end <= start)
					continue;
				var marker = markers.Create(start, end - start);
				marker.Tag = new MarkerTag(diagnostic);
				marker.MarkerColor = ColorFor(diagnostic.Severity);
				marker.MarkerTypes = TextMarkerTypes.SquigglyUnderline | TextMarkerTypes.LineInScrollBar;
				marker.ToolTip = diagnostic.Id + ": " + diagnostic.Message;
			}
			// Unused or switched-off code is drawn faded, as VS Code does; a hint has no squiggle, only this.
			foreach (var diagnostic in diagnostics.Where(d => d.IsUnnecessary)) {
				int start = Offset(diagnostic.Span.Start);
				int end = Offset(diagnostic.Span.End);
				if (end <= start)
					continue;
				var marker = markers.Create(start, end - start);
				marker.Tag = new MarkerTag(diagnostic);
				marker.ForegroundColor = UnnecessaryCodeColor;
				if (diagnostic.Severity == DiagnosticSeverity.Hidden)
					marker.ToolTip = diagnostic.Message;
			}
		}

		// The default colour of excluded code (SemanticTokenPalette's "excludedCode"), so code an LSP server reports
		// switched off looks like the code Roslyn does.
		static readonly Color UnnecessaryCodeColor = Colors.Gray;

		// An error of the compiler that the last build found has its own squiggle, on the code of that build. Once the code was
		// changed, only the analysis knows whether it is still there, and draws it then. The Error List keeps it until the next build.
		void CollectOutdatedErrors() => outdatedErrors.UnionWith(TaskService.Tasks.Where(task => !task.IsLive
			&& task.BuildError?.ErrorCode is { Length: > 2 } code && code[..2] is ("CS" or "BC" or "FS") && char.IsAsciiDigit(code[2])
			&& task.FileName != null && editor.FileName != null && FileUtility.IsEqualFileName(task.FileName, editor.FileName)));

		// The Error List keeps a file's entries while the user types, until the next result replaces them.
		void ListInErrorList(IReadOnlyList<LanguageDiagnostic> diagnostics)
			=> TaskService.SetLiveTasks(this, diagnostics
				.Where(d => d.Severity != DiagnosticSeverity.Hidden)
				.Select(d => new SDTask(editor.FileName,
					d.Id == "LSP" ? d.Message : d.Message + " (" + d.Id + ")", // the form of a build error
					d.Span.Start.Column, d.Span.Start.Line,
					d.Severity == DiagnosticSeverity.Error ? TaskType.Error
						: d.Severity == DiagnosticSeverity.Warning ? TaskType.Warning : TaskType.Message))
				.ToList());

		int Offset(TextPosition position)
		{
			int line = Math.Max(1, Math.Min(position.Line, editor.Document.LineCount));
			var documentLine = editor.Document.GetLineByNumber(line);
			return Math.Max(documentLine.Offset, Math.Min(documentLine.EndOffset, documentLine.Offset + Math.Max(0, position.Column - 1)));
		}

		static Color ColorFor(DiagnosticSeverity severity) => severity switch {
			DiagnosticSeverity.Error => Colors.Red,
			DiagnosticSeverity.Warning => Colors.Orange,
			DiagnosticSeverity.Info => Colors.DodgerBlue,
			_ => Colors.Gray
		};

		void Clear() => editor.GetRequiredService<ITextMarkerService>().RemoveAll(marker => marker.Tag is MarkerTag);

		public void Dispose()
		{
			if (disposed) return;
			disposed = true;
			timer.Stop();
			timer.Tick -= OnTimerTick;
			editor.Document.TextChanged -= OnTextChanged;
			workspaceChangedSubscription.Dispose();
			diagnosticsChangedSubscription.Dispose();
			textTakenSubscription.Dispose();
			CancelRefresh();
			Clear();
			TaskService.SetLiveTasks(this, Array.Empty<SDTask>());
			taggerRegistration.Dispose();
		}
	}

	sealed class SingleBufferErrorTaggerProvider : ITaggerProvider
	{
		readonly LanguageDiagnosticErrorTagger tagger;
		public SingleBufferErrorTaggerProvider(LanguageDiagnosticErrorTagger tagger) => this.tagger = tagger;
		public ITagger<T>? CreateTagger<T>(ITextBuffer buffer) where T : ITag
			=> ReferenceEquals(buffer, tagger.Buffer) ? tagger as ITagger<T> : null;
	}

	/// <summary>Real VS-text API error tags for extensions and tag aggregators, backed by the same diagnostics as the visible squiggles.</summary>
	sealed class LanguageDiagnosticErrorTagger : ITagger<IErrorTag>
	{
		readonly List<(int Start, int Length, IErrorTag Tag)> tags = new();
		ITextSnapshot? tagSnapshot;
		public ITextBuffer Buffer { get; }
		public event EventHandler<SnapshotSpanEventArgs>? TagsChanged;

		public LanguageDiagnosticErrorTagger(ITextBuffer buffer) => Buffer = buffer;

		public void SetDiagnostics(System.Collections.Generic.IReadOnlyList<LanguageDiagnostic> diagnostics, Func<TextPosition, int> offset)
		{
			var snapshot = Buffer.CurrentSnapshot;
			tagSnapshot = snapshot;
			tags.Clear();
			foreach (var diagnostic in diagnostics.Where(d => d.Severity != DiagnosticSeverity.Hidden)) {
				int start = Math.Max(0, Math.Min(snapshot.Length, offset(diagnostic.Span.Start)));
				int end = Math.Max(start, Math.Min(snapshot.Length, offset(diagnostic.Span.End)));
				if (end == start && start < snapshot.Length) end++;
				if (end > start)
					tags.Add((start, end - start, new ErrorTag(ErrorType(diagnostic.Severity), diagnostic.Id + ": " + diagnostic.Message)));
			}
			TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, 0, snapshot.Length)));
		}

		public void Clear()
		{
			tags.Clear();
			tagSnapshot = null;
			var snapshot = Buffer.CurrentSnapshot;
			TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, 0, snapshot.Length)));
		}

		public System.Collections.Generic.IEnumerable<ITagSpan<IErrorTag>> GetTags(NormalizedSnapshotSpanCollection spans)
		{
			var tagged = tagSnapshot;
			if (tagged == null || spans.Count == 0)
				yield break;
			// Tags were computed on tagged; a request on an older snapshot cannot be answered, a newer one gets
			// the spans translated forward.
			var requested = spans[0].Snapshot;
			if (requested.Version.VersionNumber < tagged.Version.VersionNumber)
				yield break;
			foreach (var entry in tags) {
				if (entry.Start > tagged.Length || entry.Length > tagged.Length - entry.Start)
					continue;
				var span = new SnapshotSpan(tagged, entry.Start, entry.Length).TranslateTo(requested, SpanTrackingMode.EdgeInclusive);
				if (spans.Any(request => request.IntersectsWith(span)))
					yield return new TagSpan<IErrorTag>(span, entry.Tag);
			}
		}

		static string ErrorType(DiagnosticSeverity severity) => severity switch {
			DiagnosticSeverity.Error => "syntax error",
			DiagnosticSeverity.Warning => "warning",
			_ => "suggestion"
		};
	}
}
