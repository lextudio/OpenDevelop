#nullable enable
#pragma warning disable OD0001 // IOpenLensProvider is obsolete for add-ins; the IDE itself shows its lenses through it.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;

namespace ICSharpCode.SharpDevelop.LanguageServices.OpenLens
{
	/// <summary>
	/// Generic <see cref="ILanguageService"/>-backed "N references | M implementations" provider
	/// (the two indicators the Phase 1 <c>OpenLensRenderer</c> prototype hardcoded), scoped to one
	/// file extension the same way as <see cref="LanguageOpenLensAnchorProvider"/>.
	/// </summary>
	public sealed class LanguageOpenLensProvider : IOpenLensProvider
	{
		public const string ReferencesLensId = "references";
		public const string ImplementationsLensId = "implementations";
		public const string OverridesLensId = "overrides";

		readonly string extension;

		// How long a document may keep its lens items UNRESOLVED while waiting to join its project.
		//
		// Bounded by TIME, not by a number of attempts. A retry only happens when a render/measure
		// pass finds the item still unresolved, so "give up after N attempts" measures render
		// activity, not elapsed time: three passes can all fire inside the first second, and the
		// count then gets published from a workspace that is not ready yet. That is exactly how a
		// wrong "0 references" used to get cached - permanently, since a resolved item is never
		// recomputed.
		static readonly TimeSpan UnresolvedBudget = TimeSpan.FromSeconds(30);

		// First time each document deferred, so the budget above can be applied. Keyed by file name:
		// the whole document settles at once, so per-item tracking would only multiply the entries.
		readonly Dictionary<string, DateTime> firstDeferralUtc = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// Registers the language-service lenses and their anchors for <paramref name="extension"/> under
		/// <paramref name="id"/> for the session (the new API's <c>ShowLanguageServiceLensesAsync</c>, and the built-in C#).
		/// </summary>
		public static void Register(string id, string extension)
		{
			var registry = SD.GetRequiredService<OpenLensProviderRegistry>();
			registry.RegisterAnchorProvider(new LanguageOpenLensAnchorProvider(id, extension));
			registry.RegisterProvider(new LanguageOpenLensProvider(id, extension));
		}

		public LanguageOpenLensProvider(string id, string extension, int order = 0)
		{
			Id = id ?? throw new ArgumentNullException(nameof(id));
			this.extension = extension ?? throw new ArgumentNullException(nameof(extension));
			Order = order;
		}

		public string Id { get; }
		public int Order { get; }

		public bool CanHandle(OpenLensDocumentContext context) =>
			string.Equals(Path.GetExtension(context.FileName), extension, StringComparison.OrdinalIgnoreCase);

		public Task<IReadOnlyList<OpenLensItem>> ProvideAsync(
			OpenLensDocumentContext context, IReadOnlyList<OpenLensAnchor> anchors, CancellationToken cancellationToken)
		{
			var items = new List<OpenLensItem>(anchors.Count * 2);
			foreach (var anchor in anchors) {
				items.Add(new OpenLensItem(
					ProviderId: Id, LensId: ReferencesLensId, AnchorId: anchor.AnchorId, Order: 0,
					Presentation: new OpenLensPresentation("references"),
					Command: null, ResolveData: anchor, IsResolved: false));

				// doc/technotes/openlens.md §17.3: an interface/abstract member offers
				// "implementations", a virtual member/non-sealed override offers "overrides" -
				// never both, and nothing at all for a non-virtual, non-interface member.
				if (anchor.Overridability == SymbolOverridability.Implementable) {
					items.Add(new OpenLensItem(
						ProviderId: Id, LensId: ImplementationsLensId, AnchorId: anchor.AnchorId, Order: 1,
						Presentation: new OpenLensPresentation("implementations"),
						Command: null, ResolveData: anchor, IsResolved: false));
				} else if (anchor.Overridability == SymbolOverridability.Overridable) {
					items.Add(new OpenLensItem(
						ProviderId: Id, LensId: OverridesLensId, AnchorId: anchor.AnchorId, Order: 1,
						Presentation: new OpenLensPresentation("overrides"),
						Command: null, ResolveData: anchor, IsResolved: false));
				}
			}
			return Task.FromResult<IReadOnlyList<OpenLensItem>>(items);
		}

