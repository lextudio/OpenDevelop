using System;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>"Is the application listening yet?", asked before the browser opens.</summary>
public static class UrlReadiness
{
	// A program that listens says so at once, unless its log is off.
	static readonly TimeSpan LineFollows = TimeSpan.FromSeconds(2);

	// How soon a port of this machine accepts that somebody listens at.
	static readonly TimeSpan Immediate = TimeSpan.FromMilliseconds(250);

	/// <summary>
	/// Waits until the program listens, and answers the address to open: <paramref name="url"/>, or the page at the address the program names. The
	/// program's own words count (<paramref name="listening"/>); without them, that the port accepts a connection. No request is sent unless
	/// <paramref name="requestPage"/> asks for one: it runs the code of the page, counts as a visit, and stops at a breakpoint there before the browser has opened.
	/// </summary>
	/// <param name="isDebugged">Whether the debugger holds the program. While it does the wait has no limit, as the program may stand at a
	/// breakpoint in its startup code; when it no longer does, the wait is over.</param>
	/// <param name="timeout">How long a program outside the debugger may take; 30 seconds if not given.</param>
	/// <param name="listening">What the program prints; null when that cannot be read.</param>
	/// <param name="requestPage">Whether to request the page once and to wait for its answer, whatever that is.</param>
	/// <exception cref="InvalidOperationException">The program ended, or did not listen in time.</exception>
	public static async Task<string> WaitAsync(string url, CancellationToken cancellationToken, Func<bool> isDebugged = null, TimeSpan? timeout = null,
		ListeningAddresses listening = null, bool requestPage = false)
	{
		var limit = new Limit(url, isDebugged, timeout ?? TimeSpan.FromSeconds(30));
		string page = await FindAsync(url, limit, listening, cancellationToken).ConfigureAwait(false);
		if (requestPage)
			await RequestAsync(new Uri(page), limit, cancellationToken).ConfigureAwait(false);
		return page;
	}

	/// <summary>How long to wait: as long as the program is debugged, else until a time.</summary>
	sealed class Limit(string url, Func<bool> isDebugged, TimeSpan timeout)
	{
		readonly long end = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
		bool wasDebugged;

		public bool IsDebugged()
		{
			bool debugged = isDebugged?.Invoke() == true;
			if (wasDebugged && !debugged)
				throw new InvalidOperationException("The program ended before it was ready at " + url);
			return wasDebugged = debugged;
		}

		public async Task PauseAsync(CancellationToken cancellationToken)
		{
			if (!wasDebugged && Environment.TickCount64 >= end)
				throw new InvalidOperationException("ASP.NET Core launch URL did not become reachable: " + url);
			await Task.Delay(100, cancellationToken).ConfigureAwait(false);
		}
	}

	static async Task<string> FindAsync(string url, Limit limit, ListeningAddresses listening, CancellationToken cancellationToken)
	{
		var uri = new Uri(url);
		bool isFirst = true, isTaken = false;
		long? accepted = null;
		while (true) {
			bool debugged = limit.IsDebugged();
			if (listening?.Find(url) is { } named)
				return named;
			long asked = Environment.TickCount64;
			if (await AcceptsConnectionAsync(uri, cancellationToken).ConfigureAwait(false)) {
				if (listening == null || !debugged)
					return url;
				// Before the program can have come that far, another one holds the port: then only the words of this one count. Windows goes on trying
				// for a second at a port that nobody has, and the program may take it in that time.
				isTaken |= isFirst && Environment.TickCount64 - asked < Immediate.TotalMilliseconds;
				accepted ??= Environment.TickCount64;
				if (!isTaken && Environment.TickCount64 - accepted >= LineFollows.TotalMilliseconds)
					return url;
			} else {
				isTaken = false;
				accepted = null;
			}
			isFirst = false;
			await limit.PauseAsync(cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>One request, however long the page takes: it may stand at a breakpoint.</summary>
	static async Task RequestAsync(Uri page, Limit limit, CancellationToken cancellationToken)
	{
		using var handler = new SocketsHttpHandler {
			UseProxy = false,
			ConnectCallback = async (context, token) => {
				var client = new TcpClient { NoDelay = true };
				try {
					await ConnectAsync(client, context.DnsEndPoint.Host, context.DnsEndPoint.Port, token).ConfigureAwait(false);
					return client.GetStream();
				} catch {
					client.Dispose();
					throw;
				}
			}
		};
		// The browser says whether it trusts the development certificate; that is no reason not to open it.
		handler.SslOptions.RemoteCertificateValidationCallback = (sender, _, _, errors) => errors == SslPolicyErrors.None || IsThisMachine(((SslStream)sender).TargetHostName);
		using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
		using var end = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		var request = http.GetAsync(page, HttpCompletionOption.ResponseHeadersRead, end.Token);
		try {
			while (!request.IsCompleted) {
				limit.IsDebugged();
				await limit.PauseAsync(cancellationToken).ConfigureAwait(false);
			}
			using var response = await request.ConfigureAwait(false);
		} catch (HttpRequestException) {
			// The browser shows what is wrong with the page.
		} finally {
			end.Cancel();
			_ = request.ContinueWith(ended => ended.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
		}
	}

	static bool IsThisMachine(string host) => host is "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal)
		|| IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);

	/// <summary>Not to "localhost" by its name: that may also stand for a link-local address, and iOS then asks the user about devices on the local network.</summary>
	static ValueTask ConnectAsync(TcpClient client, string host, int port, CancellationToken cancellationToken)
		=> IsThisMachine(host) && !IPAddress.TryParse(host, out _)
			? client.ConnectAsync([IPAddress.Loopback, IPAddress.IPv6Loopback], port, cancellationToken)
			: client.ConnectAsync(host, port, cancellationToken);

	static async Task<bool> AcceptsConnectionAsync(Uri uri, CancellationToken cancellationToken)
	{
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		limit.CancelAfter(TimeSpan.FromSeconds(1));
		using var client = new TcpClient();
		try {
			await ConnectAsync(client, uri.IdnHost, uri.Port, limit.Token).ConfigureAwait(false);
			return true;
		} catch (SocketException) {
			return false;
		} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
			return false;
		}
	}
}
