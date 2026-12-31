# Language Services Architecture

**Status: canonical architecture**

**Implementation state: migration in progress**
**C#/VB constraints:** see `csharp-vb-binding.md`.

This document is the architectural authority for language features. Roslyn and LSP are backend
implementations of the same IDE contract; editor features must not select a backend directly.
Language-specific documents may constrain registration and lifecycle, but may not introduce a
parallel UI-facing feature API.

OpenDevelop exposes language-service capabilities through IDE-level contracts, not by letting UI code talk directly to Roslyn/LSP or by reviving the old SharpDevelop parser stack.

The important separation is:

1. UI host layer
2. IDE semantic service layer
3. Backend implementation layer

## Layers

### 1. UI Host Layer

The UI host is WPF OpenDevelop. This layer owns editor controls, pads, commands, menus, tooltips, navigation UI, and host-specific threading or windowing behavior.

It should not directly depend on Roslyn or LSP objects. It also should not use old parser implementation details such as `IParser`, `ParserDescriptor`, `ParserServiceEntry`, or `AssemblyParserService`.

Host code should call shared IDE-level contracts and render the returned DTOs.

### 2. IDE Semantic Service Layer

This is the shared compatibility and product contract layer. It lives in OpenDevelop Base.

Canonical APIs include:

- `ILanguageService`
- `LanguageServiceRegistry`
- `DocumentId`
- `CompletionResult`
- `QuickInfo`
- `LanguageDiagnostic`
- `NavigationTarget`
- `TextEdit`
- `CodeActionInfo`

The registry contains registrations contributed by language AddIns. A registration associates a
file extension with an `ILanguageService`; disposing it removes that association. Base owns the
contract and registry, but does not activate C#, VB, F#, XAML, or another language merely because
it recognizes an extension.

`IParserService` remains only as a legacy compatibility facade for old SharpDevelop-era callers. New features should not be added to `IParserService`; they should be added to `ILanguageService` or another focused IDE semantic contract.

### 3. Backend Implementation Layer

Backends implement the same IDE semantic contracts:

- C# and Visual Basic: `CSharpVBLanguageService` backed by Roslyn.
- Other languages: `LspLanguageService` backed by an LSP server.
- Fallback: `NoOpLanguageService`.

Backend-specific objects such as Roslyn `Document`, Roslyn `ISymbol`, LSP protocol objects, and workspace internals must stay behind the shared IDE contracts.

Backend managers may exist internally to manage expensive or workspace-scoped state. For example,
an LSP backend may resolve one server per workspace root and a Roslyn backend may share one
workspace across C# and VB. Those managers are implementation details behind the registered
`ILanguageService`, not alternate APIs for editor code.

**Companion language servers (2026-12-18).** A file has one main language server, but a linter or formatter can run
beside it, as Ruff does beside a Python type checker: a `LanguageServerRegistration` (or `LspServerLaunchSpec`) with
`CompanionFeatures` is a companion rather than a replacement. The editor still reaches only the main server's
`LspLanguageService` through the registry; that service passes each document it receives (open, change, close) on to the
file's companions, adds the diagnostics and code actions of those with `Diagnostics` and `CodeActions` to its own (a
companion's action ids are mapped back to it), and lets the first one with `Formatting` format instead of the main server.
A companion that publishes diagnostics makes the main service announce new diagnostics for the file. Each companion is an
`LspLanguageService` of its own, shared like any other launch, and is called only through the main service's internal
"own" methods, so it never forwards to its siblings. A file with no main server is served by its first companion alone.
Companions join language servers only: beside the IDE's own C# and Visual Basic service they are not used, and their
registration leaves that service in place.

**CSS/SCSS/LESS and HTML (2026-08-18)** added `vscode-css-language-server` and
`vscode-html-language-server` (both from `vscode-langservers-extracted`), one launch spec per
extension (CSS's one binary serves three dialects via different `languageId`s, since the server
picks its parser from that, not the file extension - mirroring the existing `.ts`/`.js` split).

