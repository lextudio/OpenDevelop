# Razor and Blazor IDE plan

This plan covers OpenDevelop's remaining ASP.NET Core editor and browser-debugging
work. It deliberately separates two products that happen to be used together:

1. Razor semantic editing for `.razor` and `.cshtml`.
2. Blazor WebAssembly and JavaScript debugging in a browser.

The existing ASP.NET Core addin already owns launch profiles, the development
certificate, folder publish, scaffolding, Razor lexical highlighting, and the
standalone WebAssembly development server. See `aspnetcore.md` for those
implemented features. Ordinary C# Roslyn support does not make Razor semantic:
Razor has markup and generated-C# projections with different document identities
and ranges.

## Goals and non-goals

The first Razor release provides completion, diagnostics, hover, and definition
navigation in both markup and C# regions of an SDK-style Web/Razor project. A
component attribute must navigate to its C# symbol. It must work for `.razor`
and `.cshtml`, and fall back to the current lexical mode when semantic support
cannot be used.

The first browser-debug release allows F5 on a standalone Blazor WebAssembly
project to attach through the development server's debug proxy and bind a
managed client-side breakpoint. JavaScript source-map debugging is a later,
optional adapter capability and is not part of the minimum package.

This work does not replace `CSharpVBLanguageService`, which remains authoritative
for normal `.cs` and `.vb` documents. It also does not auto-install a global
.NET tool, an npm package, or a browser.

## Upstream choice

The current Roslyn project ships `roslyn-language-server`, an LSP entry point
for C# and Razor. The current C# VS Code extension also describes Razor as
integrated in that server. OpenDevelop therefore targets a **pinned,
redistributable Roslyn language-server payload and matching Razor assets from
one release line**, rather than an arbitrary `rzls` executable or the user's SDK.

The upstream payload is published as a NuGet .NET Tool with RID-specific tool
packages (for example, the `osx-arm64` package expands beneath
`tools/net10.0/osx-arm64/`). Its wire protocol is standard LSP: JSON-RPC 2.0
messages framed with `Content-Length` over stdin/stdout. That transport is
compatible with OpenDevelop's existing `LspLanguageService` framing and its
standard document/completion/hover/definition/diagnostic requests. It is not a
new OpenDevelop protocol and it is not DAP.

Transport compatibility is deliberately not confused with Razor-client
compatibility. The server's normal `initialize` response exposes standard LSP
capabilities, while Razor's generated C# and delegated HTML work remains behind
the Razor-specific adapter described below. A generic `.razor` registration
would frame messages correctly but return edits and locations in the wrong
document coordinate system.

The SDK alone is not a payload contract: it may have the Razor compiler/source
generator but does not give OpenDevelop a supported, versioned LSP distribution.
The packaging spike must establish the exact payload layout, licenses, RIDs,
third-party notices, and launch arguments. It must prove that the selected
payload loads Razor; a plain C# server launch is not evidence of Razor support.

### OSS distribution decision

The official tool's package-level MIT declaration is useful but not by itself
proof that every redistributed binary in a RID payload satisfies OpenDevelop's
OSS-only policy. The verified `5.13.0-1.26514.10` osx-arm64 payload contains
`Microsoft.VisualStudio.Telemetry.dll`, `Microsoft.VisualStudio.RemoteControl.dll`
and `Microsoft.ServiceHub.Client.dll`; Roslyn's own issue 74568 records that
the standalone server ships Telemetry and ServiceHub Client through
`Remote.Workspaces`. Treat this as a release-closure audit finding, not a legal
judgment based on DLL names.

R0 therefore supports two distribution tracks:

1. **Official evaluation payload:** allowed only for development probes, with
   its complete notices and audit evidence retained; it is not an OSS-release
   approval.
2. **OpenDevelop OSS payload:** a small downstream Roslyn-language-server
   distribution built from a pinned upstream Roslyn commit, with a documented
   patch set removing or replacing non-OSS closure dependencies and a generated
   SPDX/notice/assembly inventory.

This should be a dedicated downstream build/distribution repository or branch,
not a wholesale feature fork of the Roslyn source tree. Keep the patch set
minimal, preserve upstream commit identity, rebuild the entire co-host closure
from one source revision, and regularly rebase it. OpenDevelop's existing
`vs-editor-api` packaging precedent shows why source-based replacement is
preferable to redistributing an assembly under Visual Studio-only terms.

