using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Providers;

internal static class ChatProcessRunner
{
	public static async Task<string> RunAsync(
		string executable,
		IEnumerable<string> arguments,
		string workingDirectory,
		TimeSpan timeout,
		CancellationToken cancellationToken = default)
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
		};
		foreach (var argument in arguments)
			startInfo.ArgumentList.Add(argument);

		using var readSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		using var runner = new Process { StartInfo = startInfo };
		try {
			runner.Start();
		} catch (Win32Exception ex) {
			throw new ChatProviderUnavailableException(
				$"Could not start '{executable}'. Install it and make sure it is on PATH.",
				ex);
		}

		// OpenCode emits UTF-8 JSON; read the raw streams as UTF-8 rather than the console code page, which on
		// Windows would corrupt non-ASCII session titles.
		using var stdoutReader = new StreamReader(runner.StandardOutput.BaseStream, Encoding.UTF8);
		using var stderrReader = new StreamReader(runner.StandardError.BaseStream, Encoding.UTF8);
		var stdoutTask = stdoutReader.ReadToEndAsync(readSource.Token);
		var stderrTask = stderrReader.ReadToEndAsync(readSource.Token);
		using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeoutSource.CancelAfter(timeout);
		try {
			await runner.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) {
			try { runner.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (Win32Exception) { }
			readSource.Cancel();
			if (cancellationToken.IsCancellationRequested)
				throw;
			throw new TimeoutException($"'{executable}' did not finish within {timeout.TotalSeconds:0} seconds.");
		}

		var stdout = await stdoutTask.ConfigureAwait(false);
		var stderr = await stderrTask.ConfigureAwait(false);
		if (runner.ExitCode != 0) {
			var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
			throw new InvalidOperationException($"'{executable}' exited with code {runner.ExitCode}: {detail.Trim()}");
		}
		return stdout;
	}
}
