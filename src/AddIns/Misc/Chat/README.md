# Chat AddIn

This AddIn hosts local coding-agent sessions in a provider-neutral tool window.

The first providers are OpenCode, Codex and Claude Code. All use the same
`IChatSessionProvider` boundary, so the pad and its view models do not branch per tool.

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
- Remembers the last provider and All projects setting through `SD.PropertyService`.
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
  shows the reply as it arrives, then refreshes the session list and transcript. Cancel
  terminates the running provider process. Ctrl+Enter sends from the prompt box.
- Surfaces Codex command and file-change approval requests in the live panel and waits for
  Allow or Deny; a request the pad cannot show is refused, never granted silently.
- Copies the complete transcript as Markdown, including tool inputs and outputs.
- Copies a single message as Markdown from its Copy button.
- Copies the equivalent resume command.

Streaming uses each provider's own event output: Claude Code's
`--output-format stream-json --include-partial-messages`, OpenCode's
`run --format json` parts, and Codex app-server `turn/start` notifications
(`item/agentMessage/delta`). The pad shows a live reply panel until the turn finishes,
with a collapsible Thinking section for reasoning deltas and a compact tool-activity list;
the final formatted transcript is reloaded from the provider. New conversations still
start the provider's own interactive CLI in the integrated Terminal.

Codex app-server can pause a turn on `item/commandExecution/requestApproval` or
`item/fileChange/requestApproval`. The provider forwards the command (or grant root) and
reason to the pad, which shows Allow and Deny and returns the user's decision to the
server; with no handler, or for an unknown request method, the answer is always a denial.
Claude Code print mode and `opencode run` apply their own permission policy, so they do
not raise these requests.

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

`ChatProviderRegistry` is registered with `SD.Services`. A future AddIn can resolve
`IChatProviderRegistry` and register Claude Code or Codex without referencing the
OpenCode implementation.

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
