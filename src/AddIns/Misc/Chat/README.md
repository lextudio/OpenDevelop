# Chat AddIn

This AddIn hosts local coding-agent sessions in a provider-neutral tool window.

OpenCode, Codex and Claude Code are built in, and other add-ins can add more agents (see
"Agents of other add-ins"). All use the same `IChatSessionProvider` boundary, so the pad and
its view models do not branch per tool.

## Current scope

OpenCode sessions carry a required `projectID` and `location.directory`. The CLI lists
top-level sessions for the current project, so the pad shows that project's sessions by
default. The API can list across projects; `session/move` can move a session to another
project directory. `ChatSessionReference` therefore keeps both the workspace directory
and the provider project id.

- Lists OpenCode sessions for the current solution or project directory, or across all
  projects through `opencode api get /api/session`.
- Lists Codex threads through `codex app-server`; Codex can list all projects or only
  the current workspace.
- Lists Claude Code sessions from `~/.claude/projects`; it can list all projects or only
  the current workspace and skips subagent transcripts.
- Groups sessions by provider project in collapsible sections, with the workspace path as
  the group tooltip. A search box filters by title, project, path, or session id.
- Remembers the last provider and All projects setting in the IDE's settings.
- Marks providers whose CLI is not installed in the provider list.
- Remembers the last New Project folder.
- Shows a read-only transcript with Markdown rendering (headings, lists, quotes, links,
  inline formatting, fenced code blocks with language labels and Copy, and tables) and
  tool-call details in a virtualized list, so long conversations do not materialize every
  message at once. Only the latest 200 messages are shown initially; Show earlier loads
  another page. The transcript search box filters by message text, role and tool input/output.
- Opens the selected session in the integrated Terminal using a stable provider/session key;
  double-clicking a session does the same.
- Opens the selected session's project folder in the system file browser.
- Lets the user choose a project folder and starts a new agent conversation in it. The
  folder picker starts at the current solution directory; the picker can create a new folder.
- Starts a new conversation in the selected session's project, or the current workspace
  when no session is selected.
- Sends a prompt to the selected session through the provider's non-interactive CLI and
  shows the reply as it arrives, then refreshes the session list and transcript. Ctrl+Enter sends from the prompt box.
- Takes messages while the agent works (see "Messages while the agent works").
- Surfaces the approval requests of Codex and Claude Code in the live panel and waits for
  Allow or Deny; a request the pad cannot show is refused, never granted silently.
- Copies the complete transcript as Markdown, including tool inputs and outputs.
- Copies a single message as Markdown from its Copy button.
- Copies the equivalent resume command.

Streaming uses each provider's own event output: Claude Code's
`--output-format stream-json --include-partial-messages`, OpenCode's
`run --format json` parts, and Codex app-server `turn/start` notifications
(`item/agentMessage/delta`). The pad shows a live reply panel until the turn finishes,
with a collapsible Thinking section for reasoning deltas and a compact tool-activity list;
the final formatted transcript is reloaded from the provider. A new conversation starts in the
window.

Codex app-server can pause a turn on `item/commandExecution/requestApproval` or
`item/fileChange/requestApproval`. The provider forwards the command (or grant root) and
reason to the pad, which shows Allow and Deny and returns the user's decision to the
server; with no handler, or for an unknown request method, the answer is always a denial.
Claude Code asks the same way through `--permission-prompt-tool stdio`: what the user's own permission settings neither
allow nor deny comes as a `can_use_tool` control request on stdout, and the answer goes to its stdin. `opencode run`
applies its own permission policy and raises no requests.

## Text generation for other add-ins

The add-in proffers the brokered service `OpenDevelop.Chat.TextGeneration` 1.0 (`ChatTextGeneration.cs`): one request, one
answer, without tools and without a session that stays in the history. It uses the agent and model that the Chat window and
the AI Completion options select. The Translator uses it to translate untranslated entries. Each side carries its own copy of
the contract; the service is absent when this add-in is not installed.

Claude Code is started in an empty folder without project instructions and tools, so that a request costs little more than
its text. OpenCode keeps its own system prompt, about 11,000 tokens a request, and runs in a session
that denies every tool. Codex has no switch for that: it runs in its read-only sandbox without approvals, so it can read files
but not change any.

## Models, reasoning effort and fast mode

The model list is what each agent's own CLI reports, which costs no tokens: Claude Code's answer to its `initialize` control
request, Codex's model cache, and OpenCode's `/api/model`. Names are written in one form ("GPT-6.2 Sol", "Opus 5.5",
"DeepSeek V4.1 Flash"). The list starts with the newest version of each family, or for OpenCode with its own models;
"All models..." adds the rest. Reasoning effort and fast mode are offered only for a model that has them, and are
remembered per agent. Fast mode can cost more; the window shows what the CLI says about it.

