using System;
using System.IO;
using System.Threading.Tasks;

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

	public async ValueTask DisposeAsync()
	{
		try { await runtime.DisposeAsync().ConfigureAwait(false); }
		finally { DeleteProfile(profileDirectory); }
	}

	public static void DeleteProfile(string directory)
	{
		if (!string.IsNullOrWhiteSpace(directory))
			try { Directory.Delete(directory, recursive: true); } catch { }
	}
}
