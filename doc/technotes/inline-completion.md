# Inline completion (ghost text)

Status: design, not yet implemented. Measured 2026-12-13 on this Mac (Apple silicon, macOS), Codex CLI 0.177.1
bundled with ChatGPT.app, model `gpt-6.1-terra`, reasoning effort `low`.

## Goal

Suggest the code that follows the caret as grey "ghost text" in the editor. Tab accepts it, Esc or typing on
dismisses it. The suggestion comes from a coding agent the user already runs locally, in line with the Chat add-in:
OpenDevelop integrates command-line tools and never calls a model API or holds an API key itself.

## Backends considered

| Backend | How it runs | Fit |
|---|---|---|
| GitHub Copilot language server (`@github/copilot-language-server`) | npm package, LSP `textDocument/inlineCompletion`, own sign-in | Purpose-built and fast (a small completion model), but needs Node.js, a Copilot subscription and a separate install. Not chosen. |
| OpenAI-compatible HTTP endpoint | IDE calls the API with a key | Rejected: the IDE would call a model API and store a key. |
| Local model (llama.cpp, Ollama ...) | IDE manages a model and an inference process | Rejected: model files and process management, uneven quality. |
| **Codex CLI** (`codex`) | Command-line agent the user already has (the ChatGPT desktop app ships it) | **Chosen.** Login, model and billing stay in Codex. Slower than Copilot, see below. |

On macOS the binary is `/Applications/ChatGPT.app/Contents/Resources/codex-cli/bin/codex` (`OD_CODEX_BIN` overrides,
then `codex` on PATH), the same resolution as the Chat add-in's `CodexSessionProvider`.

## Measured latency of the Codex invocation styles

Same prompt each time: a small C# method with a `<CURSOR>` marker and the instruction to reply with only the text to
insert. All answers were correct (a `foreach` loop matching the method name: sum, sum of squares, count of positives).

| Invocation | Per completion | Notes |
|---|---|---|
| `codex exec --ephemeral -s read-only "<prompt>"`, one process per request | 4.3 - 5.0 s | Process start, login and thread creation every time. **stdin must be closed** (`</dev/null`): otherwise `codex exec` prints "Reading additional input from stdin..." and waits forever. |
| Resident `codex app-server`, first request | 3.1 s | 0.7 s of it is the first `thread/start`. |
| Resident `codex app-server`, later requests | 2.2 - 2.3 s | `thread/start` 0.02 - 0.04 s; first `item/agentMessage/delta` at 1.9 - 2.0 s, `turn/completed` about 0.3 s later. |
| `codex app-server` start-up to `initialize` answered | 0.37 s | Cheap enough to start ahead of the first request. |

Reasoning effort `low` versus the default made no measurable difference (both reported `low` for this model). The
remaining ~2 s is model time to the first token; only a faster model (a Codex configuration choice, not the IDE's)
can lower it. For comparison, a dedicated completion service such as Copilot typically answers in a few hundred
milliseconds, which is why Codex suits an explicit request better than suggestions on every keystroke.

Probe protocol (`codex app-server`, JSON-RPC 2.0, one JSON object per line on stdio):
`initialize {clientInfo}` -> `initialized`; per request `thread/start {cwd, sandbox: "read-only",
approvalPolicy: "never", ephemeral: true, config: {model_reasoning_effort: "low"}}` -> `result.thread.id`;
`turn/start {threadId, input: [{type: "text", text}]}`; collect `item/agentMessage/delta` until `turn/completed`.
Any server request (approvals) is declined.

## Design

- **Process.** One resident `codex app-server` per IDE, started when the first code document opens (so the first
  request does not pay start-up), with one warm-up `thread/start`. Restarted on exit; stopped with the IDE.
- **Request.** One ephemeral, read-only thread per request, approval policy `never`. The prompt carries the file name,
  language, the text before the caret (bounded, e.g. 6 000 characters) and after it (e.g. 2 000), a `<CURSOR>` marker
  and the instruction to answer with only the insertion. Code fences in the answer are stripped.
- **Trigger.** By default an explicit shortcut (Alt+\\): a "Generating..." hint at the caret, then the ghost text.
  An option "Request after typing pauses" (1.5 s, off by default) requests automatically; it is off because every
  request spends the user's Codex quota.
- **Cancellation.** Typing, moving the caret, Esc or switching documents cancels a pending request (`turn/interrupt`)
  and discards a shown suggestion. A late answer for an older document version is dropped.
- **Accept.** Tab inserts the whole suggestion as one undo step. (Accepting word by word can come later.)
- **Layering.** The ghost-text rendering, keys and an `IInlineCompletionProvider` contract live in OpenDevelop's
  editor (AvalonEdit.AddIn). The Codex provider lives with the Chat add-in in `opendevelop-addins`, beside the
  existing `CodexAppServerClient`, so another command-line agent can be added as another provider.
- **Options.** Tools > Options > Text Editor: enable inline completion (on when a provider is available), the
  automatic trigger, and which provider to use when several are installed.

## Open points

- Multi-line ghost text needs a line-transformer/adorner that pushes the following lines down (AvalonEdit has no
  built-in inline-completion view).
- Whether to send related files (open documents, the containing type) as context; more context costs latency.
- Measure again on Windows and Linux.