		/// <summary>
		/// Whether a count computed right now may be published as final, or the item should be left
		/// unresolved for a later pass. Untrustworthy means either the service could not answer at
		/// all, or the document is not yet part of its own project's compilation - a file opened
		/// before its project finished loading is registered against the shared loose ad-hoc project
		/// and adopted afterwards, and a search inside that window legitimately finds nothing while
		/// returning a perfectly valid (non-null) empty result.
		/// </summary>
		/// <summary>
		/// Last few resolutions, for diagnosis. Deducing what a lens saw from the outside does not
		/// work: by the time anything can be asked about it, the workspace has moved on and answers
		/// the same query correctly, which says nothing about the moment the cached count was
		/// computed. Exposed through od.openlens.resolutions.
		/// </summary>
		public readonly record struct ResolutionRecord(
			DateTime WhenUtc, string FileName, string LensId, int Offset, string Subject, int Count, bool ProjectBacked, bool Published);

		static readonly object resolutionLogLock = new();
		static readonly Queue<ResolutionRecord> resolutionLog = new();
		const int ResolutionLogCapacity = 64;

		/// <summary>Anchor discovery outcomes, same ring buffer rationale as the resolutions.</summary>
		public readonly record struct DiscoveryRecord(DateTime WhenUtc, string FileName, int OutlineTypes, int Anchors);

		static readonly Queue<DiscoveryRecord> discoveryLog = new();

		internal static void RecordDiscovery(string fileName, int outlineTypes, int anchors)
		{
			lock (resolutionLogLock)
			{
				discoveryLog.Enqueue(new DiscoveryRecord(DateTime.UtcNow, fileName, outlineTypes, anchors));
				while (discoveryLog.Count > ResolutionLogCapacity)
					discoveryLog.Dequeue();
			}
		}

		public static IReadOnlyList<DiscoveryRecord> GetDiscoveryLog()
		{
			lock (resolutionLogLock)
				return discoveryLog.ToArray();
		}

		/// <summary>
		/// One <c>IVisualLineBlockAdornmentGenerator.GetBlockAdornments</c> call, recorded by the
		/// renderer itself. Publication succeeding tells you nothing about whether a row exists:
		/// between a published value and a visible row sit visual-line construction, an anchor
		/// lookup keyed by line number, and visual creation, and a failure in any of them looks
		/// identical from outside (no row in the UI tree). An empty log means the generator was
		/// never asked at all - i.e. the editor's TextView never built a visual line - which is a
		/// different bug from being asked and declining. Exposed through od.openlens.resolutions.
		/// </summary>
		public readonly record struct AdornmentRecord(
			DateTime WhenUtc, string FileName, int LineNumber, bool AnchorFound, int ItemCount, bool VisualCreated);

		static readonly Queue<AdornmentRecord> adornmentLog = new();

		/// <summary>
		/// Public, unlike the sibling recorders: the renderer lives in the AvalonEdit.AddIn
		/// assembly, not in Base.
		/// </summary>
		public static void RecordAdornment(string fileName, int lineNumber, bool anchorFound, int itemCount, bool visualCreated)
		{
			lock (resolutionLogLock)
			{
				adornmentLog.Enqueue(new AdornmentRecord(DateTime.UtcNow, fileName, lineNumber, anchorFound, itemCount, visualCreated));
				while (adornmentLog.Count > ResolutionLogCapacity)
					adornmentLog.Dequeue();
			}
		}

		public static IReadOnlyList<AdornmentRecord> GetAdornmentLog()
		{
			lock (resolutionLogLock)
				return adornmentLog.ToArray();
		}

		internal static void RecordResolution(ResolutionRecord record)
		{
			lock (resolutionLogLock)
			{
				resolutionLog.Enqueue(record);
				while (resolutionLog.Count > ResolutionLogCapacity)
					resolutionLog.Dequeue();
			}
		}

		public static IReadOnlyList<ResolutionRecord> GetResolutionLog()
		{
			lock (resolutionLogLock)
				return resolutionLog.ToArray();
		}

