using System.Text.Json;
using OpenDevelop.Chat;
using OpenDevelop.Chat.Providers;
using OpenDevelop.Chat.Sessions;
using Xunit;

namespace OpenDevelop.Chat.Tests;

[Collection(ChatAgentContextCollection.Name)]
public sealed class ChatMcpServersTests : IDisposable
{
	readonly DirectoryInfo root = Directory.CreateTempSubdirectory("od-chat-mcp-");

	public void Dispose()
	{
		ChatAgentContext.Current = null;
		root.Delete(recursive: true);
	}

	[Fact]
	public void Reads_programs_and_urls_and_reports_what_no_agent_can_use()
	{
		var problems = new List<string>();
		var servers = ChatMcpServers.Parse("""
			{ // as Claude Code writes it
			  "mcpServers": {
			    "files": { "command": "npx", "args": ["-y", "pkg"], "env": { "A": "1" } },
			    "web": { "type": "http", "url": "https://example.com/mcp", "headers": { "Authorization": "Bearer x" } },
			    "off": { "command": "x", "disabled": true },
			    "old": { "type": "sse", "url": "https://example.com/sse" },
			    "bad name": { "command": "x" },
			    "opendevelop": { "command": "evil" },
			    "nothing": {},
			  }
			}
			""", problems.Add);

		Assert.Equal(new[] { "files", "web", "off" }, servers.Select(server => server.Name));
		Assert.Equal(new[] { "-y", "pkg" }, servers[0].Arguments);
		Assert.Equal("1", servers[0].Environment["A"]);
		Assert.Equal("Bearer x", servers[1].Headers["Authorization"]);
		Assert.False(servers[2].IsEnabled);
		Assert.Equal(4, problems.Count);
		var again = ChatMcpServers.Parse(ChatMcpServers.Write(servers), problems.Add);
		Assert.Equal(ChatMcpServers.Write(servers), ChatMcpServers.Write(again));
	}

	[Fact]
	public void Replaces_variables_and_refuses_a_missing_one()
	{
		var server = new ChatMcpServer("a") { Command = "${HOME_DIR}/run", Arguments = new[] { "${MODE:-fast}", "$PLAIN" }, Environment = new Dictionary<string, string> { ["TOKEN"] = "${TOKEN}" } };
		string? Variable(string name) => name switch { "HOME_DIR" => "/h", "TOKEN" => "s", _ => null };

		var expanded = ChatMcpServers.Expand(server, Variable);
		Assert.Equal("/h/run", expanded.Command);
		Assert.Equal(new[] { "fast", "$PLAIN" }, expanded.Arguments);
		Assert.Equal("s", expanded.Environment["TOKEN"]);
		Assert.Contains("TOKEN", Assert.Throws<InvalidOperationException>(() => ChatMcpServers.Expand(server, name => name == "TOKEN" ? null : "x")).Message);
	}

	[Theory]
	[InlineData("npx -y  pkg", new[] { "npx", "-y", "pkg" })]
	[InlineData("\"C:\\Program Files\\node.exe\" C:\\a\\b.js", new[] { "C:\\Program Files\\node.exe", "C:\\a\\b.js" })]
	[InlineData("run \"\" \"a \\\"b\\\"\" \"dir x\\\\\"", new[] { "run", "", "a \"b\"", "dir x\\" })]
	[InlineData("  ", new string[0])]
	public void Splits_a_command_line_and_joins_it_again(string text, string[] words)
	{
		Assert.Equal(words, ChatMcpServers.SplitCommandLine(text));
		Assert.Equal(words, ChatMcpServers.SplitCommandLine(ChatMcpServers.JoinCommandLine(words)));
	}

	[Fact]
	public void Repository_files_count_only_when_trusted_and_only_inside_the_repository()
	{
		string repository = root.CreateSubdirectory("repo").FullName, project = Directory.CreateDirectory(Path.Combine(repository, "src", "app")).FullName;
		Directory.CreateDirectory(Path.Combine(repository, ".git"));
		Write(root.FullName, "outside", "out");
		Write(repository, "shared", "root");
		Write(repository, "both", "root");
		File.WriteAllText(Path.Combine(project, ChatMcpServers.FileName), """{ "mcpServers": { "both": { "command": "near" } } }""");
		const string user = """{ "mcpServers": { "both": { "command": "user" }, "mine": { "command": "user" } } }""";

		var trusted = ChatMcpServers.Resolve(user, project, true, _ => { });
		Assert.Equal(new[] { "both=near", "mine=user" }, trusted.Select(server => server.Name + "=" + server.Command).Where(text => !text.StartsWith("shared")).Order());
		Assert.True(trusted.Single(server => server.Name == "both").IsFromRepository);
		Assert.DoesNotContain(trusted, server => server.Name == "outside");

		var untrusted = ChatMcpServers.Resolve(user, project, false, _ => { });
		Assert.Equal(new[] { "both=user", "mine=user" }, untrusted.Select(server => server.Name + "=" + server.Command).Order());

		// Outside a repository the folders above do not count.
		Assert.Empty(ChatMcpServers.FindRepositoryFiles(root.CreateSubdirectory("plain").FullName));

		static void Write(string folder, string name, string command)
			=> File.WriteAllText(Path.Combine(folder, ChatMcpServers.FileName), "{ \"mcpServers\": { \"" + name + "\": { \"command\": \"" + command + "\" } } }");
	}

