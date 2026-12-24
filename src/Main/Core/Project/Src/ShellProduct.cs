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

		/// <summary>Whether a folder can be opened: in OpenDevelop, and in a product with the part "folders".</summary>
		public static bool SupportsFolders => Current == null || Current.HasPart("folders");

		/// <summary>Whether assemblies open as projects to read, with the C# language service but no solution: in OpenDevelop, and in a product with the part "decompiler".</summary>
		public static bool SupportsDecompiledProjects => Current == null || Current.HasPart("decompiler");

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
				if (workspace is not ("none" or "folder"))
					throw new InvalidDataException(name + ": this host supports only \"workspace\": \"none\" or \"folder\".");
				string updates = Optional(root, "updates");
				if (updates != null && !(Uri.TryCreate(updates, UriKind.Absolute, out Uri parsed) && parsed.Scheme == Uri.UriSchemeHttps))
					throw new InvalidDataException(name + ": \"updates\" must be an https address.");
				List<string> parts = Strings(root, "parts");
				string unknown = parts.FirstOrDefault(p => !ShellProductParts.IsKnown(p));
				if (unknown != null)
					throw new InvalidDataException(name + ": this host has no part \"" + unknown + "\".");
				if (parts.Contains("folders") && workspace != "folder")
					throw new InvalidDataException(name + ": the part \"folders\" needs \"workspace\": \"folder\".");
				// The tree opens files, and without the editor nothing can show them.
				if (parts.Contains("folders") && !parts.Contains("editor"))
					throw new InvalidDataException(name + ": the part \"folders\" needs the part \"editor\".");
				// Decompiled code shows in the editor.
				if (parts.Contains("decompiler") && !parts.Contains("editor"))
					throw new InvalidDataException(name + ": the part \"decompiler\" needs the part \"editor\".");
				List<string> extensions = Strings(root, "extensions");
				if (extensions.Count == 0 && !parts.Any(ShellProductParts.IsFeature))
					throw new InvalidDataException(name + ": \"extensions\" must name at least one extension, unless a part such as \"decompiler\" is the product's feature.");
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

		/// <summary>The parts of the standard this product leaves out, which an extension's <c>ShellPart</c> constraint reads.</summary>
		public IReadOnlyList<string> AbsentParts => ShellProductParts.Standard.Where(part => !Parts.Contains(part)).ToList();

		/// <summary>Whether an add-in found in the product's folders loads: the host's own, one behind an enabled part, or a listed one.</summary>
		public bool Loads(AddIn addIn)
			=> addIn.Manifest.Identities.Keys.Any(id => ShellProductParts.IsHost(id) || Extensions.Contains(id)
				|| Parts.Any(part => ShellProductParts.AddInsOf(part).Contains(id)))
				|| (UserExtensions && !addIn.IsPreinstalled);

		/// <summary>Whether an item contributed to the add-in tree is part of the product. Only UI of the host and of the parts' add-ins is ever left out.</summary>
		public bool Shows(AddIn addIn, string path, string id)
			=> !ShellProductParts.NeedsProjects(id) && (!addIn.Manifest.Identities.Keys.Any(ShellProductParts.IsHost)
				|| !ShellProductParts.IsHostUI(path)
				|| ShellProductParts.Shows(Parts, path + "/" + id)
				|| extensionMenus.Contains(path + "/" + id));

		/// <summary>
		/// Whether a listed extension loads without an add-in it depends on that the product does not have at all: what it
		/// uses that add-in for (Run with Profiler in the Unit Tests pad, say) has no place in the product. An add-in the
		/// product lists is never waived, and neither is one that is there in another version.
		/// </summary>
		public bool Waives(AddIn addIn, string dependency)
			=> addIn.Manifest.Identities.Keys.Any(Extensions.Contains) && !Extensions.Contains(dependency)
				&& !Parts.Any(part => ShellProductParts.AddInsOf(part).Contains(dependency));

		readonly HashSet<string> extensionMenus = new HashSet<string>(StringComparer.Ordinal);

		/// <summary>
		/// Shows the host's top-level menus that the listed extensions put items into, though no part lists them: an
		/// extension's own items appear whenever their menu exists, and a menu of the host exists only for them. The host's
		/// own items in such a menu stay hidden. Called with the add-ins that load, before any of them enters the tree.
		/// </summary>
		public void ShowMenusOf(IEnumerable<AddIn> addIns)
		{
			foreach (AddIn addIn in addIns.Where(a => a.Manifest.Identities.Keys.Any(Extensions.Contains))) {
				foreach (string path in addIn.Paths.Keys) {
					if (ShellProductParts.TopLevelMenu(path) is string menu)
						extensionMenus.Add(menu);
				}
			}
		}
	}

	/// <summary>What each part of the standard is in this host: the only place that maps part names to add-in tree paths.</summary>
	static class ShellProductParts
	{
		const string Menu = "/SharpDevelop/Workbench/MainMenu";
		const string Options = "/SharpDevelop/Dialogs/OptionsDialog";
		const string EditorMenu = "/SharpDevelop/ViewContent/TextEditor/ContextMenu";
		const string FolderTree = "/SharpDevelop/Pads/ProjectBrowser/ContextMenu";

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
			// The add-in brings its own commands. The host shows the assemblies in its tree and navigates in their code.
			["decompiler"] = new[] {
				"/SharpDevelop/Workbench/Pads/ProjectBrowser",
				Menu + "/Search", Menu + "/Search/GotoDefinition", Menu + "/Search/GotoImplementation", Menu + "/Search/GotoTypeDefinition",
				Menu + "/Search/FindReferences", Menu + "/Search/FindCallers", Menu + "/Search/FindCallees",
				"/SharpDevelop/EntityContextMenu/GotoDefinition", "/SharpDevelop/EntityContextMenu/FindReferences",
			},
			["editor"] = new[] {
				Menu + "/File/New", Menu + "/File/New/NewFile", Menu + "/File/Open", Menu + "/File/Open/OpenFile",
				Menu + "/File/Close", Menu + "/File/Close/CloseFile",
				Menu + "/File/ReloadSeparator", Menu + "/File/Reloadfile",
				Menu + "/File/SaveSeparator", Menu + "/File/Save", Menu + "/File/SaveAs", Menu + "/File/SaveAll", Menu + "/File/PrintSeparator",
				Menu + "/File/RecentSeparator", Menu + "/File/RecentFiles", Menu + "/File/RecentFiles/", Menu + "/File/ExitSeparator",
				Menu + "/Edit", Menu + "/Edit/Undo", Menu + "/Edit/Redo", Menu + "/Edit/Separator1",
				Menu + "/Edit/Cut", Menu + "/Edit/Copy", Menu + "/Edit/Paste", Menu + "/Edit/Delete", Menu + "/Edit/Separator2",
				Menu + "/Edit/SelectAll", Menu + "/Edit/FormatSeparator",
				Menu + "/Edit/Format", Menu + "/Edit/Format/Comment", Menu + "/Edit/Format/Separator4",
				Menu + "/Search", Menu + "/Search/SearchSeparator", Menu + "/Search/ICSharpCode.SharpDevelop.Editor.Commands.GotoLineNumber",
				Menu + "/Window/NextWindow", Menu + "/Window/PrevWindow", Menu + "/Window/NxtPrvSeparator", Menu + "/Window/KeepTabOpen", Menu + "/Window/CloseAll",
				Menu + "/Window/ICSharpCode.SharpDevelop.Commands.OpenDocumentsMenuAnchor", Menu + "/Window/WindowLayoutSeparator",
				"/SharpDevelop/Workbench/OpenFileTab/", "/SharpDevelop/Workbench/DisplayBindings/AutoDetect", "/SharpDevelop/Workbench/DisplayBindings/ShellExecute",
				"/SharpDevelop/ViewContent/AvalonEdit/ContextMenu/DefaultEditor",
				EditorMenu + "/Cut", EditorMenu + "/Copy", EditorMenu + "/Paste", EditorMenu + "/Delete", EditorMenu + "/Separator1", EditorMenu + "/Comment",
				"/SharpDevelop/Workbench/Pads/SearchResults", "/SharpDevelop/Pads/SearchResultPad/",
				Options + "/TextEditorOptions", Options + "/TextEditorOptions/", Options + "/UIOptions/LoadSave",
			},
			["folders"] = new[] {
				Menu + "/File/Open/FolderWorkspace", Menu + "/File/Close/FolderWorkspace",
				Menu + "/Tools", Menu + "/Tools/WorkspaceTrust",
				"/SharpDevelop/Workbench/Pads/ProjectBrowser",
				FolderTree + "/FileNode/OpenItems", FolderTree + "/FileNode/Separator1", FolderTree + "/FileNode/EditItems",
				FolderTree + "/Common/Open/", FolderTree + "/Common/Edit/CopyPath",
			},
		};

		// Host UI is hidden unless a part shows it. Everything else the host contributes (services, conditions, icons) is not UI.
		static readonly string[] uiRoots = {
			Menu, Options, "/SharpDevelop/Workbench/ToolBar", "/SharpDevelop/Workbench/Pads", "/SharpDevelop/Workbench/OpenFileTab",
			"/SharpDevelop/Workbench/DisplayBindings", "/SharpDevelop/Workbench/Autostart", "/SharpDevelop/Workbench/Tools", "/SharpDevelop/Pads",
			"/SharpDevelop/ViewContent", "/SharpDevelop/EntityContextMenu", "/OpenDevelop/Extensibility/Startup",
		};

		// Commands of the editor's add-in that query the types of a project.
		static readonly HashSet<string> needProjects = new HashSet<string>(StringComparer.Ordinal) {
			"ICSharpCode.AvalonEdit.AddIn.ContextActions.FindDerivedClassesOrOverrides",
			"ICSharpCode.AvalonEdit.AddIn.ContextActions.FindBaseClassesOrMembers",
		};

		public static bool NeedsProjects(string id) => needProjects.Contains(id);

		public static bool IsKnown(string part) => parts.ContainsKey(part);

		/// <summary>Every part the standard names, including those this host does not implement yet.</summary>
		public static readonly string[] Standard = {
			"options", "themes", "terminal", "output", "editor", "properties", "errors", "folders", "projects", "debugger", "decompiler",
		};

		/// <summary>Whether a part is a feature of its own, which a product can consist of without an extension.</summary>
		public static bool IsFeature(string part) => part == "decompiler";

		/// <summary>The identities of the host's three manifests.</summary>
		public static bool IsHost(string identity)
			=> identity == "SharpDevelop" || identity == "OpenDevelop.Shell" || identity == "OpenDevelop.Workbench";

		/// <summary>The add-ins that provide a part; none when the host itself does.</summary>
		public static string[] AddInsOf(string part) => part switch {
			"terminal" => new[] { "OpenDevelop.Terminal" },
			"editor" => new[] { "ICSharpCode.AvalonEdit", "ICSharpCode.SearchAndReplace" },
			"decompiler" => new[] { "OpenDevelop.AssemblyProjects" },
			_ => Array.Empty<string>()
		};

		/// <summary>The top-level main menu a path lies in, such as ".../MainMenu/Analysis" for ".../MainMenu/Analysis/Profiler"; null outside the main menu.</summary>
		public static string TopLevelMenu(string path)
		{
			if (!path.StartsWith(Menu + "/", StringComparison.Ordinal))
				return null;
			int end = path.IndexOf('/', Menu.Length + 1);
			return end < 0 ? path : path.Substring(0, end);
		}

		public static bool IsHostUI(string path)
			=> uiRoots.Any(root => path.StartsWith(root, StringComparison.Ordinal));

		public static bool Shows(IEnumerable<string> enabled, string item)
			=> always.Concat(enabled.SelectMany(part => parts[part]))
				.Any(shown => shown.EndsWith('/') ? item.StartsWith(shown, StringComparison.Ordinal) : item == shown);
	}
}
