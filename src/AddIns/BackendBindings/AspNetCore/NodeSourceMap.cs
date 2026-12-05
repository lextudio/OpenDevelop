using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ICSharpCode.AspNetCore;

/// <summary>
/// A version 3 source map (the .js.map a TypeScript build writes): converts positions between the generated JavaScript and the
/// original sources. Lines and columns are zero-based, as in the Chrome DevTools Protocol.
/// </summary>
public sealed class NodeSourceMap
{
	readonly record struct Segment(int GeneratedLine, int GeneratedColumn, int Source, int Line, int Column);

	readonly List<Segment> segments;

	NodeSourceMap(string generatedFile, string[] sources, List<Segment> segments)
	{
		GeneratedFile = generatedFile;
		Sources = sources;
		this.segments = segments;
	}

	/// <summary>The generated file this map describes.</summary>
	public string GeneratedFile { get; }

	/// <summary>Absolute paths of the original sources.</summary>
	public IReadOnlyList<string> Sources { get; }

	/// <summary>Reads <paramref name="mapPath"/>; null when it is not a usable map.</summary>
	public static NodeSourceMap Load(string mapPath, string generatedFile)
	{
		try {
			return Parse(File.ReadAllText(mapPath), Path.GetDirectoryName(Path.GetFullPath(mapPath)), generatedFile);
		} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) {
			return null;
		}
	}

	public static NodeSourceMap Parse(string json, string mapDirectory, string generatedFile) =>
		Parse(json, (sourceRoot, source) => ToPath(mapDirectory, sourceRoot, source), generatedFile);

	/// <param name="resolveSource">Turns a map's sourceRoot and one source entry into the local file path of that source.</param>
	public static NodeSourceMap Parse(string json, Func<string, string, string> resolveSource, string generatedFile)
	{
		using var document = JsonDocument.Parse(json);
		var root = document.RootElement;
		if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("mappings", out var mappings) || mappings.ValueKind != JsonValueKind.String
			|| !root.TryGetProperty("sources", out var sourceList) || sourceList.ValueKind != JsonValueKind.Array)
			return null;
		string sourceRoot = root.TryGetProperty("sourceRoot", out var rootValue) && rootValue.ValueKind == JsonValueKind.String ? rootValue.GetString() : "";
		var sources = sourceList.EnumerateArray()
			.Select(item => resolveSource(sourceRoot, item.ValueKind == JsonValueKind.String ? item.GetString() : ""))
			.ToArray();

		var list = new List<Segment>();
		int line = 0, source = 0, origLine = 0, origColumn = 0;
		foreach (string lineText in mappings.GetString().Split(';')) {
			int column = 0;
			foreach (string text in lineText.Split(',', StringSplitOptions.RemoveEmptyEntries)) {
				int position = 0;
				var fields = new List<int>(5);
				while (position < text.Length)
					fields.Add(ReadVlq(text, ref position));
				if (fields.Count < 4)
					continue; // a generated-only segment maps to no source
				column += fields[0];
				source += fields[1];
				origLine += fields[2];
				origColumn += fields[3];
				if (source >= 0 && source < sources.Length)
					list.Add(new Segment(line, column, source, origLine, origColumn));
			}
			line++;
		}
		// Segments are produced in generated order; keep that order so a position lookup can search it.
		return new NodeSourceMap(generatedFile, sources, list);
	}

	static string ToPath(string mapDirectory, string sourceRoot, string source)
	{
		if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile)
			return uri.LocalPath;
		return Path.GetFullPath(Path.Combine(sourceRoot ?? "", source ?? ""), mapDirectory);
	}

	const string Base64 = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

	static int ReadVlq(string text, ref int position)
	{
		int result = 0, shift = 0;
		while (true) {
			if (position >= text.Length)
				throw new JsonException("Truncated source map segment.");
			int digit = Base64.IndexOf(text[position++]);
			if (digit < 0)
				throw new JsonException("Invalid source map character.");
			result += (digit & 31) << shift;
			if ((digit & 32) == 0)
				break;
			shift += 5;
		}
		return (result & 1) == 0 ? result >> 1 : -(result >> 1);
	}

	/// <summary>The original position of a generated one: the last mapping at or before it on the same generated line.</summary>
	public bool TryGetOriginal(int generatedLine, int generatedColumn, out string file, out int line, out int column)
	{
		file = null;
		line = column = 0;
		Segment? best = null;
		foreach (var segment in segments) {
			if (segment.GeneratedLine < generatedLine)
				continue;
			if (segment.GeneratedLine > generatedLine)
				break;
			// Before the line's first mapping (the indentation), the first mapping of the line stands in.
			if (best == null || segment.GeneratedColumn <= generatedColumn)
				best = segment;
		}
		if (best is not { } found)
			return false;
		file = Sources[found.Source];
		line = found.Line;
		column = found.Column;
		return true;
	}

	/// <summary>
	/// The generated line for the first statement at or after an original line: a breakpoint on a line that emits nothing
	/// (a blank line, a type declaration) moves to the next line that does, as in other debuggers.
	/// </summary>
	public bool TryGetGeneratedLine(string sourceFile, int line, out int generatedLine, out int generatedColumn)
	{
		generatedLine = generatedColumn = 0;
		int index = Array.FindIndex(Sources.ToArray(), source => SamePath(source, sourceFile));
		if (index < 0)
			return false;
		Segment? best = null;
		foreach (var segment in segments) {
			if (segment.Source != index || segment.Line < line)
				continue;
			if (best is not { } current || segment.Line < current.Line
				|| segment.Line == current.Line && (segment.GeneratedLine < current.GeneratedLine
					|| segment.GeneratedLine == current.GeneratedLine && segment.GeneratedColumn < current.GeneratedColumn))
				best = segment;
		}
		if (best is not { } found)
			return false;
		generatedLine = found.GeneratedLine;
		generatedColumn = found.GeneratedColumn;
		return true;
	}

	public bool HasSource(string file) => Sources.Any(source => SamePath(source, file));

	/// <summary>Compares paths the way the IDE's bookmarks and a Node script URL spell them (macOS reports /private/tmp for /tmp).</summary>
	public static bool SamePath(string left, string right) =>
		string.Equals(Normalize(left), Normalize(right), OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

	static string Normalize(string path)
	{
		if (string.IsNullOrEmpty(path))
			return "";
		path = Path.GetFullPath(path);
		return OperatingSystem.IsMacOS() && path.StartsWith("/private/", StringComparison.Ordinal) ? path.Substring("/private".Length) : path;
	}

	/// <summary>Maps found under a directory (a compiled output folder); node_modules and dot folders are skipped.</summary>
	public static IReadOnlyList<NodeSourceMap> Discover(string directory, int limit = 2000)
	{
		var found = new List<NodeSourceMap>();
		var pending = new Stack<string>();
		pending.Push(directory);
		int visited = 0;
		while (pending.Count > 0 && visited++ < limit) {
			string current = pending.Pop();
			try {
				foreach (string map in Directory.EnumerateFiles(current, "*.js.map")) {
					var loaded = Load(map, map.Substring(0, map.Length - ".map".Length));
					if (loaded != null)
						found.Add(loaded);
				}
				foreach (string child in Directory.EnumerateDirectories(current)) {
					string name = Path.GetFileName(child);
					if (name != "node_modules" && !name.StartsWith("."))
						pending.Push(child);
				}
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
			}
		}
		return found;
	}
}
