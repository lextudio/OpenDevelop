# Keystone and remote development (plan, 2026-12-13)

**Keystone** is the code name of OpenDevelop's add-in API, `OpenDevelop.Extensibility`, modelled on
VisualStudio.Extensibility (VS.Extensibility). **AddInTree** names the SharpDevelop add-in system it replaces (`.addin`
manifests, Codons, the `SD.*` services). How Keystone itself is built is in [extensibility-v2-design.md](extensibility-v2-design.md).

This note plans the rest of the migration around one goal: in **6.1**, OpenDevelop works like VS Code's remote
development. The UI runs on the user's machine; the workspace (its files, builds, language servers, debug adapters,
terminals, git) and the extensions that work on it run on another machine (SSH host, container, WSL). Everything
decided before 6.0 ships constrains that, because the 6.0 API cannot change afterwards without a new major version.

## Two sides

Every add-in, and every part of one, belongs to one of two sides:

| Side | Runs | What belongs there | May use |
|---|---|---|---|
| **UI** | Always on the user's machine, in or beside the IDE process | Rendering: the text editor, designer canvases, themes, docking; managing the local IDE itself (the AddIn Manager, options) | Keystone; in process, `WpfControlWrapper`, WPF, the IDE's own services |
| **Workspace** | Out of process now; on the remote machine in 6.1 | Anything that reads or changes the workspace: search in files, NuGet, test discovery and runs, git, project and build services, language services, code generation | Keystone only, through serializable calls; UI only as Remote UI |

A workspace-side extension must never hold a WPF object, an `SD.*` service, a host view or `IProject`, or assume
that a path it gets can be opened with `System.IO` on the IDE's machine. Those are exactly the things that stop
working once the extension host is on another machine. A UI-side component may use them, but must not do workspace
work itself: it asks a workspace-side service.

VS Code calls this an extension's kind (`ui` or `workspace`). VS.Extensibility has the same split in practice
(out-of-process extensions with Remote UI, in-process ones with `WpfControlWrapper`), without remoting.

### Consequences for the migration

