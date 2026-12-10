using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AspNetCore;

/// <summary>Owns a browser process created for one isolated Blazor debug session.</summary>
public sealed class BlazorBrowserProcess : IAsyncDisposable
{
	static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(5);

	private readonly Process process;

	private BlazorBrowserProcess(Process process)
	{
		this.process = process;
	}

	public int Id => process.Id;

	/// <summary>The exit code of a browser that failed to start; null while it runs, and after exit code 0, which a launcher returns
	/// once it has handed over to the real browser process.</summary>
	public int? FailureExitCode => process.HasExited && process.ExitCode != 0 ? process.ExitCode : null;

	public static BlazorBrowserProcess Start(ProcessStartInfo startInfo)
	{
		if (startInfo is null)
			throw new ArgumentNullException(nameof(startInfo));
		var process = Process.Start(startInfo)
			?? throw new InvalidOperationException("The browser process could not be started.");
		return new BlazorBrowserProcess(process);
	}

	/// <summary>Kills the browser's process tree and waits briefly for it to exit, so its profile directory can be deleted afterwards.</summary>
	public async ValueTask DisposeAsync()
	{
		try {
			if (!process.HasExited) {
				process.Kill(entireProcessTree: true);
				using var timeout = new CancellationTokenSource(ExitTimeout);
				try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
				catch (OperationCanceledException) { }
			}
		} catch (InvalidOperationException) {
		} catch (System.ComponentModel.Win32Exception) {
		}
		process.Dispose();
	}
}
