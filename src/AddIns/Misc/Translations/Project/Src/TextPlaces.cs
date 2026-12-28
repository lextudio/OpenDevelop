using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.Translations;

/// <summary>Where the program uses a text.</summary>
/// <param name="Path">The source file.</param>
/// <param name="Parts">What leads to it for a user, from the outside in, such as the menu, the page and the kind of control. A part
/// with "${res:...}" is itself a text of the program.</param>
public sealed record TextPlace(string Path, int Line, IReadOnlyList<string> Parts);

/// <summary>An item of a menu, as the sources declare it.</summary>
/// <param name="Label">Its text with "${res:...}", or "" for a separator.</param>
/// <param name="Shortcut">Its keys, such as "Ctrl+P".</param>
public sealed record MenuEntry(string Id, string Label, string Shortcut, bool HasSubmenu)
{
	/// <summary>The name of its text, or "" when the label is no text of the program.</summary>
	public string Name => Label.StartsWith("${res:", StringComparison.Ordinal) && Label.EndsWith('}') ? Label.Substring(6, Label.Length - 7) : "";
}

/// <summary>A menu with its items in the order in which the program shows them, as far as the sources say it.</summary>
/// <param name="Titles">The labels of the menus that lead to it, from the menu bar on.</param>
public sealed record MenuPlace(bool IsBar, IReadOnlyList<string> Titles, IReadOnlyList<MenuEntry> Entries);

