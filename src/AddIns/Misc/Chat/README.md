# Chat AddIn

This is the reserved home for OpenDevelop chat and external-tool integrations.

The initial AddIn is intentionally empty: it does not reference an MCP SDK, start
an external process, or participate in Razor/LSP request handling. Future work will
keep the editor's language-service path independent and add MCP/OpenCode support
here as a separate session and tool-recording layer.

Planned boundaries:

- chat/session records and persistence;
- MCP server/tool definitions and invocation history;
- OpenCode (and other agent) adapters;
- UI commands and views for browsing recorded tool activity.
