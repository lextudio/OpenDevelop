using System;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>Owns one asynchronous browser session and cancels superseded starts.</summary>
internal sealed class BrowserDebugLifecycle
{
	readonly object gate = new();
	CancellationTokenSource pending;
	IAsyncDisposable current;

	public async Task StartAsync(Func<CancellationToken, Task<IAsyncDisposable>> start)
	{
		CancellationTokenSource cancellation;
		IAsyncDisposable previous;
		lock (gate) {
			pending?.Cancel();
			pending = cancellation = new CancellationTokenSource();
			previous = current;
			current = null;
		}
		try {
			if (previous != null) await previous.DisposeAsync().ConfigureAwait(false);
			cancellation.Token.ThrowIfCancellationRequested();
			var session = await start(cancellation.Token).ConfigureAwait(false);
			bool accepted;
			lock (gate) {
				accepted = ReferenceEquals(pending, cancellation) && !cancellation.IsCancellationRequested;
				if (accepted) current = session;
			}
			if (!accepted) await session.DisposeAsync().ConfigureAwait(false);
		} finally {
			lock (gate) if (ReferenceEquals(pending, cancellation)) pending = null;
			cancellation.Dispose();
		}
	}

	public async Task StopAsync()
	{
		IAsyncDisposable session;
		lock (gate) {
			pending?.Cancel();
			session = current;
			current = null;
		}
		if (session != null) await session.DisposeAsync().ConfigureAwait(false);
	}
}
