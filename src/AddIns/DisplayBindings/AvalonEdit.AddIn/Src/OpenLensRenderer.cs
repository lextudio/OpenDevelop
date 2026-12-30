#pragma warning disable OD0001 // IOpenLensProvider is obsolete for add-ins; the IDE itself shows its lenses through it.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor.Search;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.OpenLens;
using OpenDevelop.Extensibility;
using SemanticLanguageService = ICSharpCode.SharpDevelop.LanguageServices.ILanguageService;
using TextLocation = ICSharpCode.AvalonEdit.Document.TextLocation;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// OpenLens-style "N references | M implementations" (and, once other AddIns register their own
	/// <see cref="IOpenLensProvider"/>, whatever else they contribute) annotation reserved above each
	/// declaration line.
	///
	/// This is the OpenLens host (doc/technotes/codelens.md §8/§12/§14): it owns anchor discovery
	/// orchestration, viewport-scoped lazy resolution, caching and rendering, but knows nothing about
	/// *how* a lens's value is computed - that is entirely delegated to whatever
	/// <see cref="IOpenLensAnchorProvider"/>/<see cref="IOpenLensProvider"/> instances are registered
	/// in the shared <see cref="OpenLensProviderRegistry"/> (CSharpBinding/VBBinding register the
	/// built-in references/implementations pair via <c>LanguageOpenLensAnchorProvider</c>/
	/// <c>LanguageOpenLensProvider</c>; other AddIns can add test-status/Git/coverage lenses the same
	/// way without this class changing).
	///
	/// Rendering is the production mechanism doc §14.2 calls for: this class is an
	/// <see cref="IVisualLineBlockAdornmentGenerator"/> registered on
	/// <see cref="TextView.BlockAdornmentGenerators"/>, which reserves real layout space above a
	/// declaration's visual line (folded into <see cref="VisualLine.Height"/>, and from there into
	/// AvalonEdit's height tree - the same mechanism that already makes word-wrapped lines scroll and
	/// hit-test correctly) rather than the earlier <see cref="VisualLineElementGenerator"/> +
	/// zero-width <see cref="InlineObjectElement"/> prototype (doc §14.1/§14.3), which could only fake
	/// reserved space by exploiting inline-object baseline math and never correctly participated in
	/// scrolling, hit testing, or word wrap.
	///
	/// Two stages (doc §12.1):
	/// <list type="bullet">
	/// <item><b>Anchor discovery</b> (cheap, whole document): every registered anchor provider that
	/// <see cref="IOpenLensAnchorProvider.CanHandle"/>s this file is asked for anchors, debounced
	/// after each document change. Every registered <see cref="IOpenLensProvider"/> is then asked to
	/// <see cref="IOpenLensProvider.ProvideAsync"/> cheap/placeholder items for those anchors.</item>
	/// <item><b>Resolution</b> (expensive, per-item): <see cref="IOpenLensProvider.ResolveAsync"/>
	/// runs only for items whose anchor sits within the visible viewport plus a small prefetch margin
	/// (doc §12.2) - not eagerly for the whole document - and results are cached by
	/// (AnchorId, LensId) so an anchor untouched by a subsequent edit keeps its resolved value rather
	/// than re-querying.</item>
	/// </list>
	/// </summary>
	sealed class OpenLensRenderer : IVisualLineBlockAdornmentGenerator, IDisposable
	{
		// doc §21 acceptance criteria: a file with an unbounded number of declarations must not fire
		// an unbounded number of resolutions, even lazily. Anchors beyond this count simply don't get
		// discovered - logged once per recompute rather than silently dropped.
		const int MaxAnchors = 300;

		// doc §12.2: resolve visible lenses plus a small prefetch margin, not the whole document.
		// Expressed in characters rather than lines for simplicity - generous enough to cover a
		// couple of screens' worth of prefetch either side without resolving a huge file wholesale.
		const int PrefetchMargin = 4000;

		// doc §12.3: a bounded concurrent-resolution queue ("maximum 2 expensive language
		// resolutions"), not an unbounded Task.WhenAll over every item. One queue per provider: a
		// slow provider (a Git history lens starting processes) must not hold the slots a fast one
		// needs, so each lens shows as soon as its own provider knows it.
		readonly Dictionary<string, SemaphoreSlim> resolutionThrottles = new();

		SemaphoreSlim ResolutionThrottle(string providerId)
		{
			if (!resolutionThrottles.TryGetValue(providerId, out var throttle))
				resolutionThrottles[providerId] = throttle = new SemaphoreSlim(2, 2);
			return throttle;
		}

		readonly TextView textView;
		// Registry refreshes can originate on a FileSystemWatcher or a test/build worker.  All of
		// this renderer's state, and AvalonEdit itself, belong to the editor dispatcher.
		readonly Dispatcher dispatcher;
		readonly TextDocument document;
		readonly string fileName;
		readonly DocumentId documentId;
		readonly OpenLensProviderRegistry registry;
		// The file is in no project: only extensions' taggers and CodeLens providers are asked.
		// Asked again before each discovery: a file that is renamed while open gets its new name, and with it a new
		// renderer, before the project knows that name.
		bool extensionsOnly;
		readonly List<(int Offset, int Length)> pendingEdits = new();

		// Cache of resolved items, keyed by (AnchorId, LensId) - survives across discovery passes so
		// an anchor untouched by a subsequent edit keeps its resolved value instead of re-querying.
		readonly Dictionary<(string AnchorId, string LensId), OpenLensItem> resolvedItems = new();

		// The last value each item showed. An edit or a refresh drops the item from resolvedItems so that it is computed
		// again; until the new value arrives the row keeps showing this one ("3 references") instead of hiding it.
		readonly Dictionary<(string AnchorId, string LensId), OpenLensItem> lastShownItems = new();
		// Set of items currently mid-resolution, keyed by (AnchorId, LensId) - mutated from the
		// render/measure pass (ResolveVisibleAnchors) and from ResolveAsync's finally on the
		// continuation thread, so it must tolerate concurrent access (the plain HashSet raced:
		// AddIfNotPresent threw IndexOutOfRangeException on resize while the async continuation
		// was removing).
		readonly ConcurrentDictionary<(string AnchorId, string LensId), byte> resolving = new();
		// Items a provider returned unresolved wait here before they are resolved again; see
		// OpenLensResolutionBackoff for why an immediate retry hung the IDE.
		readonly OpenLensResolutionBackoff unresolvedBackoff = new();
		DispatcherTimer unresolvedRetryTimer;
		DateTime unresolvedRetryDue;

		CancellationTokenSource refreshCancellation = new();
		// For the values being computed; an edit replaces it, because they belong to the text before.
		CancellationTokenSource resolutionCancellation = new();
		bool refreshQueued;
		bool refreshAgain;
		long documentVersion;
		IReadOnlyList<OpenLensAnchor> anchors = Array.Empty<OpenLensAnchor>();
		Dictionary<string, int> offsetByAnchorId = new();
		// Keyed by 1-based document line number - GetBlockAdornments is asked per DocumentLine, not
		// per character offset, so this is the lookup the rendering side actually needs.
		Dictionary<int, OpenLensAnchor> anchorByLineNumber = new();
		// The items of each anchor. A resolution replaces one item of one anchor; rebuilding a lookup of every item for it
		// made each pass quadratic in the number of items.
		Dictionary<string, OpenLensItem[]> itemsByAnchorId = new();
		Dictionary<string, IOpenLensProvider> providersById = new();
		// The row each built line was given, so a discovery or a resolved value builds again only the lines whose
		// row it changes. Redrawing the view for each of them rebuilt every line on screen after every edit.
		readonly LineSignatureMap<DocumentLine> rows = new LineSignatureMap<DocumentLine>();

		// doc §21 "Suggested telemetry or debug counters" - local debug instrumentation only (this
		// project has no user-consented telemetry policy), logged via AddInLog.Log.Debug so the
		// acceptance criteria ("must not issue 50 reference searches immediately", "only visible
		// lenses should begin expensive resolution", etc.) can actually be checked against real
		// numbers instead of assumed from reading the code.
		int anchorsDiscoveredCount;
		int resolutionsStartedCount;
		int resolutionsCompletedCount;
		int resolutionsCancelledCount;
		int cacheHitCount;

		OpenLensRenderer(TextDocument document, TextView textView, string fileName, OpenLensProviderRegistry registry, bool extensionsOnly)
		{
			this.extensionsOnly = extensionsOnly;
			this.document = document;
			this.textView = textView;
			dispatcher = textView.Dispatcher;
			this.fileName = fileName;
			this.documentId = new DocumentId(fileName);
			this.registry = registry;
			document.Changed += DocumentChanged;
			textView.BlockAdornmentGenerators.Add(this);
			textView.VisualLinesChanged += VisualLinesChanged;
			registry.RefreshRequested += OnRefreshRequested;
			ScheduleAnchorRefresh();
		}

		/// <summary>
		/// A provider-initiated refresh (doc §13) - e.g. a coverage run finishing, a Git HEAD
		/// change, a test run completing - none of which are document edits, so nothing else would
		/// otherwise invalidate this document's cached resolved items for that provider.
		/// <see cref="OpenLensRefreshEventArgs.DocumentId"/> null means "every open document";
		/// non-null is checked against this renderer's own <see cref="documentId"/>.
		/// <see cref="OpenLensRefreshEventArgs.AnchorIds"/> null means "every anchor for this
		/// provider" rather than "no anchors" (see its doc comment). A null provider id means
		/// every provider, which is required for cross-document semantic invalidation.
		///
		/// Drops the matching cache entries and re-runs full discovery rather than just re-resolving
		/// them in place: a provider that computes its value directly in
		/// <see cref="IOpenLensProvider.ProvideAsync"/> (e.g. the coverage lens, which is cheap
		/// enough not to need <see cref="IOpenLensProvider.ResolveAsync"/> at all) would never
		/// actually recompute if this only invalidated the cache and waited for the visible-viewport
		/// resolution pass, since that pass calls <c>ResolveAsync</c>, not <c>ProvideAsync</c>.
		/// </summary>
		void OnRefreshRequested(object sender, OpenLensRefreshEventArgs e)
		{
			// Do not let watcher/build threads mutate dictionaries or create an unpumped
			// Dispatcher.CurrentDispatcher queue.  In particular, Git's FileSystemWatcher used to
			// make an OpenLens discovery silently disappear in a full-suite run.
			if (!dispatcher.CheckAccess()) {
				dispatcher.BeginInvoke(DispatcherPriority.Background,
					new Action(() => OnRefreshRequested(sender, e)));
				return;
			}
			if (e.DocumentId != null && !e.DocumentId.Equals(documentId))
				return;

			var keysToInvalidate = resolvedItems
				.Where(pair => (e.ProviderId == null || pair.Value.ProviderId == e.ProviderId)
					&& (e.AnchorIds == null || e.AnchorIds.Contains(pair.Key.AnchorId)))
				.Select(pair => pair.Key)
				.ToArray();
			foreach (var key in keysToInvalidate)
				resolvedItems.Remove(key);
			// A refresh is the signal that a provider may answer now: try waiting items at once.
			unresolvedBackoff.Reset();
			// Everything is out of date (an edit, here or in another file): what still runs would hold the slots of the new
			// values, and in a large solution keep the language service from answering the typing.
			if (e.ProviderId == null)
				CancelResolutions();

			ScheduleAnchorRefresh();
		}

		void CancelResolutions()
		{
			var outdated = resolutionCancellation;
			resolutionCancellation = new CancellationTokenSource();
			outdated.Cancel();
			outdated.Dispose();
		}

		public static OpenLensRenderer Create(TextDocument document, TextView textView, string fileName)
		{
			if (!CodeEditorOptions.Instance.EnableOpenLens)
				return null;
			// No real language-service document can ever back a file outside any open project, so the language
			// service is not asked about one. A file on disk (of an open folder, or on its own) still shows the
			// lenses of extensions, such as those of a Dockerfile. ILSpy's decompiled "ilspy://..." documents,
			// ILSpyParser.cs/ILSpyDisplayBinding.cs's own synthetic scheme, get no renderer at all.
			bool inProject = IsInProject(fileName);
			if (!inProject && !System.IO.File.Exists(fileName))
				return null;
			var registry = SD.GetService<OpenLensProviderRegistry>();
			if (registry == null)
				return null;
			return new OpenLensRenderer(document, textView, fileName, registry, extensionsOnly: !inProject);
		}

		static bool IsInProject(string fileName) => SD.ProjectService.FindProjectContainingFile(FileName.Create(fileName)) != null;

		OpenLensDocumentContext CreateContext()
		{
			// Captures `document` by reference, not by value: the offset conversion always runs
			// against the current buffer at call time, never a stale snapshot from when the context
			// was built (discovery and resolution can straddle further edits).
			return new OpenLensDocumentContext(documentId, fileName, documentVersion,
				pos => document.GetOffset(pos.Line, pos.Column));
		}

		void DocumentChanged(object sender, DocumentChangeEventArgs e)
		{
			pendingEdits.Add((e.Offset, Math.Max(e.InsertionLength, e.RemovalLength)));
			documentVersion++;
			ScheduleAnchorRefresh();
			// A reference/implementation count for this file can depend on declarations or uses in
			// any other open editor. Ask every renderer to drop its resolved values; their lazy,
			// viewport-scoped pass will repopulate only what is visible. This is deliberately a
			// registry refresh rather than a local cache-key tweak: a resolved row otherwise never
			// calls its provider again.
			registry.RequestRefresh(new OpenLensRefreshEventArgs());
		}

		void VisualLinesChanged(object sender, EventArgs e) => ResolveVisibleAnchors();

		void ScheduleAnchorRefresh()
		{
			if (!dispatcher.CheckAccess()) {
				dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ScheduleAnchorRefresh));
				return;
			}
			// Discovery is a coalescing queue, not a cancel-and-restart debounce.  A full solution
			// load legitimately emits a burst of provider refreshes; cancelling the only pass for a
			// newly opened editor on every one starved it indefinitely.  Requests arriving while a
			// pass is waiting or running are folded into exactly one subsequent pass.
			if (LargeFileMode.IsOn(document))
				return;
			if (refreshQueued) {
				refreshAgain = true;
				return;
			}
			refreshQueued = true;
			var cancellationToken = refreshCancellation.Token;
			_ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () => {
				try {
					await Task.Delay(500, cancellationToken);
					// Snapshot now rather than clearing pendingEdits up front - if this attempt gets
					// cancelled by a newer edit before completing, none of these edits should be lost,
					// so only the edits actually accounted for by a *successful* discovery are removed
					// (below), not the whole list.
					var editsSinceLastDiscovery = pendingEdits.ToArray();
					// The file may have been loaded since this pass was queued.
					if (!LargeFileMode.IsOn(document))
						await DiscoverAsync(editsSinceLastDiscovery, cancellationToken);
					if (cancellationToken.IsCancellationRequested)
						return;
					pendingEdits.RemoveRange(0, Math.Min(editsSinceLastDiscovery.Length, pendingEdits.Count));
					// A plain repaint isn't enough - reserving/un-reserving block-adornment space
					// requires the visual lines whose row changed to be rebuilt.
					RedrawChangedRows();
					ResolveVisibleAnchors();
				}
				catch (OperationCanceledException) { }
				catch (Exception ex) { AddInLog.Log.Warn("OpenLens discovery failed for '" + fileName + "'. " + ex.Message); }
				finally {
					refreshQueued = false;
					if (refreshAgain && !cancellationToken.IsCancellationRequested) {
						refreshAgain = false;
						ScheduleAnchorRefresh();
					}
				}
			}));
		}

		/// <summary>
		/// Discovery (doc §12.1 Stage 1/2): every registered anchor provider contributes anchors,
		/// every registered provider then contributes (mostly unresolved) items for those anchors.
		/// A resolved item is kept from <see cref="resolvedItems"/> instead of the provider's fresh
		/// placeholder, unless a pending edit touches the anchor's span (approximated from the
		/// anchor's own <see cref="OpenLensAnchor.Range"/> - the shared anchor model carries only the
		/// declaration's nav span, not its full body extent, so this is a coarser touch check than
		/// the single-feature prototype this replaced; a body edit elsewhere in a large declaration
		/// may not invalidate its cached counts until the next full edit-driven refresh naturally
		/// would anyway).
		/// </summary>
		async Task DiscoverAsync(IReadOnlyList<(int Offset, int Length)> editsSinceLastDiscovery, CancellationToken cancellationToken)
		{
			long trustEpoch = WorkspaceTrust.CaptureEpoch();
			extensionsOnly = !IsInProject(fileName);
			var context = CreateContext();
			var registeredLanguage = SD.GetService<LanguageServiceRegistry>();
			if (!extensionsOnly && registeredLanguage != null && registeredLanguage.TryGetService(fileName, out var languageService))
				await languageService.UpsertDocumentAsync(documentId, document.Text, cancellationToken);

			var anchorProviders = registry.GetAnchorProviders(context).Where(p => !extensionsOnly || p is ExtensionTextViewTagger);
			var discovered = new List<OpenLensAnchor>();
			foreach (var anchorProvider in anchorProviders) {
				cancellationToken.ThrowIfCancellationRequested();
				try {
					var found = await anchorProvider.GetAnchorsAsync(context, requestedRange: null, cancellationToken).ConfigureAwait(true);
					discovered.AddRange(found);
				} catch (OperationCanceledException) {
					throw;
				} catch (Exception ex) {
					// doc §22 "one failing provider does not hide other providers" - an anchor
					// provider that throws loses only its own anchors for this pass, not everyone
					// else's.
					AddInLog.Log.Warn("OpenLens: anchor provider '" + anchorProvider.Id + "' failed for '" + fileName + "'. " + ex.Message);
				}
			}

			if (discovered.Count > MaxAnchors) {
				AddInLog.Log.Warn(
					"OpenLens: '" + fileName + "' has " + discovered.Count + " anchors, only keeping the first " + MaxAnchors + ".");
				discovered = discovered.Take(MaxAnchors).ToList();
			}

			var newOffsetByAnchorId = new Dictionary<string, int>();
			var newAnchorByLineNumber = new Dictionary<int, OpenLensAnchor>();
			foreach (var anchor in discovered) {
				try {
					newOffsetByAnchorId[anchor.AnchorId] = document.GetOffset(anchor.Range.Span.Start.Line, anchor.Range.Span.Start.Column);
					// One anchor per line is the only case the renderer supports - a second anchor
					// whose nav span starts on the same line (e.g. an expression-bodied member sharing
					// its declaration's line) simply doesn't get its own row; last one wins.
					newAnchorByLineNumber[anchor.Range.Span.Start.Line] = anchor;
				} catch (ArgumentOutOfRangeException) {
					// Stale outline data referring to a position past the current document end.
				}
			}
			discovered = discovered.Where(a => newOffsetByAnchorId.ContainsKey(a.AnchorId)).OrderBy(a => newOffsetByAnchorId[a.AnchorId]).ToList();

			foreach (var anchor in discovered) {
				int start = newOffsetByAnchorId[anchor.AnchorId];
				bool touchedByRecentEdit = editsSinceLastDiscovery.Any(edit => edit.Offset <= start + 1 && edit.Offset + edit.Length >= start);
				if (touchedByRecentEdit) {
					foreach (var key in resolvedItems.Keys.Where(k => k.AnchorId == anchor.AnchorId).ToArray())
						resolvedItems.Remove(key);
				}
			}

			// doc §16 "Provider-specific options are contributed by their AddIns" - a disabled
			// provider's items are dropped before composition, same as a disabled language Binding
			// already removes its anchors via LanguageServiceRegistry.
			var providers = registry.GetProviders(context).Where(p => (!extensionsOnly || p is ExtensionCodeLensProvider) && CodeEditorOptions.Instance.IsOpenLensProviderEnabled(p.Id)).ToArray();
			providersById = providers.ToDictionary(p => p.Id);

			// Every provider runs at once, and each one's items are shown as soon as it returns: a slow provider (one that
			// computes every element's label up front, such as the Git history lens) no longer holds back the rows of the
			// fast ones. Until a provider returns, its items of the previous pass stay, so its lenses do not blink away.
			var previousItems = itemsByAnchorId;
			var pending = providers.ToDictionary(p => p.Id, p => ProvideSafelyAsync(p, context, discovered, cancellationToken));
			var finished = new Dictionary<string, IReadOnlyList<OpenLensItem>>();
			bool published = false;
			while (pending.Count > 0) {
				var done = await Task.WhenAny(pending.Values).ConfigureAwait(true);
				var providerId = pending.First(p => p.Value == done).Key;
				pending.Remove(providerId);
				finished[providerId] = await done.ConfigureAwait(true);
				cancellationToken.ThrowIfCancellationRequested();
				// The workspace changed while providers were running: their anchors and counts describe the old one.
				if (trustEpoch != WorkspaceTrust.CaptureEpoch())
					throw new OperationCanceledException(cancellationToken);

				var items = new List<OpenLensItem>();
				foreach (var provider in providers) {
					if (finished.TryGetValue(provider.Id, out var provided)) {
						foreach (var item in provided) {
							if (resolvedItems.TryGetValue((item.AnchorId, item.LensId), out var cached)) {
								items.Add(cached);
								if (pending.Count == 0)
									cacheHitCount++;
							} else {
								items.Add(item);
							}
						}
					} else if (previousItems != null) {
						items.AddRange(previousItems.Values.SelectMany(g => g).Where(x => x.ProviderId == provider.Id));
					}
				}
				anchors = discovered;
				offsetByAnchorId = newOffsetByAnchorId;
				anchorByLineNumber = newAnchorByLineNumber;
				itemsByAnchorId = items.GroupBy(i => i.AnchorId).ToDictionary(g => g.Key, g => g.ToArray());
				ForgetLastShownItemsOfRemovedAnchors();
				anchorsDiscoveredCount = discovered.Count;
				published = true;
				if (pending.Count > 0) {
					// The caller redraws after the last provider; the earlier ones redraw here, as they arrive.
					RedrawChangedRows();
					ResolveVisibleAnchors();
				}
			}
			if (!published) {
				if (trustEpoch != WorkspaceTrust.CaptureEpoch())
					throw new OperationCanceledException(cancellationToken);
				anchors = discovered;
				offsetByAnchorId = newOffsetByAnchorId;
				anchorByLineNumber = newAnchorByLineNumber;
				itemsByAnchorId = new();
				anchorsDiscoveredCount = discovered.Count;
			}
			AddInLog.Log.Debug(
				"OpenLens: '" + fileName + "' discovered " + discovered.Count + " anchors ("
				+ "resolved=" + resolvedItems.Count + ", cacheHits=" + cacheHitCount
				+ ", resolutionsStarted=" + resolutionsStartedCount + ", completed=" + resolutionsCompletedCount
				+ ", cancelled=" + resolutionsCancelledCount + ").");
		}

		/// <summary>One provider's items for this pass; a provider that fails gives none (doc §22).</summary>
		async Task<IReadOnlyList<OpenLensItem>> ProvideSafelyAsync(IOpenLensProvider provider, OpenLensDocumentContext context, IReadOnlyList<OpenLensAnchor> discovered, CancellationToken cancellationToken)
		{
			try {
				return await provider.ProvideAsync(context, discovered, cancellationToken).ConfigureAwait(true);
			} catch (OperationCanceledException) {
				throw;
			} catch (Exception ex) {
				// doc §22 "one failing provider does not hide other providers".
				AddInLog.Log.Warn("OpenLens: provider '" + provider.Id + "' failed for '" + fileName + "'. " + ex.Message);
				return Array.Empty<OpenLensItem>();
			}
		}

		/// <summary>
		/// Resolution (doc §12.1 Stage 3 / §12.2): only items whose anchor sits within the visible
		/// viewport plus <see cref="PrefetchMargin"/> get resolved, not the whole document up front -
		/// scrolling past an unresolved anchor triggers resolution for it via
		/// <see cref="VisualLinesChanged"/>. Bounded per provider by <see cref="ResolutionThrottle"/> (doc §12.3)
		/// rather than an unbounded Task.WhenAll, and guarded by <see cref="resolving"/> so a rapid
		/// scroll doesn't queue the same item twice.
		/// </summary>
		void ResolveVisibleAnchors()
		{
			if (!textView.VisualLinesValid || textView.VisualLines.Count == 0)
				return;

			int viewStart = textView.VisualLines[0].FirstDocumentLine.Offset - PrefetchMargin;
			int viewEnd = textView.VisualLines[textView.VisualLines.Count - 1].LastDocumentLine.EndOffset + PrefetchMargin;

			var visibleAnchorIds = new HashSet<string>(
				anchors.Where(a => offsetByAnchorId.TryGetValue(a.AnchorId, out var o) && o >= viewStart && o <= viewEnd)
					.Select(a => a.AnchorId));

			var now = DateTime.UtcNow;
			var toResolve = itemsByAnchorId
				.Where(g => visibleAnchorIds.Contains(g.Key))
				.SelectMany(g => g.Value)
				.Where(i => !i.IsResolved && providersById.ContainsKey(i.ProviderId)
					&& unresolvedBackoff.CanResolve(i.AnchorId, i.LensId, now)
					&& resolving.TryAdd((i.AnchorId, i.LensId), 0))
				.ToArray();

			if (toResolve.Length > 0) {
				resolutionsStartedCount += toResolve.Length;
				AddInLog.Log.Debug("OpenLens: '" + fileName + "' resolving " + toResolve.Length + " newly-visible item(s).");
			}
			foreach (var item in toResolve)
				_ = ResolveAsync(item);
		}

		async Task ResolveAsync(OpenLensItem item)
		{
			var cancellationToken = resolutionCancellation.Token;
			var throttle = ResolutionThrottle(item.ProviderId);
			bool entered = false;
			try {
				await throttle.WaitAsync(cancellationToken).ConfigureAwait(true);
				entered = true;
				if (cancellationToken.IsCancellationRequested) {
					resolutionsCancelledCount++;
					return;
				}

				if (!providersById.TryGetValue(item.ProviderId, out var provider))
					return;

				var context = CreateContext();
				long trustEpoch = WorkspaceTrust.CaptureEpoch();
				var resolved = await provider.ResolveAsync(context, item, cancellationToken).ConfigureAwait(true);
				if (trustEpoch != WorkspaceTrust.CaptureEpoch()) {
					resolutionsCancelledCount++;
					return;
				}

				if (cancellationToken.IsCancellationRequested) {
					resolutionsCancelledCount++;
					return;
				}

				if (!resolved.IsResolved) {
					// The provider could not answer yet. Nothing changed on screen, so do not cache or
					// redraw: a redraw raises VisualLinesChanged, whose ResolveVisibleAnchors started this
					// same resolution again at once, and a document whose language service never became
					// ready spun the UI thread. Retry after a growing delay instead.
					ScheduleUnresolvedRetry(item.AnchorId, item.LensId);
					return;
				}

				unresolvedBackoff.RecordResolved(resolved.AnchorId, resolved.LensId);
				resolvedItems[(resolved.AnchorId, resolved.LensId)] = resolved;
				lastShownItems[(resolved.AnchorId, resolved.LensId)] = resolved;
				if (itemsByAnchorId.TryGetValue(resolved.AnchorId, out var anchorItems)) {
					// Replace the array rather than writing into it, so nothing holding the old one sees it change.
					itemsByAnchorId[resolved.AnchorId] = anchorItems
						.Select(i => i.LensId == resolved.LensId ? resolved : i)
						.ToArray();
				}
				resolutionsCompletedCount++;
				// The block adornment's visual was already created and arranged for the previous
				// (placeholder) item set - a plain repaint wouldn't touch it, since it's a real WPF
				// visual, not something drawn via DrawingContext each frame. Only regenerating its
				// line re-invokes GetBlockAdornments to pick up the new item. Reserved height
				// is fixed regardless of resolution state (see DesiredHeight below), so this is a
				// relayout of content, not a resize.
				RedrawChangedRows();
			}
			catch (OperationCanceledException) {
				resolutionsCancelledCount++;
			}
			catch (Exception ex) { AddInLog.Log.Warn("OpenLens resolution failed for '" + fileName + "'. " + ex.Message); }
			finally {
				resolving.TryRemove((item.AnchorId, item.LensId), out _);
				if (entered)
					throttle.Release();
			}
		}

		/// <summary>
		/// One pending timer for every waiting item: when it fires, the viewport pass picks up each
		/// item whose delay has passed (and re-arms this for any that are still waiting). It only
		/// resolves; it never redraws, so a provider that keeps answering "not yet" costs one cheap
		/// pass per delay rather than a pass per frame.
		/// </summary>
		void ScheduleUnresolvedRetry(string anchorId, string lensId)
		{
			// The backoff state is read by ResolveVisibleAnchors on the dispatcher; record it there too.
			if (!dispatcher.CheckAccess()) {
				dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ScheduleUnresolvedRetry(anchorId, lensId)));
				return;
			}
			var now = DateTime.UtcNow;
			unresolvedBackoff.RecordUnresolved(anchorId, lensId, now);
			ArmUnresolvedRetry(now);
		}

		/// <summary>
		/// Arms the single retry timer for the earliest waiting item, unless it is already armed for
		/// that time or sooner. Called after each miss and after each timer pass, so an item with a
		/// long delay is still retried when a sooner one fired (and resolved) before it.
		/// </summary>
		void ArmUnresolvedRetry(DateTime now)
		{
			if (!unresolvedBackoff.TryGetNextRetry(now, out var due))
				return;
			if (unresolvedRetryTimer != null && unresolvedRetryTimer.IsEnabled && unresolvedRetryDue <= due)
				return;
			if (unresolvedRetryTimer == null) {
				unresolvedRetryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
				unresolvedRetryTimer.Tick += (s, e) => {
					unresolvedRetryTimer.Stop();
					ResolveVisibleAnchors();
					ArmUnresolvedRetry(DateTime.UtcNow);
				};
			}
			unresolvedRetryTimer.Stop();
			unresolvedRetryDue = due;
			unresolvedRetryTimer.Interval = due - now;
			unresolvedRetryTimer.Start();
		}

		/// <summary>
		/// The items of an anchor's row, in order, with an item that is being computed again shown by its last value.
		/// </summary>
		OpenLensItem[] ItemsToShow(string anchorId)
			=> (itemsByAnchorId.TryGetValue(anchorId, out var anchorItems) ? anchorItems : Array.Empty<OpenLensItem>())
				.Select(i => !i.IsResolved && lastShownItems.TryGetValue((i.AnchorId, i.LensId), out var last) ? last : i)
				.Where(i => i.HasContent)
				.OrderBy(i => i.Order)
				.ToArray();

		void ForgetLastShownItemsOfRemovedAnchors()
		{
			foreach (var key in lastShownItems.Keys.Where(k => !itemsByAnchorId.ContainsKey(k.AnchorId)).ToArray())
				lastShownItems.Remove(key);
		}

		void RedrawChangedRows() => ChangedLineRedraw.Redraw(textView, rows, line => RowSignature(line.LineNumber));

		/// <summary>What GetBlockAdornments gives a line, as one number: its anchor and the items of its row, in order.</summary>
		long RowSignature(int lineNumber)
		{
			if (!anchorByLineNumber.TryGetValue(lineNumber, out var anchor))
				return LineSignatureMap<DocumentLine>.Empty;
			long signature = LineSignatureMap<DocumentLine>.Add(LineSignatureMap<DocumentLine>.Empty, anchor.AnchorId.GetHashCode());
			foreach (var item in ItemsToShow(anchor.AnchorId))
				signature = LineSignatureMap<DocumentLine>.Add(signature, item.GetHashCode());
			return signature;
		}

		/// <summary>
		/// <see cref="IVisualLineBlockAdornmentGenerator"/> entry point - called once per visual-line
		/// construction (<c>TextView.BuildVisualLine</c>) for whichever document line starts that
		/// visual line. Returns at most one adornment: composing every lens item for this anchor into
		/// a single row is this class's own responsibility (doc §14.4), not something the host
		/// (TextView) needs to know about.
		/// </summary>
		public IReadOnlyList<IVisualLineBlockAdornment> GetBlockAdornments(TextView view, DocumentLine documentLine)
		{
			rows.Record(documentLine, RowSignature(documentLine.LineNumber));
			// Recorded on every path, including the two declines. A published lens value that never
			// becomes a visible row can fail here (no anchor for this line, or an anchor with no
			// items) or never reach here at all, and those are different bugs that look identical
			// from outside; see LanguageOpenLensProvider.AdornmentRecord.
			if (!anchorByLineNumber.TryGetValue(documentLine.LineNumber, out var anchor)) {
				LanguageOpenLensProvider.RecordAdornment(fileName, documentLine.LineNumber, anchorFound: false, itemCount: 0, visualCreated: false);
				return null;
			}
			// Only items that show something: an empty one would add a separator with nothing after it.
			var items = ItemsToShow(anchor.AnchorId);
			if (items.Length == 0) {
				LanguageOpenLensProvider.RecordAdornment(fileName, documentLine.LineNumber, anchorFound: true, itemCount: 0, visualCreated: false);
				return null;
			}
			LanguageOpenLensProvider.RecordAdornment(fileName, documentLine.LineNumber, anchorFound: true, itemCount: items.Length, visualCreated: true);
			// Align the row with the code line's own indentation (the first non-whitespace column)
			// like Visual Studio's CodeLens rows - the anchor's range spans the declaration's
			// *name* token, which sits further right than the line's indent.
			int alignToColumn = -1;
			for (int i = documentLine.Offset; i < documentLine.EndOffset; i++) {
				char ch = document.GetCharAt(i);
				if (ch != ' ' && ch != '\t') {
					alignToColumn = i - documentLine.Offset;
					break;
				}
			}
			return new[] { (IVisualLineBlockAdornment)new OpenLensBlockAdornment(this, anchor.AnchorId, items, alignToColumn) };
		}

		/// <summary>
		/// One anchor's composed row ("N references | M implementations"). A fresh instance is
		/// produced by every <see cref="GetBlockAdornments"/> call, but <see cref="Key"/> (the stable
		/// AnchorId) lets a future host implementation recognize "the same" adornment across
		/// recomputation passes if it ever needs to (e.g. to preserve hover/focus state) - this
		/// renderer doesn't need that today.
		/// </summary>
		sealed class OpenLensBlockAdornment : IVisualLineBlockAdornment
		{
			readonly OpenLensRenderer owner;
			readonly IReadOnlyList<OpenLensItem> items;

			public OpenLensBlockAdornment(OpenLensRenderer owner, string anchorId, IReadOnlyList<OpenLensItem> items, int alignToColumn)
			{
				this.owner = owner;
				Key = anchorId;
				this.items = items;
				AlignToColumn = alignToColumn;
			}

			public object Key { get; }

			public int AlignToColumn { get; }

			// A lens row reads comfortably a bit shorter than a full text line - unlike the retired
			// inline-element prototype, this number no longer needs to relate to
			// TextView.DefaultBaseline at all: the block-adornment layer reserves exactly this much
			// space above the line regardless of font metrics (doc §14.2 point 2).
			public double DesiredHeight => owner.textView.DefaultLineHeight * 0.9;

			public UIElement CreateVisual() => owner.CreateElement(items);
		}

		/// <summary>Marks a lens row's panel (its <see cref="FrameworkElement.Tag"/>), so <see cref="IsInLensRow"/> can find it.</summary>
		static readonly object LensRowTag = new object();

		/// <summary>
		/// Whether <paramref name="element"/> is part of a lens row. The row sits above its declaration's line, so the
		/// editor's own hover tooltip (which maps the point to that line) must leave it to the lens's tooltips.
		/// </summary>
		internal static bool IsInLensRow(DependencyObject element)
		{
			for (var current = element; current != null; current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current)) {
				if (current is FrameworkElement { Tag: var tag } && ReferenceEquals(tag, LensRowTag))
					return true;
			}
			return false;
		}

		UIElement CreateElement(IReadOnlyList<OpenLensItem> items)
		{
			var panel = new StackPanel {
				Orientation = Orientation.Horizontal,
				VerticalAlignment = VerticalAlignment.Center,
				Tag = LensRowTag,
				// Hit-testable across the whole row, not just its text and icons, so hovering between items is still "on the row".
				Background = Brushes.Transparent,
			};

			// An item whose value is not known yet is not drawn: its placeholder is the bare word ("references",
			// "..."), and with a slow reference search a row read "references | perf, 9 hours ago" for seconds. The
			// row itself is there from the start (the adornment reserves its height), so the text below does not
			// move when the value arrives.
			items = items.Where(i => i.HasValueToShow).ToArray();
			for (int i = 0; i < items.Count; i++) {
				if (i > 0) {
					panel.Children.Add(new TextBlock {
						Text = " | ",
						FontSize = ((double)textView.GetValue(TextBlock.FontSizeProperty)) * 0.85,
						Foreground = Brushes.Gray,
					});
				}

				var item = items[i];
				string tooltip = string.IsNullOrEmpty(item.Presentation.Tooltip) ? null : item.Presentation.Tooltip;
				// The icon goes before the title. An item without a title (the test lens's pass/fail status) shows the
				// icon alone, and its tooltip says what it means.
				if (item.Presentation.IconKey != null) {
					var icon = LoadIcon(item.Presentation.IconKey);
					if (icon != null) {
						bool hasTitle = !string.IsNullOrWhiteSpace(item.Presentation.Title);
						icon.ToolTip = tooltip ?? item.Presentation.Title;
						System.Windows.Automation.AutomationProperties.SetAutomationId(icon, OpenLensRowAutomationId(fileName));
						System.Windows.Automation.AutomationProperties.SetName(icon, hasTitle ? item.Presentation.Title : tooltip ?? string.Empty);
						if (item.Command != null) {
							icon.Cursor = Cursors.Hand;
							var command = item.Command;
							RunOnClick(icon, () => ExecuteCommand(command, panel));
						}
						panel.Children.Add(icon);
						if (!hasTitle)
							continue;
						icon.Margin = new Thickness(0, 0, 3, 0);
					}
				}

				// One TextBlock per item (not one label + Runs) so each item's title is readable as
				// TextBlock.Text - the visual-tree walker (and assistive tech) sees "0 references"
				// instead of an empty text with a drawing surface of inlines.
				//
				// Each row also carries the document it belongs to as its AutomationId. Without it a
				// lens row is anonymous in the visual tree, and every open editor's rows look alike:
				// a walker collecting "N references" text blocks picks up rows from documents in
				// background tabs as readily as from the one it means to inspect. That is not
				// theoretical - AddInTests.OpenLens_RendersEachLensAboveItsDeclarationLine was
				// reading PassTests.cs's two "0 references" rows and asserting them against
				// OpenLensFixture.cs's expected counts, which is why it only ever failed in a run
				// where some earlier test had left another C# file open.
				var block = new TextBlock {
					Text = item.Presentation.Title,
					ToolTip = tooltip,
					FontSize = ((double)textView.GetValue(TextBlock.FontSizeProperty)) * 0.85,
					Foreground = Brushes.Gray,
					VerticalAlignment = VerticalAlignment.Center,
				};
				System.Windows.Automation.AutomationProperties.SetAutomationId(block, OpenLensRowAutomationId(fileName));
				if (item.Command != null) {
					block.Cursor = Cursors.Hand;
					var command = item.Command;
					// Run (an inline text element, not a UIElement) can't be a Popup.PlacementTarget
					// - anchor the results popup to the whole row's panel instead.
					RunOnClick(block, () => ExecuteCommand(command, panel));
				}
				panel.Children.Add(block);
			}

			return panel;
		}

		/// <summary>
		/// AutomationId stamped on every lens row, so a visual-tree walker can tell one editor's
		/// rows from another's. Public so tests can build the same value rather than hard-coding
		/// the format.
		/// </summary>
		public static string OpenLensRowAutomationId(string fileName)
		{
			return "openlens:" + System.IO.Path.GetFileName(fileName);
		}

		static Image LoadIcon(string iconKey)
		{
			try {
				var icon = new Image {
					Source = PresentationResourceService.GetImageSource(iconKey),
					Width = 12,
					Height = 12,
					VerticalAlignment = VerticalAlignment.Center,
				};
				if (icon.Source == null)
					return null;
				return icon;
			} catch (Exception ex) {
				AddInLog.Log.Warn("OpenLens: couldn't load icon '" + iconKey + "'. " + ex.Message);
				return null;
			}
		}

		/// <summary>
		/// Runs <paramref name="action"/> when the button is released over <paramref name="element"/>, not when it is pressed. The
		/// lens popups close when clicked outside (StaysOpen = false): opened on the press, the release that follows lands outside
		/// the popup that just appeared and closed it again at once.
		/// </summary>
		static void RunOnClick(UIElement element, Action action)
		{
			bool pressed = false;
			element.MouseLeftButtonDown += (sender, e) => {
				e.Handled = true;
				pressed = true;
			};
			element.MouseLeave += (sender, e) => pressed = false;
			element.MouseLeftButtonUp += (sender, e) => {
				if (!pressed)
					return;
				pressed = false;
				e.Handled = true;
				action();
			};
		}

		/// <summary>
		/// Executes a resolved item's <see cref="OpenLensCommand"/>. Only the built-in command ids
		/// from <c>LanguageOpenLensProvider</c> plus the two generic escape hatches are wired up here
		/// - a third-party provider's own command id is simply logged and ignored, matching how an
		/// unrecognized menu command id elsewhere in this codebase is a no-op rather than a crash.
		/// Dispatching arbitrary provider command ids through a general command-execution service is
		/// Phase 3+ scope (doc §20), not required for the lenses this host renders today.
		/// </summary>
		void ExecuteCommand(OpenLensCommand command, UIElement placementTarget)
		{
			// "OpenLens.RunAction" is a generic escape hatch for providers outside Base/AvalonEdit.AddIn
			// (e.g. CodeCoverageOpenLensProvider) that need to invoke their own AddIn's behavior -
			// AvalonEdit.AddIn can't reference those AddIns directly (they already depend on it), so
			// the provider supplies the click behavior itself as a plain delegate instead of a new
			// command id this class would need to know about.
			if (command.Argument is Action action) {
				action();
				return;
			}

			// "OpenLens.ShowMenu" is the same escape hatch for a provider that wants its click to
			// offer several choices (e.g. the test lens's Run/Debug menu): the provider supplies the
			// item actions, this host supplies the anchored popup (it has the placement target).
			if (command.Argument is OpenLensMenu menu) {
				new OpenLensMenuPopup(placementTarget, menu).IsOpen = true;
				return;
			}

			if (command.Argument is not OpenLensAnchor anchor) {
				AddInLog.Log.Warn("OpenLens: command '" + command.CommandId + "' has no anchor argument.");
				return;
			}
			switch (command.CommandId) {
				case "OpenLens.ShowReferences":
					_ = ShowReferencesAsync(anchor, placementTarget);
					break;
				case "OpenLens.ShowImplementations":
					_ = ShowImplementationsAsync(anchor, placementTarget);
					break;
				default:
					AddInLog.Log.Warn("OpenLens: unrecognized command id '" + command.CommandId + "'.");
					break;
			}
		}

		async Task ShowReferencesAsync(OpenLensAnchor anchor, UIElement placementTarget)
		{
			try {
				var languageService = GetLanguageService();
				if (languageService == null)
					return;
				await languageService.UpsertDocumentAsync(documentId, document.Text, CancellationToken.None);
				int offset = document.GetOffset(anchor.Range.Span.Start.Line, anchor.Range.Span.Start.Column);
				// In a large solution the search takes a minute or more.
				var cancellation = new CancellationTokenSource();
				using var progress = SD.StatusBar.CreateCancellableProgressMonitor(cancellation);
				progress.TaskName = StringParser.Parse("${res:SharpDevelop.Refactoring.FindReferences}");
				progress.Progress = double.NaN;
				var result = await languageService.FindReferencesAsync(documentId, offset, cancellation.Token);
				if (result == null)
					return;

				var matches = LanguageOpenLensProvider.WithoutDeclaration(result.References, fileName, anchor.Range.Span.Start).Where(t => t.Span != null).Select(ToSearchResultMatch).Where(m => m != null).ToArray();
				string title = StringParser.Parse("${res:SharpDevelop.Refactoring.FindReferences}") + " '" + result.Subject + "'";
				// doc §15.2: a lightweight popup anchored to the lens is the primary interaction;
				// "Show in Search Results" promotes the exact same match list into the existing pad
				// rather than this popup owning a second copy of the result data.
				var popup = new OpenLensResultsPopup(placementTarget, title, matches, () => {
					SearchResultsHost.Current.ShowSearchResults(title, matches);
					SearchResultsHost.Current.BringToFront();
				});
				popup.IsOpen = true;
			} catch (OperationCanceledException) {
			} catch (Exception ex) {
				AddInLog.Log.Warn("OpenLens: find references failed. " + ex.Message);
			}
		}

		async Task ShowImplementationsAsync(OpenLensAnchor anchor, UIElement placementTarget)
		{
			try {
				var languageService = GetLanguageService();
				if (languageService == null)
					return;
				await languageService.UpsertDocumentAsync(documentId, document.Text, CancellationToken.None);
				int offset = document.GetOffset(anchor.Range.Span.Start.Line, anchor.Range.Span.Start.Column);
				var result = await languageService.GetDerivedSymbolsAsync(documentId, offset, CancellationToken.None);
				if (result == null)
					return;

				var matches = FlattenNodes(result.Nodes)
					.Where(n => n.Target.Span != null)
					.Select(n => ToSearchResultMatch(n.Target))
					.Where(m => m != null)
					.ToArray();
				string title = "Implementations of '" + result.Subject + "'";
				var popup = new OpenLensResultsPopup(placementTarget, title, matches, () => {
					SearchResultsHost.Current.ShowSearchResults(title, matches);
					SearchResultsHost.Current.BringToFront();
				});
				popup.IsOpen = true;
			} catch (Exception ex) {
				AddInLog.Log.Warn("OpenLens: find implementations failed. " + ex.Message);
			}
		}

		SemanticLanguageService GetLanguageService()
		{
			var registry = SD.GetService<LanguageServiceRegistry>();
			return registry != null && registry.TryGetService(fileName, out var service) ? service : null;
		}

		static IEnumerable<SymbolNavigationNode> FlattenNodes(IReadOnlyList<SymbolNavigationNode> nodes)
		{
			foreach (var node in nodes) {
				yield return node;
				foreach (var child in FlattenNodes(node.Children))
					yield return child;
			}
		}

		SearchResultMatch ToSearchResultMatch(NavigationTarget target)
		{
			var span = target.Span.Value;
			string text;
			try {
				text = string.Equals(target.FileName, fileName, StringComparison.OrdinalIgnoreCase) ? document.Text : File.ReadAllText(target.FileName);
			} catch (IOException) {
				return null;
			} catch (UnauthorizedAccessException) {
				return null;
			}
			int startOffset = GetOffset(text, span.Start.Line, span.Start.Column);
			int endOffset = GetOffset(text, span.End.Line, span.End.Column);
			return new SearchResultMatch(
				FileName.Create(target.FileName),
				new TextLocation(span.Start.Line, span.Start.Column),
				new TextLocation(span.End.Line, span.End.Column),
				startOffset, Math.Max(0, endOffset - startOffset),
				displayText: null, defaultTextColor: null);
		}

		static int GetOffset(string text, int requestedLine, int requestedColumn)
		{
			int line = 1;
			int offset = 0;
			while (offset < text.Length && line < requestedLine) {
				if (text[offset++] == '\n')
					line++;
			}
			return Math.Min(text.Length, offset + Math.Max(0, requestedColumn - 1));
		}

		public void Dispose()
		{
			document.Changed -= DocumentChanged;
			textView.VisualLinesChanged -= VisualLinesChanged;
			textView.BlockAdornmentGenerators.Remove(this);
			registry.RefreshRequested -= OnRefreshRequested;
			unresolvedRetryTimer?.Stop();
			refreshCancellation.Cancel();
			refreshCancellation.Dispose();
			resolutionCancellation.Cancel();
			resolutionCancellation.Dispose();
			foreach (var throttle in resolutionThrottles.Values)
				throttle.Dispose();
		}
	}
}
