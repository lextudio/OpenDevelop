using System;
using System.Diagnostics;
using System.IO;

namespace ICSharpCode.AspNetCore
{
	public static class AspNetCoreLaunchCommand
	{
		/// <summary>
		/// The start info for one launch. Under a debugger a <c>Project</c> profile runs <paramref name="outputAssembly"/> directly (see
		/// <see cref="Create"/>), and a missing assembly is an error rather than a silent fall back to <c>dotnet run</c>, which would hang
		/// under the debugger; any other launch keeps <c>dotnet run</c>.
		/// </summary>
		public static ProcessStartInfo CreateForLaunch(string projectFileName, AspNetCoreLaunchProfile profile, string outputAssembly, bool underDebugger)
		{
			if (profile == null) throw new ArgumentNullException(nameof(profile));
			if (!underDebugger || !string.Equals(profile.CommandName, "Project", StringComparison.OrdinalIgnoreCase))
				return Create(projectFileName, profile);
			if (string.IsNullOrEmpty(outputAssembly) || !File.Exists(outputAssembly))
				throw new InvalidOperationException("The project's output assembly was not found; build the project before debugging it.");
			return Create(projectFileName, profile, debugAssembly: outputAssembly);
		}

		/// <param name="debugAssembly">
		/// The built assembly of the project when a debugger launches it. The debugger runs the program itself (<c>dotnet &lt;assembly&gt;</c>);
		/// handing it <c>dotnet run</c> instead would debug the SDK's launcher, and the server it spawns inherits the debugger's
		/// pause-at-startup setting and never starts.
		/// </param>
		public static ProcessStartInfo Create(string projectFileName, AspNetCoreLaunchProfile profile, bool noBuild = true, string debugAssembly = null)
		{
			if (string.IsNullOrWhiteSpace(projectFileName)) throw new ArgumentException("A project file is required.", nameof(projectFileName));
			if (profile == null) throw new ArgumentNullException(nameof(profile));
			var projectFile = Path.GetFullPath(projectFileName);
			var projectDirectory = Path.GetDirectoryName(projectFile)!;
			var info = new ProcessStartInfo { UseShellExecute = false };
			if (string.Equals(profile.CommandName, "Project", StringComparison.OrdinalIgnoreCase)) {
				info.WorkingDirectory = ResolveDirectory(projectDirectory, profile.WorkingDirectory);
				if (!string.IsNullOrWhiteSpace(debugAssembly)) {
					info.FileName = Path.GetFullPath(debugAssembly);
					foreach (var argument in SplitArguments(profile.CommandLineArgs)) info.ArgumentList.Add(argument);
					foreach (var variable in profile.EnvironmentVariables) info.Environment[variable.Key] = variable.Value;
					if (!info.Environment.ContainsKey("ASPNETCORE_URLS") && !string.IsNullOrWhiteSpace(profile.ApplicationUrl)) info.Environment["ASPNETCORE_URLS"] = profile.ApplicationUrl;
					return info;
				}
				info.FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet";
				info.ArgumentList.Add("run");
				if (noBuild) info.ArgumentList.Add("--no-build");
				info.ArgumentList.Add("--project");
				info.ArgumentList.Add(projectFile);
				if (!string.IsNullOrWhiteSpace(profile.CommandLineArgs)) {
					info.ArgumentList.Add("--");
					foreach (var argument in SplitArguments(profile.CommandLineArgs)) info.ArgumentList.Add(argument);
				}
			} else if (string.Equals(profile.CommandName, "Executable", StringComparison.OrdinalIgnoreCase)) {
				if (string.IsNullOrWhiteSpace(profile.ExecutablePath)) throw new InvalidOperationException($"Launch profile '{profile.Name}' has no executablePath.");
				info.FileName = ResolvePath(projectDirectory, profile.ExecutablePath);
				info.WorkingDirectory = ResolveDirectory(projectDirectory, profile.WorkingDirectory);
				foreach (var argument in SplitArguments(profile.CommandLineArgs)) info.ArgumentList.Add(argument);
			} else {
				throw new NotSupportedException($"Launch profile commandName '{profile.CommandName}' is not supported. Use Project or Executable.");
			}
			foreach (var variable in profile.EnvironmentVariables) info.Environment[variable.Key] = variable.Value;
			if (!info.Environment.ContainsKey("ASPNETCORE_URLS") && !string.IsNullOrWhiteSpace(profile.ApplicationUrl)) info.Environment["ASPNETCORE_URLS"] = profile.ApplicationUrl;
			return info;
		}

		// launchSettings uses command-line text, not an argv array. This covers the quoting rules
		// used by the SDK templates without invoking a shell.
		static string[] SplitArguments(string text)
		{
			if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
			var result = new System.Collections.Generic.List<string>();
			var current = new System.Text.StringBuilder();
			var quoted = false;
			for (var i = 0; i < text.Length; i++) {
				var c = text[i];
				if (c == '"') { quoted = !quoted; continue; }
				if (char.IsWhiteSpace(c) && !quoted) { if (current.Length > 0) { result.Add(current.ToString()); current.Clear(); } continue; }
				current.Append(c);
			}
			if (quoted) throw new FormatException("Unterminated quote in commandLineArgs.");
			if (current.Length > 0) result.Add(current.ToString());
			return result.ToArray();
		}

		static string ResolvePath(string baseDirectory, string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path));
		static string ResolveDirectory(string projectDirectory, string configured) => string.IsNullOrWhiteSpace(configured) ? projectDirectory : ResolvePath(projectDirectory, configured);
	}
}