`RazorLanguageServerPayloadAudit` inventories known review-required assemblies
in a staged payload and deliberately makes no license conclusion. The release
gate consumes that inventory together with the package license, notices and
SBOM; a payload is called OSS only after that evidence has been approved.

Upstream starting points:

- <https://github.com/dotnet/roslyn/tree/main/src/LanguageServer/roslyn-language-server>
- <https://github.com/dotnet/roslyn/blob/main/docs/razor/CohostingTroubleshooting.md>
- <https://github.com/dotnet/vscode-csharp/releases>

### R0 payload contract

R0 produces a payload which is owned by the ASP.NET Core addin and is deployed
beside the IDE, following the existing XAML-language-server convention:

```
AddIns/LanguageServices/RazorLanguageServer/
  razor-language-server.manifest.json
  server/<RID>/roslyn-language-server.dll
  server/<RID>/...matching managed/native dependencies...
  licenses/<upstream notices and license texts>
```

The manifest is the source of truth for discovery; code does not infer Razor
support from arbitrary DLL names in an SDK or NuGet cache. It records at least:

- OpenDevelop payload schema version;
- upstream release/version and immutable artifact digest;
- supported RIDs and the entry DLL relative to this directory;
- the static `dotnet exec` arguments, including selected Razor extension or
  configuration assets (the IDE alone appends workspace-specific autoload and
  log-directory arguments); and
- the capability contract expected by the client and the list of notice files.

The packaging project copies the *whole* declared payload atomically into this
folder. It must fail the build if the manifest names a missing file, an entry
DLL is outside its RID directory, or two RIDs claim the same native file. A
runtime locator verifies the manifest before any process is launched and selects
only the IDE's current RID. It never falls back to `DOTNET_ROOT`, an SDK path,
or a NuGet cache.

R0 adds one centrally pinned `RoslynLanguageServerVersion` property and one
package/artifact retrieval mechanism. The precise package ID and version are a
result of the spike, not an assumption in this design. The pin, payload
manifest, SBOM/notice data and test fixture must change together in a reviewed
update. `XamlLanguageServers.FindDeployedServer` is a useful deployment-location
precedent, but Razor needs its own manifest-aware locator rather than a
filename-only lookup.

**Current R0 status:** `RazorLanguageServerPayload` now implements manifest
validation, RID entry-point containment, mandatory stdio/telemetry policy and
the isolated selected-SDK launch specification. Its unit tests cover accepted
payloads and rejected traversal, daemon, telemetry and IDE-owned-argument
cases. A manual probe against the official `5.13.0-1.26514.10` osx-arm64 tool
payload completed standard LSP initialization and logged loading of the Razor
extension, Razor Workspaces and Remote Razor assemblies. It intentionally does
not register `.razor` yet: packaging the real cross-RID artifact, pinning its
release and automating a Razor-document semantic probe remain the R0 exit gate.

**OSS payload wiring (R0, track 2):** the `lextudio/roslyn` fork builds the OpenDevelop OSS payload as
`LeXtudio.Roslyn.LanguageServer.<rid>` packages (win-x64, win-arm64, osx-arm64, linux-x64, linux-arm64). Its
publish workflow audits each package against an open-source allow-list; the closed-source Telemetry,
RemoteControl, ServiceHub.Client and Debugger.Contracts assemblies are replaced by source-built shims, and
RpcContracts is not referenced. On this side, `RoslynLanguageServerVersion` in `Directory.Packages.props` pins the
release (empty means "not published": the feed sync, the restore and the staging all stay off),
`sync-openavalon-feed.ps1` copies the five packages into the local feed, `NuGet.config` maps
`LeXtudio.Roslyn.LanguageServer.*` to that feed and to `lextudio_github`, and `AspNetCore.csproj` stages the build
RID's payload atomically into `AddIns/LanguageServices/RazorLanguageServer/` with a generated manifest (release
and artifact SHA-256 taken from the restored package). Verified locally with an unpublished osx-arm64 build: the
staged payload starts from the manifest's arguments and answers LSP `initialize`. Still open at that point: stage both
architectures for the single Windows payload and each Linux architecture in `dist.ps1`. (The Razor extension arguments and
the first Razor-document semantic probe were open then; the 2026-11-30 notes below settle them for osx-arm64. Automating
that probe as a repository test, the R0 exit gate above, is done in `RazorLanguageServerProbeTests`; the multi-architecture
staging is still open.)