/// <summary>
/// The places where the sources of a program use its texts, by the name of the text. A menu gives its path, a page of Options its
/// place there, a view the kind of the control and the headings around it. Pure but for reading the files.
/// </summary>
public sealed class TextPlaces
{
	static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "artifacts", "packages", "node_modules", "tests", "test", "tmp" };
	// A name with a dot is looked for anywhere, one without only where a text is asked for.
	static readonly Regex Name = new(@"(?<![\w.])(?:(?<=res:)\w+(?:\.\w+)*|(?<=GetString\("")\w+(?:\.\w+)*|\w+(?:\.\w+)+)", RegexOptions.Compiled);
	static readonly Regex Class = new(@"^[ \t]*(?:\[[^\]\n]*\][ \t]*)*(?:(?:public|internal|private|protected|sealed|static|abstract|partial)\s+)*class\s+(?<name>\w+)[^{;\n]*", RegexOptions.Compiled | RegexOptions.Multiline);
	static readonly Regex Resource = new(@"\$\{res:[\w.]+\}", RegexOptions.Compiled);
	static readonly Regex Category = new(@"(?:KnownSettingCategories\.(?<known>\w+)|\bCategory\s*=\s*""(?<text>[^""]+)"")", RegexOptions.Compiled);
	static readonly Regex Placement = new(@"KnownPlacements\.(?<name>\w+)", RegexOptions.Compiled);
	static readonly Regex Submenu = new(@"\bSubmenu\(\s*(?:CommandPlacement\.)?KnownPlacements\.(?<name>\w+),\s*""(?<id>[^""]+)"",\s*""(?<label>[^""]+)""", RegexOptions.Compiled);
	static readonly Regex Command = new(@"\bCommandConfiguration\s*=>\s*new\s*(?:CommandConfiguration)?\(\s*""(?<label>\$\{res:[\w.]+\})""", RegexOptions.Compiled);
	static readonly Regex NewView = new(@"\bnew\s+(?<name>\w+)\s*\(", RegexOptions.Compiled);
	static readonly Regex Humps = new(@"(?<=[a-z])(?=[A-Z])", RegexOptions.Compiled);

	const string Options = "${res:Dialog.Options.TreeViewOptions.DialogName}";

	readonly Dictionary<string, IReadOnlyList<TextPlace>> places;

	readonly Dictionary<string, List<MenuEntry>> menus;

	TextPlaces(Dictionary<string, IReadOnlyList<TextPlace>> places, Dictionary<string, List<MenuEntry>> menus) => (this.places, this.menus) = (places, menus);

	/// <summary>The places of a text, those that say the most first.</summary>
	public IReadOnlyList<TextPlace> Of(string name) => places.GetValueOrDefault(name) ?? [];

	const string MenuBar = "/MainMenu";

	/// <summary>The menu with a text, or null. One of the menu bar comes before a context menu.</summary>
	public MenuPlace? MenuOf(string name)
	{
		var path = menus.Where(m => m.Value.Any(e => e.Name == name)).Select(m => m.Key).OrderByDescending(m => m.Contains(MenuBar, StringComparison.Ordinal)).ThenBy(m => m, StringComparer.Ordinal).FirstOrDefault();
		if (path == null) return null;
		var titles = new List<string>();
		for (var at = path; at.LastIndexOf('/') is > 0 and var end; at = at[..end])
			if (menus.GetValueOrDefault(at[..end])?.FirstOrDefault(e => e.Id == at[(end + 1)..]) is { } title) titles.Insert(0, title.Label);
			else break;
		return new MenuPlace(path.EndsWith(MenuBar, StringComparison.Ordinal), titles, menus[path]);
	}

	/// <summary>Puts the items of each menu together that several files give. The file with the most items comes first.</summary>
	static Dictionary<string, List<MenuEntry>> Join(IEnumerable<MenuItem> items) => items.GroupBy(i => i.Menu, StringComparer.Ordinal).ToDictionary(menu => menu.Key, menu => {
		var entries = new List<MenuEntry>();
		foreach (var item in menu.GroupBy(i => i.Path, StringComparer.Ordinal).OrderByDescending(f => f.Count()).ThenBy(f => f.Key, StringComparer.Ordinal).SelectMany(f => f.OrderBy(i => i.Index))) {
			// The same item for another condition.
			if (item.Entry.Label.Length > 0 && entries.Any(e => e.Label == item.Entry.Label)) continue;
			var beside = item.After.Length > 0 ? item.After : item.Before;
			var at = beside.Length > 0 ? entries.FindIndex(e => e.Id == beside) : -1;
			entries.Insert(at < 0 ? entries.Count : item.After.Length > 0 ? at + 1 : at, item.Entry);
		}
		return entries;
	}, StringComparer.Ordinal);

	sealed record MenuItem(string Menu, string Path, int Index, MenuEntry Entry, string After = "", string Before = "");

	/// <summary>The folder with a program's sources: its repository, or without one (a source archive) the folder that has both the
	/// translation project and all files with texts.</summary>
	public static string RootOf(string projectFile, IEnumerable<string> textFiles)
	{
		var folder = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
		for (var parent = folder; parent != null; parent = Path.GetDirectoryName(parent))
			if (Path.Exists(Path.Combine(parent, ".git"))) return parent;
		var common = folder;
		foreach (var file in textFiles)
			while (Path.GetDirectoryName(common) is { } parent && !Path.GetFullPath(file).StartsWith(common + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) common = parent;
		// Files in unrelated places have only the root of the disk in common.
		return Path.GetDirectoryName(common) == null ? folder : common;
	}

	/// <summary>Looks for the texts in the sources below a folder. A folder with a repository of its own is left out.</summary>
	/// <param name="menuOf">The path of the menu that a member of KnownPlacements stands for, or null when it is none.</param>
	public static TextPlaces Find(string root, IReadOnlySet<string> names, Func<string, string?>? menuOf = null, CancellationToken cancellationToken = default)
	{
		var items = new ConcurrentBag<MenuItem>();
		var found = new ConcurrentBag<(string Name, string View, TextPlace Place)>();
		var pages = new ConcurrentDictionary<string, string[]>(StringComparer.Ordinal);
		Files(root).AsParallel().WithCancellation(cancellationToken).ForAll(path => {
			string text;
			try { text = File.ReadAllText(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
			if (Path.GetExtension(path).Equals(".cs", StringComparison.OrdinalIgnoreCase)) FindInCode(path, text, names, found, pages, items, menuOf ?? (_ => null));
			else FindInXml(path, text, names, found, items);
		});
		return new TextPlaces(found.Select(f => f.View.Length > 0 && pages.TryGetValue(f.View, out var page) ? f with { Place = f.Place with { Parts = [.. page, .. f.Place.Parts] } } : f)
			.GroupBy(f => f.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (IReadOnlyList<TextPlace>)g.Select(f => f.Place)
				.OrderByDescending(p => p.Parts.Count).ThenBy(p => p.Path, StringComparer.Ordinal).ThenBy(p => p.Line).ToList(), StringComparer.Ordinal), Join(items));
	}

	static IEnumerable<string> Files(string folder)
	{
		string[] files, folders;
		try {
			files = Directory.GetFiles(folder);
			folders = Directory.GetDirectories(folder);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			yield break;
		}
		// A folder with assemblies is what a build wrote.
		if (files.Any(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) yield break;
		foreach (var file in files)
			if (Path.GetExtension(file).ToLowerInvariant() is ".cs" or ".xaml" or ".addin") yield return file;
		foreach (var child in folders) {
			var name = Path.GetFileName(child);
			if (name.StartsWith('.') || name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || SkippedFolders.Contains(name) || Path.Exists(Path.Combine(child, ".git"))) continue;
			foreach (var file in Files(child)) yield return file;
		}
	}

	static void FindInCode(string path, string text, IReadOnlySet<string> names, ConcurrentBag<(string, string, TextPlace)> found, ConcurrentDictionary<string, string[]> pages, ConcurrentBag<MenuItem> items, Func<string, string?> menuOf)
	{
		foreach (Match submenu in Submenu.Matches(text))
			if (menuOf(submenu.Groups["name"].Value) is { } menu) items.Add(new(menu, path, submenu.Index, new(submenu.Groups["id"].Value, submenu.Groups["label"].Value, "", true)));
		// Each class with its own text, up to the next one.
		var classes = Class.Matches(text);
		var parts = new string[classes.Count][];
		for (var i = 0; i < classes.Count; i++) {
			var body = text.Substring(classes[i].Index, (i + 1 < classes.Count ? classes[i + 1].Index : text.Length) - classes[i].Index);
			parts[i] = PartsOf(classes[i].Value, body);
			if (Command.Match(body) is { Success: true } command)
				foreach (var menu in Placement.Matches(body).Select(m => menuOf(m.Groups["name"].Value)).OfType<string>().Distinct(StringComparer.Ordinal))
					items.Add(new(menu, path, classes[i].Index, new(classes[i].Groups["name"].Value, command.Groups["label"].Value, "", false)));
			if (parts[i].Length > 0 && parts[i][0] == Options)
				foreach (Match view in NewView.Matches(body)) pages.TryAdd(view.Groups["name"].Value, parts[i]);
		}
		var at = 0;
		int line = 1, counted = 0;
		foreach (Match match in Name.Matches(text)) {
			if (!names.Contains(match.Value)) continue;
			for (; counted < match.Index; counted++) if (text[counted] == '\n') line++;
			while (at < classes.Count && classes[at].Index <= match.Index) at++;
			var place = at == 0 ? [] : parts[at - 1];
			// The title of a page is not inside the page.
			var self = "${res:" + match.Value + "}";
			found.Add((match.Value, "", new TextPlace(path, line, place.TakeWhile(p => p != self).ToArray())));
		}
	}

	static string[] PartsOf(string declaration, string body)
	{
		if (declaration.Contains("OptionsPage", StringComparison.Ordinal) && declaration.Contains(':') || declaration.Contains("ExternalSettingsProvider", StringComparison.Ordinal)) {
			var category = Category.Match(body);
			var known = category.Groups["known"].Value;
			var title = Resource.Matches(body).Select(m => m.Value).FirstOrDefault(t => t != category.Groups["text"].Value);
			return new[] { Options, known.Length > 0 ? Humps.Replace(known, " ") : category.Groups["text"].Value, title ?? "" }.Where(p => p.Length > 0).ToArray();
		}
		return Placement.Match(body) is { Success: true } placement ? [Humps.Replace(placement.Groups["name"].Value, " ")] : [];
	}

	// <Path name> holds the items of a menu, which can stand inside conditions; an item with items is a menu itself.
	static void FindMenus(XElement parent, string menu, string path, ConcurrentBag<MenuItem> items)
	{
		foreach (var element in parent.Elements()) {
			if (element.Name.LocalName != "MenuItem") {
				if (element.Name.LocalName is "Condition" or "ComplexCondition" or "Or" or "And") FindMenus(element, menu, path, items);
				continue;
			}
			string Value(string name) => element.Attribute(name)?.Value ?? "";
			var isMenu = Value("type") == "Menu";
			if (Value("label").Length > 0 || Value("type") == "Separator")
				items.Add(new(menu, path, ((IXmlLineInfo)element).LineNumber, new(Value("id"), Value("label"), Value("shortcut").Split('|')[0] is "Control" or "Shift" or "Alt" ? Value("shortcut").Replace("Control", "Ctrl").Replace('|', '+') : Value("shortcut"), isMenu), Value("insertafter"), Value("insertbefore")));
			if (isMenu) FindMenus(element, menu + "/" + Value("id"), path, items);
		}
	}

	static void FindInXml(string path, string text, IReadOnlySet<string> names, ConcurrentBag<(string, string, TextPlace)> found, ConcurrentBag<MenuItem> items)
	{
		if (!Name.Matches(text).Any(m => names.Contains(m.Value))) return;
		XDocument document;
		try { document = XDocument.Parse(text, LoadOptions.SetLineInfo); } catch (XmlException) { return; }
		foreach (var menu in document.Descendants().Where(e => e.Name.LocalName == "Path" && e.Attribute("name") != null)) FindMenus(menu, menu.Attribute("name")!.Value.TrimEnd('/'), path, items);
		var view = document.Root!.Attributes().FirstOrDefault(a => a.Name.LocalName == "Class")?.Value ?? "";
		view = view.Substring(view.LastIndexOf('.') + 1);
		foreach (var element in document.Descendants())
			foreach (var value in element.Attributes().Select(a => a.Value).Concat(element.Nodes().OfType<XText>().Select(t => t.Value)))
				foreach (Match match in Name.Matches(value))
					if (names.Contains(match.Value)) found.Add((match.Value, view, new TextPlace(path, ((IXmlLineInfo)element).LineNumber, PartsOf(element, match.Value))));
	}

	/// <summary>The headings around an element, and then what it is.</summary>
	static string[] PartsOf(XElement element, string name)
	{
		// <Button.ToolTip> says what it is a part of.
		var control = element;
		while (control.Name.LocalName.Contains('.') && control.Parent != null) control = control.Parent;
		var headings = control.Ancestors().Reverse().Select(HeadingOf).Where(h => h.Length > 0 && !h.Contains("${res:" + name + "}", StringComparison.Ordinal));
		return [.. headings, Humps.Replace(control.Name.LocalName, " ")];
	}

	// A menu, a tab and a group have a label, a title or a header; <core:Localize Key> is written like the others.
	static string HeadingOf(XElement element)
	{
		var text = element.Attributes().FirstOrDefault(a => a.Name.LocalName is "label" or "Header" or "Title")?.Value ?? "";
		var name = Regex.Match(text, @"^\{[\w:]*Localize\s+(?:Key=)?(?<name>[\w.]+)\}$");
		if (name.Success) return "${res:" + name.Groups["name"].Value + "}";
		return text.StartsWith('{') ? "" : text;
	}
}
