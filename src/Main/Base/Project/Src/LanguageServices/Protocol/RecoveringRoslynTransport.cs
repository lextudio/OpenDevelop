#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;

namespace ICSharpCode.SharpDevelop.LanguageServices.Protocol
{
	/// <summary>Host operations needed by recovery; separate so ordering can be tested without a process.</summary>
	public interface IRecoveringRoslynHost : IDisposable
	{
		bool IsAlive { get; }
		Task EnsureStartedAsync(CancellationToken cancellationToken);
		Task<T> InvokeAsync<T>(string method, object arguments, CancellationToken cancellationToken);
	}

    /// <summary>Parent-owned state replayed before queries enter a replacement child.</summary>
    public sealed class RecoveringRoslynTransport : IRoslynProtocolTransport, IDisposable
    {
		readonly Func<IRecoveringRoslynHost> createHost;
        readonly SemaphoreSlim gate = new(1, 1);
        readonly Dictionary<(string, string?), RemoteRoslynLanguageProtocol.ProjectUpdate> projects = new();
        readonly Dictionary<string, RemoteRoslynLanguageProtocol.DocumentUpdate> documents = new();
		IRecoveringRoslynHost? host;
		/// <summary>The start of <see cref="host"/> and the replay into it. It belongs to the host, not to the request
		/// that caused it, and a host whose start failed has been disposed by it.</summary>
		Task starting = Task.CompletedTask;
		/// <summary>The updates that <see cref="starting"/> has sent. Complete when it is; null once the request that waited for it knows.</summary>
		HashSet<object>? replayed;
		CancellationTokenSource? hostLifetime;
        bool disposed;

		public RecoveringRoslynTransport(Func<IRecoveringRoslynHost> createHost) =>
			this.createHost = createHost ?? throw new ArgumentNullException(nameof(createHost));

        public async Task<T> InvokeAsync<T>(string method, object arguments, CancellationToken cancellationToken)
        {
			var isStateMutation = arguments is RemoteRoslynLanguageProtocol.ProjectUpdate
				|| arguments is RemoteRoslynLanguageProtocol.ProjectsUpdate
				|| arguments is RemoteRoslynLanguageProtocol.DocumentUpdate
				|| arguments is RemoteRoslynLanguageProtocol.FilesUpdate
				|| method == RoslynProtocolMethods.SolutionClosed;
			IRecoveringRoslynHost activeHost;
			var updates = new List<object>();
			await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
			try {
				ObjectDisposedException.ThrowIf(disposed, this);
                // Updates are parent intent, even if the child dies before acknowledging them.
                // A later replay therefore restores the latest buffer instead of the last reply.
                // The lock is for a replay that is still running, see StartAndReplayAsync.
                lock (projects) {
                    if (arguments is RemoteRoslynLanguageProtocol.ProjectUpdate project)
                        updates.Add(projects[(project.snapshot.ProjectFileName, project.snapshot.TargetFramework)] = project);
                    // A batch is replayed as single loads, like the loads it stands for.
                    if (arguments is RemoteRoslynLanguageProtocol.ProjectsUpdate batch)
                        foreach (var snapshot in batch.snapshots)
                            updates.Add(projects[(snapshot.ProjectFileName, snapshot.TargetFramework)] = new RemoteRoslynLanguageProtocol.ProjectUpdate(snapshot));
                    if (arguments is RemoteRoslynLanguageProtocol.DocumentUpdate document)
                        updates.Add(documents[document.document.Uri] = document);
                    // No editor has these: another host reads them from disk with their project.
                    if (arguments is RemoteRoslynLanguageProtocol.FilesUpdate files)
                        foreach (var file in files.fileNames)
                            documents.Remove(new TextDocumentIdentifier(file).Uri);
                }
                if (method == RoslynProtocolMethods.SolutionClosed)
                {
                    // Closing a solution ends this child lifetime, including loose buffers.
					EndHost();
					ForgetState();
					return default!;
				}
				activeHost = await EnsureHostAndReplayAsync(cancellationToken).ConfigureAwait(false);
				var alreadySent = replayed;
				replayed = null;
				// The update that starts a host is part of its replay. Sent again, the host would load the project twice.
				if (updates.Count > 0 && alreadySent != null && updates.TrueForAll(alreadySent.Contains))
					return default!;
				// Mutations remain serialized through their acknowledgement. Queries only need the
				// short critical section above: after replay they may share StreamJsonRpc's normal
				// concurrent request path instead of one slow reference search blocking completion.
				if (isStateMutation)
					return await InvokeAndHandleFailureAsync<T>(activeHost, method, arguments, cancellationToken, stateGateAlreadyHeld: true).ConfigureAwait(false);
			}
			finally { gate.Release(); }

			return await InvokeAndHandleFailureAsync<T>(activeHost, method, arguments, cancellationToken, stateGateAlreadyHeld: false).ConfigureAwait(false);
		}

