#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.LanguageServices.Lsp
{
	// Companion servers (LspServerLaunchSpec.CompanionFeatures): a linter or formatter that runs beside a file's main server.
	// The editor talks only to the main server's service; it passes each document to the companions, merges their
	// diagnostics and code actions into its own, and lets a formatting companion format. Each companion is a service of its
	// own (LspServiceManager.GetCompanions), called through the Own methods so it never forwards to its siblings.
	partial class LspLanguageService
	{
		const string CompanionActionPrefix = "companion:";
		readonly HashSet<LspLanguageService> _hookedCompanions = new();
		// The code actions a companion offered, by the id this service handed out: the companion and its own id.
		readonly Dictionary<string, Dictionary<string, (LspLanguageService Service, string Id)>> _companionActionsByUri = new(StringComparer.Ordinal);
		readonly object _companionGate = new();

		IReadOnlyList<(LspLanguageService Service, LspCompanionFeatures Features)> Companions(string fileName)
		{
			IReadOnlyList<(LspLanguageService Service, LspCompanionFeatures Features)> companions;
			try {
				companions = LspServiceManager.GetCompanions(fileName, _spec);
			} catch (Exception ex) {
				LoggingService.Warn("LSP companions of " + fileName + " could not be found: " + ex.Message);
				return Array.Empty<(LspLanguageService, LspCompanionFeatures)>();
			}
			foreach (var (companion, _) in companions) {
				if (ReferenceEquals(companion, this))
					continue;
				lock (_companionGate) {
					if (!_hookedCompanions.Add(companion))
						continue;
				}
				// The editor asks this service for diagnostics: tell it when a companion has new ones.
				companion.ServerNotification += (method, parameters) => {
					if (method == "textDocument/publishDiagnostics" && parameters.ValueKind == JsonValueKind.Object
					    && parameters.TryGetProperty("uri", out var uri) && uri.ValueKind == JsonValueKind.String)
						ICSharpCode.ILSpy.Util.MessageBus.Send(this, new LanguageDiagnosticsChangedMessageEventArgs(FromUri(uri.GetString()!), resultsAreReady: true));
				};
			}
			return companions.Where(c => !ReferenceEquals(c.Service, this)).ToArray();
		}

		static async Task<T?> AskCompanionAsync<T>(LspLanguageService companion, Func<LspLanguageService, Task<T>> ask)
		{
			try {
				return await ask(companion).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				throw;
			} catch (Exception ex) {
				// A failing linter must not take the main server's features with it.
				LoggingService.Warn($"LSP companion '{companion._spec.Command}' failed: {ex.Message}");
				return default;
			}
		}

		public async Task UpsertDocumentAsync(DocumentId documentId, string text, CancellationToken cancellationToken)
		{
			await UpsertOwnDocumentAsync(documentId, text, cancellationToken).ConfigureAwait(false);
			await SyncCompanionsAsync(documentId, text, cancellationToken).ConfigureAwait(false);
		}

		async Task SyncCompanionsAsync(DocumentId documentId, string text, CancellationToken cancellationToken)
		{
			foreach (var (companion, _) in Companions(documentId.FileName))
				await AskCompanionAsync(companion, async c => { await c.UpsertOwnDocumentAsync(documentId, text, cancellationToken).ConfigureAwait(false); return true; }).ConfigureAwait(false);
		}

		// RequestDocumentAsync holds the document gate: the companions get the text after it, without being waited for.
		void SyncCompanionsInBackground(DocumentId documentId, string text)
			=> _ = Task.Run(() => SyncCompanionsAsync(documentId, text, CancellationToken.None));

		public async Task CloseDocumentAsync(string fileName)
		{
			if (string.IsNullOrEmpty(fileName))
				return;
			await CloseOwnDocumentAsync(fileName).ConfigureAwait(false);
			lock (_companionGate)
				_companionActionsByUri.Remove(ToUri(fileName));
			foreach (var (companion, _) in Companions(fileName))
				await AskCompanionAsync(companion, async c => { await c.CloseOwnDocumentAsync(fileName).ConfigureAwait(false); return true; }).ConfigureAwait(false);
		}

		public async Task<IReadOnlyList<LanguageDiagnostic>> GetDiagnosticsAsync(DocumentId documentId, CancellationToken cancellationToken)
		{
			var own = await GetOwnDiagnosticsAsync(documentId, cancellationToken).ConfigureAwait(false);
			var companions = Companions(documentId.FileName).Where(c => (c.Features & LspCompanionFeatures.Diagnostics) != 0).ToArray();
			if (companions.Length == 0)
				return own;
			var all = new List<LanguageDiagnostic>(own);
			foreach (var (companion, _) in companions)
				all.AddRange(await AskCompanionAsync(companion, c => c.GetOwnDiagnosticsAsync(documentId, cancellationToken)).ConfigureAwait(false) ?? Array.Empty<LanguageDiagnostic>());
			return all;
		}

		public async Task<IReadOnlyList<TextEdit>> FormatAsync(DocumentId documentId, TextSpan? span, CancellationToken cancellationToken)
		{
			var formatter = Companions(documentId.FileName).FirstOrDefault(c => (c.Features & LspCompanionFeatures.Formatting) != 0).Service;
			if (formatter == null)
				return await FormatOwnAsync(documentId, span, cancellationToken).ConfigureAwait(false);
			return await AskCompanionAsync(formatter, c => c.FormatOwnAsync(documentId, span, cancellationToken)).ConfigureAwait(false) ?? Array.Empty<TextEdit>();
		}

		public async Task<IReadOnlyList<CodeActionInfo>> GetCodeActionsAsync(DocumentId documentId, TextSpan span, CancellationToken cancellationToken)
		{
			var own = await GetOwnCodeActionsAsync(documentId, span, cancellationToken).ConfigureAwait(false);
			var companions = Companions(documentId.FileName).Where(c => (c.Features & LspCompanionFeatures.CodeActions) != 0).ToArray();
			var uri = ToUri(documentId.FileName);
			var offered = new Dictionary<string, (LspLanguageService, string)>(StringComparer.Ordinal);
			var all = new List<CodeActionInfo>(own);
			foreach (var (companion, _) in companions) {
				var actions = await AskCompanionAsync(companion, c => c.GetOwnCodeActionsAsync(documentId, span, cancellationToken)).ConfigureAwait(false);
				foreach (var action in actions ?? Array.Empty<CodeActionInfo>()) {
					string id = CompanionActionPrefix + offered.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
					offered[id] = (companion, action.Id);
					all.Add(new CodeActionInfo(id, action.Title, action.IsPreferred));
				}
			}
			lock (_companionGate)
				_companionActionsByUri[uri] = offered;
			return all;
		}

		public async Task<IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>> ApplyCodeActionAsync(
			DocumentId documentId, string actionId, CancellationToken cancellationToken)
		{
			if (actionId == null || !actionId.StartsWith(CompanionActionPrefix, StringComparison.Ordinal))
				return await ApplyOwnCodeActionAsync(documentId, actionId!, cancellationToken).ConfigureAwait(false);
			(LspLanguageService Service, string Id) target;
			lock (_companionGate) {
				if (!_companionActionsByUri.TryGetValue(ToUri(documentId.FileName), out var offered) || !offered.TryGetValue(actionId, out target))
					return new Dictionary<string, IReadOnlyList<TextEdit>>();
			}
			return await AskCompanionAsync(target.Service, c => c.ApplyOwnCodeActionAsync(documentId, target.Id, cancellationToken)).ConfigureAwait(false)
				?? new Dictionary<string, IReadOnlyList<TextEdit>>();
		}
	}
}
