using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility.Hosting;

namespace OpenDevelop.Extensibility.Documents
{
	/// <summary>The kinds of document event a listener receives.</summary>
	public enum DocumentEventKind
	{
		Opened,
		Closed,
		Saved,
	}

	/// <summary>A document event: what happened to which file (full path).</summary>
	public sealed record DocumentEventArgs(DocumentEventKind Kind, string FilePath);

	/// <summary>
	/// Receives document events, after VisualStudio.Extensibility's IDocumentEventsListener. Implement the members you
	/// need; the others do nothing. Calls arrive on a background thread, one at a time per subscription, in the order
	/// the IDE raised the events.
	/// </summary>
	public interface IDocumentEventsListener
	{
		Task OpenedAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task ClosedAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task SavedAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	/// <summary>
	/// One subscription: queues the host's events and delivers them to the listener in order on the thread pool.
	/// An exception from the listener is reported to the host and does not stop later events.
	/// </summary>
	internal sealed class DocumentEventsSubscription : IDisposable
	{
		readonly IExtensibilityHost host;
		readonly IDocumentEventsListener listener;
		readonly Regex? filter;
		readonly CancellationTokenSource disposed = new();
		readonly object gate = new();
		Task last = Task.CompletedTask;
		IDisposable? hostSubscription;

		internal DocumentEventsSubscription(IExtensibilityHost host, IDocumentEventsListener listener, string? filterRegex)
		{
			this.host = host;
			this.listener = listener;
			filter = filterRegex == null ? null : new Regex(filterRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		}

		internal void Attach(IDisposable subscription)
		{
			bool alreadyDisposed;
			lock (gate) {
				alreadyDisposed = disposed.IsCancellationRequested;
				if (!alreadyDisposed)
					hostSubscription = subscription;
			}
			if (alreadyDisposed)
				subscription.Dispose();
		}

		/// <summary>Called by the host, on any thread, for every event; returns at once.</summary>
		internal void Post(DocumentEventKind kind, string filePath)
		{
			if (filePath == null || (filter != null && !filter.IsMatch(filePath)))
				return;
			var e = new DocumentEventArgs(kind, filePath);
			lock (gate) {
				if (disposed.IsCancellationRequested)
					return;
				last = last.ContinueWith(_ => DeliverAsync(e), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
			}
		}

		async Task DeliverAsync(DocumentEventArgs e)
		{
			CancellationToken token = disposed.Token;
			if (token.IsCancellationRequested)
				return;
			try {
				switch (e.Kind) {
					case DocumentEventKind.Opened:
						await listener.OpenedAsync(e, token).ConfigureAwait(false);
						break;
					case DocumentEventKind.Closed:
						await listener.ClosedAsync(e, token).ConfigureAwait(false);
						break;
					case DocumentEventKind.Saved:
						await listener.SavedAsync(e, token).ConfigureAwait(false);
						break;
				}
			} catch (OperationCanceledException) when (token.IsCancellationRequested) {
			} catch (Exception ex) {
				host.ReportError(ex);
			}
		}

		public void Dispose()
		{
			IDisposable? subscription;
			lock (gate) {
				if (disposed.IsCancellationRequested)
					return;
				disposed.Cancel();
				subscription = hostSubscription;
				hostSubscription = null;
			}
			subscription?.Dispose();
		}
	}
}
