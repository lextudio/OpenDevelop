using System;
using System.Collections.Generic;
using System.ComponentModel;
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

		using var runner = new ICSharpCode.SharpDevelop.ProcessRunner {
			WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory,
			CreationFlags = ICSharpCode.SharpDevelop.ProcessCreationFlags.CreateNoWindow,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};

		using var readSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		try {
			runner.Start(executable, arguments.ToArray());
		} catch (Win32Exception ex) {
			throw new ChatProviderUnavailableException(
				$"Could not start '{executable}'. Install it and make sure it is on PATH.",
				ex);
		}

		// OpenCode emits UTF-8 JSON. The SDK runner's text helper uses the OEM code page on Windows,
		// which would corrupt non-ASCII session titles.
		using var stdoutReader = new StreamReader(runner.StandardOutput, Encoding.UTF8);
		using var stderrReader = new StreamReader(runner.StandardError, Encoding.UTF8);
		var stdoutTask = stdoutReader.ReadToEndAsync(readSource.Token);
		var stderrTask = stderrReader.ReadToEndAsync(readSource.Token);
		using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeoutSource.CancelAfter(timeout);
		try {
			await runner.WaitForExitAsync().WaitAsync(timeoutSource.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) {
			try { runner.Kill(); } catch (InvalidOperationException) { } catch (Win32Exception) { }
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
