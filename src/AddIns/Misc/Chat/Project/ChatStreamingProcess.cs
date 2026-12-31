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

/// <summary>The stdin of a running CLI, which takes one JSON message per line.</summary>
internal sealed class ChatProcessInput
{
	readonly SemaphoreSlim gate = new(1, 1);
	StreamWriter? writer;

	/// <summary>What asks the CLI to end its reply, when the user stops it; it then gets a moment to exit by itself.</summary>
	public string? StopLine { get; init; }

	/// <summary>Gets what the CLI writes after the caller has stopped reading, until it exits.</summary>
	public Action<string>? LastLines { get; init; }

	internal void Attach(StreamWriter stream) => writer = stream;

	/// <returns>False when the input is closed.</returns>
	public async Task<bool> WriteLineAsync(string line)
	{
		await gate.WaitAsync().ConfigureAwait(false);
		try {
			if (writer == null)
				return false;
			await writer.WriteAsync(line + "\n").ConfigureAwait(false);
			await writer.FlushAsync().ConfigureAwait(false);
			return true;
		} catch (IOException) {
			return false;
		} finally {
			gate.Release();
		}
	}

	public async Task CloseAsync()
	{
		await gate.WaitAsync().ConfigureAwait(false);
		try {
			writer?.Close();
		} catch (IOException) {
		} finally {
			writer = null;
			gate.Release();
		}
	}
}

/// <summary>
/// Starts a provider CLI and yields its stdout one line at a time, so an incremental
/// JSON event stream can be rendered while the process is still running.
/// </summary>
internal static class ChatStreamingProcess
{
	static readonly TimeSpan ExitTime = TimeSpan.FromSeconds(5);

	/// <param name="timeout">How long the CLI may be silent.</param>
	/// <param name="input">Keeps stdin open for messages; the caller writes the first one.</param>
	public static async IAsyncEnumerable<string> StreamLinesAsync(
		string executable,
		IEnumerable<string> arguments,
		string workingDirectory,
		TimeSpan timeout,
		[EnumeratorCancellation] CancellationToken cancellationToken = default,
		ChatProcessInput? input = null,
		string? firstLine = null)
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
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8,
		};
		if (input != null)
			startInfo.StandardInputEncoding = new UTF8Encoding(false);
		foreach (var argument in arguments)
			startInfo.ArgumentList.Add(argument);

		using var process = new Process { StartInfo = startInfo };
		try {
			if (!process.Start())
				throw new ChatProviderUnavailableException(ChatStrings.Format("Error.CannotStart", executable));
		} catch (Win32Exception ex) {
			throw new ChatProviderUnavailableException(
				ChatStrings.CannotStart(executable),
				ex);
		}

		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		lifetime.CancelAfter(timeout);
		var stderrTask = process.StandardError.ReadToEndAsync(lifetime.Token);
		try {
			if (input != null) {
				input.Attach(process.StandardInput);
				if (firstLine != null) {
					// A CLI that does not read its input blocks the writing until it ends.
					using var ending = lifetime.Token.Register(() => Kill(process));
					await input.WriteLineAsync(firstLine).ConfigureAwait(false);
				}
			}
			while (true) {
				string? line;
				try {
					line = await process.StandardOutput.ReadLineAsync(lifetime.Token).ConfigureAwait(false);
				} catch (OperationCanceledException) {
					if (cancellationToken.IsCancellationRequested) {
						if (input?.StopLine != null) {
							using var limit = new CancellationTokenSource(ExitTime);
							using var ending = limit.Token.Register(() => Kill(process));
							await input.WriteLineAsync(input.StopLine).ConfigureAwait(false);
						}
						throw;
					}
					throw new TimeoutException(ChatStrings.Format("Error.NoOutput", executable, (int)timeout.TotalSeconds));
				}
				if (line == null)
					break;
				lifetime.CancelAfter(timeout);
				if (line.Length > 0)
					yield return line;
			}

			try {
				await process.WaitForExitAsync(lifetime.Token).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				Kill(process);
				if (cancellationToken.IsCancellationRequested)
					throw;
				throw new TimeoutException(ChatStrings.Format("Error.NotFinished", executable, (int)timeout.TotalSeconds));
			}
		} finally {
			// Also after its exit: what it wrote before may be unread.
			if (input != null)
				await EndAsync(process, input).ConfigureAwait(false);
			if (!process.HasExited)
				Kill(process);
		}

		var stderr = await ReadErrorAsync(stderrTask).ConfigureAwait(false);
		if (process.ExitCode != 0) {
			var detail = string.IsNullOrWhiteSpace(stderr) ? ChatStrings.Text("Error.NoErrorOutput") : stderr.Trim();
			throw new InvalidOperationException(ChatStrings.Format("Error.ExitCode", executable, process.ExitCode, detail));
		}
	}

	/// <summary>Closes the CLI's input, upon which it saves its session and exits, and reads what it still writes.</summary>
	static async Task EndAsync(Process process, ChatProcessInput input)
	{
		using var limit = new CancellationTokenSource(ExitTime);
		using var ending = limit.Token.Register(() => Kill(process));
		await input.CloseAsync().ConfigureAwait(false);
		try {
			while (await process.StandardOutput.ReadLineAsync(limit.Token).ConfigureAwait(false) is { } line)
				input.LastLines?.Invoke(line);
			await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
		} catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException) {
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