		bool CanPublish(ILanguageService languageService, OpenLensDocumentContext context, bool hasResult)
		{
			var settled = hasResult && IsDocumentInItsProject(languageService, context);
			lock (firstDeferralUtc)
			{
				if (settled)
				{
					firstDeferralUtc.Remove(context.FileName);
					return true;
				}
				if (!firstDeferralUtc.TryGetValue(context.FileName, out var since))
				{
					firstDeferralUtc[context.FileName] = DateTime.UtcNow;
					return false;
				}
				// A file that belongs to no project never settles; the budget is what stops it from
				// deferring for the whole session. Its lenses are then resolved against the loose
				// project, which is the best answer available for such a file.
				if (DateTime.UtcNow - since < UnresolvedBudget)
					return false;
				firstDeferralUtc.Remove(context.FileName);
				return true;
			}
		}

		static bool IsDocumentInItsProject(ILanguageService languageService, OpenLensDocumentContext context)
		{
			// Readiness is part of ILanguageService now, so this no longer downcasts to the Roslyn
			// service and no longer reaches through a live Roslyn Document
			// (roslyn-host-process.md §5.3, §5.4). A service that reports Unknown has never seen
			// the document; treat only Ready as safe to cache, which is the whole point of the
			// distinction - an empty result from a Loading document is indistinguishable from a
			// genuine zero, and caching it is the bug this prevents.
			return languageService.GetDocumentReadiness(new DocumentId(context.FileName)) == DocumentReadiness.Ready;
		}

		/// <summary>
		/// One whole-document count, running or finished, for one text of the document and one state of the workspace: reference counts
		/// change when another file is edited, so the document's version alone is not enough.
		/// </summary>
		sealed class LensBatch
		{
			readonly WeakReference<ILanguageService> service;
			readonly DocumentId document;
			readonly long version, workspaceRevision;
			readonly CancellationTokenSource cancellation = new();
			int waiting;
			long completed;

			public readonly Task<(DocumentReadiness Readiness, Dictionary<TextPosition, LensAnchorResult> ByPosition)> Result;

			public LensBatch(ILanguageService languageService, DocumentId document, long version, long workspaceRevision)
			{
				service = new(languageService);
				this.document = document;
				this.version = version;
				this.workspaceRevision = workspaceRevision;
				var token = cancellation.Token;
				Result = Task.Run(async () => {
					var batch = await languageService.GetLensDocumentAsync(document, token).ConfigureAwait(false);
					var byPosition = new Dictionary<TextPosition, LensAnchorResult>();
					foreach (var entry in batch.Anchors)
						byPosition[entry.Range.Start] = entry;
					Volatile.Write(ref completed, Environment.TickCount64);
					return (batch.Readiness, byPosition);
				}, token);
			}

			public bool IsOf(ILanguageService languageService) => service.TryGetTarget(out var owner) && ReferenceEquals(owner, languageService);

			public bool IsFor(ILanguageService languageService, DocumentId document, long version)
				=> IsOf(languageService) && this.document.Equals(document)
					&& this.version == version && workspaceRevision == languageService.GetWorkspaceRevision()
					// Services without revisions say 0: an edit of another file is not seen, so only the rows of one pass share the counts.
					&& (workspaceRevision != 0 || !Result.IsCompleted || Environment.TickCount64 - Volatile.Read(ref completed) < UnknownRevisionLifetime.TotalMilliseconds);

			// The callers hold lensBatchLock.
			public void Join() => waiting++;

			/// <summary>Returns whether nobody waits for this count any more although it still runs; it is ended then.</summary>
			public bool Leave()
			{
				if (--waiting > 0 || Result.IsCompleted)
					return false;
				cancellation.Cancel();
				return true;
			}
		}

		static LanguageOpenLensProvider() => MessageBus<LanguageDocumentTextTakenMessageEventArgs>.Subscribe(OnTextTaken);

		/// <summary>
		/// The renderers ask again at every key press, which can be before the service has the new text. When it has, the counts
		/// of a service without revisions are out of date in every file, and nothing else would tell so.
		/// </summary>
		static void OnTextTaken(object? sender, LanguageDocumentTextTakenMessageEventArgs e)
		{
			if (SD.GetService<LanguageServiceRegistry>() is not { } services || !services.TryGetService(e.FileName, out var service)
				|| service.GetWorkspaceRevision() != 0)
				return;
			lock (lensBatchLock) {
				foreach (string file in lensBatchByFile.Where(entry => entry.Value.IsOf(service)).Select(entry => entry.Key).ToArray())
					lensBatchByFile.Remove(file);
			}
			SD.GetService<OpenLensProviderRegistry>()?.RequestRefresh(new OpenLensRefreshEventArgs());
		}