**Published and probed (2026-11-30):** `5.13.0-opendevelop.7` of all five packages is published to GitHub Packages
(each workflow run packed, checked the package identity and passed the closure audit before pushing) and pinned here;
the build deploys the payload and `RazorLanguageServerPayloadTests` loads the deployed manifest through `TryLoad`. A
headless LSP probe (osx-arm64, a plain `Microsoft.NET.Sdk` project with a `.razor` file, `project/open`) found:

- Without `--extension`, `textDocument/documentSymbol` and `hover` on a `.razor` document answer (`void Counter.Increment()`).
- Razor cohosting needs **both** `--extension <server>/Microsoft.VisualStudioCode.RazorExtension.dll` and
  `--csharpDesignTimePath <server>/Targets/Microsoft.CSharpExtension.DesignTime.targets`. Without the second, the
  server never imports the polyfill that adds each `.razor` file as an AdditionalFile and references
  `Microsoft.CodeAnalysis.Razor.Compiler.dll`, so the document lands in `Miscellaneous Files` and requests fail with
  `Couldn't get a source generator run result`. With both, the document belongs to the loaded project (`Web (net10.0)`).
- **Root cause of the remaining failure and its fix.** With both options the document belonged to the project but every
  request failed with `Razor source generator is not referenced or no run result found`. Instrumenting
  `GeneratorRunResult` showed the Razor compiler analyzer was in the project's analyzer references, instantiable and
  carrying `[Generator]`, yet `AnalyzerFileReference` reported `NoAnalyzers`: loaded from the host directory, the Razor
  extension's load context gets its own copy of Microsoft.CodeAnalysis, so the generator fails the host's
  `IIncrementalGenerator` type check. The Razor extension and its own assemblies (`Microsoft.VisualStudioCode.RazorExtension`,
  `Razor.Workspaces`, `Remote.Razor`, `Razor.Compiler`, `AspNetCore.Razor.Utilities.Shared`,
  `ExternalAccess.RazorCompiler`) must therefore sit in their own directory. `AspNetCore.csproj` now stages them into
  `extensions/<rid>/`, and the manifest's RID entry declares `extension` and `designTimeTargets` (relative paths, contained
  in `extensions/<rid>` and `server/<rid>`, both or neither, never as raw `arguments`); `CreateStartInfo` turns them into
  `--extension` and `--csharpDesignTimePath`. Probed with the arguments `CreateStartInfo` produced from the deployed manifest
  (osx-arm64): `hover` on `@currentCount` in markup returns `(field) int Counter.currentCount`, and `documentSymbol`
  returns the component's symbols (container `Web..Counter`).
- Same probe, both a `Microsoft.NET.Sdk` project (`FrameworkReference Microsoft.AspNetCore.App`) and a
  `Microsoft.NET.Sdk.Razor` project: `hover` and `documentSymbol` behave identically. `completion` returns `null` when the
  client declares no `textDocument.completion` capability (the first probes sent empty capabilities); with it declared,
  a C# position inside `@code` returns C# completion items (for example `Assets`) and a Razor expression position returns
  items too. Completion inside an HTML tag (`<h1>`) is delegated to the separately registered HTML language service;
  it is intentionally not bundled into the Razor payload. The HTML add-in resolves
  `vscode-html-language-server`, while `RazorHtmlBridge` rewrites the virtual projection URI and maps returned ranges
  back to the physical Razor document. Do not declare `workspace.configuration` in a probe client that does not
  answer the server's configuration requests: every request then waits for it.
- The probe is now a repository test, `RazorLanguageServerProbeTests` (AspNetCore.Tests): it launches the deployed payload
  through `CreateStartInfo`, restores a temporary `Microsoft.NET.Sdk` + `Microsoft.AspNetCore.App` project, opens its
  `.razor` document with `project/open` and `didOpen`, and asserts `hover` on `@currentCount` and `documentSymbol`
  (`Increment`); it also opens `Index.cshtml` and requests document symbols. It runs in about 12 seconds and is **skipped** (never passed) when no payload with a
  Razor extension is deployed for the host RID, `DOTNET_HOST_PATH` is unset, or the restore cannot reach the targeting pack.
- Still open: other RIDs and Windows staging (the probe only covers the host RID), and the multi-architecture staging in
  `dist.ps1`. The HTML-region scope is now covered by the separate HTML add-in and bridge tests; a full IDE journey with
  a real Razor co-host and real HTML server remains an integration-test expansion.

## Razor architecture

### Mapping boundary

