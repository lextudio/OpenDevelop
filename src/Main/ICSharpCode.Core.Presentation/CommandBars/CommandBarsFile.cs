using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.Core.Presentation;

/// <summary>What an item shows, with the choices of Visual Studio.</summary>
public enum CommandBarItemStyle
{
	/// <summary>What the add-in chose: usually the picture on a tool bar, and both in a menu.</summary>
	Default,
	TextOnly,
	TextOnlyInMenus,
	ImageAndText
}

/// <summary>One item of a menu or a tool bar as the user sees it: of an add-in, or added by the user.</summary>
public sealed record CommandBarItem
{
	/// <summary>The id in the AddIn tree (a second item with the same id gets <c>#2</c>), or <c>user:</c> and a number.</summary>
	public string Id { get; init; }

	/// <summary>The <see cref="CommandKey"/> of a command the user added; null for the items of the add-ins and for separators.</summary>
	public string Command { get; init; }

	/// <summary>A separator the user added.</summary>
	public bool IsSeparator { get; init; }

	/// <summary>The name the user gave it, with <c>&amp;</c> in front of the access key; null for its own.</summary>
	public string Name { get; init; }

	public CommandBarItemStyle Style { get; init; }

	public bool IsUserItem => Command != null || IsSeparator;
}

/// <summary>
/// What the user changed in the menus and tool bars of the main window, as stored in <c>CommandBars.xml</c>: only the DIFFERENCES from what the
/// add-ins contribute, so an item that an add-in brings later appears at its own place, and one of an add-in that is not loaded waits in the file.
/// </summary>
/// <remarks>
/// <code>
/// &lt;CommandBars version="1"&gt;
///   &lt;Strips&gt;&lt;Strip id="Edit" startsRow="true" visible="false"/&gt;&lt;/Strips&gt;
///   &lt;Bar path="/SharpDevelop/Workbench/ToolBar/Standard"&gt;
///     &lt;Remove id="Open"/&gt; &lt;Move id="Save" after="New" before="Print"/&gt; &lt;Add id="user:1" command="class:..." after="Save"/&gt; &lt;Separator id="user:2" after="user:1"/&gt;
///     &lt;Look id="Save" name="&amp;amp;Keep" style="ImageAndText"/&gt;
///   &lt;/Bar&gt;
/// &lt;/CommandBars&gt;
/// </code>
/// The entries of a bar are applied in their order. The place is behind <c>after</c> (empty: the start), else in front of <c>before</c>, else the end.
/// As <see cref="KeyBindingsFile"/>, the document is edited in place, and a file that cannot be read counts as empty and is kept as <c>.corrupt</c>.
/// </remarks>
public sealed class CommandBarsFile
{
	public const int CurrentVersion = 1;
	public const string RootName = "CommandBars";
	public const string UserPrefix = "user:";

	readonly XDocument document;
	string unreadableOriginalPath;

	public CommandBarsFile() : this(new XDocument(new XElement(RootName, new XAttribute("version", CurrentVersion))))
	{
	}

	CommandBarsFile(XDocument document) => this.document = document;

