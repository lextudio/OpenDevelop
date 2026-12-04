using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Providers;

/// <summary>
/// Starts a provider CLI and yields its stdout one line at a time, so an incremental
/// JSON event stream can be rendered while the process is still running.
/// </summary>
internal static class ChatStreamingProcess
{
	public static async IAsyncEnumerable<string> StreamLinesAsync(
		string executable,
		IEnumerable<string> arguments,
		string workingDirectory,
		TimeSpan timeout,
		[EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(executable))
			throw new ArgumentException("An executable is required.", nameof(executable));
		if (arguments == null)
			throw new ArgumentNullException(nameof(arguments));
		if (timeout <= TimeSpan.Zero)
			throw new ArgumentOutOfRangeException(nameof(timeout));

		var startInfo = new ProcessStartInfo {
			FileName = executable,
			WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8,
		};
		foreach (var argument in arguments)
			startInfo.ArgumentList.Add(argument);

		using var process = new Process { StartInfo = startInfo };
		try {
			if (!process.Start())
				throw new ChatProviderUnavailableException($"Could not start '{executable}'.");
		} catch (Win32Exception ex) {
			throw new ChatProviderUnavailableException(
				$"Could not start '{executable}'. Install it and make sure it is on PATH.",
				ex);
		}

		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		lifetime.CancelAfter(timeout);
		var stderrTask = process.StandardError.ReadToEndAsync(lifetime.Token);
		try {
			while (true) {
				string? line;
				try {
					line = await process.StandardOutput.ReadLineAsync(lifetime.Token).ConfigureAwait(false);
				} catch (OperationCanceledException) {
					Kill(process);
					if (cancellationToken.IsCancellationRequested)
						throw;
					throw new TimeoutException($"'{executable}' produced no output for {timeout.TotalSeconds:0} seconds.");
				}
				if (line == null)
					break;
				if (line.Length > 0)
					yield return line;
			}

			try {
				await process.WaitForExitAsync(lifetime.Token).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				Kill(process);
				if (cancellationToken.IsCancellationRequested)
					throw;
				throw new TimeoutException($"'{executable}' did not finish within {timeout.TotalSeconds:0} seconds.");
			}
		} finally {
			if (!process.HasExited)
				Kill(process);
		}

		var stderr = await ReadErrorAsync(stderrTask).ConfigureAwait(false);
		if (process.ExitCode != 0) {
			var detail = string.IsNullOrWhiteSpace(stderr) ? "(no error output)" : stderr.Trim();
			throw new InvalidOperationException($"'{executable}' exited with code {process.ExitCode}: {detail}");
		}
	}

	static void Kill(Process process)
	{
		try {
			process.Kill(entireProcessTree: true);
		} catch (InvalidOperationException) {
		} catch (Win32Exception) {
		}
	}

	static async Task<string> ReadErrorAsync(Task<string> task)
	{
		try {
			return await task.ConfigureAwait(false);
		} catch (OperationCanceledException) {
			return string.Empty;
		}
	}
}
