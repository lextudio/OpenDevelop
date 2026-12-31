using System;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using ProtocolHotReloadDeltaStatus = ICSharpCode.SharpDevelop.LanguageServices.Protocol.HotReloadDeltaStatus;

namespace ICSharpCode.SharpDevelop.Project.HotReload
{
	/// <summary>
	/// A live session with an in-process Hot Reload agent that speaks the newline-delimited JSON
	/// pipe protocol the WPF agent introduced and the WinUI agent shares. Framework adapters live in
	/// their own addins and only configure the launch; this is the part they have in common.
	/// Readiness is proved by the agent answering on its pipe, never by the application process
	/// merely existing.
	/// </summary>
	public sealed class AgentPipeHotReloadSession : IHotReloadSession, IHotReloadDeltaApplier
	{
		readonly AgentPipeClient client;
		IRoslynLanguageProtocol codeDeltaProtocol;
		bool previousDeltaApplied;
		readonly SemaphoreSlim codeDeltaGate = new SemaphoreSlim(1, 1);
		HotReloadProjectId codeDeltaProject;
		IHotReloadDeltaApplier debuggerDeltaApplier;
		readonly CancellationTokenSource disposal = new CancellationTokenSource();
		HotReloadSessionState state = HotReloadSessionState.Starting;

		public AgentPipeHotReloadSession(IApplicationHotReloadAdapter adapter, HotReloadCapabilities capabilities,
			string pipeName, string logFile, IRoslynLanguageProtocol codeDeltaProtocol = null,
			HotReloadProjectId codeDeltaProject = null)
		{
			Framework = adapter.Framework;
			Capabilities = capabilities;
			PipeName = pipeName;
			LogFile = logFile;
			client = new AgentPipeClient(pipeName);
			this.codeDeltaProtocol = codeDeltaProtocol;
			this.codeDeltaProject = codeDeltaProject;
		}

		public string Framework { get; }

		public HotReloadCapabilities Capabilities { get; }

		public string PipeName { get; }

		public string LogFile { get; }

		/// <summary>Supplied by the shared launch service once it has frozen the matching baseline.</summary>
		public void ConfigureCodeDelta(IRoslynLanguageProtocol protocol, HotReloadProjectId project, IHotReloadDeltaApplier debuggerDeltaApplier = null)
		{
			codeDeltaProtocol = protocol;
			codeDeltaProject = project;
			this.debuggerDeltaApplier = debuggerDeltaApplier;
		}

		public int? ProcessId { get; internal set; }

		/// <summary>
		/// A request of the Live Visual Tree and the Live Property Explorer to the agent (action: tree, poll, properties, setProperty,
		/// highlight, pickStart or badge), which answers with JSON. A program the debugger has paused does not answer, so ask only while it runs.
		/// </summary>
		/// <exception cref="InvalidOperationException">The agent could not do it; the message is its answer.</exception>
		public async Task<string> SendLiveTreeAsync(string action, string elementId, string property, string value, TimeSpan timeout,
			CancellationToken token)
		{
			var response = await client.SendAsync(new AgentPipeClient.AgentRequest {
				Kind = "liveTree", Action = action, Query = elementId, Property = property, Value = value,
			}, timeout, token).ConfigureAwait(false);
			if (!response.IsOk)
				throw new InvalidOperationException(response.Result);
			return response.Value;
		}

		/// <summary>A value the agent knows by a name; null for a name it does not know, so an older agent can be asked for a newer one.</summary>
		public Task<string> QueryAsync(string query, TimeSpan timeout, CancellationToken token) => client.QueryAsync(query, timeout, token);

		/// <summary>Why the last readiness or apply attempt failed, for the status surface and tests.</summary>
		public string LastError { get; private set; }

		public HotReloadSessionState State {
			get => state;
			private set {
				if (state == value)
					return;
				state = value;
				StateChanged?.Invoke(this, value);
			}
		}

		public event EventHandler<HotReloadSessionState> StateChanged;

		public System.Collections.Generic.IReadOnlyDictionary<string, string> GetDiagnostics()
			=> new System.Collections.Generic.Dictionary<string, string> {
				["endpoint"] = PipeName,
				["agentLog"] = LogFile,
				["state"] = State.ToString(),
				["lastError"] = LastError ?? "",
			};

