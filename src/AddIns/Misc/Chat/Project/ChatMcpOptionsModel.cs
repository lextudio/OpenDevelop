using System.Collections.ObjectModel;
using System.Text.Json;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Chat;

/// <summary>A server in the page's list, as the user types it.</summary>
public sealed class ChatMcpServerRow : NotifyPropertyChangedObject
{
	string name = string.Empty;

	public string Name {
		get => name;
		set => SetProperty(ref name, value);
	}

	/// <summary>A URL, or a command line.</summary>
	internal string Target { get; set; } = string.Empty;

	/// <summary>One <c>NAME=value</c> per line: a program's environment variables, or a URL's HTTP headers.</summary>
	internal string Variables { get; set; } = string.Empty;

	internal bool IsEnabled { get; set; } = true;

	/// <summary>The server as it was saved; null for a new one.</summary>
	internal ChatMcpServer? Saved { get; private init; }

	internal static ChatMcpServerRow From(ChatMcpServer server) => new() {
		Name = server.Name,
		Target = server.Url ?? ChatMcpServers.JoinCommandLine(server.Arguments.Prepend(server.Command!)),
		Variables = string.Join("\n", (server.Url == null ? server.Environment : server.Headers).Select(pair => pair.Key + "=" + pair.Value)),
		IsEnabled = server.IsEnabled,
		Saved = server,
	};

	/// <summary>What is typed, as a server; null while there is neither a command nor a URL.</summary>
	internal ChatMcpServer? ToServer()
	{
		string target = Target.Trim();
		var variables = new Dictionary<string, string>();
		foreach (string line in Variables.Split('\n')) {
			int equals = line.IndexOf('=');
			if (equals > 0)
				variables[line[..equals].Trim()] = line[(equals + 1)..].Trim();
		}
		if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
			return new ChatMcpServer(Name) { Url = target, Headers = variables, IsEnabled = IsEnabled };
		var command = ChatMcpServers.SplitCommandLine(target);
		return command.Count == 0 || command[0].Length == 0 ? null
			: new ChatMcpServer(Name) { Command = command[0], Arguments = command.Skip(1).ToArray(), Environment = variables, IsEnabled = IsEnabled };
	}
}

/// <summary>The MCP Servers page's state; the setting is written when the user accepts the Options dialog.</summary>
public sealed class ChatMcpOptionsModel : OptionsPageModel
{
	readonly string saved;
	ChatMcpServerRow? selected;

	/// <param name="json">The setting.</param>
	/// <param name="repositoryFiles">The <c>.mcp.json</c> files of the open solution.</param>
	internal ChatMcpOptionsModel(string json, IReadOnlyList<string> repositoryFiles, bool isTrusted)
	{
		AddCommand = new AsyncCommand((_, _) => { Add(); return Task.CompletedTask; });
		RemoveCommand = new AsyncCommand((_, _) => { Remove(); return Task.CompletedTask; }) { CanExecute = false };
		if (!string.IsNullOrWhiteSpace(json)) {
			try {
				foreach (var server in ChatMcpServers.Parse(json, _ => { }))
					Servers.Add(ChatMcpServerRow.From(server));
			} catch (JsonException) {
				// Not written by this page; it stays unless the user changes the list.
			}
		}
		saved = ToJson();
		RepositoryText = Describe(repositoryFiles, isTrusted);
		SelectedServer = Servers.FirstOrDefault();
	}

	public ObservableCollection<ChatMcpServerRow> Servers { get; } = new();

	public AsyncCommand AddCommand { get; }
	public AsyncCommand RemoveCommand { get; }

	/// <summary>What the solution's own files add, or why they do not.</summary>
	public string RepositoryText { get; }

	internal bool HasChanges => ToJson() != saved;

	public ChatMcpServerRow? SelectedServer {
		get => selected;
		set {
			if (!SetProperty(ref selected, value))
				return;
			RemoveCommand.CanExecute = value != null;
			foreach (string name in new[] { nameof(HasSelection), nameof(ServerName), nameof(ServerTarget), nameof(ServerVariables), nameof(IsServerEnabled), nameof(Problem) })
				RaiseNotifyPropertyChangedEvent(name);
		}
	}

	public bool HasSelection => selected != null;

	public string ServerName {
		get => selected?.Name ?? string.Empty;
		set => Change(row => row.Name = value ?? string.Empty, nameof(ServerName));
	}

	public string ServerTarget {
		get => selected?.Target ?? string.Empty;
		set => Change(row => row.Target = value ?? string.Empty, nameof(ServerTarget));
	}

	public string ServerVariables {
		get => selected?.Variables ?? string.Empty;
		set => Change(row => row.Variables = value ?? string.Empty, nameof(ServerVariables));
	}

	public bool IsServerEnabled {
		get => selected?.IsEnabled ?? false;
		set => Change(row => row.IsEnabled = value, nameof(IsServerEnabled));
	}

	void Change(Action<ChatMcpServerRow> change, string property)
	{
		if (selected == null)
			return;
		change(selected);
		RaiseNotifyPropertyChangedEvent(property);
		RaiseNotifyPropertyChangedEvent(nameof(Problem));
	}

	/// <summary>Why the selected server would not be saved; empty when it would.</summary>
	public string Problem
		=> selected == null ? string.Empty
			: !ChatMcpServers.IsValidName(selected.Name) || Servers.Any(row => row != selected && row.Name == selected.Name) ? ChatStrings.Text("Mcp.BadName")
			: selected.ToServer() == null ? ChatStrings.Text("Mcp.NoTarget")
			: string.Empty;

	void Add()
	{
		int number = 1;
		while (Servers.Any(row => row.Name == "server" + number))
			number++;
		var added = new ChatMcpServerRow { Name = "server" + number };
		Servers.Add(added);
		SelectedServer = added;
	}

	void Remove()
	{
		if (selected == null)
			return;
		int index = Servers.IndexOf(selected);
		Servers.RemoveAt(index);
		SelectedServer = Servers.Count == 0 ? null : Servers[Math.Min(index, Servers.Count - 1)];
	}

	/// <summary>
	/// The list as the setting keeps it; empty for none. An entry that has a <see cref="Problem"/> stays as it was saved, and a
	/// new one is left out.
	/// </summary>
	internal string ToJson()
	{
		var names = new HashSet<string>(StringComparer.Ordinal);
		var servers = new List<ChatMcpServer>();
		foreach (var row in Servers) {
			if (ChatMcpServers.IsValidName(row.Name) && row.ToServer() is { } edited && names.Add(edited.Name))
				servers.Add(edited);
			else if (row.Saved != null && names.Add(row.Saved.Name))
				servers.Add(row.Saved);
		}
		return servers.Count == 0 ? string.Empty : ChatMcpServers.Write(servers);
	}

	static string Describe(IReadOnlyList<string> files, bool isTrusted)
	{
		if (files.Count == 0)
			return ChatStrings.Text("Mcp.NoRepositoryFile");
		string list = string.Join(", ", files);
		if (!isTrusted)
			return ChatStrings.Format("Mcp.RepositoryNotTrusted", list);
		var problems = new List<string>();
		var names = new List<string>();
		foreach (string file in files) {
			try {
				names.AddRange(ChatMcpServers.Parse(File.ReadAllText(file), problems.Add).Where(server => server.IsEnabled).Select(server => server.Name));
			} catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) {
				problems.Add(ex.Message);
			}
		}
		return ChatStrings.Format("Mcp.Repository", list, names.Count == 0 ? "-" : string.Join(", ", names.Distinct()))
			+ (problems.Count == 0 ? "" : "\n" + string.Join("\n", problems));
	}
}
