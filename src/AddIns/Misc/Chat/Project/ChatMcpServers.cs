using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenDevelop.Chat;

/// <summary>
/// An MCP server the user added in Tools &gt; Options or a repository names in its <c>.mcp.json</c>: a program
/// (<see cref="Command"/>) that speaks on stdin and stdout, or a <see cref="Url"/> (streamable HTTP).
/// </summary>
public sealed record ChatMcpServer(string Name)
{
	public string? Command { get; init; }
	public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();
	public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
	public string? Url { get; init; }
	public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
	public bool IsEnabled { get; init; } = true;

	/// <summary>It comes from the repository's <c>.mcp.json</c>, which Claude Code reads by itself.</summary>
	public bool IsFromRepository { get; init; }
}

/// <summary>
/// Reads and writes the <c>.mcp.json</c> format that Claude Code, Visual Studio and others share:
/// <c>{ "mcpServers": { "name": { "command": "...", "args": [...], "env": {...} } } }</c>, or <c>"type": "http"</c> with
/// <c>"url"</c> and <c>"headers"</c>.
/// </summary>
public static partial class ChatMcpServers
{
	public const string FileName = ".mcp.json";

	// What every agent takes as a name; Codex takes nothing else.
	[GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
	private static partial Regex ValidName();

	[GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)(?::-([^}]*))?\}")]
	private static partial Regex Variable();

	/// <summary>Whether a server may have this name; the IDE's own server keeps its name.</summary>
	public static bool IsValidName(string? name) => name != null && ValidName().IsMatch(name) && name != ChatAgentContext.ServerName;

	/// <summary>The servers of <paramref name="json"/> as written, without their variables replaced.</summary>
	/// <param name="report">Gets a line for each entry that cannot be used.</param>
	/// <exception cref="JsonException">It is not a JSON object.</exception>
	public static IReadOnlyList<ChatMcpServer> Parse(string json, Action<string> report)
	{
		var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
			?? throw new JsonException("The file is not a JSON object.");
		var found = new List<ChatMcpServer>();
		// Visual Studio also writes "servers".
		if ((root["mcpServers"] ?? root["servers"]) is not JsonObject servers)
			return found;
		foreach (var (name, node) in servers) {
			if (!IsValidName(name)) {
				report("the server name '" + name + "' cannot be used.");
				continue;
			}
			if (node is not JsonObject entry)
				continue;
			string? command = Text(entry["command"]), url = Text(entry["url"]);
			if (string.IsNullOrWhiteSpace(command) == string.IsNullOrWhiteSpace(url)) {
				report("the server '" + name + "' needs either a command or a URL.");
				continue;
			}
			if (Text(entry["type"]) is { } type && type is not ("stdio" or "http" or "streamable-http")) {
				report("the server '" + name + "' has the transport '" + type + "', which not every agent has.");
				continue;
			}
			found.Add(new ChatMcpServer(name) {
				Command = string.IsNullOrWhiteSpace(command) ? null : command,
				Arguments = (entry["args"] as JsonArray)?.Select(Text).OfType<string>().ToArray() ?? Array.Empty<string>(),
				Environment = Pairs(entry["env"]),
				Url = string.IsNullOrWhiteSpace(url) ? null : url,
				Headers = Pairs(entry["headers"]),
				IsEnabled = !(entry["disabled"] is JsonValue disabled && disabled.TryGetValue(out bool isDisabled) && isDisabled),
			});
		}
		return found;
	}

	static string? Text(JsonNode? node) => node is JsonValue value ? value.TryGetValue(out string? text) ? text : value.ToJsonString() : null;

	static IReadOnlyDictionary<string, string> Pairs(JsonNode? node)
		=> (node as JsonObject)?.Where(pair => Text(pair.Value) != null).ToDictionary(pair => pair.Key, pair => Text(pair.Value)!) ?? new Dictionary<string, string>();

	/// <summary>
	/// The words of a command line: separated by blanks, unless in double quotes. A backslash is an ordinary character (a Windows
	/// path) except before a double quote, by the rules Windows programs share.
	/// </summary>
	public static IReadOnlyList<string> SplitCommandLine(string text)
	{
		var words = new List<string>();
		var word = new System.Text.StringBuilder();
		bool quoted = false, any = false;
		for (int i = 0; i < text.Length; i++) {
			int slashes = 0;
			while (i < text.Length && text[i] == '\\') {
				slashes++;
				i++;
			}
			bool beforeQuote = i < text.Length && text[i] == '"';
			word.Append('\\', beforeQuote ? slashes / 2 : slashes);
			any |= slashes > 0;
			if (i == text.Length)
				break;
			if (beforeQuote) {
				any = true;
				if (slashes % 2 == 1)
					word.Append('"');
				else
					quoted = !quoted;
			} else if (char.IsWhiteSpace(text[i]) && !quoted) {
				if (any)
					words.Add(word.ToString());
				word.Clear();
				any = false;
			} else {
				word.Append(text[i]);
				any = true;
			}
		}
		if (any)
			words.Add(word.ToString());
		return words;
	}

	/// <summary>The opposite of <see cref="SplitCommandLine"/>.</summary>
	public static string JoinCommandLine(IEnumerable<string> words) => string.Join(' ', words.Select(word => {
		if (word.Length > 0 && !word.Any(character => char.IsWhiteSpace(character) || character == '"'))
			return word;
		var quoted = new System.Text.StringBuilder("\"");
		int slashes = 0;
		foreach (char character in word) {
			// Backslashes count as themselves until a quote follows them.
			if (character == '"')
				quoted.Append('\\', slashes + 1);
			slashes = character == '\\' ? slashes + 1 : 0;
			quoted.Append(character);
		}
		return quoted.Append('\\', slashes).Append('"').ToString();
	}));

	/// <summary>The servers as a <c>.mcp.json</c> text.</summary>
	public static string Write(IEnumerable<ChatMcpServer> servers, bool indented = false)
	{
		var entries = new JsonObject();
		foreach (var server in servers) {
			var entry = new JsonObject();
			if (server.Url != null) {
				entry["type"] = "http";
				entry["url"] = server.Url;
				if (server.Headers.Count > 0)
					entry["headers"] = Object(server.Headers);
			} else {
				entry["command"] = server.Command;
				if (server.Arguments.Count > 0)
					entry["args"] = new JsonArray(server.Arguments.Select(argument => (JsonNode)argument).ToArray());
				if (server.Environment.Count > 0)
					entry["env"] = Object(server.Environment);
			}
			if (!server.IsEnabled)
				entry["disabled"] = true;
			entries[server.Name] = entry;
		}
		return new JsonObject { ["mcpServers"] = entries }.ToJsonString(new JsonSerializerOptions { WriteIndented = indented });
	}

	static JsonObject Object(IReadOnlyDictionary<string, string> pairs)
	{
		var result = new JsonObject();
		foreach (var (name, value) in pairs)
			result[name] = value;
		return result;
	}

	/// <summary>
	/// The server with <c>${NAME}</c> and <c>${NAME:-default}</c> replaced from the environment, as Claude Code does. A variable
	/// that is not set and has no default is an error: the server would get the placeholder as its password.
	/// </summary>
	/// <exception cref="InvalidOperationException">A variable is not set.</exception>
	public static ChatMcpServer Expand(ChatMcpServer server, Func<string, string?> variable)
	{
		string Replace(string text) => Variable().Replace(text, match =>
			variable(match.Groups[1].Value) is { Length: > 0 } value ? value
			: match.Groups[2].Success ? match.Groups[2].Value
			: throw new InvalidOperationException("the server '" + server.Name + "' needs the environment variable " + match.Groups[1].Value + "."));

		return server with {
			Command = server.Command == null ? null : Replace(server.Command),
			Arguments = server.Arguments.Select(Replace).ToArray(),
			Environment = server.Environment.ToDictionary(pair => pair.Key, pair => Replace(pair.Value)),
			Url = server.Url == null ? null : Replace(server.Url),
			Headers = server.Headers.ToDictionary(pair => pair.Key, pair => Replace(pair.Value)),
		};
	}

	/// <summary>
	/// The <c>.mcp.json</c> files that apply to <paramref name="directory"/>, the nearest first: its own and those of the folders
	/// above it up to the repository's root. Outside a repository only its own counts.
	/// </summary>
	public static IReadOnlyList<string> FindRepositoryFiles(string directory)
	{
		var folders = new List<string>();
		bool inRepository = false;
		for (var folder = new DirectoryInfo(Path.GetFullPath(directory)); folder != null && !inRepository; folder = folder.Parent) {
			folders.Add(folder.FullName);
			string git = Path.Combine(folder.FullName, ".git");
			inRepository = Directory.Exists(git) || File.Exists(git); // a file in a worktree or submodule
		}
		return (inRepository ? folders : folders.Take(1)).Select(folder => Path.Combine(folder, FileName)).Where(File.Exists).ToArray();
	}

	/// <summary>
	/// The enabled servers for a conversation in <paramref name="directory"/>, ready to start. For a name that is used twice, the
	/// nearest repository file wins, and the user's own list comes last. An entry or file that cannot be used is reported and
	/// left out.
	/// </summary>
	/// <param name="userJson">The user's list, in the same format.</param>
	/// <param name="includeRepository">Whether the user trusts the folder: these files start programs.</param>
	public static IReadOnlyList<ChatMcpServer> Resolve(string? userJson, string directory, bool includeRepository, Action<string> report)
	{
		var found = new Dictionary<string, ChatMcpServer>(StringComparer.Ordinal);
		void Add(string json, string from, bool isFromRepository)
		{
			try {
				foreach (var server in Parse(json, message => report(from + ": " + message)))
					found.TryAdd(server.Name, server with { IsFromRepository = isFromRepository });
			} catch (JsonException ex) {
				report(from + ": " + ex.Message);
			}
		}
		if (includeRepository) {
			foreach (string file in FindRepositoryFiles(directory)) {
				try {
					Add(File.ReadAllText(file), file, true);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
					report(ex.Message);
				}
			}
		}
		if (!string.IsNullOrWhiteSpace(userJson))
			Add(userJson, "Options", false);
		var result = new List<ChatMcpServer>();
		foreach (var server in found.Values.Where(server => server.IsEnabled)) {
			try {
				result.Add(Expand(server, System.Environment.GetEnvironmentVariable));
			} catch (InvalidOperationException ex) {
				report(ex.Message);
			}
		}
		return result;
	}
}
