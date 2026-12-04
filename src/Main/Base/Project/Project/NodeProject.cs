using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ICSharpCode.SharpDevelop.LanguageServices.Lsp;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>One entry of the "scripts" object of a package.json.</summary>
	public sealed record NodeScript(string Name, string Command);

	/// <summary>
	/// What the IDE knows about a Node/TypeScript folder workspace: the contents of its package.json and whether it has
	/// a tsconfig.json. Reading it only parses JSON; nothing here runs workspace code, so it is available in Restricted Mode.
	/// Running a script is a separate step and demands <see cref="TrustCapability.RunProgram"/>.
	/// </summary>
	public sealed class NodeProject
	{
		static readonly JsonDocumentOptions Lenient = new JsonDocumentOptions {
			AllowTrailingCommas = true,
			CommentHandling = JsonCommentHandling.Skip
		};

		NodeProject(string root)
		{
			Root = root;
		}

		public string Root { get; }

		/// <summary>The package.json path, or null when the folder only has a tsconfig.json.</summary>
		public string PackageJsonPath { get; private set; }

		public string TsConfigPath { get; private set; }

		public string Name { get; private set; }

		public string Version { get; private set; }

		/// <summary>"module" or "commonjs" (the package.json "type" field); null when unset.</summary>
		public string ModuleType { get; private set; }

		/// <summary>The "main" entry, as written.</summary>
		public string Main { get; private set; }

		/// <summary>The package manager: npm, pnpm, yarn or bun.</summary>
		public string PackageManager { get; private set; } = "npm";

		/// <summary>The scripts in file order.</summary>
		public IReadOnlyList<NodeScript> Scripts { get; private set; } = Array.Empty<NodeScript>();

		/// <summary>Set when package.json could not be read; the project still loads, with no scripts.</summary>
		public string Error { get; private set; }

		/// <summary>Loads the project in <paramref name="root"/>; null when it has neither package.json nor tsconfig.json.</summary>
		public static NodeProject Load(string root)
		{
			if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
				return null;
			string packageJson = Path.Combine(root, "package.json");
			string tsConfig = Path.Combine(root, "tsconfig.json");
			bool hasPackage = File.Exists(packageJson);
			bool hasTsConfig = File.Exists(tsConfig);
			if (!hasPackage && !hasTsConfig)
				return null;
			var project = new NodeProject(root) {
				PackageJsonPath = hasPackage ? packageJson : null,
				TsConfigPath = hasTsConfig ? tsConfig : null,
			};
			if (hasPackage)
				project.ReadPackageJson(packageJson);
			project.PackageManager = DetectPackageManager(root, project.packageManagerField);
			return project;
		}

		string packageManagerField;

		void ReadPackageJson(string path)
		{
			try {
				using var document = JsonDocument.Parse(File.ReadAllText(path), Lenient);
				if (document.RootElement.ValueKind != JsonValueKind.Object) {
					Error = "package.json is not a JSON object.";
					return;
				}
				var element = document.RootElement;
				Name = ReadString(element, "name");
				Version = ReadString(element, "version");
				Main = ReadString(element, "main");
				ModuleType = ReadString(element, "type");
				packageManagerField = ReadString(element, "packageManager");
				if (element.TryGetProperty("scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Object) {
					Scripts = scripts.EnumerateObject()
						.Where(p => p.Value.ValueKind == JsonValueKind.String)
						.Select(p => new NodeScript(p.Name, p.Value.GetString()))
						.ToArray();
				}
			} catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException) {
				Error = ex.Message;
			}
		}

		static string ReadString(JsonElement element, string name) =>
			element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

		/// <summary>The "packageManager" field ("pnpm@9.1.0") wins; otherwise the lock file; otherwise npm.</summary>
		internal static string DetectPackageManager(string root, string packageManagerField)
		{
			if (!string.IsNullOrEmpty(packageManagerField)) {
				string name = packageManagerField.Split('@')[0];
				if (name is "npm" or "pnpm" or "yarn" or "bun")
					return name;
			}
			if (File.Exists(Path.Combine(root, "pnpm-lock.yaml")))
				return "pnpm";
			if (File.Exists(Path.Combine(root, "yarn.lock")))
				return "yarn";
			if (File.Exists(Path.Combine(root, "bun.lock")) || File.Exists(Path.Combine(root, "bun.lockb")))
				return "bun";
			return "npm";
		}
	}

	/// <summary>
	/// Finds the Node executable. Same sources as <see cref="NpmLanguageServerLocator"/>: the <c>OD_NODE_BIN</c> override,
	/// then PATH, then the <c>bin</c> folder next to each known npm global root (Homebrew, nvm, ...). The first match wins;
	/// versions are not compared or ranked.
	/// </summary>
	public static class NodeRuntimeLocator
	{
		public const string OverrideVariable = "OD_NODE_BIN";

		public static string TryFindNode()
		{
			string configured = Environment.GetEnvironmentVariable(OverrideVariable);
			if (!string.IsNullOrEmpty(configured) && File.Exists(configured))
				return configured;
			string name = OperatingSystem.IsWindows() ? "node.exe" : "node";
			foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)) {
				if (string.IsNullOrEmpty(directory))
					continue;
				string candidate = Path.Combine(directory, name);
				if (File.Exists(candidate))
					return candidate;
			}
			foreach (string globalRoot in NpmLanguageServerLocator.NpmGlobalRoots()) {
				// <prefix>/lib/node_modules -> <prefix>/bin/node
				string prefix = Directory.GetParent(globalRoot)?.Parent?.FullName;
				if (prefix == null)
					continue;
				string candidate = Path.Combine(prefix, "bin", name);
				if (File.Exists(candidate))
					return candidate;
			}
			return null;
		}
	}
}
