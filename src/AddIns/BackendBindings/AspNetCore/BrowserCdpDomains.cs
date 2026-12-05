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

	/// <summary>Lets a process that was started with <c>--inspect-brk</c> run the program; it waits for this after the debugger attached.</summary>
	public Task<JsonElement> RunIfWaitingForDebuggerAsync(CancellationToken cancellationToken = default) =>
		client.SendCommandAsync("Runtime.runIfWaitingForDebugger", cancellationToken: cancellationToken);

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

	/// <summary>Sets a breakpoint on every script whose URL matches <paramref name="urlRegex"/>; <paramref name="lineNumber"/> is zero-based.</summary>
	public Task<JsonElement> SetBreakpointByUrlRegexAsync(string urlRegex, int lineNumber, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(urlRegex))
			throw new ArgumentException("A URL pattern is required.", nameof(urlRegex));
		if (lineNumber < 0)
			throw new ArgumentOutOfRangeException(nameof(lineNumber));
		return client.SendCommandAsync("Debugger.setBreakpointByUrl", new { urlRegex, lineNumber }, cancellationToken);
	}

	/// <summary>Pauses before every script runs (reason "instrumentation"): time to load its source map and set breakpoints in it.</summary>
	public Task<JsonElement> SetScriptInstrumentationBreakpointAsync(CancellationToken cancellationToken = default) =>
		client.SendCommandAsync("Debugger.setInstrumentationBreakpoint", new { instrumentation = "beforeScriptExecution" }, cancellationToken);

	public Task<JsonElement> RemoveBreakpointAsync(string breakpointId, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(breakpointId))
			throw new ArgumentException("A breakpoint id is required.", nameof(breakpointId));
		return client.SendCommandAsync("Debugger.removeBreakpoint", new { breakpointId }, cancellationToken);
	}

	public Task<JsonElement> StepOverAsync(CancellationToken cancellationToken = default) =>
		client.SendCommandAsync("Debugger.stepOver", cancellationToken: cancellationToken);

	public Task<JsonElement> StepIntoAsync(CancellationToken cancellationToken = default) =>
		client.SendCommandAsync("Debugger.stepInto", cancellationToken: cancellationToken);

	public Task<JsonElement> StepOutAsync(CancellationToken cancellationToken = default) =>
		client.SendCommandAsync("Debugger.stepOut", cancellationToken: cancellationToken);

	public Task<JsonElement> EvaluateOnCallFrameAsync(string callFrameId, string expression, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(callFrameId)) throw new ArgumentException("A call frame is required.", nameof(callFrameId));
		if (string.IsNullOrWhiteSpace(expression)) throw new ArgumentException("An expression is required.", nameof(expression));
		return client.SendCommandAsync("Debugger.evaluateOnCallFrame", new { callFrameId, expression }, cancellationToken);
	}

	public Task<JsonElement> GetPropertiesAsync(string objectId, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(objectId)) throw new ArgumentException("An object id is required.", nameof(objectId));
		return client.SendCommandAsync("Runtime.getProperties", new { objectId, ownProperties = true }, cancellationToken);
	}

	public Task<JsonElement> EvaluateAsync(string expression, CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(expression))
			throw new ArgumentException("An expression is required.", nameof(expression));
		return client.SendCommandAsync("Runtime.evaluate", new { expression }, cancellationToken);
	}
}
