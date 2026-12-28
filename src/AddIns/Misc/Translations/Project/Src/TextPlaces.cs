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
	static readonly Regex NewView = new(@"\bnew\s+(?<name>\w+)\s*\(", RegexOptions.Compiled);
	static readonly Regex Humps = new(@"(?<=[a-z])(?=[A-Z])", RegexOptions.Compiled);

	const string Options = "${res:Dialog.Options.TreeViewOptions.DialogName}";

	readonly Dictionary<string, IReadOnlyList<TextPlace>> places;

	TextPlaces(Dictionary<string, IReadOnlyList<TextPlace>> places) => this.places = places;

	/// <summary>The places of a text, those that say the most first.</summary>
	public IReadOnlyList<TextPlace> Of(string name) => places.GetValueOrDefault(name) ?? [];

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
	public static TextPlaces Find(string root, IReadOnlySet<string> names, CancellationToken cancellationToken = default)
	{
		var found = new ConcurrentBag<(string Name, string View, TextPlace Place)>();
		var pages = new ConcurrentDictionary<string, string[]>(StringComparer.Ordinal);
		Files(root).AsParallel().WithCancellation(cancellationToken).ForAll(path => {
			string text;
			try { text = File.ReadAllText(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
			if (Path.GetExtension(path).Equals(".cs", StringComparison.OrdinalIgnoreCase)) FindInCode(path, text, names, found, pages);
			else FindInXml(path, text, names, found);
		});
		return new TextPlaces(found.Select(f => f.View.Length > 0 && pages.TryGetValue(f.View, out var page) ? f with { Place = f.Place with { Parts = [.. page, .. f.Place.Parts] } } : f)
			.GroupBy(f => f.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (IReadOnlyList<TextPlace>)g.Select(f => f.Place)
				.OrderByDescending(p => p.Parts.Count).ThenBy(p => p.Path, StringComparer.Ordinal).ThenBy(p => p.Line).ToList(), StringComparer.Ordinal));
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

	static void FindInCode(string path, string text, IReadOnlySet<string> names, ConcurrentBag<(string, string, TextPlace)> found, ConcurrentDictionary<string, string[]> pages)
	{
		// Each class with its own text, up to the next one.
		var classes = Class.Matches(text);
		var parts = new string[classes.Count][];
		for (var i = 0; i < classes.Count; i++) {
			var body = text.Substring(classes[i].Index, (i + 1 < classes.Count ? classes[i + 1].Index : text.Length) - classes[i].Index);
			parts[i] = PartsOf(classes[i].Value, body);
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

	static void FindInXml(string path, string text, IReadOnlySet<string> names, ConcurrentBag<(string, string, TextPlace)> found)
	{
		if (!Name.Matches(text).Any(m => names.Contains(m.Value))) return;
		XDocument document;
		try { document = XDocument.Parse(text, LoadOptions.SetLineInfo); } catch (XmlException) { return; }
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
