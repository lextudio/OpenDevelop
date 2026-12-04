using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>
/// The IDE side of debugging a Blazor WebAssembly app in the browser: keeps the browser's breakpoints equal to the IDE's breakpoint
/// bookmarks for files of the project, shows where the debuggee stops, and lets the Continue, Step and Stop commands drive it.
/// </summary>
internal sealed class BlazorIdeDebugSession : IExternalDebugSession, IAsyncDisposable
{
	readonly BlazorDebugClient client;
	readonly string projectDirectory;
	readonly Action stop;
	// One sync at a time, and each reads the bookmarks only once it holds the gate: the last sync to run always sends the newest state.
	readonly SemaphoreSlim syncGate = new(1, 1);
	int disposed;

	BlazorIdeDebugSession(BlazorDebugClient client, string projectDirectory, Action stop)
	{
		this.client = client;
		this.projectDirectory = Path.GetFullPath(projectDirectory);
		this.stop = stop;
	}

	/// <summary>Registers the session with the IDE and binds the breakpoints that already exist.</summary>
	public static async Task<BlazorIdeDebugSession> StartAsync(BlazorDebugClient client, string projectDirectory, Action stop)
	{
		var session = new BlazorIdeDebugSession(client, projectDirectory, stop);
		client.Paused += session.OnPaused;
		client.Resumed += session.OnResumed;
		SD.MainThread.InvokeIfRequired(() => {
			SD.BookmarkManager.BookmarkAdded += session.OnBookmarkAdded;
			SD.BookmarkManager.BookmarkRemoved += session.OnBookmarkRemoved;
			foreach (var bookmark in SD.BookmarkManager.Bookmarks.Where(b => b is IBreakpointBookmark))
				((IBreakpointBookmark)bookmark).IsEnabledChanged += session.OnEnabledChanged;
		});
		try {
			foreach (var file in session.BreakpointFiles())
				await session.SyncFileAsync(file).ConfigureAwait(false);
			ExternalDebugSessions.Register(session);
			return session;
		} catch {
			await session.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	public bool IsPaused => client.IsPaused;
	public void Continue() => Run(client.ResumeAsync);
	public void StepInto() => Run(client.StepIntoAsync);
	public void StepOver() => Run(client.StepOverAsync);
	public void StepOut() => Run(client.StepOutAsync);
	public void Stop() => stop();

	static void Run(Func<System.Threading.CancellationToken, Task> command)
	{
		Task.Run(async () => {
			try { await command(default).ConfigureAwait(false); }
			catch (Exception ex) { LoggingService.Warn("Blazor debug command failed: " + ex.Message); }
		});
	}

	bool InProject(string file) =>
		file != null && Path.GetFullPath(file).StartsWith(projectDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

	/// <summary>The files of the project that have a breakpoint bookmark, enabled or not (a disabled one must still clear its line).</summary>
	List<string> BreakpointFiles() =>
		SD.MainThread.InvokeIfRequired(() => SD.BookmarkManager.Bookmarks
			.Where(b => b is IBreakpointBookmark && b.FileName != null && InProject(b.FileName.ToString()))
			.Select(b => b.FileName.ToString())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList());

	async Task SyncFileAsync(string file)
	{
		await syncGate.WaitAsync().ConfigureAwait(false);
		try {
			var lines = SD.MainThread.InvokeIfRequired(() => SD.BookmarkManager.Bookmarks
				.Where(b => b is IBreakpointBookmark { IsEnabled: true } && b.FileName != null && string.Equals(b.FileName.ToString(), file, StringComparison.OrdinalIgnoreCase))
				.Select(b => b.LineNumber)
				.ToList());
			await client.SetBreakpointsAsync(file, lines).ConfigureAwait(false);
		} finally {
			syncGate.Release();
		}
	}

	void SyncSoon(string file)
	{
		if (!InProject(file) || Volatile.Read(ref disposed) != 0)
			return;
		// Bookmark events fire inside the UI-thread change; read the settled state from the thread pool.
		Task.Run(async () => {
			try { await SyncFileAsync(file).ConfigureAwait(false); }
			catch (Exception ex) { LoggingService.Warn("Unable to update the Blazor breakpoints of '" + file + "': " + ex.Message); }
		});
	}

	void OnBookmarkAdded(object sender, BookmarkEventArgs e)
	{
		if (e.Bookmark is IBreakpointBookmark breakpoint) {
			breakpoint.IsEnabledChanged -= OnEnabledChanged;
			breakpoint.IsEnabledChanged += OnEnabledChanged;
			SyncSoon(e.Bookmark.FileName?.ToString());
		}
	}

	void OnBookmarkRemoved(object sender, BookmarkEventArgs e)
	{
		if (e.Bookmark is IBreakpointBookmark breakpoint) {
			breakpoint.IsEnabledChanged -= OnEnabledChanged;
			SyncSoon(e.Bookmark.FileName?.ToString());
		}
	}

	void OnEnabledChanged(object sender, EventArgs e) => SyncSoon((sender as SDBookmark)?.FileName?.ToString());

	void OnPaused(BlazorPauseLocation location)
	{
		SD.MainThread.InvokeAsyncAndForget(() =>
			SD.Debugger.JumpToCurrentLine(location.File, location.Line, location.Column, location.Line, location.Column + 1));
	}

	void OnResumed() => SD.MainThread.InvokeAsyncAndForget(() => SD.Debugger.RemoveCurrentLineMarker());

	public async ValueTask DisposeAsync()
	{
		if (System.Threading.Interlocked.Exchange(ref disposed, 1) != 0)
			return;
		ExternalDebugSessions.Unregister(this);
		client.Paused -= OnPaused;
		client.Resumed -= OnResumed;
		// Disposal also runs while the IDE exits, when the UI thread may no longer pump: never wait for it here. The registration
		// above and the client below are what must not be left behind; the bookmark handlers and the line marker die with the process.
		SD.MainThread.InvokeAsyncAndForget(() => {
			SD.BookmarkManager.BookmarkAdded -= OnBookmarkAdded;
			SD.BookmarkManager.BookmarkRemoved -= OnBookmarkRemoved;
			foreach (var bookmark in SD.BookmarkManager.Bookmarks.Where(b => b is IBreakpointBookmark))
				((IBreakpointBookmark)bookmark).IsEnabledChanged -= OnEnabledChanged;
			SD.Debugger.RemoveCurrentLineMarker();
		});
		await client.DisposeAsync().ConfigureAwait(false);
	}
}