- **Workspace-side features become out-of-process Keystone extensions**, with Remote UI for whatever they show. Moving
  only their windows onto Keystone (a `WpfControlWrapper` around the old view) keeps them in process and does not
  survive 6.1, so it is not done for them. This decides the paused items: Search and Replace (its engine and Find
  in Files), NuGet (Manage Packages, restore), and Unit Testing (discovery, runs, the test tree's model) are each
  rewritten as an out-of-process extension, adding the Keystone API they lack as they go.
- **UI-side features may stay in process**, using `WpfControlWrapper` where Remote UI cannot express the control. The
  AddIn Manager (1f0e10004c) is UI-side and stays as it is.
- **Host components** (AvalonEdit, the debugger UI, the designers' surfaces, the docking workbench) are the IDE, not
  extensions, and keep their internal API. Their workspace-side halves (the debug adapter, the designer hosts, the
  language servers) are already separate processes, which is what lets them move to the remote machine.

## Decide before 6.0 ships

These change the public API, so they cannot wait for 6.1.

1. **Locations.** About 95 members of the public API take or return a path string (`ProjectSnapshot.Path`,
   `OpenDocumentAsync(string path)`, `FileDialogOptions`, `TerminalRequest.WorkingDirectory`); a dozen already use
   `Uri` (`ITextViewSnapshot.Uri`, `ITextDocumentSnapshot.Uri`). Remote development needs to say which machine a file
   is on. Choose one:
   - **Uri everywhere**, like VS Code (`vscode-remote://ssh-remote+host/path`), as VS.Extensibility does for documents.
     A breaking change across the API, but a clean one while nothing has shipped.
   - **Workspace paths**: keep strings, and define them as paths *on the workspace's machine*. The IDE maps them to
     what the UI side can show. Cheaper now; every path an extension builds itself stays meaningful only on the
     workspace side, which is where workspace-side extensions run anyway.
   **Decided 2026-12-13: workspace paths.** A path string in the API is a full path on the workspace's machine; the
   IDE maps it for the UI side. Where VS.Extensibility takes a `Uri` there is a `Uri` overload as well
   (`DocumentsExtensibility.OpenDocumentAsync`, `SaveDocumentAsync`, `CloseDocumentAsync`, `GetOpenDocumentAsync`,
   `ClientContextExtensions.GetActiveDocumentUriAsync`), which accepts `file:` URIs only and turns them into the same
   workspace path. 6.1 may accept a remote scheme there without changing a signature. An extension must not build
   a path from the UI machine's state (its home folder, its temp folder) and hand it to the workspace, or the
   reverse.
2. **Declared side.** `ExtensionConfiguration.RequiresInProcessHosting` says *in process or not*; 6.1 needs *which
   machine*. **Done 2026-12-13:** `ExtensionConfiguration.Kind` (`ExtensionKind.UI` or `Workspace`, null by default)
   and `EffectiveKind`, which is the declaration or, without one, `UI` for an in-process extension and `Workspace`
   otherwise. The manifest generator refuses an in-process `Workspace` extension. Extensions built against 6.0
   therefore already say where they belong, and the 6.1 IDE can place them without guessing.
3. **What is experimental.** An API that VS.Extensibility does not have, or that cannot work across machines, is
   marked `[Experimental]` with its own diagnostic ID, beside the existing `ODEXT001` (designers) and `ODEXT002` (the
   IDE side). Using it is then a compile error an author has to suppress on purpose. **First batch done 2026-12-13,
   as `ODEXT003`** (`ExtensibilityContract.OpenDevelopOnlyDiagnosticId`), checked by hand against
   `../vs-extensibility-apigap`: `ShellExtensibility.ExecuteCommandAsync` with `IdeCommand`, `OpenTerminalAsync` with
   `TerminalRequest`, `SetClipboardTextAsync`, `LocalizeAsync` (and, added 2026-12-20,
   `SubscribeUILanguageChangedAsync`), `GetProductInfoAsync` with `ProductInfo`,
   `ShowSearchResultsAsync` with `SearchResultsWriter` and `SearchMatch`, `CloseToolWindowAsync`;
   `WorkspacesExtensibility.GetDotNetSdkAsync` with `DotNetSdkSnapshot`, `GetRecentSolutionsAsync`,
   `RemoveRecentSolutionAsync`, `OpenSolutionAsync`, `IsTrustedForAsync` with `WorkspaceCapability`,
   `RegisterItemBadgeProviderAsync` with the item badge types; `DocumentsExtensibility.GetOpenDocumentPathsAsync`.
   This repository suppresses it in `Directory.Build.props`; the sample extension suppresses it in its source, as
   an author would; `../opendevelop-addins` needs the same suppression when it moves past rc2.
   Not marked, though name matching against the apigap map flags them: members that have a counterpart under
   another shape (`ITextViewSnapshot.Document`, `ShowDialogAsync`'s `DialogOption`, `ProgressStatus`), and types a
   VS-equivalent member returns (`ProjectSnapshot` from `GetActiveProjectAsync`).
   **Second batch, same day:** dynamic menus (`DynamicMenuItem` and its kinds, `DynamicCommandMetadata`); completion
   and quick info (`CompletionSource`, `CompletionItem`, `CompletionList`, `CompletionRequest`, `QuickInfoSource`, their
   configurations) and `MenuCodeLens`; language servers registered by an extension (`LanguageServerRegistration`,
   `ILanguageServerClient`, and the `LanguagesExtensibility` members that drive a registered server); options pages
   (`OptionsPage`, `OptionsPageModel`, `OptionsPageConfiguration`, `KnownSettingCategories`) and `FeatureFlag`;
   document editors (`DocumentEditor`, its configuration, `TextDocumentModel`, `BinaryDocumentModel`) and file-type
   `Templates`; custom tools; workspace builds (`WorkspaceBuildAction`, `WorkspaceBuildResult`, `BuildMessage`);
   project languages, options tabs and template subcategories.
   Left unmarked because the apigap catalog omits VS's RpcContracts types, where these have counterparts:
   document events and options, `DiagnosticSeverity`, the language server provider's initialization types. Also left:
   the editor's margin and tagger targets (passed to VS-shaped providers), `ExtensionLog`, `OperatingSystems`, the host
   contribution types, solution and file-operation listeners, and members added to VS-backed types.
4. **An analyzer** that reports, in a Keystone extension part, a use of the AddInTree API (`SD.*`) where Keystone has
   an equivalent, and, in a workspace-side extension, any use of WPF or of a UI-side-only API. It keeps the migration
   from going backwards.
   **First rule done 2026-12-13:** `ODEXT100` (warning, `OpenDevelop.Extensibility.Analyzers`) reports a use of
   `ICSharpCode.SharpDevelop.SD` inside a type deriving from `Extension` or `ExtensionPart` (nested types included), and
   names the Keystone area that replaces the service. Host components are not checked. `OpenDevelop.Extensibility.Build.targets`
   adds the analyzer to every extension project, and the installed IDE carries it in `ExtensibilityBuild/`. Still to
   write: WPF and other UI-only API in a `Workspace` extension.
   **Decided 2026-12-13: ODEXT100 also stays on for UI-side, in-process extensions.** Their remaining warnings (the
   debugger, editor, designers, terminal and XML editor bridging to host components) are kept visible as the list of
   host API Keystone does not cover yet. They are fixed by adding that API, not by suppressing the rule. Found missing
   so far: project user preferences (Android/iOS device menus), a new untitled document (XML editor), status bar text
   (AvalonEdit), and a terminal's environment (Package Manager Console; `TerminalRequest.Environment` added, the
   console moves to it with the NuGet rewrite).

## Phases

The base infrastructure of the 6.1 phase (connection, server, services, paths) is designed in
[remote-workspace.md](remote-workspace.md).

| Phase | Work |
|---|---|
| Before 6.0 GA | The four decisions above; mark every in-tree add-in as UI side, workspace side or host component; this note in the docs. |
| 6.0.x | Workspace-side features become out-of-process extensions, one at a time: Search and Replace, Unit Testing, NuGet, then git and the project services. The Keystone API each one lacks is added as it is needed. |
| 6.1 | A remote add-in host: the same `IExtensibilityHost` over StreamJsonRpc, carried over SSH or a socket instead of the local named pipe; a remote file system for the editor and dialogs; terminals, language servers, debug adapters and builds started on the workspace's machine. |

The transport is the part that already exists: out-of-process extensions talk to the IDE over StreamJsonRpc on a
named pipe (`ExtensionProcessHost`), with live objects as ids and events as notifications. Only the pipe changes in
6.1. What has to change before then is everything that assumes both ends share a machine.

## Where things stand

- 26 of the in-tree Keystone extensions declare `RequiresInProcessHosting = true`; two (Start Page, Text Templating)
  already run out of process.
- Extension parts no longer call the AddInTree message, project, document, trust and resource services where
  Keystone has an equivalent (2026-12-12).
- Commands of ILSpy, the Terminal's options button and the AddIn Manager no longer use `SD.MainThread`.
