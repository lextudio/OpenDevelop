using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;

namespace Debugger.AddIn.Breakpoints
{
	/// <summary>A line breakpoint in an exported file. What a breakpoint does by default is left out.</summary>
	public sealed class BreakpointFileEntry
	{
		/// <summary>Relative to the file's folder (the solution's when exported), with forward slashes.</summary>
		public string File { get; set; }
		public int Line { get; set; }
		/// <summary>The statement's column for a breakpoint on one statement of a line; 0 for the line's.</summary>
		public int Column { get; set; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool Disabled { get; set; }
		public string Condition { get; set; }
		public string HitCondition { get; set; }
		public string LogMessage { get; set; }
		public bool Snapshot { get; set; }
		public int SnapshotLimit { get; set; }
		public string[] SnapshotExpressions { get; set; }
		public string Filter { get; set; }
		public bool Temporary { get; set; }
		public string[] Labels { get; set; }
		/// <summary>The breakpoint's name for those that wait for it.</summary>
		public string Key { get; set; }
		public string WaitFor { get; set; }
	}

	/// <summary>A function breakpoint in an exported file.</summary>
	public sealed class FunctionBreakpointFileEntry
	{
		public string Name { get; set; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool Disabled { get; set; }
		public string Condition { get; set; }
	}

	/// <summary>
	/// Breakpoints saved to a JSON file and read back, to move them to another machine, another clone or a colleague:
	/// <c>{ "version": 1, "breakpoints": [ { "file": "src/Program.cs", "line": 12, "condition": "x > 1" } ], "functionBreakpoints": [ { "name": "Main" } ] }</c>.
	/// </summary>
	public static class BreakpointFile
	{
		public const int Version = 1;

		static readonly JsonSerializerOptions options = new() {
			PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
			WriteIndented = true,
			ReadCommentHandling = JsonCommentHandling.Skip,
			AllowTrailingCommas = true,
			PropertyNameCaseInsensitive = true,
		};

		sealed class Content
		{
			public int Version { get; set; }
			public List<BreakpointFileEntry> Breakpoints { get; set; }
			public List<FunctionBreakpointFileEntry> FunctionBreakpoints { get; set; }
		}

		public static string Write(IEnumerable<BreakpointFileEntry> breakpoints, IEnumerable<FunctionBreakpointFileEntry> functionBreakpoints)
		{
			var content = new Content { Version = Version, Breakpoints = breakpoints.ToList(), FunctionBreakpoints = functionBreakpoints.ToList() };
			if (content.FunctionBreakpoints.Count == 0)
				content.FunctionBreakpoints = null;
			return JsonSerializer.Serialize(content, options);
		}

		/// <exception cref="FormatException">Not a breakpoint file, or one of a newer version.</exception>
		public static (IReadOnlyList<BreakpointFileEntry> Breakpoints, IReadOnlyList<FunctionBreakpointFileEntry> FunctionBreakpoints) Read(string json)
		{
			Content content;
			try {
				content = JsonSerializer.Deserialize<Content>(json, options);
			} catch (JsonException ex) {
				throw new FormatException(ex.Message, ex);
			}
			if (content == null || content.Breakpoints == null && content.FunctionBreakpoints == null)
				throw new FormatException("The file holds no breakpoints.");
			if (content.Version > Version)
				throw new FormatException("The file is of a newer version (" + content.Version + ") of the format.");
			var breakpoints = (content.Breakpoints ?? new List<BreakpointFileEntry>()).Where(b => !string.IsNullOrWhiteSpace(b?.File) && b.Line > 0).ToList();
			var functions = (content.FunctionBreakpoints ?? new List<FunctionBreakpointFileEntry>()).Where(f => !string.IsNullOrWhiteSpace(f?.Name)).ToList();
			return (breakpoints, functions);
		}

		/// <summary>The path to write for a file: relative to <paramref name="baseDirectory"/> where it is inside, with forward slashes.</summary>
		public static string RelativePath(string baseDirectory, string path)
		{
			if (!string.IsNullOrEmpty(baseDirectory)) {
				var relative = Path.GetRelativePath(baseDirectory, path);
				if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
					return relative.Replace('\\', '/');
			}
			return path.Replace('\\', '/');
		}

		/// <summary>The full path of a file as written, relative to <paramref name="baseDirectory"/> or rooted.</summary>
		public static string FullPath(string baseDirectory, string path)
		{
			var native = path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
			return Path.GetFullPath(Path.IsPathRooted(native) || string.IsNullOrEmpty(baseDirectory) ? native : Path.Combine(baseDirectory, native));
		}