**LSP registration is decentralized, not owned by `LspServerRegistry.CreateDefault()`
(2026-08-18, same-day refactor).** The first pass at TypeScript/CSS copied the `.xaml`/F#/Python
pattern too literally, hardcoding each language's binary-resolution logic directly into
`LspServerRegistry.CreateDefault()` (Base). That was wrong: Base is the shared IDE semantic
service layer described above and has no business knowing that TypeScript needs a Go binary or
that CSS/HTML need a Node one - that per-language knowledge belongs in each language's own addin,
so that disabling e.g. `CssBinding` means Base never even tries to resolve
`vscode-css-language-server`, not just skip registering the extension mapping. Each of
`TypeScriptBinding`, `CssBinding`, and `HtmlBinding` now resolves its own server binary and
registers its own `LspServerLaunchSpec`s directly from its own addin's `Autostart` command, via
the pre-existing-but-previously-unused `LspServiceManager.RegisterExtension` API ("Allows addins
to register additional LSP server mappings at startup"). `LspServerRegistry.CreateDefault()`
now only knows about `.xaml`, `.fs`/`.fsi`, and `.py`. The genuinely shared, generic mechanics
(walking npm global roots, finding a plain bin shim on PATH or under a package's `bin/`) were
promoted to a new public `NpmLanguageServerLocator`
(`src/Main/Base/Project/Src/LanguageServices/Lsp/NpmLanguageServerLocator.cs`); the *decision* of
which package/binary/extensions to use stays entirely in each language's own addin. See
`typescript.md`, `css.md`, and `html.md` for the full implementation and verification notes.

**LSP protocol-compliance fix affecting every LSP backend (2026-08-18).** `LspLanguageService`'s
handshake sent the `initialized` notification via `rpc.NotifyAsync("initialized")` - StreamJsonRpc's
no-parameters overload, which omits the `params` member entirely. That is a real JSON-RPC/LSP
protocol violation: `InitializedParams` is an object-typed params shape (not `NoParams`), and a
strict server is entitled to reject a params-less `initialized` outright rather than treat it as
an empty object. The TypeScript 7 (Go) server does exactly that - confirmed by cloning
`microsoft/typescript-go` at the exact installed commit and instrumenting its own dispatch loop -
which meant the server's `initialized` handler (the one that constructs its session/workspace
state) never ran at all, and every later request crashed it. Fixed by sending a literal empty
object (`rpc.NotifyWithParameterObjectAsync("initialized", new { })`) instead. This is a client-side
protocol fix in the shared `LspLanguageService`, so it applies to every LSP-backed language
(F#/fsautocomplete, XAML/wpf-xaml-ls and the others), not just TypeScript - those servers likely
tolerated the missing `params` (many LSP servers are lenient here), which is presumably why this
had gone unnoticed until a stricter server exposed it. See `typescript.md` "Known problems" #1 for
the full investigation, live reproduction, and confirmation.

### Editor features shared by Roslyn and language servers

`ILanguageServerFeatures` holds what goes beyond `ILanguageService`: completion by trigger character and its late
details, parameter help, highlights, folding, inlay hints, implementation and type definition, callers and callees,
symbol search and formatting while typing. The editor asks only whether the registered service implements it, so one UI
serves both backends: `LspLanguageService` and, for C# and Visual Basic, `RemoteLanguageService`.

For Roslyn each feature is a method of `IRoslynLanguageProtocol`, answered in the host process by
`CSharpVBLanguageService.Features.cs`. Roslyn's own parameter help, hint, highlight and outlining services are internal,
so these are written on its public API (syntax trees, semantic model, `SymbolFinder`); `SyntaxFeatures.cs` holds the part
that differs between the two languages. Worth knowing:

- A completion item carries a `ResolveId`. What it inserts (a whole override, a type with its `using`) is computed only
  when it is selected or chosen, on the document the list was made for; the host remembers the last four lists.
- `(` does not open a list. Roslyn answers it with everything in scope, and the `)` typed next would insert the first item.
- Types of namespaces that are not imported appear once Roslyn has indexed the references in the background, so the first
  list after opening a project can lack them.
- Formatting while typing is C# only, at `;` and `}`. Without an `.editorconfig` a file indented with tabs keeps them.
- Document links have no Roslyn counterpart and are empty.

### Formatting and imports

`DocumentFormatter` applies the edits of `textDocument/formatting` and `roslyn/organizeImports` as one undo step,
unless the text changed meanwhile. Removing and sorting usings takes the compiler's CS8019/BC50001; nothing is
removed while the file has errors, while it has code that `#if` turns off, or when another target framework needs
the import. The two on-save options (**Tools > Options > Text Editor > Behavior**, off by default) run only for File >
Save and Save All, for at most three seconds. Saves that must be done at once (before a build, on closing) write
the text as it is.

## Compatibility Facade

The legacy direction is:

```text
WPF / Uno UI
    -> shared IDE contracts
        -> Roslyn / LSP / NoOp
```

For old code that still calls `SD.ParserService`, the compatibility direction is:

```text
IParserService
    -> LanguageServiceRegistry
        -> ILanguageService
            -> Roslyn / LSP / NoOp
```

`IParserService` should therefore behave as a language-service adapter, not as the real parser backend.

Expected responsibilities:

- `Parse*` synchronizes the document text to `ILanguageService.UpsertDocumentAsync`.
- `Parse*` maintains legacy `ParseInformation` and `IUnresolvedFile` caches for old listeners.
- `AddOwnerProject`, `RemoveOwnerProject`, and `RegisterUnresolvedFile` keep `ProjectContentContainer` and parse update events working.
- `GetCompilation*` returns a safe compatibility compilation for old code paths.
- `ResolveContext` returns an `UnknownCodeContext` fallback when no richer Roslyn-backed context is available.
- `Resolve*` should gradually migrate to semantic APIs such as navigation, quick info, or a future symbol API; it should not revive NRefactory parser behavior.

The compatibility service is named `LanguageServiceParserAdapter` to make its role explicit: it adapts legacy `IParserService` callers to modern `ILanguageService` implementations.

## Do Not Revive The Old Parser Stack

The old `SharpDevelop/Parser` stack depends on NRefactory-era concepts:

- `ParserService`
- `ParserServiceEntry`
- `ParserDescriptor`
- `AssemblyParserService`
- `CecilLoader`
- serialized project-content caches

That stack is not the desired common implementation for modern OpenDevelop. `AssemblyParserService` especially pulls toward old Cecil/NRefactory assembly loading, while the current codebase already has Roslyn and LSP language services.

When a legacy caller still requires `IParserService`, adapt it to the modern language-service layer instead of linking the old parser backend.

## Migration Rules

Prefer these moves:

- UI features use `LanguageServiceRegistry.GetService(fileName)` and call `ILanguageService`.
- Document text changes use `ILanguageService.UpsertDocumentAsync` or `OnTextChanged`.
- New semantic operations are added to `ILanguageService` as DTO-based APIs.
- Old `IParserService` calls are kept working through the adapter until the caller is migrated.

Avoid these moves:

- Do not introduce UI-specific conditionals into shared semantic contracts.
- Do not expose Roslyn or LSP types through UI-facing APIs.
- Do not add new feature surface to `IParserService`.
- Do not bring back NRefactory/Cecil just to satisfy old parser call sites.
- Do not create Uno-only parser stubs when the behavior belongs in OpenDevelop shared code.

Temporary direct calls to `RoslynWorkspaceHelper` or `LspServiceManager` must be documented as
migration debt. No new editor feature should be added through those paths.

## Current Implementation State

The contract layer and backend implementations were originally added ahead of application wiring.
Until August 2026, no live composition root instantiated `LanguageServiceRegistry` or
`CSharpVBLanguageService`; C#/VB editor features called `RoslynWorkspaceHelper` directly, while LSP
features called `LspServiceManager` directly.

The migration now starts at the feature boundary:

- Base installs `LanguageServiceRegistry` as an application service.
- CSharpBinding and VBBinding own `.cs` and `.vb` registrations respectively.
- FSharpBinding and XamlBinding own their LSP-backed extension registrations; the registry resolver
  selects the workspace-root-specific LSP service lazily.
- Completion for a language that is only an `ILanguageService` (external LSP servers, `.po`, `.ui`) is
  one base class, `LanguageServiceCodeCompletionBinding`: a language states which typed characters may open
  the window (`IsTriggerCharacter`) and the service decides what the caret means. The request is asynchronous,
  cancels the editor's previous one and opens the window only if document, file and caret are unchanged
  (`LspCodeCompletionBinding` is the subclass a `FileType` with `UsesLanguageServer` gets, with the triggers it declares).
- A service that keeps per-document state implements the optional `ILanguageServiceDocumentLifecycle`
  (`CloseDocumentAsync(fileName)`). `LanguageServiceRegistry` subscribes once to the workbench's
  `DocumentClosedMessageEventArgs` and relays it to the service registered for that file
  (`NotifyDocumentClosed`; failures are logged, never thrown). The LSP service answers with
  `textDocument/didClose` and drops its cached diagnostics; the `.po` and `.ui` services drop the text.
  Roslyn-backed services do not implement it (their workspace has its own project lifecycle).
- One backend-agnostic semantic colorizer resolves `ILanguageService` through the registry for both
  Roslyn and LSP; the UI maps token vocabulary to theme colors without selecting a backend.
- Roslyn and LSP completion bindings resolve `ILanguageService` through the registry.
- Ctrl+Click navigation, Quick Info tooltips, and the class/member navigation bar consume
  `NavigationTarget`, `QuickInfo`, and `DocumentOutlineNode` DTOs through the registry.
- The existing Reformat command now means Format Selection when text is selected and Format
  Document otherwise; it applies backend-neutral `TextEdit` DTOs returned by `FormatAsync`.
- **Language server features** beyond `ILanguageService` are in `ILanguageServerFeatures`, which `LspLanguageService` implements
  (`LspLanguageService.Features.cs`); the UI asks `service is ILanguageServerFeatures`, so the Roslyn services are not affected. Each
  one is used only when the server announces it: trigger characters, lazy completion documentation and additional edits, parameter
  help, formatting while typing, folding ranges, occurrences of the symbol at the caret, document links, inlay hints
  (`LanguageServerDecorations`), workspace symbols in Go To, implementation, type definition, callers and callees, type hierarchy,
  server messages and progress (`LspUserInterface`), and `didSave`.
  Not done: linked editing, the server's code lenses, and `workspace/didChangeWatchedFiles`. Settings are declared per server
  (`LanguageServerRegistration.Settings`, a JSON object of sections): the client sends them in `workspace/didChangeConfiguration`
  right after `initialized` and answers `workspace/configuration` from them (a dotted section is a nested object; a missing one, or
  any section of a server without settings, is null). PowerShell Editor Services needs this: it reads settings only when they are
  pushed, and without them runs with every formatting option off. A server that reads its paths from environment variables gets them
  from `LanguageServerRegistration.Environment`, set after `EnvironmentVariablesToRemove` are removed. Registrations with different
  variables get separate server processes. A server behind `PipeName` and the XAML server take none. Snippets are declared per language (`SupportsCompletionSnippets`). A workspace edit that also creates, renames or deletes files is refused as a whole.
  Formatting sends the editor's own indentation options.
- Base/derived type and override navigation uses `SymbolHierarchyResult`/
  `SymbolNavigationNode`; hierarchy popup UI no longer stores backend symbols. Roslyn implements
  the queries, while an LSP backend may return no result when its server lacks type-hierarchy
  capability.
- F1 help-keyword lookup, snippet containing-type expansion, target-framework project refresh, and
  the menu/keyboard Go to Definition command now use focused `ILanguageService` operations.
- Find References now uses `FindReferencesAsync` and backend-neutral symbol/range DTOs. Roslyn uses
  `SymbolFinder`; LSP uses the standard `textDocument/references` request. The Search Results UI
  contains no backend types.
- `IParserService` is now registered as `LanguageServiceParserAdapter`; parse requests synchronize
  live text into the registry-selected service while maintaining the minimal unresolved-file/event
  compatibility required by old callers. The old threaded `ParserService` is no longer instantiated.
- Remaining feature-specific Roslyn/LSP integrations are transitional callers and must be migrated
  feature by feature.

Remaining direct Roslyn calls are outside the ordinary AvalonEdit editing loop: Rename and other
refactoring commands whose DTO migrations are not complete, legacy symbol-shaped compatibility consumers, and DevFlow
diagnostic actions. They must not be migrated by exposing Roslyn symbols through `ILanguageService`.

This section describes current wiring. The steady state below remains the target, not a claim that
all callers have already migrated.

## iOS, Android, Mac and MAUI projects

The IDE's own evaluation runs without the workload resolver, so it never imports the platform
SDK's props: no `UIKit` or `Android.App` implicit usings, no `__IOS__`. The dotnet process that resolves the references has them and
reports `Using`, the symbols, `NoWarn` and the platform versions in the same run (`WorkloadEvaluation`), and the snapshot prefers them.
These projects are resolved one by one, not in the batch. The reference cache keeps the values and also depends on the installed packs.

- A build for an iOS device restores for `ios-arm64` only; resolving for the default, the simulator, then fails with NETSDK1047. The
  engine resolves again for the runtime identifier that `project.assets.json` has.
- Android's `Resource` class is a generated file (`GeneratedFileNames`); its resource assembly comes from the resolution.

## Analyzers in the Roslyn Backend: StyleCop.Analyzers

OpenDevelop has no StyleCop feature of its own, and does not pursue one. The old `src/AddIns/Analysis/SourceAnalysis` add-in
wrapped StyleCop 4.x (`StyleCop.dll`, a .NET Framework 4.5 project that is in no solution and was never deployed); that tool is
unmaintained. [StyleCop.Analyzers](https://github.com/DotNetAnalyzers/StyleCopAnalyzers) (Roslyn analyzers, MIT) is its maintained
successor (stable 1.3.180 on 2026-11-10, betas into late November 2026, maintainer commits the same week), and what the IDE has to
support is a project that references that package, through the Roslyn backend it already has.

The path, end to end: the background restore of a trusted workspace (`TrustCapability.ExecuteBuild`) -> `ResolvedAnalyzerPaths` and
`LanguageServiceProjectSnapshot.AnalyzerAssemblyFileNames` (dropped when `LoadAnalyzers` is not allowed or `OD_RESOLVE_ANALYZERS=0`)
-> `CSharpVBLanguageService.CreateAnalyzerReferences` -> the diagnostics of an open file (`od.diagnostics`). `AdditionalFiles` items
such as `stylecop.json` are passed to the analyzers too.

Verified in real isolated IDEs (`StyleCopAnalyzersIntegrationTests`: a throwaway `net10.0` library referencing StyleCop.Analyzers
1.3.180, restored from nuget.org by the IDE):

- **Works with nothing OpenDevelop-specific.** `od.diagnostics` lists SA1200, SA1300, SA1502, SA1600, SA1633 and SA1649 at their default
  severity (Warning); `stylecop.json` with `usingDirectivesPlacement: outsideNamespace` removes SA1200 and leaves the rest.
- **Trust ON with the folder trusted** enables restore, semantic analysis and analyzers. Tests seed `workspace-trust.json` in the isolated IDE's config directory.
- **Trust ON with nothing trusted (restricted)** has no language service at all: `TrustCapability.SemanticAnalysis` is denied, so
  `od.diagnostics` answers "no language service for file" and no diagnostic of any kind appears, the compiler's included (the same
  restored project reports the StyleCop diagnostics and CS0169 when trusted). `LoadAnalyzers` is a second gate behind it that opens and
  closes with the same trust state, so StyleCop is never withheld on its own. Changing the state in a running IDE (choosing Trust in the
  prompt) is not covered: no DevFlow action does it.

The Roslyn workspace receives the source files' `.editorconfig` chains and evaluated analyzer config files, along with
`NoWarn`, `WarningsAsErrors`, `WarningsNotAsErrors` and `TreatWarningsAsErrors`. The integration tests verify suppression,
error and suggestion severities without a build. Project right-click **Restore Project** runs the same coordinator as the
automatic restore; output is in the **Restore** channel. Diagnostics appear as editor markers and `IErrorTag` entries, and
the existing language-service light bulb offers available code actions, including the quick fixes the analyzer packages ship (see "Planned: Roslynator Refactorings and Fixes", phase 4).

### SDK and threading analyzers

Tools > Options > Projects and Solutions > Live analysis offers **Enable .NET SDK code-quality analyzers**. It is off by default;
reopen the solution after changing it. It only controls SDK code-quality analyzers, not project analyzers or source generators.
The selected project's resolved analyzers and configuration still determine which rules run. The IDE records the full resolved
analyzer list and filters when constructing the workspace snapshot; old filtered reference caches and TFM snapshots from a different
setting are invalidated.

`SdkAnalyzerIntegrationTests` uses isolated IDEs with workspace trust on and the project folder trusted. On macOS ARM64,
CA2200 appeared once with the option on and was absent with it off, while CS0169 proved both projects were analyzed. One run's
five sequential warm `od.diagnostics` requests took 4.82 s off and 1.77 s on; this small end-to-end measurement includes DevFlow,
host scheduling and startup variation. The off case always ran first and warmed the shared project cache for the on case, so it is
not a controlled comparison or a claim that enabling analyzers improves performance. A separate project
referencing `Microsoft.VisualStudio.Threading.Analyzers` 18.7.131 restored on open, reported VSTHRD200, and applied the
`Rename to WorkAsync` fix through the editor light bulb.

## Planned: Roslynator Refactorings and Fixes in the Roslyn Backend

**Status: phases 1 (the refactoring pipeline), 2 (the built-in Roslynator providers), 3 (the `.editorconfig` switches; no Options toggle) and 4 (fixers from project analyzer assemblies) are implemented. The package and load questions are answered by an experiment (2026-11-29, below).**

The goal is to offer [Roslynator](https://github.com/dotnet/roslynator) (Apache 2.0) refactorings and compiler-diagnostic fixes in the
editor **without requiring a NuGet package**. Roslynator ships analyzers (`Roslynator.Analyzers`, a package a project references, which
already works the way StyleCop.Analyzers does above), IDE-side refactorings and fixes, and a CLI. A `PackageReference` brings only the
diagnostics, so the IDE-side part is what is missing. The CLI (batch analyze and format) is out of scope.

Gaps in `CSharpVBLanguageService.CodeActions.cs`, read from source:

| Gap | Effect |
| --- | --- |
| No `CodeRefactoringProvider` path; only diagnostic-driven `CodeFixProvider`s are computed. | None of Roslynator's refactorings (they do not depend on a diagnostic) can appear; Roslyn's own Extract Method and Introduce Variable are missing for the same reason. |
| `GetCodeFixProviders` composes MEF over `MefHostServices.DefaultAssemblies` only (its comment says so). | Fixers inside a project's analyzer DLLs (Roslynator.Analyzers, StyleCop.Analyzers) are not discovered: diagnostics without quick fixes. |
| `CodeActionInfo` carries an id and a title. | Enough for a flat list; a grouped menu for ~190 refactorings needs a category field later. |

### Experiment: can the Roslynator providers load into this Roslyn?

A throwaway `net11.0` console (not in the repository) with `Microsoft.CodeAnalysis.CSharp.Workspaces` and `.Features` 5.6.0, loading the
**Roslynator 5.0.1** packages from nuget.org (Apache-2.0 in each nuspec) by `Assembly.LoadFrom`:

- **Shape of the packages.** `Roslynator.Refactorings`, `Roslynator.CodeFixes` and `Roslynator.Analyzers` are analyzer-only packages: no `lib/`,
  only `analyzers/dotnet/roslyn3.8|4.7|5.0/cs/`. Each carries its own privately renamed copies of `Roslynator.Core/Common/CSharp/Workspaces`
  (`Roslynator_Refactorings_Roslynator.Core.dll` and so on), so the three do not clash with one another or with the IDE. Only the library
  packages (`Roslynator.CSharp.Workspaces`, `Roslynator.Core`, ...) have `lib/netstandard2.0`, and they want Roslyn 5.0.0.
  A `PackageReference` from `LanguageServices.Roslyn.csproj` therefore cannot reference the providers as compile-time assemblies, and the
  earlier idea of "reference the three packages" is wrong; the `roslyn5.0` files have to be copied from the package (restore with
  `GeneratePathProperty`, then ship the folder) or fetched some other way. This is an open packaging decision.
- **Loading works with no separate `AssemblyLoadContext`.** The `roslyn5.0` assemblies reference `Microsoft.CodeAnalysis` 5.0.0.0; they bind to
  the 5.6.0 in the process.
- **Refactorings.** One provider type, `RoslynatorCodeRefactoringProvider` (`[ExportCodeRefactoringProvider]`), carries every refactoring.
  Swept over 71 spans of a small sample it offered 18 distinct refactorings (Invert if, Remove braces, Check 'x' for null, Swap operands,
  Wrap call chain, ...), and applying one produced the expected text. So per-refactoring switches are Roslynator's own `.editorconfig` keys, not
  separate MEF parts.
- **Code fixes.** 60 `CodeFixProvider`s fixing 173 diagnostic ids, all of them compiler `CS*` ids (the `RCS*` analyzer ids belong to
  `Roslynator.Analyzers`' own fixers). Fixes registered and applied correctly for CS0163 (Add 'break' statement), CS0500 (Remove body) and
  CS0621 (modifier choice).
- **Nested actions.** Some registered actions are containers (`CodeAction.NestedActions`, for example the CS0621 modifier choice). Calling
  `GetOperationsAsync` on a container throws `NotSupportedException`. The current pipeline lists and applies a flat list, so phase 1 must
  flatten nested actions (a path-aware action id, or one entry per leaf) before any of this is reachable from the light bulb.

Not covered by the experiment: loading the analyzer side (`Roslynator.Analyzers`) at 5.6.0, the cost of a refactoring sweep per caret move,
Roslynator's `.editorconfig` switches inside the IDE, and anything on Windows or Linux.

Phases, one small reviewed commit each (1 and 4 are useful without Roslynator):

1. **Refactoring pipeline (done).** Add `CodeRefactoringProvider` discovery and invocation (`CodeRefactoringContext`) beside the fix path, with
   per-provider try/catch. Prefix the action-id key by origin (`fix:` / `refactor:`) so an `EquivalenceKey` cannot collide, and keep
   `ApplyCodeActionAsync` in step. Flatten `NestedActions` (see the experiment). Acceptance: a Roslyn built-in refactoring is listed and applies,
   including one that edits several documents and one with nested actions.
   Implemented in `CSharpVBLanguageService.CodeActions.cs`: `CodeRefactoringProvider`s are discovered by the same MEF composition as the fixers and
   run after them; action ids are `v1|<version>|<span>|fix:<key>` or `...|refactor:<key>` (a repeated key gets the ordinal appended); a container
   action is listed as one entry per leaf titled `Parent > Child`; an action whose title ends with an ellipsis (it opens a dialog, and applying it throws for want
   of an options service) is not offered; an action that adds or removes a document applies to nothing (the whole action reports no edits) instead of
   half-applying, which the light bulb already reports as "cannot be applied yet". Covered by `RoslynCodeActionTests` in `OpenDevelop.Base.Tests`
   (an Invert if refactoring, the add-using fix, nested leaves, unique ids and every listed action applying, no dialog action, the new-file action, a stale id).
   Not covered: refactorings that edit several documents, and the light bulb UI itself (the unit tests call the service, which is what the light bulb calls).
2. **Built-in Roslynator providers (done).** `LanguageServices.Roslyn.csproj` references `Roslynator.Refactorings` and `Roslynator.CodeFixes` 5.0.1
   (pinned in `Directory.Packages.props`, from nuget.org like the other packages) with `ExcludeAssets="all"`, `PrivateAssets="all"` and
   `GeneratePathProperty`, so nothing is compiled against or run as an analyzer, and copies the `roslyn5.0` assemblies of each package into
   `Roslynator/Refactorings/` and `Roslynator/CodeFixes/` as `Content` (output and publish). The content flows through the project references to
   the shell and to `RoslynHost/` (checked in a Debug shell build: both directories hold the seven assemblies of each package).
   `RoslynatorProviders` loads `Roslynator.CSharp.Refactorings.dll` and `Roslynator.CSharp.CodeFixes.dll` from `AppContext.BaseDirectory` with
   `Assembly.LoadFrom` and instantiates the exported providers (C# only); a missing folder or a failed load means no Roslynator actions, never a
   failing language service. The providers are added to the discovery in `CSharpVBLanguageService.CodeActions.cs`. Roslynator overlaps Roslyn
   ("Invert if" is offered by both): a Roslynator action whose title a non-Roslynator provider already registered is dropped. Licence:
   Apache-2.0; the packages are in `LanguageServices.Roslyn`'s `project.assets.json`, so the generated SPDX inventory and notice copy pick them up
   like any other NuGet package. Covered by `RoslynCodeActionTests` (a Roslynator-only refactoring, "Comment out class", and a compiler-diagnostic
   fix, "Remove body" for CS0500, both listed and applied; no duplicate "Invert if"). `RoslynatorRefactoringsIntegrationTests` runs it in an isolated IDE through the real light bulb (`od.editor.bulb-actions`: listed, then executed by title).    The packaged-app checks (`build/verify-packaged-common.sh` for macOS and Linux, `build/windows/verify-packaged-app.ps1`, same journey in both) ask the
   payload's own light bulb for "Comment out class" at the class body's brace of the Solution Explorer fixture right after the Roslyn child host check, because a
   payload without `RoslynHost/Roslynator/` is otherwise silent (the actions are just absent); a packaged IDE runs Roslyn in that child host, so that
   folder is the one that matters. Both scripts' snippets were run against a live Debug IDE (the bash function and the PowerShell lines with the script's own
   `Invoke-DevFlow` / `Wait-DevFlow`); they have not run against a built distribution, nor against a payload that lacks the folder. Not verified: the published
   payload (`dist.*`) of any platform contains the folders (`CopyToPublishDirectory` is set; that is what those checks will show).
   Cost (measured 2026-11-29, a Debug build on macOS ARM64, `GetCodeActionsAsync` called directly on a 2,292-line C# file, not through the UI, no project
   analyzers): the first call after the document is opened took 1.75 s (MEF composition, the Roslynator load, the first compilation); 40 later caret
   positions took a median of 15 ms, 70 ms at the 90th percentile and 630 ms at worst (one outlier, not explained), about four actions each; a 200-line selection
   took 88 ms. That is acceptable for an on-demand light bulb, so there is no per-provider timeout yet; a project with many analyzers, a release build and the
   real editor's request pattern were not measured.
3. **Switches (the `.editorconfig` keys done; an Options toggle not done).** Roslynator reads its own switches from the analyzer config of the document, and
   the workspace's analyzer config documents (above) carry the project's `.editorconfig` chain, so they work in the IDE without any code of ours:
   `roslynator_refactorings.enabled = false` turns every refactoring off, `roslynator_refactoring.<name>.enabled = false` one (the name is the
   refactoring's, not its menu title: "Comment out class" is `comment_out_member_declaration`; the names are in `Roslynator.CSharp.Refactorings.dll`),
   `roslynator_compiler_diagnostic_fixes.enabled = false` every compiler-diagnostic fix, and `roslynator_compiler_diagnostic_fix.<CS id>.enabled = false` one.
   The chain climbs to the filesystem root, so a user-level `.editorconfig` in a parent folder applies to every project below it (by construction; not
   tested). Verified in isolated IDEs (`RoslynatorRefactoringsIntegrationTests`): the whole-refactorings key (with "Copy class" re-enabled by its own key, since a
   refactoring's key set to `true` overrides the whole-refactorings `false`, which keeps the fact from passing vacuously) leaves "Copy class" and removes "Comment out class",
   "Remove class" and "Remove all members"; the per-refactoring key removes "Comment out class" and keeps its neighbours. Verified with a throwaway Roslyn harness (not in the IDE): the two compiler-fix
   keys (the global one and `CS0500`; `CS0163` leaves the CS0500 fix alone). The first light-bulb answers after a project opens can precede its `.editorconfig`
   reaching the workspace (the facts wait for the bulb to settle, which took up to about a minute), so a switched-off refactoring may show briefly. Not
   done: a Tools > Options toggle. The code actions are computed in the Roslyn child host, so it needs a setting carried to that process (for example a
   field of the project snapshot that adds a synthetic global analyzer config setting the two `.enabled` keys), plus an Options panel; the `.editorconfig`
   keys already cover turning them off for a project, a folder or a user.
4. **Fixers from project analyzer assemblies (done).** `GetProjectAnalyzerProviders` (`CSharpVBLanguageService.CodeActions.cs`) reads the
   `[ExportCodeFixProvider]` / `[ExportCodeRefactoringProvider]` types of every `AnalyzerFileReference` of the document's project
   (`AnalyzerFileReference.GetAssembly()`, so the assembly is the one the diagnostics already loaded), through `CodeActionProviderLoader`
   (parameterless constructors; a type that fails to load or construct is skipped and logged), cached per assembly path and file write time (an assembly that cannot be read is remembered as empty for that write time, so it is logged once). StyleCop.Analyzers
   keeps its fixers in `StyleCop.Analyzers.CodeFixes.dll` beside the analyzers, Roslynator.Analyzers likewise, so the project's own analyzer
   packages now bring their quick fixes. The project only has analyzer references when analyzers may load (workspace trust), so nothing more is
   loaded than the diagnostics already loaded. Everything that does not come from Roslyn itself counts as "external" and is de-duplicated:
   dropped when Roslyn's own providers already registered the title for the same span, and when an earlier external action has the same span, title and
   `EquivalenceKey` (the bundled Roslynator fixers and a project's Roslynator.Analyzers carry the same fixes); the span is what keeps two diagnostics
   of one rule at different places from collapsing into one entry. Verified in an isolated IDE
   (`StyleCopFixes_ShippedBesideTheAnalyzers_AreOfferedAndApplied`, StyleCop.Analyzers 1.3.180 from nuget.org): "Expand element" (SA1502, one per
   single-line method: two in the fixture), "Reorder using statements" (SA1200) and "Add file header" (SA1633) are offered over the whole file, and both "Expand element" entries apply. Not verified: a
   project referencing Roslynator.Analyzers (the same path, not run); analyzers built for another Roslyn than the one in the process (their types that cannot
   load are skipped, the rest are kept, but no such analyzer was tried); fixes that create files (still reported as "cannot be applied yet", see phase 1).

A project that references Roslynator itself. The bundled assemblies and the project's own copies share one process, and an assembly cannot be loaded in two
versions (checked with `Assembly.LoadFrom` in a throwaway harness): `Roslynator.Analyzers` (what most projects reference) never clashes, because each
Roslynator package carries privately renamed copies of the libraries under its own prefix and its own assemblies are not bundled; the same package in the **same**
version (`Roslynator.Refactorings` or `Roslynator.CodeFixes` 5.0.1) is not a clash either, the runtime hands back the copy already loaded; the same package in **another**
version (for example `Roslynator.CodeFixes` 4.16.1) cannot be loaded and throws `FileLoadException`. Whichever copy loads first wins, so the language service
loads the bundled assemblies before it creates the analyzer references of any project that has some (`RoslynatorProviders.EnsureLoaded`), which makes the bundled copy
always the one in use. The project's copy is then reported instead of failing silently: `CSharpVBLanguageService.AnalyzerLoadFailures.cs` records every analyzer
assembly that cannot be loaded (Roslyn's `AnalyzerLoadFailed` event for assemblies that hold analyzers, and the language service's own read of a project's
assemblies for the fixer-only ones, which Roslyn never loads) and `GetDiagnosticsAsync` adds one warning, `OD0002`, at the start of every document of that project, one per
package folder (a clash fails all of a package's assemblies, which would otherwise be a warning per DLL). When the cause is a clash it says what to do: for a Roslynator package, "remove this
project's reference to that Roslynator package to use the bundled one"; for any other package, remove one of the references. Assemblies without analyzers are not reported (Roslyn's
"no analyzers" is normal for fixer assemblies). Verified: unit facts (`AnalyzerLoadFailureTests`: a conflicting assembly built at test time is reported; a fixer-only assembly is not) and an
isolated IDE with a project referencing `Roslynator.CodeFixes` 4.16.1 (`ProjectReferencingAnotherVersionOfABundledPackage_IsToldToRemoveTheReference`: one `OD0002` naming Roslynator, and the
bundled refactorings still offered). Not verified: `Roslynator.Refactorings` in another version (the same mechanism), other analyzer packages whose private dependencies clash
with each other (the message is generic), how the warning looks in the editor and the Error List, and that it can be suppressed (it is a warning of the language service, not of the compiler, so
`.editorconfig` severities do not apply to it).

Risks: the Roslyn version folder (Roslynator builds `roslyn5.0` against 5.0.0; it loaded at 5.6.0 but a later Roslyn major needs a re-check);
packaging of analyzer-only packages; nested actions; refactorings computed on every caret move (kept on demand; measured, see phase 2; a per-provider
timeout is the answer if it ever shows); actions needing a dialog (exclude interactive preview operations at first); licence (add to `licensing-audit.md`).

Verification: isolated-IDE facts in `tests/OpenDevelop.IntegrationTests`, one method at a time, through editor light bulb /
`GetCodeActionsAsync` -> action id -> `ApplyCodeActionAsync`, not the RPC alone: a built-in refactoring (phase 1); a Roslynator refactoring such
as Invert if, removed by the Options switch (phase 2/3); a project referencing `Roslynator.Analyzers` showing a diagnostic with its fix (phase 4).
Open questions: whether phase 4 should follow next, since it also repairs StyleCop and
would load the same fixers from a project that references the analyzer packages.

## Current Target

The desired steady state is:

- `ILanguageService` is the primary language feature API.
- `LanguageServiceRegistry` selects Roslyn, LSP, or NoOp by file type.
- `IParserService` is a compatibility adapter over `ILanguageService`.
- UI hosts remain thin and host-specific.

This keeps IDE semantics in one layer while keeping backend implementation choices replaceable.

## Running the Roslyn Backend Out of Process

`roslyn-host-process.md` is a proposal for moving the Roslyn backend into its own process, shaped as
a Roslyn-specific extension of LSP and reusing the designers' existing host infrastructure
(`src/Main/Designer/`). It is worth reading alongside this document for two reasons even if the host
is never built:

- It depends on the layering rule above already holding, and it inventories the places where it does
  not yet (a live Roslyn `Document` handed out by `TryGetProjectDocument`, `RoslynWorkspaceHelper`'s
  `ISymbol`/`Solution` API, opaque code-action ids backed by live `CodeAction` objects).
- Its first phase is a list of defects that exist in-process today - notably the language-service
  calls that block the UI thread, and the absence of any "the workspace is not ready yet" state,
  which lets a legitimately empty result be cached as a real answer.