OpenDevelop does not reimplement Razor generated-document mapping in the editor process. The
mapping implementation is maintained as a separate Roslynk-based workspace service (MIT licensed,
kept in the sibling `../roslynk` checkout). Its boundary is deliberately source-oriented:

- input: workspace root, physical Razor path, source text/version, and the requested semantic action;
- output: physical source ranges, locations, diagnostics, and verified text edits;
- invariant: generated C#/HTML documents and `#line`/Razor mappings never leak into editor-facing APIs;
- failure: an unmappable or stale edit is rejected rather than applied approximately.

The OpenDevelop add-in remains responsible for document lifecycle and LSP transport to the bundled
LeXtudio Roslyn/Razor payload. The mapping service owns Roslyn `Solution`/`Project` snapshots and
Razor generated documents. This avoids maintaining a second incomplete mapping implementation in
the IDE and keeps the generated-document logic independently testable.

The concrete sidecar contract is documented in [razor-mapping-protocol.md](razor-mapping-protocol.md).

```
AvalonEdit .razor/.cshtml
        |
RazorLanguageServiceRegistration (ASP.NET Core addin)
        |
RazorLanguageServiceClient
  | capability gate / fallback --> existing Razor .xshd only
  |
Razor-aware LSP transport adapter
  | didOpen/didChange, projections, delegated C#/HTML requests
  v
dotnet exec <pinned Roslyn LSP payload> --stdio
  |                        |
  |                        +-- matching Razor co-host/source-generator assets
  v
Roslyn + Razor semantic service
```

`LspServiceManager` is useful for process lifetime, solution-close cleanup and
standard framing. It must not be used as a direct `.razor` registration: its
generic `LspLanguageService` assumes one source document and forwards positions
unchanged. That is correct for HTML/CSS/TypeScript but incorrect for Razor's
generated C# and delegated HTML requests.

The new client is a Razor-specific `ILanguageService`, not another mapping to
`LspServiceManager.GetService`. It may reuse generic transport after the protocol
boundary is explicit, but its document lifecycle and request routing remain
Razor-owned. The ASP.NET Core addin registers only `.razor` and `.cshtml`; it
never replaces CSharpBinding's `.cs` registration or HtmlBinding's `.html` one.

### Process and trust invariants

- Launch only `dotnet exec <absolute payload DLL> ... --stdio`; never an
  SDK-discovered server or global tool.
- Resolve that `dotnet` through the same selected-SDK policy as project work;
  use the selected SDK's absolute host (or the already-fixed startup SDK only
  when no selection exists), and clear inherited `DOTNET_ROOT`,
  `DOTNET_HOST_PATH` and `MSBuildSDKsPath` overrides. This avoids loading a
  Razor build host from a different SDK root.
- Redirect diagnostics/logging away from stdout; stdout is exclusively the LSP
  stream, as in existing XAML LSP registrations.
- Include payload release and all launch arguments in the service key, so
  incompatible payloads cannot share a process.
- Start one process per solution/workspace and release it on solution close.
- On missing or incompatible payload, failed initialization, or an unsupported
  project, retain lexical highlighting and report one actionable status reason.
- Apply the existing workspace-trust policy before enabling project loading.

The probe begins with payload-declared `--stdio` and telemetry disabled, then
adds an IDE-controlled extension-log directory and Roslyn's documented
project-autoload option with a bounded maximum. It sends the selected
solution/project directory as the sole workspace folder. `--daemon-mode` is
explicitly out of scope for R0: OpenDevelop owns server disposal at solution
close, whereas a user-wide daemon deliberately outlives a client session. The
manifest cannot override the IDE-owned autoload or logging arguments, and the
complete resulting argument list is asserted by a unit test so an upstream
option change cannot silently alter startup behavior.

### Capability gate

Before registering semantic behavior, the addin validates:

1. The payload manifest matches the compiled-in release identifier.
2. The RID-specific executable and Razor assets exist.
3. Initialization reports the required standard LSP capabilities, and a probe
   opens a Razor document in a Web SDK fixture and receives a Razor-semantic
   result. The current Roslyn server does not advertise a separate public
   "Razor enabled" initialize capability, so a standard capability list alone
   is not proof that the co-host loaded.
4. The active project is SDK-style Web/Razor and its source generator is
   enabled. `UseRazorSourceGenerator` and `RazorCompileOnBuild` cannot be
   `false`; additional-file defaults must not be disabled without replacements.