		internal static BreakpointFileEntry ToEntry(BreakpointBookmark b, string baseDirectory) => new() {
			File = RelativePath(baseDirectory, b.FileName.ToString()),
			Line = b.LineNumber,
			Column = b.IsColumnBreakpoint ? b.ColumnNumber : 0,
			Disabled = !b.IsEnabled,
			Condition = b.Condition,
			HitCondition = b.HitCondition,
			LogMessage = b.LogMessage,
			Snapshot = b.TakesSnapshot,
			SnapshotLimit = b.SnapshotLimit,
			SnapshotExpressions = b.SnapshotExpressionList.Count > 0 ? b.SnapshotExpressionList.ToArray() : null,
			Filter = b.Filter,
			Temporary = b.IsTemporary,
			Labels = b.Labels == null ? null : BreakpointBookmark.SplitLabels(b.Labels).ToArray(),
			// Only one that others wait for needs its name
			Key = b.Key != null && SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>().Any(other => other.WaitFor == b.Key) ? b.Key : null,
			WaitFor = b.WaitForBreakpoint?.Key,
		};

		/// <summary>Writes the solution's breakpoints, function breakpoints included.</summary>
		public static void Export(string path)
		{
			var baseDirectory = Path.GetDirectoryName(Path.GetFullPath(path));
			var breakpoints = SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>().Where(b => b.FileName != null)
				.OrderBy(b => b.FileName.ToString(), StringComparer.OrdinalIgnoreCase).ThenBy(b => b.LineNumber).ThenBy(b => b.ColumnNumber)
				.Select(b => ToEntry(b, baseDirectory)).ToList();
			FunctionBreakpoints.EnsureLoaded();
			var functions = FunctionBreakpoints.All.Select(f => new FunctionBreakpointFileEntry { Name = f.FunctionName, Disabled = !f.IsEnabled, Condition = f.Condition });
			File.WriteAllText(path, Write(breakpoints, functions));
		}

		/// <summary>
		/// Adds a file's breakpoints to the solution's: a line, statement or method that has a breakpoint keeps its own. Their paths are
		/// relative to the file's folder.
		/// </summary>
		/// <returns>How many were added.</returns>
		public static int Import(string path)
		{
			var (entries, functions) = Read(File.ReadAllText(path));
			var baseDirectory = Path.GetDirectoryName(Path.GetFullPath(path));
			var existing = SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>().ToList();
			// A name taken already gets a new one, which those that wait for it in the file follow
			var keys = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (var entry in entries.Where(e => e.Key != null))
				keys[entry.Key] = existing.Any(b => b.Key == entry.Key) ? Guid.NewGuid().ToString("N").Substring(0, 12) : entry.Key;
			var added = new List<BreakpointBookmark>();
			foreach (var entry in entries) {
				var fileName = FileName.Create(FullPath(baseDirectory, entry.File));
				bool taken = existing.Concat(added).Any(b => b.FileName == fileName && b.LineNumber == entry.Line
					&& (b.IsColumnBreakpoint ? b.ColumnNumber : 0) == Math.Max(0, entry.Column));
				if (taken)
					continue;
				var bookmark = new BreakpointBookmark(fileName, new TextLocation(entry.Line, Math.Max(1, entry.Column))) {
					IsColumnBreakpoint = entry.Column > 0,
					IsEnabled = !entry.Disabled,
					Condition = entry.Condition,
					HitCondition = entry.HitCondition,
					LogMessage = entry.LogMessage,
					TakesSnapshot = entry.Snapshot,
					SnapshotLimit = entry.SnapshotLimit,
					SnapshotExpressions = entry.SnapshotExpressions == null ? null : string.Join("; ", entry.SnapshotExpressions),
					Filter = entry.Filter,
					IsTemporary = entry.Temporary,
					Labels = entry.Labels == null ? null : string.Join(", ", entry.Labels),
					Key = entry.Key == null ? null : keys[entry.Key],
					WaitFor = entry.WaitFor == null ? null : keys.TryGetValue(entry.WaitFor, out var key) ? key : entry.WaitFor,
				};
				SD.BookmarkManager.AddMark(bookmark);
				added.Add(bookmark);
			}
			foreach (var file in added.GroupBy(b => b.FileName))
				ICSharpCode.SharpDevelop.Services.WindowsDebugger.BreakpointsChanged(file.Key, file.First().LineNumber);
			FunctionBreakpoints.EnsureLoaded();
			int functionsAdded = 0;
			foreach (var function in functions.Where(f => FunctionBreakpoints.All.All(b => b.FunctionName != f.Name.Trim()))) {
				FunctionBreakpoints.Add(function.Name, function.Condition).IsEnabled = !function.Disabled;
				functionsAdded++;
			}
			return added.Count + functionsAdded;
		}
	}
}
