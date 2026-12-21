using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Harness;

/// <summary>A tool the built-in agent offers the model: its name, what it does and the JSON schema of its input.</summary>
public sealed record HarnessToolDefinition(string Name, string Description, string InputSchema, ChatPermissionKind? Permission = null);

/// <summary>What a tool answered; <see cref="IsError"/> goes back to the model as an error result.</summary>
public sealed record HarnessToolResult(string Output, bool IsError = false);

/// <summary>A tool call the user has to allow first, and what it would do.</summary>
public sealed record HarnessApproval(ChatPermissionKind Kind, string Title, string? Detail);

/// <summary>A tool's input that does not match its schema; the model gets it back as an error.</summary>
public sealed class HarnessToolInputException : Exception
{
	public HarnessToolInputException(string message) : base(message)
	{
	}
}

/// <summary>
/// The tools the built-in agent works with, confined to one workspace folder: reading and searching run at once,
/// writing a file and running a command wait for the user's approval.
/// </summary>
public sealed class HarnessTools
{
	/// <summary>The most text one result carries; the model is told when the rest was left out.</summary>
	internal const int MaxOutput = 60_000;

	static readonly TimeSpan CommandTime = TimeSpan.FromMinutes(5);

	static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj", "node_modules", ".vs", ".idea" };

	readonly string root;

