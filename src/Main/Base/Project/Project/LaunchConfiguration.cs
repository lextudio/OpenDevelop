using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>One entry of a VS Code compatible <c>.vscode/launch.json</c>. Only the properties the IDE acts on are kept.</summary>
	public sealed record LaunchConfiguration(
		string Name, string Type, string Request, string Program, IReadOnlyList<string> Args, IReadOnlyList<string> RuntimeArgs,
		string Cwd, IReadOnlyDictionary<string, string> Env, string Url, string File, string WebRoot, int Port)
	{
		public bool IsNode => Type is "node" or "pwa-node";
		public bool IsBrowser => Type is "chrome" or "pwa-chrome" or "msedge" or "pwa-msedge";
		public bool IsLaunch => string.Equals(Request, "launch", StringComparison.OrdinalIgnoreCase);
		public bool IsAttach => string.Equals(Request, "attach", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>Starts a browser configuration of launch.json (configuration, workspace root); registered by the add-in that can debug a page.</summary>
	public static class BrowserDebug
	{
		public static System.Func<LaunchConfiguration, string, System.Threading.Tasks.Task> Starter { get; set; }
	}

	/// <summary>
	/// Reads <c>.vscode/launch.json</c> of a folder workspace. Parsing only reads JSON (comments and trailing commas allowed, as
	/// in VS Code), so it is available in Restricted Mode; running a configuration needs the RunProgram capability.
	/// </summary>
	public static class LaunchConfigurations
	{
		/// <summary>The configuration F5 runs; the first usable one when null or unknown.</summary>
		public static string SelectedName { get; set; }

		public static string PathOf(string root) => Path.Combine(root, ".vscode", "launch.json");

		/// <summary>The configurations of the workspace in file order; empty with <paramref name="error"/> set when the file is unusable.</summary>
		public static IReadOnlyList<LaunchConfiguration> Load(string root, out string error)
		{
			error = null;
			string path = PathOf(root);
			if (!File.Exists(path))
				return Array.Empty<LaunchConfiguration>();
			try {
				using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions {
					CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
				});
				if (document.RootElement.ValueKind != JsonValueKind.Object
					|| !document.RootElement.TryGetProperty("configurations", out var list) || list.ValueKind != JsonValueKind.Array)
					return Array.Empty<LaunchConfiguration>();
				return list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Select(item => Read(item, root)).ToArray();
			} catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException) {
				error = "launch.json: " + ex.Message;
				return Array.Empty<LaunchConfiguration>();
			}
		}

		/// <summary>The configuration F5 should run: the selected one, else the first launch or attach configuration the IDE can run.</summary>
		public static LaunchConfiguration Choose(IReadOnlyList<LaunchConfiguration> configurations)
		{
			var selected = SelectedName == null ? null : configurations.FirstOrDefault(c => c.Name == SelectedName && IsRunnable(c));
			return selected ?? configurations.FirstOrDefault(IsRunnable);
		}

		public static bool IsRunnable(LaunchConfiguration c) => c.IsNode && c.IsLaunch && !string.IsNullOrEmpty(c.Program) || c.IsBrowser && c.IsLaunch && (!string.IsNullOrEmpty(c.Url) || !string.IsNullOrEmpty(c.File));

		static LaunchConfiguration Read(JsonElement item, string root)
		{
			string Text(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Expand(v.GetString(), root) : null;
			IReadOnlyList<string> Texts(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
				? v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => Expand(e.GetString(), root)).ToArray()
				: Array.Empty<string>();
			var env = new Dictionary<string, string>();
			if (item.TryGetProperty("env", out var envValue) && envValue.ValueKind == JsonValueKind.Object)
				foreach (var property in envValue.EnumerateObject())
					if (property.Value.ValueKind == JsonValueKind.String)
						env[property.Name] = Expand(property.Value.GetString(), root);
			int port = item.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var number) ? number : 0;
			return new LaunchConfiguration(Text("name") ?? "(unnamed)", Text("type"), Text("request"), Text("program"), Texts("args"), Texts("runtimeArgs"),
				Text("cwd"), env, Text("url"), Text("file"), Text("webRoot"), port);
		}

		/// <summary>Expands the variables of VS Code that make sense for a folder workspace: workspaceFolder, workspaceFolderBasename, env:NAME.</summary>
		public static string Expand(string value, string root)
		{
			if (string.IsNullOrEmpty(value) || value.IndexOf("${", StringComparison.Ordinal) < 0)
				return value;
			string folder = Path.TrimEndingDirectorySeparator(root);
			value = value.Replace("${workspaceFolder}", folder).Replace("${workspaceRoot}", folder)
				.Replace("${workspaceFolderBasename}", Path.GetFileName(folder)).Replace("${/}", Path.DirectorySeparatorChar.ToString());
			int start;
			while ((start = value.IndexOf("${env:", StringComparison.Ordinal)) >= 0) {
				int end = value.IndexOf('}', start);
				if (end < 0)
					break;
				string name = value.Substring(start + 6, end - start - 6);
				value = value.Substring(0, start) + (Environment.GetEnvironmentVariable(name) ?? "") + value.Substring(end + 1);
			}
			return value;
		}
	}
}