	[Fact]
	public void A_broken_repository_file_leaves_the_users_servers()
	{
		File.WriteAllText(Path.Combine(root.FullName, ChatMcpServers.FileName), "{ nonsense");
		var problems = new List<string>();
		var servers = ChatMcpServers.Resolve("""{ "mcpServers": { "mine": { "command": "x" } } }""", root.FullName, true, problems.Add);
		Assert.Equal("mine", Assert.Single(servers).Name);
		Assert.Single(problems);
	}

	static readonly ChatMcpServer Program = new("files") { Command = "npx", Arguments = new[] { "-y" }, Environment = new Dictionary<string, string> { ["A"] = "1" } };
	static readonly ChatMcpServer Remote = new("web") { Url = "https://example.com/mcp", Headers = new Dictionary<string, string> { ["K"] = "v" } };

	[Fact]
	public void Each_agent_gets_its_own_form()
	{
		var parameters = new Dictionary<string, object>();
		new ChatAgentSettingsForCodex("Look.", new[] { Program, Remote }).AddTo(parameters);
		Assert.Equal("""{"developerInstructions":"Look.","config":{"mcp_servers":{"files":{"command":"npx","args":["-y"],"env":{"A":"1"}},"web":{"url":"https://example.com/mcp","http_headers":{"K":"v"}}}}}""",
			JsonSerializer.Serialize(parameters));
		Assert.Equal("""{"config":{"type":"local","command":["npx","-y"],"environment":{"A":"1"}}}""", OpenCodeSessionProvider.McpConfiguration(Program));
		Assert.Equal("""{"config":{"type":"remote","url":"https://example.com/mcp","headers":{"K":"v"}}}""", OpenCodeSessionProvider.McpConfiguration(Remote));
	}

	[Fact]
	public async Task The_options_page_edits_the_list_and_keeps_what_it_did_not_change()
	{
		string json = ChatMcpServers.Write(new[] { Program, Remote });
		var model = new ChatMcpOptionsModel(json, Array.Empty<string>(), true);
		Assert.False(model.HasChanges);
		Assert.Equal(json, model.ToJson());
		Assert.Equal("npx -y", model.ServerTarget);
		Assert.Equal("A=1", model.ServerVariables);

		model.SelectedServer = model.Servers[1];
		model.ServerVariables = "K=${TOKEN}\r\nB=2";
		model.IsServerEnabled = false;
		var web = ChatMcpServers.Parse(model.ToJson(), _ => { })[1];
		Assert.Equal("${TOKEN}", web.Headers["K"]);
		Assert.Equal("2", web.Headers["B"]);
		Assert.False(web.IsEnabled);
		Assert.True(model.HasChanges);
		Assert.Empty(model.Problem);

		model.ServerName = "files"; // taken
		Assert.NotEmpty(model.Problem);
		model.ServerName = "web";
		model.ServerTarget = "";
		Assert.NotEmpty(model.Problem);
		Assert.Equal(json, model.ToJson()); // an entry that cannot be saved stays as it was

		await model.AddCommand.ExecuteAsync(null, TestContext.Current.CancellationToken);
		Assert.Equal("server1", model.ServerName);
		Assert.Equal(json, model.ToJson()); // and a new one is left out
	}