DevFlow exposes the selected payload, gate result, and fallback reason for
integration tests. Failure is not an error dialog on every editor focus.

## Document and request routing

The adapter owns a `RazorDocumentState` per physical Razor file: physical URI,
UTF-16 source snapshot and version; generated C#/HTML projection URIs and
versions; and range maps between physical source and each projection.

Every editor request starts in physical Razor coordinates. The adapter routes it
to Razor, C# or HTML, then maps each returned range, edit and location back
before it reaches AvalonEdit. Cross-projection edits are ordered physical-file
edits or a visible safe failure; a generated-document offset is never applied to
the physical document.

`RazorProjectionMap` is the first implemented R1 building block. It maps only
one contiguous projection segment at a time using zero-based UTF-16 LSP
positions; it rejects segment-spanning ranges, overlapping maps and offsets in
the middle of a surrogate pair. The adapter must preserve that refusal instead
of inventing a physical edit. Delegated-request wire decoding is the next layer
on top of this tested mapping boundary.

The current request set is initialize, document lifecycle, completion, hover,
published/pull diagnostics, definition, references, rename, formatting,
document highlights, semantic tokens and code actions. Code lens remains a
later slice.

OpenLens integration is now registered by the ASP.NET Core AddIn for `.razor`
and `.cshtml`:
the existing generic anchor provider consumes Razor document symbols and the
existing language provider resolves reference/implementation counts through the
same `ILanguageService` instance. No separate Razor lens renderer or protocol is
introduced.

The generic LSP backend now implements `GetLensDocumentAsync`: it flattens the
document-symbol tree and resolves each declaration through
`textDocument/references`, returning OpenLens anchors and reference counts. A
loading/unavailable request reports an unresolved count (`-1`) so OpenLens keeps
its existing readiness/backoff behavior instead of publishing a false zero.

The co-host sends `razor/updateHtml` with a physical document URI, checksum and
HTML projection; its forwarded HTML requests carry that URI and checksum.
`RazorHtmlDocumentStore` implements the checksum gate and close cleanup for this
boundary; `RazorHtmlRequestRouter` decodes the update and forwarded-request shapes
and refuses stale projections before invoking a forwarding callback. `RazorHtmlBridge`
forwards requests to the registered HTML service using a separate virtual `.html`
path, rewrites projection URI values and WorkspaceEdit document keys, and maps
nested ranges back to physical source coordinates. Ranges spanning multiple
segments remain unmodified and therefore cannot silently corrupt source text.

The host-RID probe exercises the co-host HTML delegation envelope. The bridge's
unit path injects an HTML service and verifies forwarding plus source-coordinate
mapping, while `HtmlLanguageServerProbeTests` separately launches the installed
`vscode-html-language-server --stdio` payload and verifies a real LSP
`initialize` followed by `shutdown`/`exit`. Together these cover the transport,
service boundary, and projection mapping; a full IDE journey with both spawned
servers remains an integration-test expansion.

## Delivery plan

The first lifecycle slice is now implemented: the add-in registers `.razor` with the shared
language-service registry at startup when the deployed RID payload validates. It uses the selected
IDE SDK (or the fixed in-process startup SDK fallback), starts the manifest-defined Razor co-host,
and retains lexical highlighting when the payload or SDK gate is unavailable. Project/workspace
initialization and projection-coordinate mapping remain the next integration steps.

| Slice | Deliverable | Exit criterion |
| --- | --- | --- |
| R0: payload spike | Reproducible package/payload manifest and headless probe | A test launches the exact payload and proves Razor initialization; license and RID review is complete. |
| R1: lifecycle | Razor client, gate, status, `.razor`/`.cshtml` registration | Failure never breaks opening or lexical highlighting; service releases on solution close. |
| R2: semantics | Projection-aware completion, diagnostics, hover and definition | Editor journey passes in markup and `@code`, including component-attribute-to-C# navigation. |
| R3: editing | Projection-aware edits, rename and code actions | Every edit maps to physical source and multi-segment safety is tested. |
| B0: adapter spike | Pinned `vscode-js-debug`-compatible DAP payload | A headless adapter connects to Chromium without using SharpDbg. |
| B1: Blazor attach | Browser launch, isolated profile, inspect-URI substitution, CDP attach | F5 binds and hits a Blazor WASM managed breakpoint. |
| B2: JavaScript | Source-map breakpoints, stepping, variables, console | A JavaScript breakpoint and source-map stack frame work in a fixture. |

