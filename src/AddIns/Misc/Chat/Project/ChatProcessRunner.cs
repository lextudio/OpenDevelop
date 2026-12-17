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
	/// <summary>
	/// As <see cref="RunAsync"/>, for a CLI that can exit before its output is read: OpenCode loses what does not fit in
	/// the pipe (64 KB) unless the reader keeps up. A shell sends the output to a private temporary file instead. Windows
	/// has no such shell, and reads the pipe.
	/// </summary>
	public static async Task<string> RunToFileAsync(
		string executable,
		IEnumerable<string> arguments,
		string workingDirectory,
		TimeSpan timeout,
		CancellationToken cancellationToken = default)
	{
		if (OperatingSystem.IsWindows())
			return await RunAsync(executable, arguments, workingDirectory, timeout, cancellationToken).ConfigureAwait(false);
		// The shell would report a missing program as an exit code.
		if (Path.IsPathRooted(executable) && !File.Exists(executable))
			throw new ChatProviderUnavailableException($"Could not start '{executable}'. Install it and make sure it is on PATH.");
		var directory = Directory.CreateTempSubdirectory("od-chat-");
		try {
			string file = Path.Combine(directory.FullName, "output");
			await RunAsync("/bin/sh", new[] { "-c", "exec \"$@\" > \"$0\"", file, executable }.Concat(arguments), workingDirectory, timeout, cancellationToken).ConfigureAwait(false);
			return await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
		} finally {
			directory.Delete(recursive: true);
		}
	}

	public static async Task<string> RunAsync(
		string executable,
		IEnumerable<string> arguments,
		string workingDirectory,
		TimeSpan timeout,
		CancellationToken cancellationToken = default,
		string? input = null)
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
			RedirectStandardInput = input != null,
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
			if (input != null) {
				// A process that does not read its input blocks the writing, and the closing after it, until it ends.
				using var ending = timeoutSource.Token.Register(() => Kill(runner));
				try {
					await using var stdin = new StreamWriter(runner.StandardInput.BaseStream, new UTF8Encoding(false));
					await stdin.WriteAsync(input.AsMemory(), timeoutSource.Token).ConfigureAwait(false);
				} catch (IOException) {
					// It ended without reading the input; its exit code and output say why.
				}
			}
			await runner.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) {
			Kill(runner);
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

	static void Kill(Process process)
	{
		try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (Win32Exception) { }
	}
}
