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

		/// <summary>
		/// The whole entry as JSON, its variables not expanded yet (<see cref="LaunchConfigurations.ExpandJson"/>), for a
		/// debugger that takes properties the IDE does not read; null when the configuration did not come from launch.json.
		/// </summary>
		public string Json { get; init; }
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

		/// <summary>
		/// The configuration F5 should run: the selected one, else the first one the IDE can run (<paramref name="canRun"/>, by
		/// default <see cref="IsRunnable"/>).
		/// </summary>
		public static LaunchConfiguration Choose(IReadOnlyList<LaunchConfiguration> configurations, Func<LaunchConfiguration, bool> canRun = null)
		{
			canRun ??= IsRunnable;
			var selected = SelectedName == null ? null : configurations.FirstOrDefault(c => c.Name == SelectedName && canRun(c));
			return selected ?? configurations.FirstOrDefault(canRun);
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
				Text("cwd"), env, Text("url"), Text("file"), Text("webRoot"), port) { Json = JsonSerializer.Serialize(item) };
		}

		/// <summary>
		/// <paramref name="json"/> (a configuration's <see cref="LaunchConfiguration.Json"/>) with <see cref="Expand"/> applied to
		/// every string value, at any depth; property names are kept.
		/// </summary>
		public static string ExpandJson(string json, string root)
		{
			var node = System.Text.Json.Nodes.JsonNode.Parse(json ?? "{}");
			ExpandStrings(node, root);
			return node?.ToJsonString() ?? "null";
		}

		// Replaces string values in place; containers keep their identity, since a node cannot be given a second parent.
		static void ExpandStrings(System.Text.Json.Nodes.JsonNode node, string root)
		{
			if (node is System.Text.Json.Nodes.JsonObject obj) {
				foreach (var key in obj.Select(p => p.Key).ToArray()) {
					if (IsString(obj[key]))
						obj[key] = Expand(obj[key].GetValue<string>(), root);
					else
						ExpandStrings(obj[key], root);
				}
			} else if (node is System.Text.Json.Nodes.JsonArray array) {
				for (int i = 0; i < array.Count; i++) {
					if (IsString(array[i]))
						array[i] = Expand(array[i].GetValue<string>(), root);
					else
						ExpandStrings(array[i], root);
				}
			}
		}

		static bool IsString(System.Text.Json.Nodes.JsonNode node) => node is System.Text.Json.Nodes.JsonValue value && value.GetValueKind() == JsonValueKind.String;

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