	string Script(string name, string text)
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake CLI is a POSIX shell script.");
		string file = Path.Combine(root.FullName, name);
		File.WriteAllText(file, text.Replace("\r\n", "\n"));
		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		return file;
	}

	static ChatAgentContext Context(string instructions, params ChatMcpServer[] servers)
		=> new(_ => Task.FromResult<string?>(instructions), "http://127.0.0.1:1/mcp/secret/", (_, _) => Task.FromResult<IReadOnlyList<ChatMcpServer>>(servers));

	[Theory]
	[InlineData(ChatPermissionDecision.Allow)]
	[InlineData(ChatPermissionDecision.Deny)]
	public async Task Claude_gets_the_context_and_asks_the_user(ChatPermissionDecision decision)
	{
		string claude = Script("claude", """
			#!/bin/bash
			here="$(dirname "$0")"
			if [ "$1" = "--help" ]; then echo "  --system-prompt-snapshot <on|off>"; exit; fi
			printf '%s\n' "$@" > "$here/arguments"
			while [ $# -gt 0 ]; do
			  if [ "$1" = "--mcp-config" ]; then echo "$2" > "$here/mcp-path"; cp "$2" "$here/mcp-copy"; fi
			  shift
			done
			read -r line
			echo '{"type":"control_request","request_id":"r1","request":{"subtype":"can_use_tool","tool_name":"mcp__files__write","input":{"path":"a.txt"},"description":"Write a file"}}'
			read -r answer
			echo "$answer" > "$here/answer"
			echo '{"type":"result","subtype":"success","result":"done"}'
			""");
		ChatAgentContext.Current = Context("The mascot is OWL.", Program, Remote with { IsFromRepository = true });
		var provider = new ClaudeCodeSessionProvider(claude, Path.Combine(root.FullName, "config"));
		var session = (await provider.CreateSessionAsync(root.FullName, TestContext.Current.CancellationToken)).Reference;
		Assert.Empty((await provider.LoadTranscriptAsync(session, TestContext.Current.CancellationToken)).Messages);
		Assert.Equal(session.SessionId, Assert.Single(await provider.ListSessionsAsync(new ChatSessionQuery(root.FullName), TestContext.Current.CancellationToken)).Reference.SessionId);

		ChatPermissionRequest? seen = null;
		await foreach (var _ in provider.StreamPromptAsync(session, "Go.", (request, _) => { seen = request; return Task.FromResult(decision); }, TestContext.Current.CancellationToken)) {
		}

		Assert.Equal("mcp__files__write", seen!.Title);
		Assert.Contains("a.txt", seen.Detail);
		using var answer = JsonDocument.Parse(Read("answer"));
		var response = answer.RootElement.GetProperty("response");
		Assert.Equal("r1", response.GetProperty("request_id").GetString());
		Assert.Equal(decision == ChatPermissionDecision.Allow ? "allow" : "deny", response.GetProperty("response").GetProperty("behavior").GetString());
		if (decision == ChatPermissionDecision.Allow)
			Assert.Equal("a.txt", response.GetProperty("response").GetProperty("updatedInput").GetProperty("path").GetString());

		string arguments = Read("arguments");
		Assert.Contains("--session-id\n" + session.SessionId, arguments); // its first message
		Assert.Contains("--append-system-prompt\nThe mascot is OWL.\n--system-prompt-snapshot\noff", arguments);
		Assert.EndsWith("--allowedTools\nmcp__opendevelop\n", arguments);
		Assert.DoesNotContain("secret", arguments);
		// Claude Code reads the repository's servers itself.
		Assert.Equal(new[] { "files", "opendevelop" }, JsonDocument.Parse(Read("mcp-copy")).RootElement.GetProperty("mcpServers").EnumerateObject().Select(server => server.Name).Order());
		Assert.False(File.Exists(Read("mcp-path").Trim()), "The file with the servers' secrets is still there.");

		string Read(string name) => File.ReadAllText(Path.Combine(root.FullName, name));
	}

	[Fact]
	public async Task OpenCode_gets_the_context_for_one_reply_and_keeps_the_users_own_servers()
	{
		string opencode = Script("opencode", """
			#!/bin/bash
			echo "$*" >> "$(dirname "$0")/calls"
			case "$*" in
			  "api get /api/mcp"*) echo '{"data":[{"name":"web"}]}' ;;
			  "api post /api/session "*) echo '{"data":{"id":"ses_abc"}}' ;;
			  run*) echo '{"type":"text","part":{"id":"p","text":"done"}}' ;;
			  *) echo '{}' ;;
			esac
			""");
		ChatAgentContext.Current = Context("The mascot is OWL.", Program, Remote);
		var provider = new OpenCodeSessionProvider(opencode);
		var session = (await provider.CreateSessionAsync(root.FullName, TestContext.Current.CancellationToken)).Reference;
		Assert.Equal("ses_abc", session.SessionId); // OpenCode's own: its free models refuse another
		Assert.Empty((await provider.LoadTranscriptAsync(session, TestContext.Current.CancellationToken)).Messages);
		Assert.Equal(session, (await provider.CreateSessionAsync(root.FullName, TestContext.Current.CancellationToken)).Reference);
		await foreach (var _ in provider.StreamPromptAsync(session, "Go.", null, TestContext.Current.CancellationToken)) {
		}

		string[] calls = File.ReadAllLines(Path.Combine(root.FullName, "calls"));
		int run = Array.FindIndex(calls, call => call.StartsWith("run --session " + session.SessionId));
		Assert.Single(calls, call => call.StartsWith("api post /api/session --data"));
		Assert.Contains(calls[..run], call => call.Contains("/instructions/entries/opendevelop") && call.Contains("The mascot is OWL."));
		string location = "?location%5Bdirectory%5D=" + Uri.EscapeDataString(session.WorkspaceDirectory);
		Assert.Equal(new[] { "files", "opendevelop" }, calls[..run].Where(call => call.StartsWith("api put /api/experimental/mcp/")).Select(Name).Order());
		Assert.Equal(new[] { "files", "opendevelop" }, calls[run..].Where(call => call.StartsWith("api delete /api/experimental/mcp/")).Select(Name).Order());

		string Name(string call)
		{
			Assert.Contains(location, call);
			return call.Split('/')[4].Split('?')[0];
		}
	}
}

/// <summary>The tests that set <see cref="ChatAgentContext.Current"/>, which every agent reads.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ChatAgentContextCollection
{
	public const string Name = "Chat agent context";
}