		async Task<IRecoveringRoslynHost> EnsureHostAndReplayAsync(CancellationToken cancellationToken)
		{
			if (host == null || starting.IsCompleted && !(starting.IsCompletedSuccessfully && host.IsAlive)) {
				EndHost();
				host = createHost();
				hostLifetime = new CancellationTokenSource();
				starting = StartAndReplayAsync(host, replayed = new HashSet<object>(ReferenceEqualityComparer.Instance), hostLifetime.Token);
				// Every request may have been given up when the start fails; the next one starts another host.
				_ = starting.ContinueWith(static start => _ = start.Exception, CancellationToken.None,
					TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
			}
			// Only the waiting is cancelled. Typing cancels requests all the time; when that ended the host,
			// a machine that needs longer to start it than the pause between two keys never got one.
			await starting.WaitAsync(cancellationToken).ConfigureAwait(false);
			return host;
		}

		async Task StartAndReplayAsync(IRecoveringRoslynHost newHost, HashSet<object> sent, CancellationToken lifetime)
		{
			try {
				await newHost.EnsureStartedAsync(lifetime).ConfigureAwait(false);
				// Looked up one by one: an update that arrives meanwhile is replayed too, even if its request is cancelled.
				while (NextToReplay(sent) is { } update)
					await newHost.InvokeAsync<object?>(update is RemoteRoslynLanguageProtocol.ProjectUpdate ? RoslynProtocolMethods.ProjectLoad : RoslynProtocolMethods.DidChange,
						update, lifetime).ConfigureAwait(false);
			} catch {
				if (!lifetime.IsCancellationRequested) // otherwise EndHost disposes it
					newHost.Dispose();
				throw;
			}
		}

		object? NextToReplay(HashSet<object> sent)
		{
			lock (projects) {
				foreach (var project in projects.Values)
					if (sent.Add(project))
						return project;
				foreach (var document in documents.Values)
					if (sent.Add(document))
						return document;
				return null;
			}
		}

		void EndHost()
		{
			hostLifetime?.Cancel();
			host?.Dispose();
			host = null;
			hostLifetime = null;
		}

		void ForgetState()
		{
			lock (projects) {
				projects.Clear();
				documents.Clear();
			}
		}

		async Task<T> InvokeAndHandleFailureAsync<T>(IRecoveringRoslynHost activeHost, string method, object arguments, CancellationToken cancellationToken, bool stateGateAlreadyHeld)
		{
			try { return await activeHost.InvokeAsync<T>(method, arguments, cancellationToken).ConfigureAwait(false); }
				catch (RemoteInvocationException)
                {
                    // A reply containing a language-service error proves that RPC is working.
                    // Stale selections and invalid requests are not process failures: restarting
                    // here would discard a healthy workspace and turn retries into cold starts.
                    throw;
                }
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && activeHost.IsAlive)
                {
                    // Caret movement cancels queries routinely. Keep a live transport and its
                    // workspace; cancellation is not evidence of a crashed child.
                    throw;
                }
				catch {
                    // Do not replay a request with an uncertain outcome automatically. Next
                    // request reconstructs state, including partially applied/cancelled updates.
					if (!stateGateAlreadyHeld)
						await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
					try {
						if (ReferenceEquals(host, activeHost))
							EndHost();
					} finally {
						if (!stateGateAlreadyHeld) gate.Release();
					}
					throw;
				}
		}

        public void Dispose()
        {
            gate.Wait();
            try
            {
                if (disposed) return;
                disposed = true;
                EndHost();
                ForgetState();
            }
            finally { gate.Release(); }
        }
    }
}
