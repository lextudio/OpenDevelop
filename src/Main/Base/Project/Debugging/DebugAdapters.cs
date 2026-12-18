using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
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

		/// <summary>
		/// The host's own checks of what an extension sent (ArgumentException): an extension's library validates the launch
		/// too, but an add-in host connection is not trusted to have done so.
		/// </summary>
		public void Validate()
		{
			if (string.IsNullOrWhiteSpace(Name))
				throw new ArgumentException("A debug session needs a name.");
			if (string.IsNullOrWhiteSpace(Executable) || !Path.IsPathFullyQualified(Executable))
				throw new ArgumentException("A debug adapter's executable must be a full path: " + Executable);
			if (Arguments == null || Arguments.Any(a => a == null))
				throw new ArgumentException("A debug adapter's arguments cannot be null.");
			if (Request != "launch" && Request != "attach")
				throw new ArgumentException("A debug adapter is started with \"launch\" or \"attach\", not " + Request + ".");
			if (string.IsNullOrWhiteSpace(AdapterId))
				throw new ArgumentException("A debug adapter needs an adapter id.");
			if (!string.IsNullOrEmpty(WorkingDirectory) && !Path.IsPathFullyQualified(WorkingDirectory))
				throw new ArgumentException("A debug adapter's working directory must be a full path: " + WorkingDirectory);
			if (Environment != null && Environment.Any(e => string.IsNullOrEmpty(e.Key) || e.Value == null))
				throw new ArgumentException("A debug adapter's environment has an empty name or a null value.");
			if (BreakpointExtensions != null && BreakpointExtensions.Any(e => string.IsNullOrEmpty(e) || e[0] != '.' || e.Length < 2))
				throw new ArgumentException("Breakpoint extensions start with a dot, such as \".py\".");
			JsonNode configuration;
			try {
				configuration = JsonNode.Parse(Configuration ?? "");
			} catch (System.Text.Json.JsonException ex) {
				throw new ArgumentException("A debug configuration is not JSON: " + ex.Message);
			}
			if (configuration is not JsonObject)
				throw new ArgumentException("A debug configuration must be a JSON object.");
		}
	}

	/// <summary>Starts a debug adapter session; set by the debugger add-in, null without one.</summary>
	public static class DebugAdapters
	{
		/// <summary>Completes once the adapter accepted the configuration; it runs as the current <see cref="ExternalDebugSessions"/> session.</summary>
		public static Func<DebugAdapterRequest, Task> Starter { get; set; }
	}
}
