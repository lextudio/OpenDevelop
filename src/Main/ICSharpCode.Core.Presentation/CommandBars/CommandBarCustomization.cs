using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.Core.Presentation;

/// <summary>
/// Applies the user's changes (<see cref="CommandBarsFile"/>) to the menus and tool bars of the main window and to the context menus while they are
/// built. It works on the descriptors of the AddIn tree, so what a Keystone extension contributes is there like everything else.
/// </summary>
public static class CommandBarCustomization
{
	public const string ToolBarPath = "/SharpDevelop/Workbench/ToolBar";

	/// <summary>The property of an item made for an added command that names the command, for <see cref="CommandKey.FromCodon"/>.</summary>
	internal const string CommandKeyProperty = "customizedcommand";
	/// <summary>The property that says what such an item shows on a tool bar.</summary>
	internal const string DisplayProperty = "customizeddisplay";

	static string filePath;
	static string olderToolBarFile;
	static bool isLocated;
	static readonly Dictionary<(string Path, string Id, string Command), Codon> codons = [];
	static CommandBarsFile file;
	// What the user changed of the items being built. An item takes it when it is made, because its codon can be in several menus.
	static readonly ConditionalWeakTable<Codon, CommandBarItem> looks = new();
	// What the commands of the main window get as their owner, also when the user put one into a context menu.
	static object mainWindow;

	/// <summary>Counts the changes, so a menu that is kept knows when to be built again.</summary>
	internal static int Version { get; private set; }

	/// <summary>The name and the style the user gave the item that is being made from this codon; null for none.</summary>
	internal static CommandBarItem GetLook(Codon codon) => codon != null && looks.TryGetValue(codon, out var look) ? look : null;

	/// <summary>A name the user typed, without its access key.</summary>
	internal static string StripAccessKey(string name) => name.Replace("&&", "\0").Replace("&", "").Replace("\0", "&");

	/// <summary>
	/// Uses this file instead of <c>CommandBars.xml</c> in the user's configuration directory; null keeps the changes in memory only.
	/// </summary>
	/// <param name="olderToolBarFile">The file 6.0.0 kept the order of the tool bars in, read while there is no <paramref name="path"/> yet.</param>
	public static void Use(string path, string olderToolBarFile = null)
	{
		filePath = path;
		CommandBarCustomization.olderToolBarFile = olderToolBarFile;
		isLocated = true;
		file = null;
		codons.Clear();
		looks.Clear();
		Version++;
	}