	public HarnessTools(string workspaceDirectory)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(workspaceDirectory);
		root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceDirectory));
	}

	public string WorkspaceDirectory => root;

	public static IReadOnlyList<HarnessToolDefinition> Definitions { get; } = new[] {
		new HarnessToolDefinition("read_file",
			"Read a text file of the workspace. Lines are numbered from 1. Give offset and limit to read part of a long file.",
			"""{"type":"object","properties":{"path":{"type":"string","description":"Path relative to the workspace folder."},"offset":{"type":"integer","description":"First line to read, from 1."},"limit":{"type":"integer","description":"How many lines to read."}},"required":["path"],"additionalProperties":false}"""),
		new HarnessToolDefinition("list_directory",
			"List the files and folders in a folder of the workspace. Folders end with a slash.",
			"""{"type":"object","properties":{"path":{"type":"string","description":"Folder relative to the workspace folder; empty for the workspace itself."}},"required":["path"],"additionalProperties":false}"""),
		new HarnessToolDefinition("find_files",
			"Find files of the workspace whose path matches a glob such as **/*.cs or src/*.json. Build output and .git are skipped.",
			"""{"type":"object","properties":{"pattern":{"type":"string","description":"Glob relative to the workspace folder."}},"required":["pattern"],"additionalProperties":false}"""),
		new HarnessToolDefinition("search_text",
			"Search the text files of the workspace for a regular expression and list the matching lines with their paths and line numbers.",
			"""{"type":"object","properties":{"pattern":{"type":"string","description":".NET regular expression."},"glob":{"type":"string","description":"Only files whose path matches this glob, such as **/*.cs."}},"required":["pattern"],"additionalProperties":false}"""),
		new HarnessToolDefinition("write_file",
			"Create a file of the workspace or replace all of its text. The user approves the change first.",
			"""{"type":"object","properties":{"path":{"type":"string","description":"Path relative to the workspace folder."},"content":{"type":"string","description":"The file's whole new text."}},"required":["path","content"],"additionalProperties":false}""",
			ChatPermissionKind.FileChange),
		new HarnessToolDefinition("edit_file",
			"Replace one exact piece of text in a file of the workspace. old_text must occur exactly once; include enough context to make it unique. The user approves the change first.",
			"""{"type":"object","properties":{"path":{"type":"string","description":"Path relative to the workspace folder."},"old_text":{"type":"string"},"new_text":{"type":"string"}},"required":["path","old_text","new_text"],"additionalProperties":false}""",
			ChatPermissionKind.FileChange),
		new HarnessToolDefinition("run_command",
			"Run a shell command in the workspace folder (sh on macOS and Linux, cmd on Windows) and return its output and exit code. It stops after five minutes. The user approves the command first.",
			"""{"type":"object","properties":{"command":{"type":"string"}},"required":["command"],"additionalProperties":false}""",
			ChatPermissionKind.Command),
	};

	public static HarnessToolDefinition? Find(string name) => Definitions.FirstOrDefault(tool => tool.Name == name);

	/// <summary>What the user is asked before the call runs; null for a tool that runs without asking.</summary>
	public HarnessApproval? Approval(string name, JsonElement input)
	{
		switch (name) {
			case "write_file": {
				string path = Relative(Resolve(Text(input, "path")));
				return new HarnessApproval(ChatPermissionKind.FileChange, "Write " + path, Excerpt(Text(input, "content")));
			}
			case "edit_file": {
				string path = Relative(Resolve(Text(input, "path")));
				return new HarnessApproval(ChatPermissionKind.FileChange, "Edit " + path,
					"- " + Excerpt(Text(input, "old_text")) + Environment.NewLine + "+ " + Excerpt(Text(input, "new_text")));
			}
			case "run_command":
				return new HarnessApproval(ChatPermissionKind.Command, Text(input, "command"), "in " + root);
			default:
				return null;
		}
	}

	/// <summary>Runs a tool. A wrong input or a failure comes back as an error result, never as an exception.</summary>
	public async Task<HarnessToolResult> RunAsync(string name, JsonElement input, CancellationToken cancellationToken)
	{
		try {
			return name switch {
				"read_file" => ReadFile(input),
				"list_directory" => ListDirectory(input),
				"find_files" => FindFiles(input),
				"search_text" => SearchText(input, cancellationToken),
				"write_file" => WriteFile(input),
				"edit_file" => EditFile(input),
				"run_command" => await RunCommandAsync(Text(input, "command"), cancellationToken).ConfigureAwait(false),
				_ => new HarnessToolResult("There is no tool named " + name + ".", true),
			};
		} catch (OperationCanceledException) {
			throw;
		} catch (Exception ex) when (ex is HarnessToolInputException or IOException or UnauthorizedAccessException or ArgumentException or RegexParseException) {
			return new HarnessToolResult(ex.Message, true);
		}
	}

	/// <summary>Throws <see cref="HarnessToolInputException"/> unless the input has every property the tool's schema requires, with the right type.</summary>
	public static void Validate(HarnessToolDefinition tool, JsonElement input)
	{
		if (input.ValueKind != JsonValueKind.Object)
			throw new HarnessToolInputException("The input of " + tool.Name + " must be a JSON object.");
		using var schema = JsonDocument.Parse(tool.InputSchema);
		var properties = schema.RootElement.GetProperty("properties");
		foreach (var required in schema.RootElement.GetProperty("required").EnumerateArray()) {
			string property = required.GetString()!;
			if (!input.TryGetProperty(property, out _))
				throw new HarnessToolInputException(tool.Name + " needs \"" + property + "\".");
		}
		foreach (var given in input.EnumerateObject()) {
			if (!properties.TryGetProperty(given.Name, out var definition))
				throw new HarnessToolInputException(tool.Name + " has no input \"" + given.Name + "\".");
			string type = definition.GetProperty("type").GetString()!;
			bool matches = type switch {
				"string" => given.Value.ValueKind == JsonValueKind.String,
				"integer" => given.Value.ValueKind == JsonValueKind.Number && given.Value.TryGetInt32(out _),
				_ => true,
			};
			if (!matches)
				throw new HarnessToolInputException("\"" + given.Name + "\" of " + tool.Name + " must be a " + type + ".");
		}
	}

	HarnessToolResult ReadFile(JsonElement input)
	{
		string path = Resolve(Text(input, "path"));
		if (!File.Exists(path))
			return new HarnessToolResult(Relative(path) + " does not exist.", true);
		string[] lines = File.ReadAllLines(path);
		int offset = Math.Max(1, Number(input, "offset") ?? 1);
		int limit = Math.Max(1, Number(input, "limit") ?? 2000);
		var text = new StringBuilder();
		for (int line = offset; line <= lines.Length && line < offset + limit; line++)
			text.Append(line).Append('\t').AppendLine(lines[line - 1]);
		if (lines.Length == 0)
			text.Append("(empty file)");
		else if (offset + limit <= lines.Length)
			text.Append("(").Append(lines.Length - offset - limit + 1).Append(" more lines; read on with offset ").Append(offset + limit).Append(')');
		return new HarnessToolResult(Limit(text.ToString()));
	}

	HarnessToolResult ListDirectory(JsonElement input)
	{
		string path = Resolve(Text(input, "path"));
		if (!Directory.Exists(path))
			return new HarnessToolResult(Relative(path) + " is not a folder.", true);
		var entries = Directory.EnumerateDirectories(path).Select(entry => Path.GetFileName(entry) + "/")
			.Concat(Directory.EnumerateFiles(path).Select(Path.GetFileName))
			.OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase);
		string text = string.Join("\n", entries);
		return new HarnessToolResult(text.Length == 0 ? "(empty folder)" : Limit(text));
	}

	HarnessToolResult FindFiles(JsonElement input)
	{
		var glob = Glob(Text(input, "pattern"));
		var found = WorkspaceFiles().Select(Relative).Where(path => glob.IsMatch(path)).Take(1000).ToList();
		return new HarnessToolResult(found.Count == 0 ? "No file matches." : Limit(string.Join("\n", found)));
	}

	HarnessToolResult SearchText(JsonElement input, CancellationToken cancellationToken)
	{
		var pattern = new Regex(Text(input, "pattern"), RegexOptions.None, TimeSpan.FromSeconds(2));
		var glob = input.TryGetProperty("glob", out var value) && value.GetString() is { Length: > 0 } given ? Glob(given) : null;
		var text = new StringBuilder();
		int matches = 0;
		foreach (string file in WorkspaceFiles()) {
			cancellationToken.ThrowIfCancellationRequested();
			string relative = Relative(file);
			if (glob != null && !glob.IsMatch(relative))
				continue;
			if (new FileInfo(file).Length > 2_000_000 || IsBinary(file))
				continue;
			int number = 0;
			foreach (string line in File.ReadLines(file)) {
				number++;
				if (!pattern.IsMatch(line))
					continue;
				text.Append(relative).Append(':').Append(number).Append(": ").AppendLine(line.Length > 300 ? line[..300] + "..." : line);
				if (++matches >= 500 || text.Length > MaxOutput)
					return new HarnessToolResult(Limit(text.ToString()) + "\n(more matches left out; narrow the search)");
			}
		}
		return new HarnessToolResult(matches == 0 ? "No match." : text.ToString());
	}

	HarnessToolResult WriteFile(JsonElement input)
	{
		string path = Resolve(Text(input, "path"));
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		bool existed = File.Exists(path);
		File.WriteAllText(path, Text(input, "content"));
		return new HarnessToolResult((existed ? "Replaced " : "Created ") + Relative(path) + ".");
	}

	HarnessToolResult EditFile(JsonElement input)
	{
		string path = Resolve(Text(input, "path"));
		if (!File.Exists(path))
			return new HarnessToolResult(Relative(path) + " does not exist.", true);
		string oldText = Text(input, "old_text");
		if (oldText.Length == 0)
			return new HarnessToolResult("old_text is empty.", true);
		string text = File.ReadAllText(path);
		int first = text.IndexOf(oldText, StringComparison.Ordinal);
		if (first < 0)
			return new HarnessToolResult("old_text does not occur in " + Relative(path) + ".", true);
		if (text.IndexOf(oldText, first + oldText.Length, StringComparison.Ordinal) >= 0)
			return new HarnessToolResult("old_text occurs more than once in " + Relative(path) + "; include more context.", true);
		File.WriteAllText(path, string.Concat(text.AsSpan(0, first), Text(input, "new_text"), text.AsSpan(first + oldText.Length)));
		return new HarnessToolResult("Edited " + Relative(path) + ".");
	}

	async Task<HarnessToolResult> RunCommandAsync(string command, CancellationToken cancellationToken)
	{
		var start = OperatingSystem.IsWindows()
			? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/d", "/c", command } }
			: new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", command } };
		start.WorkingDirectory = root;
		start.RedirectStandardOutput = true;
		start.RedirectStandardError = true;
		start.RedirectStandardInput = true;
		start.UseShellExecute = false;
		using var process = Process.Start(start) ?? throw new IOException("The command did not start.");
		process.StandardInput.Close();
		var output = new StringBuilder();
		var gate = new object();
		void Add(string? line)
		{
			if (line == null)
				return;
			lock (gate) {
				if (output.Length <= MaxOutput)
					output.AppendLine(line);
			}
		}
		process.OutputDataReceived += (_, e) => Add(e.Data);
		process.ErrorDataReceived += (_, e) => Add(e.Data);
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		limit.CancelAfter(CommandTime);
		try {
			await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
		} catch (OperationCanceledException) {
			try {
				process.Kill(entireProcessTree: true);
			} catch (InvalidOperationException) {
			}
			cancellationToken.ThrowIfCancellationRequested();
			lock (gate)
				return new HarnessToolResult(Limit(output.ToString()) + "\n(stopped after " + CommandTime.TotalMinutes + " minutes)", true);
		}
		process.WaitForExit();
		lock (gate) {
			string text = Limit(output.ToString()).TrimEnd();
			return new HarnessToolResult((text.Length == 0 ? "(no output)" : text) + "\nexit code " + process.ExitCode, process.ExitCode != 0);
		}
	}

	/// <summary>The full path of a workspace path; a path that leads out of the workspace is refused.</summary>
	internal string Resolve(string path)
	{
		string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, path)));
		if (!Inside(full))
			throw new HarnessToolInputException(path + " is outside the workspace folder.");
		// A link inside the workspace may point out of it.
		for (string? current = full; current != null && current.Length > root.Length; current = Path.GetDirectoryName(current)) {
			var info = new FileInfo(current);
			if (info.Exists || Directory.Exists(current)) {
				var target = info.Exists ? info.ResolveLinkTarget(returnFinalTarget: true) : new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true);
				if (target != null && !Inside(Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.FullName))))
					throw new HarnessToolInputException(path + " leads outside the workspace folder.");
			}
		}
		return full;
	}

	bool Inside(string full)
	{
		var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
		return string.Equals(full, root, comparison)
			|| full.StartsWith(root + Path.DirectorySeparatorChar, comparison);
	}

	string Relative(string full)
	{
		string relative = Path.GetRelativePath(root, full).Replace('\\', '/');
		return relative == "." ? "." : relative;
	}

	IEnumerable<string> WorkspaceFiles()
	{
		var folders = new Stack<string>();
		folders.Push(root);
		while (folders.Count > 0) {
			string folder = folders.Pop();
			IEnumerable<string> files, children;
			try {
				files = Directory.EnumerateFiles(folder).ToList();
				children = Directory.EnumerateDirectories(folder).ToList();
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				continue;
			}
			foreach (string file in files)
				yield return file;
			foreach (string child in children) {
				if (!SkippedFolders.Contains(Path.GetFileName(child)) && new DirectoryInfo(child).LinkTarget == null)
					folders.Push(child);
			}
		}
	}

	/// <summary>A glob as a regular expression over a '/'-separated relative path: ** crosses folders, * and ? do not.</summary>
	internal static Regex Glob(string glob)
	{
		var pattern = new StringBuilder("^");
		glob = glob.Replace('\\', '/').TrimStart('/');
		for (int i = 0; i < glob.Length; i++) {
			char c = glob[i];
			if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*') {
				bool slash = i + 2 < glob.Length && glob[i + 2] == '/';
				pattern.Append(slash ? "(?:.*/)?" : ".*");
				i += slash ? 2 : 1;
			} else if (c == '*') {
				pattern.Append("[^/]*");
			} else if (c == '?') {
				pattern.Append("[^/]");
			} else {
				pattern.Append(Regex.Escape(c.ToString()));
			}
		}
		return new Regex(pattern.Append('$').ToString(), RegexOptions.IgnoreCase);
	}

	static bool IsBinary(string file)
	{
		using var stream = File.OpenRead(file);
		Span<byte> start = stackalloc byte[4096];
		int read = stream.Read(start);
		return start[..read].IndexOf((byte)0) >= 0;
	}

	static string Text(JsonElement input, string property)
	{
		if (!input.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
			throw new HarnessToolInputException("\"" + property + "\" must be a string.");
		return value.GetString()!;
	}

	static int? Number(JsonElement input, string property)
		=> input.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

	static string Excerpt(string text) => text.Length > 2000 ? text[..2000] + "..." : text;

	internal static string Limit(string text)
		=> text.Length <= MaxOutput ? text : text[..MaxOutput] + "\n(" + (text.Length - MaxOutput) + " more characters left out)";
}