The packages and the host-RID semantic probe are in place. Complete R0 by staging
the distribution's required RIDs and validating each shipped payload before
enabling semantic-service registration. Then implement R1 and R2 through the
editor-to-server path; the headless probe alone does not establish editor support.

The Windows payload phase now stages both published Windows RID packages and writes
a schema 2 manifest with a separate package SHA-256 per RID. Schema 1 manifests
remain readable. The packaging host must have both pinned packages in the local
feed or NuGet cache; missing packages fail the payload phase. Linux and macOS
continue to stage the build host RID, and cross-platform release validation and
the editor client remain open. Windows payload and archive checks require the
manifest, both server entries, isolated extensions, design-time targets and
per-RID notices; `pwsh build/windows/test-stage-razor-server.ps1` exercises the
staging and missing-package behavior without building the distribution.

## Browser debug design

### Minimum Blazor package (B0)

The minimum Blazor debugging package is deliberately a pure .NET package. It
contains only the OpenDevelop CDP transport and the small set of protocol
models needed to connect to the ASP.NET Core Blazor debug proxy. It does not
ship Node.js, npm, Chromium, `vscode-js-debug`, PuppeteerSharp, or a global
tool installation. Chrome or Edge remains a user-provided prerequisite.

The initial package boundary is:

```text
OpenDevelop.BrowserDebug.Abstractions.dll
OpenDevelop.BrowserDebug.Cdp.dll
```

The call chain is `launch profile -> Blazor development server -> inspectUri ->
WebSocket CDP connection -> Page/Runtime/Debugger commands`. The proxy speaks
the Chrome DevTools Protocol and adds Blazor-specific support, so this package
can handle managed WebAssembly breakpoints without a JavaScript debug adapter.
The package must not assume that every ordinary Chromium CDP command is
available through the proxy; unsupported commands are surfaced as protocol
errors.

B0 is complete only when a local Chromium session can connect, enable the
required domains, set a mapped `.razor`/C# breakpoint, receive a pause event,
resume, and disconnect cleanly. The test fixture must exercise the complete
launch-to-proxy URI chain rather than call the CDP client in isolation.

**Current B0 implementation status:** `BrowserCdpClient`,
`BrowserCdpDomains` and `BrowserDebugSession` now provide the pure-.NET
transport/session boundary, including `ws`/`wss` validation, command-response
correlation, event delivery and propagation of receive-loop failures to pending
commands. `BlazorBrowserDebugLauncher`, `ChromiumExecutableLocator`,
`BlazorBrowserProcess` and `BlazorBrowserDebugRuntime` now compose isolated
Chromium startup, `/json/version` endpoint discovery, inspect-URI substitution,
CDP connection and cleanup. The CDP layer also supports explicit page-target
creation through `/json/new` and page-level WebSocket attachment for
`Page`/`Runtime`/`Debugger` commands; the browser-level connection remains the
endpoint used by the Blazor proxy. `AspNetCoreProjectBehavior` invokes this path for a
debug launch whose selected profile has `inspectUri` and `launchBrowser: true`, that resolves a
browser URL (`launchUrl`, or `applicationUrl` alone), and for which a Chromium-family browser
is installed; normal launches retain the existing browser behavior.
`BrowserDebugPortAllocator` supplies a loopback ephemeral port for each session; the package must
not reserve or assume a global `9222` port.

**Standalone WebAssembly sessions run the server without a managed debugger.** The development
server is only a static file host and the launcher of the debug proxy (`BrowserDebugHost`); it has
no server-side code to debug. Under SharpDbg the debuggee gets `DOTNET_DefaultDiagnosticPortSuspend=1`,
the proxy child inherits it, pauses at startup and never listens, so the browser connection fails
with HTTP 500 after ten seconds. `BlazorWasmDebugSession` therefore starts the server as a plain
process (output goes to the Debug pad) together with the isolated browser, as one session. It ends
when the server exits, the browser is closed, the solution closes, the IDE exits, or a new session
replaces it; each ending stops the other half and deletes the throw-away profile. A standalone
project with `inspectUri` that misses any of the other conditions runs undebugged; the default
browser opens only when `launchBrowser` is true and a browser URL resolves.
Hosted Blazor projects (server code under SharpDbg) still take the lifecycle path in
`BrowserDebugLifecycle` and still hit the proxy suspend problem; they need the proxy started
outside the debuggee's environment.

