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
		/// <summary>Right before the document is written to disk.</summary>
		Saving,
		/// <summary>The open document's file was renamed; see <see cref="RenamedDocumentEventArgs"/>.</summary>
		Renamed,
		/// <summary>The document became the one shown in front.</summary>
		Shown,
		/// <summary>Another document (or none) is shown in front of it now.</summary>
		Hidden,
	}

	/// <summary>A document event: what happened to which file (full path).</summary>
	public record DocumentEventArgs(DocumentEventKind Kind, string FilePath);

	/// <summary>A rename, as VisualStudio.Extensibility's RenamedDocumentEventArgs: the new path and the old one.</summary>
	public sealed record RenamedDocumentEventArgs(string FilePath, string OldFilePath) : DocumentEventArgs(DocumentEventKind.Renamed, FilePath);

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
		Task SavingAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task RenamedAsync(RenamedDocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task ShownAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		Task HiddenAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	/// <summary>A document subscription: <see cref="OrderedEventSubscription{TArgs}"/> with the path filter.</summary>
	internal sealed class DocumentEventsSubscription : OrderedEventSubscription<DocumentEventArgs>
	{
		readonly IDocumentEventsListener listener;
		readonly Regex? filter;

		internal DocumentEventsSubscription(IExtensibilityHost host, IDocumentEventsListener listener, string? filterRegex)
			: base(host)
		{
			this.listener = listener;
			filter = filterRegex == null ? null : new Regex(filterRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		}

		/// <summary>Called by the host, on any thread, for every event; returns at once.</summary>
		internal void Post(DocumentEventKind kind, string filePath, string? oldFilePath)
		{
			// A rename passes the filter when either name matches it (a file renamed into or out of the filter).
			if (filePath == null || (filter != null && !filter.IsMatch(filePath) && (oldFilePath == null || !filter.IsMatch(oldFilePath))))
				return;
			Enqueue(kind == DocumentEventKind.Renamed && oldFilePath != null
				? new RenamedDocumentEventArgs(filePath, oldFilePath)
				: new DocumentEventArgs(kind, filePath));
		}

		protected override Task DeliverAsync(DocumentEventArgs e, CancellationToken cancellationToken) => e.Kind switch {
			DocumentEventKind.Opened => listener.OpenedAsync(e, cancellationToken),
			DocumentEventKind.Closed => listener.ClosedAsync(e, cancellationToken),
			DocumentEventKind.Saved => listener.SavedAsync(e, cancellationToken),
			DocumentEventKind.Saving => listener.SavingAsync(e, cancellationToken),
			DocumentEventKind.Renamed when e is RenamedDocumentEventArgs renamed => listener.RenamedAsync(renamed, cancellationToken),
			DocumentEventKind.Shown => listener.ShownAsync(e, cancellationToken),
			DocumentEventKind.Hidden => listener.HiddenAsync(e, cancellationToken),
			_ => Task.CompletedTask,
		};
	}
}

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// One event subscription: queues the host's events and delivers them to the listener in order on the thread pool.
	/// An exception from the listener is reported to the host and does not stop later events.
	/// </summary>
	internal abstract class OrderedEventSubscription<TArgs> : IDisposable
	{
		readonly IExtensibilityHost host;
		readonly CancellationTokenSource disposed = new();
		readonly object gate = new();
		Task last = Task.CompletedTask;
		IDisposable? hostSubscription;

		protected OrderedEventSubscription(IExtensibilityHost host)
		{
			this.host = host;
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

		protected void Enqueue(TArgs e)
		{
			lock (gate) {
				if (disposed.IsCancellationRequested)
					return;
				last = last.ContinueWith(_ => RunAsync(e), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
			}
		}

		protected abstract Task DeliverAsync(TArgs e, CancellationToken cancellationToken);

		async Task RunAsync(TArgs e)
		{
			CancellationToken token = disposed.Token;
			if (token.IsCancellationRequested)
				return;
			try {
				await DeliverAsync(e, token).ConfigureAwait(false);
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
