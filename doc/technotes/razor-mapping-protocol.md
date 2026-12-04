# OpenDevelop Razor mapping boundary

This document defines the process boundary between the OpenDevelop AspNetCore add-in and the
MIT-licensed Roslynk-based Razor workspace/mapping service. The boundary is source-oriented:
generated C# and HTML document identities never escape the mapping service.

## Request

Each operation carries a stable workspace and source snapshot:

```json
{
  "workspace": "file:///workspace/App.slnx",
  "document": "file:///workspace/Pages/Counter.razor",
  "version": 17,
  "textChecksum": "sha256:...",
  "operation": "diagnostics|hover|completion|definition|rename|codeAction",
  "position": { "line": 12, "character": 8 },
  "range": null,
  "payload": {}
}
```

The source checksum is an optimistic-concurrency guard. A service must reject a request whose
version/checksum is not the current source snapshot; it must never answer against a stale generated
document.

## Response

All locations and edits are physical source locations:

```json
{
  "document": "file:///workspace/Pages/Counter.razor",
  "version": 17,
  "diagnostics": [],
  "locations": [],
  "edits": [],
  "verified": true,
  "error": null
}
```

`verified` is false when a generated span cannot be mapped or an edit cannot be folded back and
validated against the source text. OpenDevelop must display the error and refuse to apply edits.

## Lifecycle

`workspace/open`, `document/open`, `document/change`, and `document/close` are ordered before
semantic operations. The mapping service owns its Roslyn `Solution` and generated documents; the
OpenDevelop add-in owns editor buffers and forwards the source version/checksum. A workspace is
disposed only after all documents under it are closed.

## Transport choice

The first implementation may use a private stdio JSON-RPC sidecar. The message names are intentionally
not exposed as public OpenDevelop APIs, so the sidecar can later become an in-process library without
changing editor integrations.
