// Copyright (c) LeXtudio Inc.
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ICSharpCode.Core
{
	/// <summary>
	/// The Keystone Shell product this host runs as (doc/technotes/keystone-shell.md), read from <c>product.json</c> in the
	/// application's root folder. Without that file <see cref="Current"/> is null and the host is OpenDevelop.
	/// </summary>
	public sealed class ShellProduct
	{
		public const string FileName = "product.json";
		public const int SupportedSchema = 1;

		/// <summary>The running product, or null in OpenDevelop.</summary>
		public static ShellProduct Current { get; private set; }

		/// <summary>The name shown to the user: the product's, or OpenDevelop.</summary>
		public static string DisplayName => Current?.Name ?? "OpenDevelop";

		/// <summary>Whether solutions, and with them MSBuild, NuGet and Roslyn, are available.</summary>
		public static bool SupportsProjects => Current == null;

		public string Id { get; private set; }
		public string Name { get; private set; }
		public string Version { get; private set; }
		public string Publisher { get; private set; }
		/// <summary>Full path of the product's icon (PNG).</summary>
		public string Icon { get; private set; }
		public IReadOnlyCollection<string> Parts { get; private set; }
		/// <summary>Identities of the extensions that load.</summary>
		public IReadOnlyCollection<string> Extensions { get; private set; }
		public bool UserExtensions { get; private set; }
		/// <summary>A GitHub "latest release" endpoint, or null for no update check.</summary>
		public Uri Updates { get; private set; }

		/// <summary>Reads <see cref="Current"/>; called once, before anything of the host is shown or loaded.</summary>
		/// <exception cref="InvalidDataException">The file exists but is not a valid product.</exception>
		public static void Initialize(string applicationRootPath)
		{
			string file = Path.Combine(applicationRootPath, FileName);
			Current = File.Exists(file) ? Parse(File.ReadAllText(file), applicationRootPath) : null;
		}

		/// <summary>Reads a product definition whose files are in <paramref name="directory"/>.</summary>
		public static ShellProduct Parse(string json, string directory)
		{
			JsonDocument document;
			try {
				document = JsonDocument.Parse(json);
			} catch (JsonException ex) {
				throw new InvalidDataException(FileName + " is not valid JSON: " + ex.Message, ex);
			}
			using (document) {
				JsonElement root = document.RootElement;
				if (root.ValueKind != JsonValueKind.Object)
					throw new InvalidDataException(FileName + " must hold one JSON object.");
				string name = Required(root, "name");
				if (!root.TryGetProperty("schema", out JsonElement schema) || schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int number) || number != SupportedSchema)
					throw new InvalidDataException(name + ": this host reads only schema " + SupportedSchema + " of " + FileName + ".");
				string id = Required(root, "id");
				// It names the settings folder, so it must not leave the folder it is put in.
				if (!Regex.IsMatch(id, @"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$"))
					throw new InvalidDataException(name + ": \"id\" must be a reverse DNS name such as com.example.product.");
				string workspace = Optional(root, "workspace") ?? "none";
				if (workspace != "none")
					throw new InvalidDataException(name + ": this host supports only \"workspace\": \"none\".");
				string updates = Optional(root, "updates");
				if (updates != null && !(Uri.TryCreate(updates, UriKind.Absolute, out Uri parsed) && parsed.Scheme == Uri.UriSchemeHttps))
					throw new InvalidDataException(name + ": \"updates\" must be an https address.");
				List<string> parts = Strings(root, "parts");
				string unknown = parts.FirstOrDefault(p => !ShellProductParts.IsKnown(p));
				if (unknown != null)
					throw new InvalidDataException(name + ": this host has no part \"" + unknown + "\".");
				List<string> extensions = Strings(root, "extensions");
				if (extensions.Count == 0)
					throw new InvalidDataException(name + ": \"extensions\" must name at least one extension.");
				return new ShellProduct {
					Id = id,
					Name = name,
					Version = Required(root, "version"),
					Publisher = Required(root, "publisher"),
					Icon = Path.Combine(directory, Required(root, "icon")),
					Parts = new HashSet<string>(parts, StringComparer.Ordinal),
					Extensions = new HashSet<string>(extensions, StringComparer.Ordinal),
					UserExtensions = root.TryGetProperty("userExtensions", out JsonElement user) && user.ValueKind == JsonValueKind.True,
					Updates = updates == null ? null : new Uri(updates),
				};
			}
		}

		static string Optional(JsonElement root, string property)
		{
			if (!root.TryGetProperty(property, out JsonElement value))
				return null;
			if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
				throw new InvalidDataException(FileName + ": \"" + property + "\" must be a non-empty string.");
			return value.GetString();
		}

		static string Required(JsonElement root, string property)
			=> Optional(root, property) ?? throw new InvalidDataException(FileName + ": \"" + property + "\" is missing.");

		static List<string> Strings(JsonElement root, string property)
		{
			var result = new List<string>();
			if (!root.TryGetProperty(property, out JsonElement value))
				return result;
			if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String))
				throw new InvalidDataException(FileName + ": \"" + property + "\" must be a list of strings.");
			result.AddRange(value.EnumerateArray().Select(e => e.GetString()));
			return result;
		}

		public bool HasPart(string part) => Parts.Contains(part);

		/// <summary>Whether an add-in found in the product's folders loads: the host's own, one behind an enabled part, or a listed one.</summary>
		public bool Loads(AddIn addIn)
			=> addIn.Manifest.Identities.Keys.Any(id => ShellProductParts.IsHost(id) || Extensions.Contains(id)
				|| Parts.Any(part => ShellProductParts.AddInOf(part) == id))
				|| (UserExtensions && !addIn.IsPreinstalled);

		/// <summary>Whether an item contributed to the add-in tree is part of the product. Only the host's own UI is ever left out.</summary>
		public bool Shows(AddIn addIn, string path, string id)
			=> !addIn.Manifest.Identities.Keys.Any(ShellProductParts.IsHost)
				|| !ShellProductParts.IsHostUI(path)
				|| ShellProductParts.Shows(Parts, path + "/" + id);
	}

	/// <summary>What each part of the standard is in this host: the only place that maps part names to add-in tree paths.</summary>
	static class ShellProductParts
	{
		const string Menu = "/SharpDevelop/Workbench/MainMenu";
		const string Options = "/SharpDevelop/Dialogs/OptionsDialog";

		// The items of the host's UI every product has.
		static readonly string[] always = {
			Menu + "/File", Menu + "/File/Exit",
			Menu + "/View", Menu + "/View/ICSharpCode.SharpDevelop.Commands.MainPadsMenuAnchor", Menu + "/View/ViewItemsSeparator", Menu + "/View/FullScreen",
			Menu + "/Window", Menu + "/Window/ResetWindowLayout",
			Menu + "/Help", Menu + "/Help/About",
		};

		static readonly Dictionary<string, string[]> parts = new Dictionary<string, string[]>(StringComparer.Ordinal) {
			["options"] = new[] {
				Menu + "/Tools", Menu + "/Tools/Options",
				Options + "/UIOptions", Options + "/UIOptions/SelectCulture", Options + "/UIOptions/Keyboard",
			},
			["themes"] = new[] { Options + "/UIOptions/IdeTheme", Options + "/UIOptions/SelectStyle" },
			["output"] = new[] {
				"/SharpDevelop/Workbench/Pads/OutputPad", Options + "/UIOptions/OutputWindowOptions",
				"/SharpDevelop/Pads/CompilerMessageView/",
			},
			["terminal"] = Array.Empty<string>(),
		};

		// Host UI is hidden unless a part shows it. Everything else the host contributes (services, conditions, icons) is not UI.
		static readonly string[] uiRoots = {
			Menu, Options, "/SharpDevelop/Workbench/ToolBar", "/SharpDevelop/Workbench/Pads", "/SharpDevelop/Workbench/OpenFileTab",
			"/SharpDevelop/Workbench/DisplayBindings", "/SharpDevelop/Workbench/Autostart", "/SharpDevelop/Workbench/Tools", "/SharpDevelop/Pads",
			"/SharpDevelop/ViewContent", "/SharpDevelop/EntityContextMenu", "/OpenDevelop/Extensibility/Startup",
		};

		public static bool IsKnown(string part) => parts.ContainsKey(part);

		/// <summary>The identities of the host's three manifests.</summary>
		public static bool IsHost(string identity)
			=> identity == "SharpDevelop" || identity == "OpenDevelop.Shell" || identity == "OpenDevelop.Workbench";

		/// <summary>The add-in that provides a part, or null when the host itself does.</summary>
		public static string AddInOf(string part) => part == "terminal" ? "OpenDevelop.Terminal" : null;

		public static bool IsHostUI(string path)
			=> uiRoots.Any(root => path.StartsWith(root, StringComparison.Ordinal));

		public static bool Shows(IEnumerable<string> enabled, string item)
			=> always.Concat(enabled.SelectMany(part => parts[part]))
				.Any(shown => shown.EndsWith('/') ? item.StartsWith(shown, StringComparison.Ordinal) : item == shown);
	}
}
