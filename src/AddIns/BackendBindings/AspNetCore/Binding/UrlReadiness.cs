using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>"Is the application listening yet?" probes.</summary>
internal static class UrlReadiness
{
	/// <summary>
	/// A client for readiness probes. For a loopback URL the certificate is not validated: the probe sends
	/// nothing sensitive, and an untrusted ASP.NET Core development certificate must not read as "not ready".
	/// </summary>
	public static HttpClient CreateClient(string url)
	{
		var handler = new HttpClientHandler();
		if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
			handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
		return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(1) };
	}

	/// <summary>Waits until any HTTP response arrives, for up to about 30 seconds.</summary>
	public static async Task WaitAsync(string url, CancellationToken cancellationToken)
	{
		using var client = CreateClient(url);
		for (var attempt = 0; attempt < 300; attempt++) {
			try { using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false); return; }
			catch (HttpRequestException) { await Task.Delay(100, cancellationToken).ConfigureAwait(false); }
			catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { await Task.Delay(100, cancellationToken).ConfigureAwait(false); }
		}
		throw new InvalidOperationException("ASP.NET Core launch URL did not become reachable: " + url);
	}
}