		/// <summary>
		/// The references without the declaration at <paramref name="declaration"/> itself. F#'s server lists it although it is asked not to.
		/// </summary>
		public static IEnumerable<NavigationTarget> WithoutDeclaration(IEnumerable<NavigationTarget> references, string fileName, TextPosition declaration)
			=> references.Where(target => !(target.Span is { } span && span.Start.Line == declaration.Line && span.End.Line == declaration.Line
				&& span.Start.Column <= declaration.Column && declaration.Column <= span.End.Column
				&& FileUtility.IsEqualFileName(target.FileName, fileName)));

		static readonly object lensBatchLock = new();
		static readonly Dictionary<string, LensBatch> lensBatchByFile = new(StringComparer.OrdinalIgnoreCase);
		const int MaxLensBatches = 8;
		internal static TimeSpan UnknownRevisionLifetime = TimeSpan.FromSeconds(5);

		/// <summary>
		/// The counts for one anchor, taken from a single whole-document resolution shared by every
		/// anchor of that document (roslyn-host-process.md §6).
		///
		/// The framework resolves lens items one at a time, so without this each anchor made its own
		/// document load, semantic model and symbol lookup - and, more importantly, raced workspace
		/// loading independently, so a document could end up with some anchors resolved against a
		/// warm workspace and others against a cold one, all cached together (openlens.md §13.2).
		/// One batch means one readiness for the whole set.
		///
		/// The anchors that ask while the batch runs wait for it: two of them used to start two whole batches side by side. It is
		/// cancelled when the last of them gives up.
		///
		/// The anchor is null when the batch cannot answer for it, and the caller falls back to
		/// the per-anchor path; the batch is an optimisation of a correct path, not a replacement
		/// that can strand a row.
		/// </summary>
		static async Task<(LensAnchorResult? Anchor, DocumentReadiness Readiness)> GetBatchedAnchorAsync(
			ILanguageService languageService, OpenLensDocumentContext context, OpenLensAnchor anchor, CancellationToken cancellationToken)
		{
			LensBatch? batch;
			lock (lensBatchLock) {
				if (!lensBatchByFile.TryGetValue(context.FileName, out batch) || !batch.IsFor(languageService, context.DocumentId, anchor.DocumentVersion)) {
					// Lens resolution is viewport-driven, so the working set is the few documents on screen.
					if (lensBatchByFile.Count >= MaxLensBatches)
						lensBatchByFile.Clear();
					batch = new LensBatch(languageService, context.DocumentId, anchor.DocumentVersion, languageService.GetWorkspaceRevision());
					lensBatchByFile[context.FileName] = batch;
				}
				batch.Join();
			}
			bool keep = false;
			try {
				var (readiness, byPosition) = await batch.Result.WaitAsync(cancellationToken).ConfigureAwait(false);
				// An unresolved batch must be queried again after project loading advances,
				// even when the editor text/version has not changed.
				keep = readiness == DocumentReadiness.Ready && byPosition.Count > 0;
				return (byPosition.TryGetValue(anchor.Range.Span.Start, out var resolved) ? resolved : null, readiness);
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				LoggingService.Debug("OpenLens: batched lens query failed for '" + context.FileName + "'. " + ex.Message);
				return (null, DocumentReadiness.Unknown);
			} finally {
				lock (lensBatchLock) {
					bool ended = batch.Leave();
					if ((ended || !keep && batch.Result.IsCompleted) && lensBatchByFile.TryGetValue(context.FileName, out var current) && ReferenceEquals(current, batch))
						lensBatchByFile.Remove(context.FileName);
				}
			}
		}

		public async Task<OpenLensItem> ResolveAsync(OpenLensDocumentContext context, OpenLensItem item, CancellationToken cancellationToken)
		{
			if (item.ResolveData is not OpenLensAnchor anchor)
				return item;

			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null || !registry.TryGetService(context.FileName, out var languageService))
				return item;

			int offset = context.ResolveOffset(anchor.Range.Span.Start);