	/// <summary>Reads a file; a missing one is empty. Problems go to <paramref name="report"/>.</summary>
	public static CommandBarsFile Load(string path, Action<string> report = null)
	{
		if (path == null || !File.Exists(path))
			return new CommandBarsFile();
		try {
			var document = XDocument.Load(path);
			if (document.Root.Name != RootName)
				throw new XmlException("The root element is not <" + RootName + ">.");
			return new CommandBarsFile(document);
		} catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException) {
			report?.Invoke("The changes of the menus and tool bars in " + path + " could not be read and are ignored: " + ex.Message);
			return new CommandBarsFile { unreadableOriginalPath = path };
		}
	}

	/// <summary>Writes the file atomically (a temporary file in the same directory, then a rename).</summary>
	public void Save(string path)
	{
		string directory = Path.GetDirectoryName(Path.GetFullPath(path));
		Directory.CreateDirectory(directory);
		if (unreadableOriginalPath != null && File.Exists(unreadableOriginalPath)) {
			// The user may want to repair it.
			File.Copy(unreadableOriginalPath, unreadableOriginalPath + ".corrupt", true);
			unreadableOriginalPath = null;
		}
		string temporary = Path.Combine(directory, Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
		try {
			document.Save(temporary);
			File.Move(temporary, path, true);
		} finally {
			File.Delete(temporary);
		}
	}

	/// <summary>The tool bar strips in their order, with their rows and the hidden ones; null when the user has not changed them.</summary>
	public XElement Strips {
		get => document.Root.Element("Strips");
		set {
			document.Root.Element("Strips")?.Remove();
			if (value != null)
				document.Root.AddFirst(new XElement("Strips", value.Attributes(), value.Elements()));
		}
	}

	/// <summary>The ids of the strips the user made.</summary>
	public IReadOnlyList<string> UserStrips => Strips?.Elements("Strip").Select(s => (string)s.Attribute("id"))
		.Where(id => id?.StartsWith(UserPrefix, StringComparison.Ordinal) == true).Distinct().ToList() ?? [];

	IEnumerable<XElement> Bars => document.Root.Elements("Bar");

	XElement FindBar(string path) => Bars.FirstOrDefault(bar => (string)bar.Attribute("path") == path);

	/// <summary>Whether the items of any menu or tool bar are changed.</summary>
	public bool HasBars => Bars.Any();

	/// <summary>
	/// The items of a menu or tool bar with the user's changes.
	/// </summary>
	/// <param name="defaults">The ids the add-ins contribute, in their order.</param>
	/// <param name="isKnown">Whether the command of a <see cref="CommandKey"/> is there now.</param>
	/// <param name="removed">The items of the add-ins the user removed.</param>
	public List<CommandBarItem> Arrange(string path, IEnumerable<string> defaults, Func<string, bool> isKnown, out List<CommandBarItem> removed)
	{
		var items = WithUniqueIds(defaults).Select(id => new CommandBarItem { Id = id }).ToList();
		removed = [];
		var entries = FindBar(path)?.Elements().ToList() ?? [];
		foreach (var entry in entries) {
			string id = (string)entry.Attribute("id");
			int index = items.FindIndex(i => i.Id == id);
			CommandBarItem item;
			if (string.IsNullOrEmpty(id))
				continue;
			if (entry.Name == "Move" && index >= 0) {
				item = items[index];
				items.RemoveAt(index);
			} else if (entry.Name == "Add" && index < 0 && (string)entry.Attribute("command") is { Length: > 0 } command && isKnown(command)) {
				item = new CommandBarItem { Id = id, Command = command };
			} else if (entry.Name == "Separator" && index < 0) {
				item = new CommandBarItem { Id = id, IsSeparator = true };
			} else {
				continue;
			}
			items.Insert(FindPlace(items, (string)entry.Attribute("after"), (string)entry.Attribute("before")), item);
		}
		// Last, because the others may name one of them as their place.
		foreach (var entry in entries.Where(e => e.Name == "Remove")) {
			int index = items.FindIndex(i => i.Id == (string)entry.Attribute("id"));
			if (index >= 0) {
				removed.Add(items[index]);
				items.RemoveAt(index);
			}
		}
		foreach (var entry in entries.Where(e => e.Name == "Look")) {
			SetLook(items, entry);
			SetLook(removed, entry);
		}
		return items;
	}

	static void SetLook(List<CommandBarItem> items, XElement entry)
	{
		int index = items.FindIndex(i => i.Id == (string)entry.Attribute("id"));
		if (index < 0)
			return;
		string name = (string)entry.Attribute("name");
		Enum.TryParse((string)entry.Attribute("style"), out CommandBarItemStyle style);
		items[index] = items[index] with { Name = string.IsNullOrWhiteSpace(name) ? null : name, Style = Enum.IsDefined(style) ? style : default };
	}

	static int FindPlace(List<CommandBarItem> items, string after, string before)
	{
		if (after == "")
			return 0;
		int index = after == null ? -1 : items.FindIndex(i => i.Id == after);
		if (index >= 0)
			return index + 1;
		index = before == null ? -1 : items.FindIndex(i => i.Id == before);
		return index >= 0 ? index : items.Count;
	}

	/// <summary>
	/// Changes the items of a menu or tool bar: <paramref name="edit"/> gets the list as <see cref="Arrange"/> gives it, and removes, moves, adds or replaces an item by one with another name or style.
	/// What the file says about items and commands that are not there now stays.
	/// </summary>
	public void Change(string path, IEnumerable<string> defaults, Func<string, bool> isKnown, Action<List<CommandBarItem>> edit)
	{
		var original = WithUniqueIds(defaults).ToList();
		var items = Arrange(path, original, isKnown, out var removed);
		var known = original.Concat(items.Select(i => i.Id)).ToHashSet();
		edit(items);

		var bar = FindBar(path);
		if (bar == null)
			document.Root.Add(bar = new XElement("Bar", new XAttribute("path", path)));
		foreach (var entry in bar.Elements().Where(e => e.Name.LocalName is "Remove" or "Move" or "Add" or "Separator" && known.Contains((string)e.Attribute("id"))).ToList())
			entry.Remove();

		var staying = LongestInOrder(items.Select(i => original.IndexOf(i.Id)).ToList());
		var entries = new List<XElement>();
		for (int i = 0; i < items.Count; i++) {
			if (staying.Contains(i))
				continue;
			var item = items[i];
			entries.Add(new XElement(item.IsSeparator ? "Separator" : item.Command != null ? "Add" : "Move", new XAttribute("id", item.Id),
				item.Command == null ? null : new XAttribute("command", item.Command),
				new XAttribute("after", i == 0 ? "" : items[i - 1].Id),
				i + 1 < items.Count ? new XAttribute("before", items[i + 1].Id) : null));
		}
		entries.AddRange(original.Except(items.Select(i => i.Id)).Select(id => new XElement("Remove", new XAttribute("id", id))));
		bar.AddFirst(entries);
		// One of an add-in that is removed keeps its name and style for when it comes back.
		bar.Elements("Look").Where(e => (string)e.Attribute("id") is var id && (items.Exists(i => i.Id == id) || known.Contains(id) && !original.Contains(id))).Remove();
		bar.Add(items.Where(i => i.Name != null || i.Style != CommandBarItemStyle.Default).Select(i => new XElement("Look", new XAttribute("id", i.Id),
			i.Name == null ? null : new XAttribute("name", i.Name),
			i.Style == CommandBarItemStyle.Default ? null : new XAttribute("style", i.Style))));
		if (!bar.HasElements)
			bar.Remove();
	}

	IEnumerable<XElement> BarsBelow(string path) => Bars.Where(b => ((string)b.Attribute("path") + "/").StartsWith(path + "/", StringComparison.Ordinal));

	/// <summary>Whether there are changes of a menu or tool bar or of the menus in it.</summary>
	public bool IsChanged(string path) => BarsBelow(path).Any();

	/// <summary>Forgets the changes of a menu or tool bar and of the menus in it.</summary>
	public void Reset(string path)
	{
		foreach (var bar in BarsBelow(path).ToList())
			bar.Remove();
	}

	/// <summary>Forgets every change, the strips included.</summary>
	public void ResetAll()
	{
		foreach (var bar in Bars.ToList())
			bar.Remove();
		Strips = null;
	}

	/// <summary>An id for an item or a strip of the user that the file does not have yet: the same one until it is in the file.</summary>
	public string NewUserId()
	{
		var used = document.Descendants().Attributes("id").Select(a => a.Value).ToHashSet();
		return Enumerable.Range(1, int.MaxValue).Select(n => UserPrefix + n).First(id => !used.Contains(id));
	}

	/// <summary>Included menus can bring the same id twice.</summary>
	internal static IEnumerable<string> WithUniqueIds(IEnumerable<string> ids)
	{
		var seen = new Dictionary<string, int>();
		foreach (string id in ids) {
			int count = seen[id] = seen.GetValueOrDefault(id) + 1;
			yield return count == 1 ? id : id + "#" + count;
		}
	}

	/// <summary>The positions of the longest part of <paramref name="values"/> that is in ascending order; negative values are left out.</summary>
	static HashSet<int> LongestInOrder(List<int> values)
	{
		var length = new int[values.Count];
		var previous = new int[values.Count];
		int best = -1;
		for (int i = 0; i < values.Count; i++) {
			previous[i] = -1;
			if (values[i] < 0)
				continue;
			length[i] = 1;
			for (int j = 0; j < i; j++) {
				if (values[j] >= 0 && values[j] < values[i] && length[j] + 1 > length[i]) {
					length[i] = length[j] + 1;
					previous[i] = j;
				}
			}
			if (best < 0 || length[i] > length[best])
				best = i;
		}
		var result = new HashSet<int>();
		for (; best >= 0; best = previous[best])
			result.Add(best);
		return result;
	}
}
