using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Debugging
{
	/// <summary>
	/// A Debug Adapter Protocol adapter to debug through, as an extension asks for it
	/// (<c>Shell().StartDebugAdapterAsync</c>). <see cref="Configuration"/> is the JSON object of the launch or attach request.
	/// </summary>
	public sealed record DebugAdapterRequest(string Name, string Executable, IReadOnlyList<string> Arguments, string Configuration)
	{
		public string Request { get; init; } = "launch";
		public string AdapterId { get; init; } = "opendevelop";
		public string WorkingDirectory { get; init; }
		public IReadOnlyDictionary<string, string> Environment { get; init; }
		/// <summary>The extensions of the files whose breakpoints the adapter gets; null for every file.</summary>
		public IReadOnlyList<string> BreakpointExtensions { get; init; }
	}

	/// <summary>Starts a debug adapter session; set by the debugger add-in, null without one.</summary>
	public static class DebugAdapters
	{
		/// <summary>Completes once the adapter accepted the configuration; it runs as the current <see cref="ExternalDebugSessions"/> session.</summary>
		public static Func<DebugAdapterRequest, Task> Starter { get; set; }
	}
}