		public async Task<bool> WaitForReadyAsync(TimeSpan timeout, CancellationToken token)
		{
			if (State == HotReloadSessionState.Ready)
				return true;

			State = HotReloadSessionState.Connecting;
			using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, disposal.Token);
			try {
				// "agent.ready" is answered on the UI thread of the target application, so a reply
				// also proves the application is up and pumping, not merely that a socket exists.
				// "0" means "up, but not able to take a change yet" (no window, say) and is polled;
				// only an error answer - an agent that knows it will never be ready - fails fast.
				var deadline = DateTime.UtcNow + timeout;
				while (true) {
					var remaining = deadline - DateTime.UtcNow;
					if (remaining <= TimeSpan.Zero)
						throw new TimeoutException($"The {Framework} Hot Reload agent did not report ready within {timeout}.");
					var response = await client.SendAsync(new AgentPipeClient.AgentRequest { Kind = "query", Query = "agent.ready" },
						remaining, linked.Token).ConfigureAwait(false);
					if (response.Value == "1") {
						State = HotReloadSessionState.Ready;
						return true;
					}
					if (!response.IsOk) {
						LastError = response.Result;
						LoggingService.Warn($"{Framework} Hot Reload: agent will not become ready: {response.Result}");
						State = HotReloadSessionState.Failed;
						return false;
					}
					await Task.Delay(200, linked.Token).ConfigureAwait(false);
				}
			} catch (OperationCanceledException) {
				State = HotReloadSessionState.Disconnected;
				return false;
			} catch (Exception ex) {
				LastError = ex.Message;
				LoggingService.Warn($"{Framework} Hot Reload: agent did not become ready: {ex.Message}");
				State = HotReloadSessionState.Failed;
				return false;
			}
		}

		public async Task<HotReloadApplyResult> ApplyAsync(HotReloadDocumentChange change, CancellationToken token)
		{
			if (change == null)
				throw new ArgumentNullException(nameof(change));
			if (State == HotReloadSessionState.Disconnected || State == HotReloadSessionState.Stopped)
				return new HotReloadApplyResult(HotReloadOutcome.Disconnected, "The Hot Reload session has ended.");

			// A text push cannot carry these, and the agent would otherwise guess: say so up front.
			if (change.Kind == HotReloadChangeKind.RestartRequired) {
				State = HotReloadSessionState.RestartRequired;
				return new HotReloadApplyResult(HotReloadOutcome.RestartRequired,
					"This edit changes x:Class or removes an x:Name; restart the application.");
			}
			if (change.Kind == HotReloadChangeKind.CodeDelta) {
				if (!Capabilities.Supports(HotReloadChangeKind.CodeDelta))
					return new HotReloadApplyResult(HotReloadOutcome.BuildRequired,
						"This edit adds an x:Name or changes a C# expression; rebuild the application to apply it.");
				return await ApplyCodeDeltaAsync(change, token).ConfigureAwait(false);
			}

			using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, disposal.Token);
			if (State != HotReloadSessionState.Ready
				&& !await WaitForReadyAsync(TimeSpan.FromSeconds(30), linked.Token).ConfigureAwait(false)) {
				return new HotReloadApplyResult(HotReloadOutcome.Failed, $"The {Framework} Hot Reload agent is not ready.");
			}

