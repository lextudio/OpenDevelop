using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>A Node process started with its inspector listening, waiting for a debugger before it runs the program.</summary>
public sealed class NodeInspectorProcess : IAsyncDisposable
{
	readonly Process process;
	readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

	internal NodeInspectorProcess(Process process, Uri inspectUri)
	{
		this.process = process;
		InspectUri = inspectUri;
		process.EnableRaisingEvents = true;
		process.Exited += (_, _) => exited.TrySetResult(SafeExitCode());
		if (process.HasExited)
			exited.TrySetResult(SafeExitCode());
	}

	int SafeExitCode()
	{
		try { return process.ExitCode; } catch (InvalidOperationException) { return -1; }
	}

	/// <summary>The <c>ws://127.0.0.1:port/id</c> endpoint the debugger connects to.</summary>
	public Uri InspectUri { get; }

	public int ProcessId => process.Id;

	/// <summary>Completes with the exit code when the process ends.</summary>
	public Task<int> Exited => exited.Task;

	public void Kill()
	{
		try {
			if (!process.HasExited)
				process.Kill(entireProcessTree: true);
		} catch (InvalidOperationException) {
		}
	}

	public ValueTask DisposeAsync()
	{
		Kill();
		process.Dispose();
		return ValueTask.CompletedTask;
	}
}

/// <summary>
/// Starts <c>node --inspect-brk=127.0.0.1:0 &lt;arguments&gt;</c>. Port 0 lets the OS pick a free port, and Node reports the
/// endpoint on stderr (<c>Debugger listening on ws://...</c>), which is read here. The inspector only listens on loopback.
/// </summary>
public static class NodeInspectorLauncher
{
	static readonly Regex Listening = new(@"Debugger listening on (?<uri>wss?://\S+)", RegexOptions.CultureInvariant);

	/// <param name="output">Receives every line the program writes to stdout or stderr (Node's own inspector banner excluded).</param>
	/// <exception cref="TimeoutException">Node did not report its inspector endpoint in time.</exception>
	public static async Task<NodeInspectorProcess> LaunchAsync(string nodeExecutable, IEnumerable<string> arguments, string workingDirectory,
		Action<string> output, TimeSpan? timeout = null, CancellationToken cancellationToken = default,
		IReadOnlyDictionary<string, string> environment = null)
	{
		if (string.IsNullOrWhiteSpace(nodeExecutable))
			throw new ArgumentException("A Node executable is required.", nameof(nodeExecutable));
		var startInfo = new ProcessStartInfo(nodeExecutable) {
			WorkingDirectory = workingDirectory,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};
		if (environment != null)
			foreach (var pair in environment)
				startInfo.Environment[pair.Key] = pair.Value;
		startInfo.ArgumentList.Add("--inspect-brk=127.0.0.1:0");
		foreach (var argument in arguments)
			startInfo.ArgumentList.Add(argument);

		var endpoint = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
		var process = new Process { StartInfo = startInfo };
		process.OutputDataReceived += (_, e) => { if (e.Data != null) output?.Invoke(e.Data); };
		process.ErrorDataReceived += (_, e) => {
			if (e.Data == null)
				return;
			var match = Listening.Match(e.Data);
			if (match.Success && Uri.TryCreate(match.Groups["uri"].Value, UriKind.Absolute, out var uri))
				endpoint.TrySetResult(uri);
			else if (!e.Data.StartsWith("For help, see:", StringComparison.Ordinal))
				output?.Invoke(e.Data);
		};
		process.Exited += (_, _) => endpoint.TrySetException(new InvalidOperationException("Node exited before its inspector was ready."));
		process.EnableRaisingEvents = true;
		if (!process.Start()) {
			process.Dispose();
			throw new InvalidOperationException("Could not start Node.");
		}
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();

		using var timeoutSource = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(20));
		using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
		try {
			var uri = await endpoint.Task.WaitAsync(linked.Token).ConfigureAwait(false);
			return new NodeInspectorProcess(process, uri);
		} catch (Exception ex) {
			try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
			process.Dispose();
			if (ex is OperationCanceledException && timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
				throw new TimeoutException("Node did not report its inspector endpoint in time.");
			throw;
		}
	}
}
