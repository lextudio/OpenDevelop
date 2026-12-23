using System;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Designer.Remote
{
	/// <summary>
	/// Keeps one host connection alive for all documents of a designer backend. The idle
	/// grace period avoids process and Dock churn when documents are closed and reopened.
	/// </summary>
	public sealed class SharedDesignerHostBroker<TConnection> where TConnection : class, IDisposable
	{
		// Held for a few assignments only, never while a connection starts or ends: Release and Invalidate are called on
		// the UI thread and from the end of a host.
		readonly object gate = new object();
		readonly Func<TConnection, bool> isAlive;
		readonly Func<CancellationToken, Task<TConnection>> start;
		readonly TimeSpan idleDelay;
		TConnection? shared;
		// Set while a caller starts the connection; completes, without a result, when that has ended either way.
		TaskCompletionSource? starting;
		CancellationTokenSource? idleShutdown;
		int leases;
		long generation;

		public int ActiveLeaseCount {
			get { lock (gate) return leases; }
		}

		public long Generation {
			get { lock (gate) return generation; }
		}

		public SharedDesignerHostBroker(Func<TConnection, bool> isAlive,
			Func<CancellationToken, Task<TConnection>> start, TimeSpan? idleDelay = null)
		{
			this.isAlive = isAlive ?? throw new ArgumentNullException(nameof(isAlive));
			this.start = start ?? throw new ArgumentNullException(nameof(start));
			this.idleDelay = idleDelay ?? TimeSpan.FromSeconds(10);
		}

		public async Task<TConnection> AcquireAsync(CancellationToken cancellationToken = default)
		{
			while (true) {
				cancellationToken.ThrowIfCancellationRequested();
				TaskCompletionSource? own = null;
				Task othersStart = Task.CompletedTask;
				TConnection? ended = null;
				lock (gate) {
					if (starting != null) {
						othersStart = starting.Task;
					} else {
						CancelIdleShutdown();
						if (shared != null && isAlive(shared)) {
							leases++;
							return shared;
						}
						ended = shared;
						shared = null;
						leases = 0;
						starting = own = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
					}
				}
				if (own == null) {
					// Then look again: that start may have failed or been cancelled, and the next caller tries for itself.
					await othersStart.WaitAsync(cancellationToken).ConfigureAwait(false);
					continue;
				}
				TConnection? started = null;
				try {
					if (ended != null)
						await EndAsync(ended).ConfigureAwait(false);
					started = await start(cancellationToken).ConfigureAwait(false);
					return started;
				} finally {
					lock (gate) {
						starting = null;
						if (started != null) {
							shared = started;
							generation++;
							leases = 1;
						}
					}
					own.SetResult();
				}
			}
		}

		public void Release(TConnection connection)
		{
			lock (gate) {
				if (!ReferenceEquals(shared, connection) || leases == 0) return;
				leases--;
				if (leases != 0) return;
				CancelIdleShutdown();
				idleShutdown = new CancellationTokenSource();
				_ = EndWhenIdleAsync(connection, idleShutdown.Token);
			}
		}

		/// <summary>Gives up the shared connection and ends it. Returns when it has ended; <see cref="InvalidateAsync"/> does
		/// not keep the caller's thread for that.</summary>
		public void Invalidate(TConnection connection)
		{
			if (Forget(connection))
				connection.Dispose();
		}

		/// <summary>Gives up the shared connection at once; the task completes when it has ended.</summary>
		public Task InvalidateAsync(TConnection connection)
			=> Forget(connection) ? EndAsync(connection) : Task.CompletedTask;

		bool Forget(TConnection connection)
		{
			lock (gate) {
				if (!ReferenceEquals(shared, connection)) return false;
				CancelIdleShutdown();
				shared = null;
				leases = 0;
				return true;
			}
		}

		void CancelIdleShutdown()
		{
			idleShutdown?.Cancel();
			idleShutdown?.Dispose();
			idleShutdown = null;
		}

		async Task EndWhenIdleAsync(TConnection connection, CancellationToken cancellationToken)
		{
			try { await Task.Delay(idleDelay, cancellationToken).ConfigureAwait(false); }
			catch (OperationCanceledException) { return; }
			lock (gate) {
				// Leased again, and perhaps released again, while the delay was ending.
				if (cancellationToken.IsCancellationRequested || leases != 0 || !ReferenceEquals(shared, connection)) return;
				CancelIdleShutdown();
				shared = null;
			}
			await EndAsync(connection).ConfigureAwait(false);
		}

		static async Task EndAsync(TConnection connection)
		{
			if (connection is IAsyncDisposable asynchronous)
				await asynchronous.DisposeAsync().ConfigureAwait(false);
			else
				connection.Dispose();
		}
	}
}