			State = HotReloadSessionState.Applying;
			try {
				var response = await client.SendAsync(new AgentPipeClient.AgentRequest {
					Kind = "apply",
					FilePath = change.FilePath,
					XamlText = change.CurrentText,
					PreviousXamlText = change.PreviousAcceptedText,
					ChangeKind = change.Kind.ToString(),
				}, TimeSpan.FromSeconds(30), linked.Token).ConfigureAwait(false);

				// The agent's own wording decides the outcome; a delivered request is not success.
				if (!response.IsOk) {
					var message = response.Result ?? "The agent rejected the change.";
					var outcome = message.IndexOf("restart", StringComparison.OrdinalIgnoreCase) >= 0
						? HotReloadOutcome.RestartRequired
						: HotReloadOutcome.Failed;
					State = outcome == HotReloadOutcome.RestartRequired
						? HotReloadSessionState.RestartRequired
						: HotReloadSessionState.Failed;
					return new HotReloadApplyResult(outcome, message, message);
				}

				State = HotReloadSessionState.Applied;
				State = HotReloadSessionState.Ready;
				return new HotReloadApplyResult(HotReloadOutcome.Applied, response.Result, response.Result);
			} catch (OperationCanceledException) {
				State = HotReloadSessionState.Disconnected;
				return new HotReloadApplyResult(HotReloadOutcome.Disconnected, "The Hot Reload session has ended.");
			} catch (TimeoutException ex) {
				// The endpoint stopped answering. Closing an application that was started WITHOUT a
				// debugger raises no IDE event, so this is the only signal that the session is over;
				// reporting Failed instead would leave Apply enabled against a dead process.
				LastError = ex.Message;
				State = HotReloadSessionState.Disconnected;
				return new HotReloadApplyResult(HotReloadOutcome.Disconnected,
					"The application is no longer reachable; its Hot Reload session has ended.", ex.Message);
			} catch (Exception ex) {
				LastError = ex.Message;
				State = HotReloadSessionState.Failed;
				return new HotReloadApplyResult(HotReloadOutcome.Failed, ex.Message, ex.ToString());
			}
		}

		async Task<HotReloadApplyResult> ApplyCodeDeltaAsync(HotReloadDocumentChange change, CancellationToken token)
		{
			if (codeDeltaProtocol is null || codeDeltaProject is null)
				return new HotReloadApplyResult(HotReloadOutcome.BuildRequired,
					"No Roslyn EnC producer is available for this launch.");
			using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, disposal.Token);
			if (debuggerDeltaApplier is null && State != HotReloadSessionState.Ready
				&& !await WaitForReadyAsync(TimeSpan.FromSeconds(30), linked.Token).ConfigureAwait(false))
				return new HotReloadApplyResult(HotReloadOutcome.Failed, $"The {Framework} Hot Reload agent is not ready.");
			// One code delta at a time, from producing it to recording whether it applied: deltas form a
			// chain, and a second Apply that asked for its delta while the first was still being applied
			// would report the first as not applied and be computed against the wrong generation.
			await codeDeltaGate.WaitAsync(linked.Token).ConfigureAwait(false);
			State = HotReloadSessionState.Applying;
			try {
				var delta = await codeDeltaProtocol.RoslynHotReloadProduceDeltaAsync(
					new HotReloadDeltaRequest(codeDeltaProject, AdditionalTextsFor(change), previousDeltaApplied), linked.Token).ConfigureAwait(false);
				previousDeltaApplied = false;
				if (delta.Status == ProtocolHotReloadDeltaStatus.RudeEdit) {
					State = HotReloadSessionState.RestartRequired;
					return new HotReloadApplyResult(HotReloadOutcome.RestartRequired, delta.Diagnostic);
				}
				if (delta.Status == ProtocolHotReloadDeltaStatus.CompilationError) {
					State = HotReloadSessionState.Ready;
					return new HotReloadApplyResult(HotReloadOutcome.BuildRequired, delta.Diagnostic);
				}
				if (delta.Status != ProtocolHotReloadDeltaStatus.Applied || delta.Delta is null) {
					State = HotReloadSessionState.Ready;
					return new HotReloadApplyResult(HotReloadOutcome.Failed, delta.Diagnostic ?? "Could not produce a code delta.");
				}
				var applied = await ApplyAsync(delta.Delta, linked.Token).ConfigureAwait(false);
				// The next request tells the host whether to build on this generation.
				previousDeltaApplied = applied.Outcome == HotReloadOutcome.Applied;
				return applied;
			} catch (Exception ex) {
				LastError = ex.Message;
				State = HotReloadSessionState.Failed;
				return new HotReloadApplyResult(HotReloadOutcome.Failed, ex.Message, ex.ToString());
			} finally {
				codeDeltaGate.Release();
			}
		}

		/// <summary>
		/// A XAML edit reaches the delta through the XAML source generator, which reads the file as an
		/// AdditionalFiles item; the host's C# document sync never sees that buffer, so send it along.
		/// A C# edit is already in the host workspace.
		/// </summary>
		static HotReloadAdditionalText[]? AdditionalTextsFor(HotReloadDocumentChange change) =>
			change.FilePath.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
				? new[] { new HotReloadAdditionalText(change.FilePath, change.CurrentText) }
				: null;

		public async Task<HotReloadApplyResult> ApplyAsync(HotReloadModuleDelta delta, CancellationToken token)
		{
			if (delta is null)
				throw new ArgumentNullException(nameof(delta));
			try {
				if (debuggerDeltaApplier is not null) {
					var result = await debuggerDeltaApplier.ApplyAsync(delta, token).ConfigureAwait(false);
					if (result.IsSuccess)
						result = await RunUpdateHandlersAsync(delta, result, token).ConfigureAwait(false);
					State = result.Outcome == HotReloadOutcome.RestartRequired ? HotReloadSessionState.RestartRequired
						: result.IsSuccess || result.Outcome is HotReloadOutcome.BuildRequired or HotReloadOutcome.Unsupported
							? HotReloadSessionState.Ready : HotReloadSessionState.Failed;
					return result;
				}
				var response = await client.SendAsync(new AgentPipeClient.AgentRequest {
					Kind = "applyDelta", Mvid = delta.Mvid.ToString("D"), Metadata = delta.Metadata,
					Il = delta.IL, Pdb = delta.Pdb, UpdatedTypeTokens = delta.UpdatedTypeTokens,
				}, TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
				if (!response.IsOk) {
					var message = response.Result ?? "The agent rejected the code delta.";
					var outcome = message.IndexOf("restart", StringComparison.OrdinalIgnoreCase) >= 0
						? HotReloadOutcome.RestartRequired : HotReloadOutcome.Failed;
					State = outcome == HotReloadOutcome.RestartRequired ? HotReloadSessionState.RestartRequired : HotReloadSessionState.Failed;
					return new HotReloadApplyResult(outcome, message);
				}
				State = HotReloadSessionState.Applied;
				State = HotReloadSessionState.Ready;
				return new HotReloadApplyResult(HotReloadOutcome.Applied, response.Result);
			} catch (Exception ex) {
				LastError = ex.Message;
				State = HotReloadSessionState.Failed;
				return new HotReloadApplyResult(HotReloadOutcome.Failed, ex.Message, ex.ToString());
			}
		}

		/// <summary>
		/// A debugger-applied delta runs no <c>MetadataUpdateHandler</c> (the runtime only does that for
		/// <c>MetadataUpdater.ApplyUpdate</c>), so the generated XAML handler would never rebuild the
		/// view. The agent runs them in the app. A paused debuggee cannot answer: the code is updated
		/// either way, so that is reported, not failed.
		/// </summary>
		async Task<HotReloadApplyResult> RunUpdateHandlersAsync(HotReloadModuleDelta delta, HotReloadApplyResult applied, CancellationToken token)
		{
			try {
				var response = await client.SendAsync(new AgentPipeClient.AgentRequest {
					Kind = "runUpdateHandlers", Mvid = delta.Mvid.ToString("D"), UpdatedTypeTokens = delta.UpdatedTypeTokens,
				}, TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
				return response.IsOk ? applied
					: new HotReloadApplyResult(HotReloadOutcome.Applied, applied.Message + " The view was not refreshed: " + response.Result);
			} catch (Exception ex) when (ex is TimeoutException || ex is System.IO.IOException || ex is OperationCanceledException && !token.IsCancellationRequested) {
				return new HotReloadApplyResult(HotReloadOutcome.Applied,
					applied.Message + " The view refreshes once the application runs again (" + ex.Message + ").");
			}
		}

		public ValueTask DisposeAsync()
		{
			// The agent lives and dies with the application; there is nothing to tear down
			// remotely, so ending the session only stops this side talking to it.
			disposal.Cancel();
			State = HotReloadSessionState.Stopped;
			disposal.Dispose();
			return default;
		}
	}
}
