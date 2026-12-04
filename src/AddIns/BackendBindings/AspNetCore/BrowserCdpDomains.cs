using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>Minimal CDP domains needed by the first browser-debug journey.</summary>
public sealed class BrowserCdpDomains
{
	private readonly BrowserCdpClient client;

	public BrowserCdpDomains(BrowserCdpClient client)
	{
		this.client = client ?? throw new ArgumentNullException(nameof(client));
	}

	public Task<JsonElement> EnableRuntimeAsync(CancellationToken cancellationToken = default) =>
		client.SendCommandAsync("Runtime.enable", cancellationToken: cancellationToken);

	public Task<JsonElement> EnableDebuggerAsync(CancellationToken cancellationToken = default) =>
		client.SendCommandAsync("Debugger.enable", cancellationToken: cancellationToken);

	public Task<JsonElement> EnablePageAsync(CancellationToken cancellationToken = default) =>
		client.SendCommandAsync("Page.enable", cancellationToken: cancellationToken);

	public Task<JsonElement> NavigateAsync(string url, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(url))
			throw new ArgumentException("A URL is required.", nameof(url));
		return client.SendCommandAsync("Page.navigate", new { url }, cancellationToken);
	}

	public Task<JsonElement> ResumeAsync(CancellationToken cancellationToken = default) =>
		client.SendCommandAsync("Debugger.resume", cancellationToken: cancellationToken);

	public Task<JsonElement> SetBreakpointByUrlAsync(string url, int lineNumber, int? columnNumber = null, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(url))
			throw new ArgumentException("A source URL is required.", nameof(url));
		if (lineNumber < 0)
			throw new ArgumentOutOfRangeException(nameof(lineNumber));
		// CDP rejects an explicit null for an optional integer, so omit columnNumber instead of sending it.
		var parameters = new Dictionary<string, object> { ["url"] = url, ["lineNumber"] = lineNumber };
		if (columnNumber is int column)
			parameters["columnNumber"] = column;
		return client.SendCommandAsync("Debugger.setBreakpointByUrl", parameters, cancellationToken);
	}

	public Task<JsonElement> EvaluateAsync(string expression, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(expression))
			throw new ArgumentException("An expression is required.", nameof(expression));
		return client.SendCommandAsync("Runtime.evaluate", new { expression }, cancellationToken);
	}
}