	static CommandBarsFile Read()
	{
		if (!isLocated) {
			try {
				string directory = PropertyService.ConfigDirectory?.ToString();
				if (directory != null)
					Use(Path.Combine(directory, "CommandBars.xml"), Path.Combine(directory, "layouts", "ToolBarLayout.xml"));
			} catch (Exception ex) {
				LoggingService.Warn("The changes of the menus and tool bars will not be saved: no configuration directory.", ex);
			}
			isLocated = true;
		}
		var result = CommandBarsFile.Load(filePath, LoggingService.Warn);
		if (olderToolBarFile != null && !File.Exists(filePath) && File.Exists(olderToolBarFile)) {
			try {
				result.Strips = XElement.Load(olderToolBarFile);
			} catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException) {
				LoggingService.Warn("The layout of the tool bars in " + olderToolBarFile + " could not be read and is ignored.", ex);
			}
		}
		return result;
	}

	/// <summary>The changes as last read or written.</summary>
	public static CommandBarsFile Current => file ??= Read();

	/// <summary>
	/// Changes the file. It is read again first, because another window of the IDE may have written it since; so <paramref name="edit"/> has to
	/// make its one change to what it gets, not to put back a state it kept.
	/// </summary>
	public static void Change(Action<CommandBarsFile> edit)
	{
		// Without a file the changes are only here.
		var changed = filePath == null && file != null ? file : Read();
		edit(changed);
		file = changed;
		looks.Clear();
		Version++;
		if (filePath == null)
			return;
		try {
			changed.Save(filePath);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			LoggingService.Warn("The changes of the menus and tool bars could not be saved.", ex);
		}
	}

	static bool IsCustomizable(string path) => IsBelow(path, CommandCatalog.MainMenuPath) || IsBelow(path, ToolBarPath) && path != ToolBarPath || IsContextMenu(path);

	/// <summary>By the names all context menus have in the AddIn tree, those of the extensions (<c>ContextMenus/</c>) too.</summary>
	static bool IsContextMenu(string path) => path.Contains("ContextMenu", StringComparison.Ordinal);

	static bool IsBelow(string path, string root) => path == root || path.StartsWith(root + "/", StringComparison.Ordinal);

	/// <param name="removed">The items the user removed: they are not shown, but their shortcuts go on working, as in Visual Studio.</param>
	internal static List<MenuItemDescriptor> Arrange(string path, IEnumerable<MenuItemDescriptor> items, object owner, out List<MenuItemDescriptor> removed)
	{
		var list = items.ToList();
		removed = [];
		if (path == CommandCatalog.MainMenuPath)
			mainWindow = owner;
		if (!IsCustomizable(path) || !Current.HasBars)
			return list;
		return Arrange(path, list, new Commands(), IsContextMenu(path) ? mainWindow ?? owner : owner, removed);
	}

	static List<MenuItemDescriptor> Arrange(string path, List<MenuItemDescriptor> items, Commands commands, object owner, List<MenuItemDescriptor> removed)
	{
		return Arrange(path, items, d => d.Codon, codon => new MenuItemDescriptor(owner, codon, null, codon.Conditions), "MenuItem", commands, removed)
			.Select(d => d.Codon.Properties["type"] == "Menu" && d.SubItems != null
				? new MenuItemDescriptor(d.Parameter, d.Codon, Arrange(path + "/" + d.Codon.Id, d.SubItems.Cast<MenuItemDescriptor>().ToList(), commands, owner, removed), d.Conditions)
				: d).ToList();
	}

	internal static List<ToolbarItemDescriptor> Arrange(string path, IEnumerable<ToolbarItemDescriptor> items, object owner, out List<ToolbarItemDescriptor> removed)
	{
		var list = items.ToList();
		removed = [];
		if (!IsCustomizable(path) || !Current.HasBars)
			return list;
		return Arrange(path, list, d => d.Codon, codon => new ToolbarItemDescriptor(owner, codon, null, codon.Conditions), "ToolbarItem", new Commands(), removed);
	}

	static List<T> Arrange<T>(string path, List<T> items, Func<T, Codon> codonOf, Func<Codon, T> create, string kind, Commands commands, List<T> removed)
	{
		var ids = CommandBarsFile.WithUniqueIds(items.Select(i => codonOf(i).Id)).ToList();
		var arranged = Current.Arrange(path, ids, key => commands.Find(key) != null, out var removedItems);
		removed.AddRange(removedItems.Where(i => !i.IsUserItem).Select(i => items[ids.IndexOf(i.Id)]));
		return arranged.Select(i => {
			var item = i.IsUserItem ? create(GetCodon(path, kind, i, commands.Find(i.Command))) : items[ids.IndexOf(i.Id)];
			looks.Remove(codonOf(item));
			if (i.Name != null || i.Style != CommandBarItemStyle.Default)
				looks.Add(codonOf(item), i);
			return item;
		}).ToList();
	}

	/// <summary>One line of a menu or tool bar in the Customize dialog.</summary>
	public sealed class Row
	{
		public CommandBarItem Item { get; init; }

		/// <summary>The name in the user's language without its access key; null for a separator, a list of commands and a control.</summary>
		public string Label { get; init; }

		/// <summary>The name of the picture; null for none.</summary>
		public string Icon { get; init; }

		public bool IsSeparator { get; init; }

		/// <summary>A menu with items of its own, at <see cref="Path"/>.</summary>
		public bool IsMenu { get; init; }

		/// <summary>One entry that makes several commands, such as the list of the open files.</summary>
		public bool IsList { get; init; }

		/// <summary>The name with <c>&amp;</c> in front of its access key, to be changed; null where the user cannot give a name.</summary>
		public string EditableName { get; init; }

		/// <summary>The <see cref="Presentation.CommandKey"/>; null for what is no command.</summary>
		public string CommandKey { get; init; }

		/// <summary>The user removed it from the bar.</summary>
		public bool IsRemoved { get; init; }

		/// <summary>The path in the AddIn tree; for an item the user added only its id is of use.</summary>
		public string Path { get; init; }
	}

	/// <summary>What a menu or tool bar holds now, with the user's changes.</summary>
	/// <param name="owner">What the bar was built for.</param>
	/// <param name="withRemoved">Also the items of the add-ins that the user removed, each at its place.</param>
	public static IReadOnlyList<Row> GetRows(string path, object owner, bool withRemoved = false)
	{
		var commands = new Commands();
		var codons = DefaultCodons(path, owner);
		var ids = CommandBarsFile.WithUniqueIds(codons.Select(c => c.Id)).ToList();
		var items = Current.Arrange(path, ids, key => commands.Find(key) != null, out var removed);
		if (withRemoved) {
			foreach (var item in removed.OrderBy(i => ids.IndexOf(i.Id)))
				InsertInOrder(items, ids, item);
		}
		return items.Select(item => {
			var codon = item.IsUserItem ? GetCodon(path, IsBelow(path, ToolBarPath) ? "ToolbarItem" : "MenuItem", item, commands.Find(item.Command)) : codons[ids.IndexOf(item.Id)];
			string label = new[] { "label", "title", "tooltip" }.Select(name => codon.Properties[name]).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
			string type = codon.Properties["type"];
			return new Row {
				Item = item,
				IsRemoved = removed.Contains(item),
				Label = item.Name != null ? StripAccessKey(item.Name) : label == null ? null : CommandCatalog.StripMnemonic(StringParser.Parse(label)),
				EditableName = label == null || type is "Separator" or "Builder" or "Custom" ? null : item.Name ?? StringParser.Parse(label),
				CommandKey = CommandCatalog.IsCommand(codon) ? CommandKey.FromCodon(codon) : null,
				Icon = codon.Properties.Contains("icon") ? StringParser.Parse(codon.Properties["icon"]) : null,
				IsSeparator = type == "Separator",
				IsMenu = type == "Menu",
				IsList = type == "Builder",
				Path = path + "/" + codon.Id
			};
		}).ToList();
	}

	/// <summary>Changes the items of a menu or tool bar in the file, as <see cref="CommandBarsFile.Change"/>.</summary>
	/// <param name="edit">Gets the items, and an id for one it adds.</param>
	public static void ChangeItems(string path, object owner, Action<List<CommandBarItem>, string> edit)
	{
		var commands = new Commands();
		var ids = DefaultCodons(path, owner).Select(c => c.Id).ToList();
		Change(file => file.Change(path, ids, key => commands.Find(key) != null, items => edit(items, file.NewUserId())));
	}

	/// <summary>Inserts an item behind the nearest one that comes before it in <paramref name="order"/>.</summary>
	/// <param name="order">Ids, that of the item too.</param>
	public static void InsertInOrder(List<CommandBarItem> items, IReadOnlyList<string> order, CommandBarItem item)
	{
		int place = 0;
		foreach (string id in order.TakeWhile(id => id != item.Id).Reverse()) {
			place = items.FindIndex(i => i.Id == id) + 1;
			if (place > 0)
				break;
		}
		items.Insert(place, item);
	}

	/// <summary>Whether this is a tool bar to be shown although nothing is on it: one of the user, or one the user took everything off.</summary>
	public static bool IsEmptied(string path, object owner) => IsUserToolBar(path) || DefaultCodons(path, owner).Count > 0;

	internal static bool IsUserToolBar(string path) => path.StartsWith(ToolBarPath + "/" + CommandBarsFile.UserPrefix, StringComparison.Ordinal);

	static List<Codon> DefaultCodons(string path, object owner)
	{
		if (IsUserToolBar(path))
			return [];
		return IsBelow(path, ToolBarPath)
			? AddInTree.BuildItems<ToolbarItemDescriptor>(path, owner, false).Select(d => d.Codon).ToList()
			: AddInTree.BuildItems<MenuItemDescriptor>(path, owner, false).Select(d => d.Codon).ToList();
	}

	/// <summary>
	/// The commands that make sense anywhere: those of the main menu, the main tool bars and the tool windows. One that is only in a context menu
	/// needs what the menu was opened on, so it is there for that menu only.
	/// </summary>
	/// <param name="path">The menu or tool bar to add one to.</param>
	public static IReadOnlyList<CommandCatalogEntry> GetAddableCommands(IEnumerable<AddIn> addIns, string path = null)
	{
		var own = path != null && IsContextMenu(path) ? GetRows(path, null, withRemoved: true).Select(row => row.CommandKey).ToHashSet() : [];
		return CommandCatalog.Build(addIns).Where(entry => own.Contains(entry.Key) || entry.Items.Where((_, index) => IsInMainWindow(entry, index)).Any()).ToList();
	}

	static bool IsInMainWindow(CommandCatalogEntry entry, int index)
		=> entry.Items[index].Name == "Pad" || IsBelow(entry.ItemPaths[index], CommandCatalog.MainMenuPath) || IsBelow(entry.ItemPaths[index], ToolBarPath)
			|| IsBelow(entry.ItemPaths[index], "/SharpDevelop/Workbench/Tools"); // included in the Tools menu

	/// <summary>The commands of the loaded add-ins, collected only when the user has added one.</summary>
	sealed class Commands
	{
		Dictionary<string, CommandCatalogEntry> entries;

		public CommandCatalogEntry Find(string key)
		{
			entries ??= CommandCatalog.Build(ServiceSingleton.GetRequiredService<IAddInTree>().AddIns).ToDictionary(e => e.Key);
			return key == null ? null : entries.GetValueOrDefault(key);
		}
	}

	/// <summary>The same codon each time the bar is built, so its shortcut is registered once.</summary>
	static Codon GetCodon(string path, string kind, CommandBarItem item, CommandCatalogEntry command)
	{
		if (!codons.TryGetValue((path, item.Id, item.Command), out var codon) || command != null && command.Items.All(c => c.AddIn != codon.AddIn))
			codons[(path, item.Id, item.Command)] = codon = CreateCodon(kind, item, command);
		return codon;
	}

	/// <summary>
	/// An item for a command that no add-in has at this place. It is a codon of its own, so the shortcut service does not take it for the item it is
	/// made from. The items of one command each carry a part: a menu item the name, a button the picture.
	/// </summary>
	static Codon CreateCodon(string kind, CommandBarItem item, CommandCatalogEntry command)
	{
		var properties = new Properties();
		properties.Set("id", item.Id);
		if (item.IsSeparator) {
			properties.Set("type", "Separator");
			return new Codon(null, kind, properties, []);
		}
		// One of a context menu can have conditions that need what the menu was opened on.
		var sources = command.Items.Where((_, index) => IsInMainWindow(command, index)).DefaultIfEmpty(command.Items[0]).ToList();
		var source = sources.FirstOrDefault(c => c.Name == kind) ?? sources[0];
		foreach (string name in new[] { "class", "command", "link", "loadclasslazy" }) {
			if (!string.IsNullOrEmpty(source.Properties[name]) && source.Name != "Pad")
				properties.Set(name, source.Properties[name]);
		}
		if (source.Name == "Pad")
			properties.Set("command", command.Key);
		if (string.Equals(source.Properties["type"], "CheckBox", StringComparison.OrdinalIgnoreCase))
			properties.Set("type", "CheckBox");
		foreach (string name in new[] { "icon", "shortcut" }) {
			if (command.Items.Select(c => c.Properties[name]).FirstOrDefault(v => !string.IsNullOrEmpty(v)) is { } value)
				properties.Set(name, value);
		}
		string label = new[] { "label", "title", "tooltip" }.SelectMany(name => command.Items.Select(c => c.Properties[name])).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
		properties.Set("label", label ?? command.Key);
		properties.Set(CommandKeyProperty, command.Key);
		// As in Visual Studio: a picture on a tool bar, and the name where there is none.
		properties.Set(DisplayProperty, properties.Contains("icon") ? "image" : "text");
		return new Codon(source.AddIn, kind, properties, source.Conditions ?? []);
	}
}
