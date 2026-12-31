using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.Core.Presentation;

/// <summary>
/// Applies the user's changes (<see cref="CommandBarsFile"/>) to the menus and tool bars of the main window while they are built. It works on the
/// descriptors of the AddIn tree, so what a Keystone extension contributes is there like everything else. Other menus are left alone.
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
	static CommandBarsFile file;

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
		if (filePath == null)
			return;
		try {
			changed.Save(filePath);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			LoggingService.Warn("The changes of the menus and tool bars could not be saved.", ex);
		}
	}

	static bool IsCustomizable(string path) => IsBelow(path, CommandCatalog.MainMenuPath) || IsBelow(path, ToolBarPath) && path != ToolBarPath;

	static bool IsBelow(string path, string root) => path == root || path.StartsWith(root + "/", StringComparison.Ordinal);

	/// <param name="removed">The items the user removed: they are not shown, but their shortcuts go on working, as in Visual Studio.</param>
	internal static List<MenuItemDescriptor> Arrange(string path, IEnumerable<MenuItemDescriptor> items, object owner, out List<MenuItemDescriptor> removed)
	{
		var list = items.ToList();
		removed = [];
		if (!IsCustomizable(path) || !Current.HasBars)
			return list;
		return Arrange(path, list, new Commands(), owner, removed);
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
		return arranged.Select(i => i.IsUserItem ? create(CreateCodon(kind, i, commands.Find(i.Command))) : items[ids.IndexOf(i.Id)]).ToList();
	}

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
		var source = command.Items.FirstOrDefault(c => c.Name == kind) ?? command.Items[0];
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