			if (item.LensId == ReferencesLensId) {
				// Prefer the whole-document batch: one resolution shared by every anchor, with one
				// readiness. Falls back to the per-anchor search when the batch cannot answer.
				var (batched, readiness) = await GetBatchedAnchorAsync(languageService, context, anchor, cancellationToken).ConfigureAwait(false);
				// The renderer asks again later; a search for this one anchor would be as incomplete.
				if (readiness == DocumentReadiness.Loading)
					return item;
				if (batched is { ReferenceCount: >= 0 }) {
					bool batchPublish = readiness == DocumentReadiness.Ready;
					RecordResolution(new ResolutionRecord(
						DateTime.UtcNow, context.FileName, item.LensId, offset,
						batched.DisplayName ?? "<batch>", batched.ReferenceCount,
						batchPublish, batchPublish));
					if (!batchPublish)
						return item;
					return item with {
						Presentation = new OpenLensPresentation(FormatReferenceCount(batched.ReferenceCount)),
						Command = new OpenLensCommand("OpenLens.ShowReferences", anchor),
						IsResolved = true,
					};
				}

				var result = await languageService.FindReferencesAsync(context.DocumentId, offset, cancellationToken).ConfigureAwait(false);
				// A null result means the service could not answer - typically no symbol resolved at
				// the offset yet, because the document is not in its project's compilation at this
				// instant (a file opened before its project finished loading is registered loose
				// first and adopted afterwards). Leaving the item UNRESOLVED gets it retried; the
				// previous "?? 0" instead rendered a confident "0 references" and set
				// IsResolved: true, which is cached, so one early miss poisoned the row for the rest
				// of the session. That is why OpenLens showed "0 references" for symbols with
				// obvious callers only in a long batch run, where the workspace is slower to settle.
				var publish = CanPublish(languageService, context, result != null);
				RecordResolution(new ResolutionRecord(
					DateTime.UtcNow, context.FileName, item.LensId, offset,
					result?.Subject ?? "<null result>", result?.References.Count ?? -1,
					IsDocumentInItsProject(languageService, context), publish));
				if (!publish)
					return item;
				int count = result == null ? 0 : WithoutDeclaration(result.References, context.FileName, anchor.Range.Span.Start).Count();
				return item with {
					Presentation = new OpenLensPresentation(FormatReferenceCount(count)),
					Command = new OpenLensCommand("OpenLens.ShowReferences", anchor),
					IsResolved = true,
				};
			}

			if (item.LensId == ImplementationsLensId || item.LensId == OverridesLensId) {
				var result = await languageService.GetDerivedSymbolsAsync(context.DocumentId, offset, cancellationToken).ConfigureAwait(false);
				// Same reasoning as the references branch above: do not cache a count derived from
				// "the service could not answer".
				if (!CanPublish(languageService, context, result != null))
					return item;
				int count = CountNodes(result?.Nodes);
				var (resource, singular, plural) = item.LensId == OverridesLensId
					? ("OpenLens.Overrides", "override", "overrides")
					: ("OpenLens.Implementations", "implementation", "implementations");
				return item with {
					Presentation = new OpenLensPresentation(FormatCount(count, resource, singular, plural)),
					Command = new OpenLensCommand("OpenLens.ShowImplementations", anchor),
					IsResolved = true,
				};
			}

			return item;
		}

		static int CountNodes(IReadOnlyList<SymbolNavigationNode>? nodes)
		{
			if (nodes == null)
				return 0;
			int count = 0;
			foreach (var node in nodes) {
				count++;
				count += CountNodes(node.Children);
			}
			return count;
		}

		/// <summary>"99+ references" as in Visual Studio, where the counting ends too.</summary>
		static string FormatReferenceCount(int count) => count >= LensAnchorResult.ReferenceCountLimit
			? FormatCount(count, "OpenLens.References", "reference", "references", $"{LensAnchorResult.ReferenceCountLimit - 1}+")
			: FormatCount(count, "OpenLens.References", "reference", "references");

		static string FormatCount(int count, string resource, string singular, string plural, string? shownCount = null)
			=> (count == 1 ? ResourceText.Get(resource + ".One", "${Count} " + singular) : ResourceText.Get(resource, "${Count} " + plural))
				.Replace("${Count}", shownCount ?? count.ToString());
	}
}
