using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace Debugger.AddIn.PackagedApp
{
	/// <summary>
	/// The Windows App Development CLI (<c>winapp</c>, winget id Microsoft.WinAppCli). It registers a
	/// project's output as a loose-layout development package and activates it, so the process has the
	/// package identity a packaged WinUI app needs. This class only finds it, reads its version, builds
	/// its command line and reads its JSON answer; it starts nothing itself.
	/// </summary>
	public static class WinAppCli
	{
		/// <summary>The oldest version whose <c>run --detach --json --arch</c> behaviour was checked.</summary>
		public static readonly Version MinimumVersion = new Version(0, 8, 0);

		public const string InstallCommand = "winget install --id Microsoft.WinAppCli --source winget";

		/// <summary>The first winapp.exe in <paramref name="directories"/>, searched in order.</summary>
		public static string FindExecutable(IEnumerable<string> directories)
		{
			foreach (string directory in directories ?? Enumerable.Empty<string>()) {
				if (string.IsNullOrWhiteSpace(directory))
					continue;
				try {
					string candidate = Path.Combine(directory.Trim().Trim('"'), "winapp.exe");
					if (File.Exists(candidate))
						return candidate;
				} catch (ArgumentException) {
					// a malformed PATH entry
				}
			}
			return null;
		}

		/// <summary>PATH entries, then the per-user WindowsApps folder winget puts the app execution alias in.</summary>
		public static IEnumerable<string> DefaultSearchDirectories()
		{
			string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
			foreach (string entry in path.Split(Path.PathSeparator))
				yield return entry;
			string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
			if (!string.IsNullOrEmpty(local))
				yield return Path.Combine(local, "Microsoft", "WindowsApps");
		}

		/// <summary>
		/// The version in the output of <c>winapp --version</c>: the last dotted number, because the CLI prints
		/// a banner and a telemetry notice before it. Null when there is none.
		/// </summary>
		public static Version ParseVersion(string output)
		{
			if (string.IsNullOrEmpty(output))
				return null;
			Match last = null;
			foreach (Match match in Regex.Matches(output, @"\b\d+\.\d+\.\d+(?:\.\d+)?\b"))
				last = match;
			return last != null && Version.TryParse(last.Value, out var version) ? version : null;
		}

		/// <summary>Maps a project platform ("x64", "ARM64", "AnyCPU", ...) to winapp's --arch, or null to omit it.</summary>
		public static string ToArchitecture(string platform)
		{
			switch (platform?.Trim().ToLowerInvariant()) {
				case "x64": return "x64";
				case "arm64": return "arm64";
				case "x86": return "x86";
				default: return null;
			}
		}

		/// <summary>
		/// <c>run &lt;project&gt; [--arch a] -c &lt;configuration&gt; --detach --json</c>. winapp builds the project itself;
		/// --detach returns once the app is started and --json prints its process id. With <paramref name="launch"/> false it passes --no-launch instead: build and register only, and --json prints just the app user model id (the caller starts the app itself, suspended for a debugger).
		/// </summary>
		public static IReadOnlyList<string> BuildRunArguments(string projectFile, string configuration, string platform, bool launch = true)
		{
			var arguments = new List<string> { "run", projectFile };
			string architecture = ToArchitecture(platform);
			if (architecture != null) {
				arguments.Add("--arch");
				arguments.Add(architecture);
			}
			if (!string.IsNullOrWhiteSpace(configuration)) {
				arguments.Add("--configuration");
				arguments.Add(configuration);
			}
			arguments.Add(launch ? "--detach" : "--no-launch");
			arguments.Add("--json");
			return arguments;
		}

		public sealed class RunResult
		{
			public int? ProcessId { get; init; }
			public string AppUserModelId { get; init; }
			public string Error { get; init; }
		}

		/// <summary>
		/// The JSON object at the end of the output of <c>run --json</c>. The build's own output precedes it on
		/// the same stream, so the last line that opens an object starts it. Null when there is no JSON.
		/// </summary>
		public static RunResult ParseRunOutput(string output)
		{
			if (string.IsNullOrWhiteSpace(output))
				return null;
			string normalized = output.Replace("\r\n", "\n");
			int start = normalized.StartsWith("{", StringComparison.Ordinal) && normalized.LastIndexOf("\n{", StringComparison.Ordinal) < 0
				? 0
				: normalized.LastIndexOf("\n{", StringComparison.Ordinal) + 1;
			if (start < 0 || start >= normalized.Length || normalized[start] != '{')
				return null;
			try {
				using (var document = JsonDocument.Parse(normalized.Substring(start))) {
					var root = document.RootElement;
					return new RunResult {
						ProcessId = root.TryGetProperty("ProcessId", out var pid) && pid.ValueKind == JsonValueKind.Number ? pid.GetInt32() : null,
						AppUserModelId = root.TryGetProperty("AUMID", out var aumid) && aumid.ValueKind == JsonValueKind.String ? aumid.GetString() : null,
						Error = root.TryGetProperty("Error", out var error) && error.ValueKind == JsonValueKind.String ? error.GetString() : null
					};
				}
			} catch (JsonException) {
				return null;
			}
		}
	}
}