**Breakpoints (B1).** The Blazor proxy debugs one page: `{browserInspectUri}` must be the WebSocket of the
page target showing the app (from `/json/list`), not the browser endpoint from `/json/version`; with the
browser endpoint the connection is accepted but `Debugger` commands are never answered. The proxy
(`BrowserDebugHost`) is reached through a 302 from the dev server's `ws-proxy` endpoint and then speaks
CDP with Mono-debugger semantics: `Debugger.setBreakpointByUrl` with a `urlRegex` matched against the
document's `file://` URL (a plain `dotnet://` URL did not resolve) and zero-based lines, `breakpointResolved`,
`Debugger.paused` whose first managed frame carries the `file://` URL and location (earlier frames are
WebAssembly), `Debugger.resume`/`stepOver`/`stepInto`/`stepOut`. `BlazorDebugClient` implements that in the
pure-.NET package. The IDE side is `BlazorIdeDebugSession` (`IExternalDebugSession`, registered in
`ExternalDebugSessions`): it keeps the browser's breakpoints equal to the enabled `IBreakpointBookmark`s of
files below the project directory (initially and on bookmark add, remove and enable changes), shows a pause
with `SD.Debugger.JumpToCurrentLine`, and the Run/Continue, Step and Stop commands drive it while it is
registered. `SD.Debugger` itself is not involved: `IsDebugging` stays false for a browser session.