## Provider model

`IChatSessionProvider` exposes:

- a stable provider id and display name;
- `ChatProviderCapabilities`, so the UI can hide actions a provider does not support;
- session listing and transcript loading;
- a `ChatSessionLaunchInfo` that maps to `ITerminalHost` and to a copyable command.

A provider that can report a turn incrementally also implements
`IChatStreamingSessionProvider` and yields `ChatStreamEvent` values
(`AssistantDelta`, `ReasoningDelta`, `ToolCall`, `Completed`). Its optional permission
callback lets the provider pause on a CLI approval prompt. The pad falls back to the
completion-based `SendPromptAsync` for a provider without that interface.

Steering, models, inline completion and single questions are optional in the same way: `IChatSteeringProvider`,
`IChatModelProvider`, `IChatInlineCompletionProvider` and `IChatTextProvider`.

## Messages while the agent works

| Mode | What happens |
|---|---|
| Steer with Message | The agent reads the message after the tool it is running and goes on with the same reply. |
| Add to Queue | The message waits above the prompt box, where it can be sent at once, edited or removed, and is sent when the reply is complete. |
| Stop and Send | The reply is stopped and the message sent. Files the agent has changed stay changed. |

The menu beside the Send button has all three. Ctrl+Enter steers, or queues with "Queue by Default". A message that an agent
cannot take into its reply is queued instead.

## Agents of other add-ins

