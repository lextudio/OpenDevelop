using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.Core.Presentation
{
	/// <summary>One command a user can give a keyboard shortcut: every AddIn-tree item that runs it is one of its <see cref="Items"/>.</summary>
	public sealed class CommandCatalogEntry
	{
		public string Key { get; internal set; }

		/// <summary>The label of the first item that runs the command, mnemonics removed; without a label the title of its pad or the tool tip of its button, else the key.</summary>
		public string DisplayName { get; internal set; }

		/// <summary>The manifest shortcut of the command (null for none): the one any item carries; the first when items disagree.</summary>
		public string DefaultGesture { get; internal set; }

		/// <summary>The command is a WPF routed command: its keys come from the framework, so it is shown but not changed.</summary>
		public bool IsRouted { get { return Key.StartsWith(CommandKey.RoutedPrefix, StringComparison.Ordinal); } }

		/// <summary>The codons (menu items, toolbar items, pads) that run the command.</summary>
		public IReadOnlyList<Codon> Items { get; internal set; }

		/// <summary>The AddIn-tree path each item of <see cref="Items"/> sits in, in the same order.</summary>
		public IReadOnlyList<string> ItemPaths { get; internal set; }

		/// <summary>For a command that is not an AddIn-tree item (<see cref="ExternalCommand"/>): the scope and heading it names itself; null for a tree command.</summary>
		public string ExplicitScope { get; internal set; }

		public string ExplicitGroup { get; internal set; }
	}

	/// <summary>
	/// The commands of the AddIn tree, found by walking the codons of the loaded AddIns: nothing is instantiated, so it also covers sub-menus
	/// and context menus, which are built only when opened. doc/technotes/keyboard-shortcuts.md.
	/// </summary>
	public static class CommandCatalog
	{
		/// <summary>The codon kinds that run a command; Menu, Separator and the like do not.</summary>
		static readonly HashSet<string> CommandCodons = new HashSet<string> { "MenuItem", "ToolbarItem", "Pad" };

		/// <summary>An item <c>type</c> that is not one plain command: a Builder makes items, a Custom or DropDownButton item builds its own control.</summary>
		static readonly HashSet<string> NonCommandTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Builder", "Menu", "Separator", "Custom", "DropDownButton" };

		/// <summary>Whether the codon is an item that runs a command (it has a class, a routed command or a link, or is a pad).</summary>
		public static bool IsCommand(Codon codon)
		{
			if (codon == null || !CommandCodons.Contains(codon.Name))
				return false;
			if (codon.Name == "Pad")
				return !string.IsNullOrEmpty(codon.Id) || !string.IsNullOrEmpty(codon.Properties["class"]);
			string type = codon.Properties["type"];
			if (!string.IsNullOrEmpty(type) && NonCommandTypes.Contains(type))
				return false;
			return !string.IsNullOrEmpty(codon.Properties["class"]) || !string.IsNullOrEmpty(codon.Properties["command"])
				|| !string.IsNullOrEmpty(codon.Properties["link"]);
		}

		/// <summary>The commands of these AddIns (the loaded ones), ordered by name.</summary>
		public static IReadOnlyList<CommandCatalogEntry> Build(IEnumerable<AddIn> addIns)
		{
			return Build(addIns, null);
		}

		/// <summary>The commands of these AddIns plus <paramref name="external"/> ones (a key an AddIn item already has is not added twice), ordered by name.</summary>
		public static IReadOnlyList<CommandCatalogEntry> Build(IEnumerable<AddIn> addIns, IEnumerable<ExternalCommand> external)
		{
			if (addIns == null)
				throw new ArgumentNullException("addIns");
			var groups = new Dictionary<string, List<KeyValuePair<string, Codon>>>();
			var order = new List<string>();
			foreach (AddIn addIn in addIns) {
				if (addIn.Action != AddInAction.Enable || addIn.Suspended)
					continue;
				foreach (ExtensionPath path in addIn.Paths.Values) {
					foreach (Codon codon in path.Codons) {
						if (!IsCommand(codon))
							continue;
						string key = CommandKey.FromCodon(codon);
						List<KeyValuePair<string, Codon>> list;
						if (!groups.TryGetValue(key, out list)) {
							list = new List<KeyValuePair<string, Codon>>();
							groups.Add(key, list);
							order.Add(key);
						}
						list.Add(new KeyValuePair<string, Codon>(path.Name, codon));
					}
				}
			}
			var entries = order.Select(key => Create(key, groups[key])).ToList();
			if (external != null) {
				foreach (ExternalCommand command in external) {
					if (groups.ContainsKey(command.Key) || entries.Any(e => e.Key == command.Key))
						continue;
					entries.Add(new CommandCatalogEntry {
						Key = command.Key, DisplayName = command.Name, DefaultGesture = command.DefaultGesture,
						Items = new Codon[0], ItemPaths = new string[0], ExplicitScope = command.Scope, ExplicitGroup = command.Group
					});
				}
			}
			return entries
				.OrderBy(entry => entry.DisplayName, StringComparer.CurrentCultureIgnoreCase)
				.ThenBy(entry => entry.Key, StringComparer.Ordinal)
				.ToList();
		}

		static CommandCatalogEntry Create(string key, List<KeyValuePair<string, Codon>> pairs)
		{
			List<Codon> items = pairs.Select(p => p.Value).ToList();
			string label = new[] { "label", "title", "tooltip" }.SelectMany(name => items.Select(c => c.Properties[name])).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
			string shortcut = items.Select(c => c.Properties["shortcut"]).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
			return new CommandCatalogEntry {
				Key = key,
				DisplayName = label != null ? StripMnemonic(StringParser.Parse(label)) : key,
				DefaultGesture = shortcut,
				Items = items,
				ItemPaths = pairs.Select(p => p.Key).ToList()
			};
		}

		/// <summary>The labels of the main menu's top-level menus (id -> label, mnemonics removed), for naming the groups of the Keyboard page.</summary>
		public static IReadOnlyDictionary<string, string> MainMenuLabels(IEnumerable<AddIn> addIns)
		{
			var result = new Dictionary<string, string>();
			foreach (AddIn addIn in addIns) {
				if (addIn.Action != AddInAction.Enable || addIn.Suspended)
					continue;
				ExtensionPath path;
				if (!addIn.Paths.TryGetValue(MainMenuPath, out path))
					continue;
				foreach (Codon codon in path.Codons) {
					string label = codon.Properties["label"];
					if (codon.Name == "MenuItem" && !string.IsNullOrEmpty(codon.Id) && !string.IsNullOrWhiteSpace(label) && !result.ContainsKey(codon.Id))
						result[codon.Id] = StripMnemonic(StringParser.Parse(label));
				}
			}
			return result;
		}

		/// <summary>
		/// The titles of the pads, for naming the groups of the commands in their toolbars and context menus. Such a group is a segment of
		/// a path (/SharpDevelop/Pads/BookmarkPad/Toolbar), which is the pad's id, the name of its class, or one of three older names.
		/// </summary>
		public static IReadOnlyDictionary<string, string> PadTitles(IEnumerable<AddIn> addIns)
		{
			var result = new Dictionary<string, string>();
			foreach (AddIn addIn in addIns) {
				if (addIn.Action != AddInAction.Enable || addIn.Suspended)
					continue;
				foreach (Codon codon in addIn.Paths.Values.SelectMany(path => path.Codons)) {
					string title = codon.Properties["title"];
					if (codon.Name != "Pad" || string.IsNullOrWhiteSpace(title))
						continue;
					string type = codon.Properties["class"] ?? "";
					type = type.Substring(type.LastIndexOf('.') + 1);
					title = StripMnemonic(StringParser.Parse(title));
					foreach (string name in new[] { codon.Id, type, OlderPadNames.TryGetValue(type, out string older) ? older : null })
						if (!string.IsNullOrEmpty(name) && !result.ContainsKey(name))
							result[name] = title;
				}
			}
			return result;
		}

		static readonly Dictionary<string, string> OlderPadNames = new Dictionary<string, string> {
			{ "BreakPointsPad", "BreakpointPad" }, { "SearchResultsPad", "SearchResultPad" }, { "ConsolePad", "CommonConsole" }
		};

		public const string MainMenuPath = "/SharpDevelop/Workbench/MainMenu";

		/// <summary>The shortcut a command has in the manifests: what an item without a <c>shortcut</c> of its own takes.</summary>
		public static IReadOnlyDictionary<string, string> DefaultGestures(IEnumerable<AddIn> addIns)
		{
			var result = new Dictionary<string, string>();
			foreach (CommandCatalogEntry entry in Build(addIns))
				if (entry.DefaultGesture != null)
					result[entry.Key] = entry.DefaultGesture;
			return result;
		}

		/// <summary>
		/// The conditions single shortcuts have in the manifests (the <c>shortcutwhen</c> attribute: <c>&lt;When shortcut="..."&gt;</c> elements
		/// with a condition each), by command key.
		/// </summary>
		public static IReadOnlyDictionary<string, IReadOnlyList<KeyValuePair<ShortcutGesture, ICondition>>> ShortcutConditions(IEnumerable<AddIn> addIns)
		{
			var result = new Dictionary<string, IReadOnlyList<KeyValuePair<ShortcutGesture, ICondition>>>();
			foreach (CommandCatalogEntry entry in Build(addIns)) {
				Codon codon = entry.Items.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Properties["shortcut"]));
				string text = codon?.Properties["shortcutwhen"];
				if (!string.IsNullOrEmpty(text))
					result[entry.Key] = ReadShortcutConditions(text, codon.AddIn);
			}
			return result;
		}

		internal static IReadOnlyList<KeyValuePair<ShortcutGesture, ICondition>> ReadShortcutConditions(string text, AddIn addIn)
		{
			var conditions = new List<KeyValuePair<ShortcutGesture, ICondition>>();
			using (var reader = System.Xml.XmlReader.Create(new System.IO.StringReader(text), new System.Xml.XmlReaderSettings { ConformanceLevel = System.Xml.ConformanceLevel.Fragment })) {
				while (reader.Read()) {
					if (reader.NodeType != System.Xml.XmlNodeType.Element || reader.LocalName != "When")
						continue;
					bool parsed = ShortcutGesture.TryParse(reader.GetAttribute("shortcut"), out ShortcutGesture gesture);
					ICondition[] read = Condition.ReadConditionList(reader, "When", addIn);
					if (parsed && read.Length > 0)
						conditions.Add(new KeyValuePair<ShortcutGesture, ICondition>(gesture, read.Length == 1 ? read[0] : new AndCondition(read)));
				}
			}
			return conditions;
		}

		/// <summary>"_Build" or "&amp;Build" as shown without the access key marker.</summary>
		internal static string StripMnemonic(string label)
		{
			return label.Replace("&&", "\u0001").Replace("&", "").Replace("_", "").Replace("\u0001", "&");
		}
	}
}