**Verified:** real IDE run through DevFlow (`od.aspnetcore.debug-status`, `od.aspnetcore.debug-command`): the
server and proxy carry no suspend variable, a breakpoint on `Counter.razor` line 16 is hit when the button is
clicked, the editor opens the file with the caret on that line, step over and continue work, a breakpoint added
while running binds and one removed no longer stops, and Stop while paused removes server, proxy and profile.
While paused, the Call Stack pad lists the proxy's frames (managed frame first, then WebAssembly and JavaScript), the
Locals pad shows the selected frame's locals with `this` expandable through `Runtime.getProperties`, and the Debug
Console evaluates through `Debugger.evaluateOnCallFrame` on the selected frame. The pads follow the browser only
while it is the paused side (`ExternalDebugSessions.BrowserFocused`); when a managed debugger stop happens they
show that instead. Verified manually: a pause on `Counter.razor` line 16 lists `IncrementCount:16`, a locals
entry for `this`, and the console evaluates `currentCount + 41`.
The Watch pad re-evaluates its expressions on the selected browser frame the same way (values only, no expansion); verified with `od.debug.add-watch` and `od.debug.pad-snapshot WatchPad`, which returned `currentCount + 41` = 41.
**Not implemented:** expandable watch values for browser sessions, conditions, hit counts and logpoints on browser
breakpoints, exception breakpoints, pause-on-start, and JavaScript. Breakpoints are bound by source path only:
a file that the proxy cannot map (not in the built assembly's PDB) stays unbound and is not marked unhealthy.
A fixture with a real Chromium process, proxy and managed breakpoint that runs in CI is still missing; the
verification above was manual.

**Server projects under the managed debugger.** A debugger launch no longer goes through `dotnet run`: the SDK launcher
was the debuggee, and the server it spawned inherited `DOTNET_DefaultDiagnosticPortSuspend=1`, waited for a diagnostics
resume that never came and never listened. `AspNetCoreLaunchCommand.Create(..., debugAssembly:)` now names the built
assembly with the launch profile's arguments and variables (`ASPNETCORE_URLS` from `applicationUrl`), and SharpDbg runs
it as `dotnet <assembly>`. Verified with a hosted Blazor Web App (server plus `.Client`): the server listens and
a managed breakpoint on the server's `Program.cs` is hit.

**Children of a debuggee.** The suspend variable is process-wide, so the debuggee's own .NET child processes inherited
it and waited forever (the hosted server's `UseWebAssemblyDebugging` proxy timed out after 10 seconds with HTTP 500).
`DapSession` now adds `OpenDevelop.Debugger.StartupHook.dll` (`src/AddIns/Debugger/Debugger.StartupHook`, net6.0,
deployed beside `Debugger.AddIn.dll`) to the debuggee's `DOTNET_STARTUP_HOOKS`, first and once, keeping a Hot Reload
agent's hooks. It runs after the debugger has resumed the process and before `Main`, removes the suspend variable and
itself from the managed environment that `Process.Start` hands to children. Verified with the hosted Blazor Web App
(an `inspectUri` added to the server profile and `app.UseWebAssemblyDebugging()` in Development): the browser session
attaches, a breakpoint on the `.Client` project's `Counter.razor` line 16 is hit, the Call Stack shows
`IncrementCount:16` and the console evaluates `currentCount + 41` to 41; Stop leaves no process behind. Limits: a
program with startup hooks disabled (`System.StartupHookProvider.IsSupported=false`, for example trimmed) keeps the old
behaviour; a child started from native code through the C environment still inherits the variable; SharpDbg's own
"launch" request (native hosts) sets the variable too and is not covered.

JavaScript debugging is a separate optional package and release line. A future
`OpenDevelop.BrowserDebug.JsAdapter` may host `vscode-js-debug` or another
implementation, but its Node runtime, RID payload, notices, SBOM and upgrade
cadence must not become dependencies of the minimum Blazor package.

The browser adapter spike now has an isolated payload boundary for the
standalone `vscode-js-debug` distribution. `BrowserDebugAdapterPayload` locates
`dapDebugServer.js` under either `out/src` (published payload) or `src` (source
checkout), then creates a Node stdio `ProcessStartInfo`. It remains separate
from the SharpDbg adapter. It is unused: the Blazor path talks CDP to the proxy directly.

`BlazorWebAssemblyDevServer` already starts the SDK-defined server and exposes
the framework debug proxy. The bundled SharpDbg adapter is for managed processes
and cannot be repurposed as a Chromium adapter.

A browser addin owns a separate adapter process and creates a fresh temporary
Chromium profile per debug session. It launches Chromium with remote debugging,
obtains its actual endpoint, replaces `browserInspectUri` in the selected launch
profile's inspect template, and passes the resolved URI to the Blazor CDP proxy.
It deletes the temporary profile after the adapter and browser exit without
touching a user's normal profile.

`vscode-js-debug` is a candidate because it speaks DAP and supports Chromium/CDP;
it is not an automatic dependency decision. B0 must pin a redistributable build,
record its Node/runtime and license closure, define launch without global npm
state, and prove its DAP dialect against `DapClient`. If it fails, retain the
adapter boundary and select another CDP/DAP implementation rather than
contaminating SharpDbg.

The browser adapter payload has the same reproducibility standard as Razor: a
manifest records upstream revision/digest, supported RIDs, entry point, embedded
Node runtime if needed, notices, and DAP capabilities exercised by OpenDevelop.
The adapter receives a pipe/socket supplied by OpenDevelop for DAP traffic; its
stdout is never parsed as application logging. It is only enabled after B0 has
proved the `initialize`, `launch`/`attach`, breakpoint and `disconnect` paths
against the pinned payload.

## Test matrix and ownership

The Razor fixture contains markup, an `@code` block and a second component used
as an attribute. Tests prove lexical fallback reasons, markup and C# completion
and diagnostics, mapped hover/definition locations, attribute-to-C# navigation,
ordered unsaved-edit synchronization, and server disposal on solution close.
Unit tests cover URI/version/UTF-16 maps, malformed delegated responses,
multi-segment edits and process-spec construction. The integration journey must
exercise `editor -> Razor adapter -> co-host -> delegated service -> mapped
editor result`, not direct final RPC calls.

| Area | Owner |
| --- | --- |
| launch, development server, lexical Razor mode | `AspNetCore` addin |
| Razor gate, projections and semantic client | new Razor portion of `AspNetCore` addin |
| ordinary C#/VB semantics | `CSharpVBLanguageService` |
| generic LSP framing and lifecycle | Base `LanguageServices/Lsp` |
| HTML semantics | `HtmlBinding` |
| managed-process debugging | SharpDbg adapter |
| Chromium/CDP DAP session | new browser-debug adapter |

## Razor HTML projection metadata

`razor/updateHtml` may carry an optional `projectionMap` array while the co-host
updates its HTML virtual document. Each segment is JSON with `sourceStart`,
`generatedStart` and `length`; all three values are UTF-16 code-unit offsets in
the physical Razor source and generated HTML projection respectively. Segments
must not overlap in either coordinate space. OpenDevelop stores the map with the
same checksum as the projection and discards it on `razor/closeHtml`.

The map is metadata only until the caller supplies the matching source-text
snapshot. Diagnostics and edits reject stale or cross-segment ranges rather than
applying an inferred offset. WorkspaceEdit URI keys are mapped as well as nested
range values, preserving the projection safety invariant for multi-file rename and
code-action results.