Another add-in adds an agent by offering the brokered service `OpenDevelop.Chat.Agents` 1.0. It only says how to start the
agent; the Chat add-in speaks to it over the [Agent Client Protocol](https://agentclientprotocol.com) (ACP), version 1, on
stdin and stdout. [CopilotAgent](https://github.com/lextudio/opendevelop-addins/tree/master/CopilotAgent) in opendevelop-addins is
a complete example. Any number of add-ins can offer agents, in any order of
installation, and neither side references the other: the add-in has its own copy of this contract.

```csharp
public sealed record ChatAgentDescription(string Id, string Name, string Command, IReadOnlyList<string> Arguments)
{
	public string? CommandVariable { get; init; }        // an environment variable that replaces Command
	public string? InstallHint { get; init; }            // shown when the command is not found
	public string? Badge { get; init; }                  // up to three letters
	public IReadOnlyList<string>? NewTerminalArguments { get; init; }
	public IReadOnlyList<string>? ResumeTerminalArguments { get; init; } // {sessionId} stands for the session's id
}

public interface IChatAgentSource
{
	Task<IReadOnlyList<ChatAgentDescription>> GetAgentsAsync(CancellationToken cancellationToken);
}

public sealed class MyAgents : IChatAgentSource
{
	[Contribution]
	public static BrokeredServiceConfiguration Configuration { get; } =
		new("OpenDevelop.Chat.Agents", new Version(1, 0), typeof(IChatAgentSource), typeof(MyAgents));

	public Task<IReadOnlyList<ChatAgentDescription>> GetAgentsAsync(CancellationToken cancellationToken)
		=> Task.FromResult<IReadOnlyList<ChatAgentDescription>>(new[] {
			new ChatAgentDescription("my-agent", "My Agent", "my-agent", new[] { "--acp" }),
		});
}
```

An id has lower-case letters, digits, `-` and `.`; settings are kept under it. An id that is taken stays with its first owner.

What the window offers follows from what the agent supports:

| Agent | Window |
|---|---|
| `session/load` or `session/resume` | required to go on with a conversation |
| `session/list` | the history |
| configuration options `model` and `thought_level` | the model and effort lists |
| `_session/steering` (an extension of OpenCode and Copilot CLI) | Steer with Message; otherwise messages are queued |
| `session/delete` | text generation and inline completion, which must not fill the user's history |

To learn the models, the window starts a session and deletes or closes it. Copilot CLI cannot delete one: an empty folder stays
in `~/.copilot/session-state`, which Copilot does not list.

Permissions are only ever answered for the one request, never with an agent's "always allow".

## Tools of other add-ins

The window never calls a model itself: every agent is one of the CLIs. What the IDE or a Keystone Shell product knows reaches
the agent in two ways, both offered by other add-ins through the brokered service `OpenDevelop.Chat.Tools` 1.0:

- instructions, a few sentences on what the product does and what it shows now (the open capture, the selected container),
  given to the agent when a conversation starts or goes on;
- tools, served to the agent as the MCP server `opendevelop` over streamable HTTP on `127.0.0.1`, at a path with a random
  secret, for as long as the IDE runs.

```csharp
public sealed record ChatTool(string Name, string Description, string InputSchema); // InputSchema: a JSON Schema object
public sealed record ChatToolResult(string Text, bool IsError = false);

public interface IChatToolSource
{
	Task<string?> GetInstructionsAsync(CancellationToken cancellationToken);
	Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken);
	Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken); // arguments: JSON
}
```

As with agents, the add-in has its own copy of the contract. ContainerManager and Profiler in opendevelop-addins offer it. The
sources are read once, when the Chat window first opens; a tool name taken by an earlier source stays with it. A tool call
that throws or takes over two minutes is answered as an error. The instructions also say which folder the agent works in: the
solution's, or else the process's working folder unless that is a filesystem root or inside the application, or else
`<local application data>/<product>/Chat`.

A tool must only read: Claude Code gets the IDE's tools as allowed, so it calls them without asking.

In the IDE itself, these tools are offered:

| Add-in | Tools |
|---|---|
| Shell | `active_document`, `open_documents` (with unsaved changes), `error_list`, `solution_info` |
| Debugger | `debug_state`, `debug_variables` |
| Unit Testing | `test_results` |

## MCP servers

The agents also get the user's own MCP servers and the repository's:

- **Tools > Options > Tools > MCP Servers** has the user's list, once for all agents. A server is a command line or an
  HTTP(S) URL, with environment variables or headers.
- **`.mcp.json`** in the solution's folder or above it, up to the repository's root, is the file Claude Code and other tools
  share. It is used only when the user trusts the workspace, as its servers are programs, and only for conversations in the
  solution's folder. The nearest file wins for a name used twice, and a repository's server wins over the user's.

`${NAME}` and `${NAME:-default}` are replaced from the IDE's environment, so a secret need not be in either place. A server
whose variable is not set is left out. Names have letters, digits, `-` and `_`; `opendevelop` is the IDE's own. The `sse`
transport is not supported.

Each CLI reads its own per-repository file besides, by its own rules: Codex `.codex/config.toml`, OpenCode `opencode.json`.
Claude Code starts the servers of `.mcp.json` by itself, so it is not given them again. In print mode it does so without
asking; the window therefore starts no agent for a workspace that is not trusted.

How the instructions and servers reach each agent:

| Agent | Instructions | Servers |
|---|---|---|
| Codex | `developerInstructions` of `thread/start` and `thread/resume` | `config.mcp_servers` of the same |
| Claude Code | `--append-system-prompt`, with `--system-prompt-snapshot off` where the CLI has it | `--mcp-config`, a file only the user can read, deleted after the reply |
| OpenCode | the session's instruction entry `opendevelop` | added to OpenCode's server for the session's folder, removed after the reply |
| ACP agents | the MCP server's own `instructions` | `mcpServers` of the session; URLs only if the agent supports them |

No CLI's configuration files are changed. OpenCode's server is shared with the user's other OpenCode windows, which can see the
added servers in the same folder while a reply runs; a server the user already has there under the same name is left alone.

A new conversation is a draft in the window until its first message. Codex gives a thread its own id, and the window keeps the
draft's id for it for this run of the IDE; Claude Code takes the draft's id. OpenCode creates its session at once, as its free
models refuse a session with an id of ours; New gives a session without a message again instead of a second one.

## OpenCode executable

The provider uses `opencode session list --format json` and
`opencode session export <id>`. The CLI must be on the IDE's `PATH`; set
`OD_OPENCODE_BIN` to an absolute path when a GUI launch does not inherit the
interactive shell's `PATH`.

On Windows, the provider prefers the npm-installed
`%APPDATA%\npm\node_modules\@opencode\cli\bin\opencode.exe` over a PATH shim.

## Codex executable

The provider starts `codex app-server` and uses newline-delimited JSON-RPC:
`thread/list` for summaries and `thread/read` for the transcript. It never reads the
Codex SQLite databases directly.

The CLI must be on the IDE's `PATH`; set `OD_CODEX_BIN` to an absolute path otherwise.
On macOS the provider also finds the CLI bundled in the ChatGPT application.

## Claude Code sessions

The provider reads `~/.claude/projects/<encoded-cwd>/<session-id>.jsonl` (or
`$CLAUDE_CONFIG_DIR/projects`) without reading `auth.json`. It ignores `subagents/`
transcripts and resumes with `claude --resume <session-id>` in the session directory.

The CLI must be on the IDE's `PATH`; set `OD_CLAUDE_BIN` to an absolute path otherwise.
On macOS the provider also checks `~/.local/bin/claude`.

## Safety

- Session listing is disabled when the workspace is in Restricted Mode.
- Resuming goes through `ITerminalHost`, which enforces `LaunchTerminal` trust.
- The providers never read OpenCode's database, `auth.json`, or service password, nor
  Codex's SQLite databases or `auth.json`.
- Transcripts are displayed only in the IDE; they are not logged or uploaded.
