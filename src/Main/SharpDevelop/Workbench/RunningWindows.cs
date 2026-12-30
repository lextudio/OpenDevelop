using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// The open main windows of the same program of the same user, one per process. Each leaves a file named after its process
	/// in a folder and answers on a pipe of its own: what its title is, and that it opens the files it is given.
	/// </summary>
	sealed class RunningWindows
	{
		/// <summary>A process that has the window open.</summary>
		internal sealed record Window(int ProcessId, string Title, long LastActive);

		sealed record Request(string[] Files);

		sealed record Answer(string Title, long LastActive);

		// Of a window that is there, the pipe answers at once: it does not wait for the main thread.
		static readonly TimeSpan ConnectTime = TimeSpan.FromMilliseconds(500);
		static readonly TimeSpan TalkTime = TimeSpan.FromSeconds(3);

		readonly string folder;
		readonly string pipePrefix;

		/// <param name="folder">Where the open windows leave their files; made when it is not there.</param>
		/// <param name="program">The folder of the program: another copy of it has windows of its own.</param>
		internal RunningWindows(string folder, string program)
		{
			// Short, because a pipe is a socket file outside Windows and the length of its path is limited (about 104 characters).
			var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(program)), 0, 4);
			this.folder = Path.Combine(folder, id);
			pipePrefix = "OpenDevelop." + id + ".";
		}

		string PipeName(int processId) => pipePrefix + processId.ToString(CultureInfo.InvariantCulture);

		string FileOf(int processId) => Path.Combine(folder, processId.ToString(CultureInfo.InvariantCulture));

		/// <summary>Answers for this process until <paramref name="cancellationToken"/> is cancelled.</summary>
		/// <param name="describe">The title of the window and when it was last active; called on a background thread.</param>
		/// <param name="open">Takes the full paths to open; called on a background thread and must not wait for the files.</param>
		internal async Task ServeAsync(int processId, Func<(string Title, long LastActive)> describe, Action<string[]> open, CancellationToken cancellationToken)
		{
			Directory.CreateDirectory(folder);
			File.WriteAllText(FileOf(processId), "");
			try {
				while (!cancellationToken.IsCancellationRequested) {
					using var pipe = new NamedPipeServerStream(PipeName(processId), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
						PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
					await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
					try {
						// One that connects and says nothing must not keep the others out.
						using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
						time.CancelAfter(TalkTime);
						var request = await ReadAsync<Request>(pipe, time.Token).ConfigureAwait(false);
						if (request?.Files is { Length: > 0 } files)
							open(files);
						var (title, lastActive) = describe();
						await WriteAsync(pipe, new Answer(title, lastActive), time.Token).ConfigureAwait(false);
						// Until the other side has read the answer and gone: disposing the pipe before could drop it.
						await pipe.ReadAsync(new byte[1], time.Token).ConfigureAwait(false);
					} catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
						LoggingService.Warn("A request of another OpenDevelop could not be answered: " + ex.Message);
					}
				}
			} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
			} finally {
				File.Delete(FileOf(processId));
			}
		}

		/// <summary>The other windows that answer, the last used one first.</summary>
		internal async Task<IReadOnlyList<Window>> FindAsync(int ownProcessId)
		{
			if (!Directory.Exists(folder))
				return Array.Empty<Window>();
			var ids = Directory.GetFiles(folder)
				.Select(file => int.TryParse(Path.GetFileName(file), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
				.Where(id => id != 0 && id != ownProcessId);
			var windows = await Task.WhenAll(ids.Select(AskAsync)).ConfigureAwait(false);
			return windows.Where(window => window != null).OrderByDescending(window => window.LastActive).ToList();

			async Task<Window> AskAsync(int processId)
			{
				var answer = await TalkAsync(processId, new Request(null)).ConfigureAwait(false);
				if (answer != null)
					return new Window(processId, answer.Title, answer.LastActive);
				// A process that was ended from outside leaves its file.
				if (!IsRunning(processId))
					File.Delete(FileOf(processId));
				return null;
			}
		}

		/// <summary>Hands the files to a window; false when it did not take them.</summary>
		internal async Task<bool> OpenAsync(int processId, string[] files)
			=> await TalkAsync(processId, new Request(files)).ConfigureAwait(false) != null;

		async Task<Answer> TalkAsync(int processId, Request request)
		{
			try {
				using var pipe = new NamedPipeClientStream(".", PipeName(processId), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
				await pipe.ConnectAsync((int)ConnectTime.TotalMilliseconds).ConfigureAwait(false);
				using var time = new CancellationTokenSource(TalkTime);
				await WriteAsync(pipe, request, time.Token).ConfigureAwait(false);
				return await ReadAsync<Answer>(pipe, time.Token).ConfigureAwait(false);
			} catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or JsonException) {
				LoggingService.Info("OpenDevelop with process " + processId + " does not answer: " + ex.Message);
				return null;
			}
		}

		static bool IsRunning(int processId)
		{
			try {
				using var process = System.Diagnostics.Process.GetProcessById(processId);
				return true;
			} catch (ArgumentException) {
				return false;
			}
		}

		// A message is its length in four bytes and JSON.
		static async Task WriteAsync<T>(Stream pipe, T message, CancellationToken cancellationToken)
		{
			var json = JsonSerializer.SerializeToUtf8Bytes(message);
			await pipe.WriteAsync(BitConverter.GetBytes(json.Length), cancellationToken).ConfigureAwait(false);
			await pipe.WriteAsync(json, cancellationToken).ConfigureAwait(false);
			await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
		}

		static async Task<T> ReadAsync<T>(Stream pipe, CancellationToken cancellationToken)
		{
			var length = new byte[4];
			await pipe.ReadExactlyAsync(length, cancellationToken).ConfigureAwait(false);
			var count = BitConverter.ToInt32(length);
			if (count is < 0 or > 1 << 20)
				throw new IOException("A message of " + count + " bytes.");
			var json = new byte[count];
			await pipe.ReadExactlyAsync(json, cancellationToken).ConfigureAwait(false);
			return JsonSerializer.Deserialize<T>(json);
		}
	}
}
