using System;
using System.Threading.Tasks;
using ICSharpCode.Core;

namespace ICSharpCode.AspNetCore.AddIn;

/// <summary>A running debug browser plus the throw-away profile directory it owns.</summary>
internal sealed class IsolatedBrowserSession : IAsyncDisposable
{
	readonly BlazorBrowserDebugRuntime runtime;
	readonly string profileDirectory;

	public IsolatedBrowserSession(BlazorBrowserDebugRuntime runtime, string profileDirectory)
	{
		this.runtime = runtime;
		this.profileDirectory = profileDirectory;
	}

	/// <summary>Completes when the browser's DevTools connection ends, for example because the user closed the browser.</summary>
	public Task Closed => runtime.Closed;

	/// <summary>The IDE side of the debug session (breakpoints, pause display); released before the browser goes away.</summary>
	public IAsyncDisposable Debugger { get; set; }

	/// <summary>The page connection the debugger runs on.</summary>
	public BrowserDebugSession Session => runtime.Session;

	public async ValueTask DisposeAsync()
	{
		try {
			if (Debugger is { } debugger)
				try { await debugger.DisposeAsync().ConfigureAwait(false); } catch { }
			await runtime.DisposeAsync().ConfigureAwait(false);
		} finally { await DeleteProfileAsync(profileDirectory).ConfigureAwait(false); }
	}

	public static async Task DeleteProfileAsync(string directory)
	{
		if (!await BrowserProfileDirectory.DeleteAsync(directory).ConfigureAwait(false))
			LoggingService.Warn("The profile of the debug browser could not be deleted: " + directory);
	}
}
