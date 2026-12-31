# Designers as OpenDevelop.Extensibility contributions

Status: implemented for GTK, MewUI, Workflow, MAUI, WinUI/Uno and WPF; one or two key journeys of each were run on macOS
(2026-12-09, see "What was run" under "Implementation status").
Not part of the public 1.0 API (decided 2026-12-10): only OpenDevelop's own designers use it, see "Decisions" at the end.
Related: [extensibility-v2-design.md](extensibility-v2-design.md) (the add-in API),
[designer-common.md](designer-common.md) (DDP, the designer out-of-process protocol),
[designer-canvas-addin.md](designer-canvas-addin.md) (the shared canvas).

## Goal

Fit the out-of-process visual designers into the VisualStudio.Extensibility-shaped add-in model, and use the move to
shrink what each designer add-in has to write on the IDE side. The idea in one line: **DDP is to a designer what LSP is
to a language.** The extension model already turns a language into a declaration (`FileType.UsesLanguageServer`) plus a
server registration (`Languages().RegisterLanguageServerAsync`), and the IDE supplies the editor features. A designer
should become a declaration plus a design host, and the IDE should supply the design view.

## Where we are (2026-12-08)

Two out-of-process systems exist side by side.

| | DDP (designers) | Extensibility add-in host |
|---|---|---|
| Child process | one per runtime-compatible pool key (`SharedDesignerHostPool`), started with the **project's** runtimeconfig/deps | one per extension assembly, started with the **IDE's** runtime |
| Transport | StreamJsonRpc over loopback TCP, random token checked in `initialize` | StreamJsonRpc over a current-user named pipe |
| Versioning | `HostHandshake.ProtocolVersion` (hand-rolled) | `ExtensibilityContract.Version` in the manifest dependency |
| Restart | `SharedDesignerHostRecovery` (reopen every document from the parent snapshot) | `ExtensionToolWindowPad.MaxRestarts`/`StableAfter`, `MaxListenerRestarts` |
| UI | frames on the shared `DesignSurface`; pads fed by the backend | Remote UI (XAML + `DataContextMirror`) |

The designer add-ins that already moved to `OpenDevelop.Extensibility` moved only their shell:

- GTK 4 (`GtkDesignerExtension`) and WinUI/Uno (`WinUIXamlDesignerExtension`) are `RequiresInProcessHosting = true`
  extensions whose design tab is `HostContribution.DisplayBinding(typeof(...DisplayBinding), pattern, secondary: true)`,
  i.e. the legacy `ISecondaryDisplayBinding` and a legacy view content that calls `SD.*`.
- MewUI, Workflow (CoreWF) and MAUI still ship hand-written `.addin` manifests with `DisplayBinding` and `Autostart`
  codons; Workflow and MAUI register their XAML dialect from an autostart class (`XamlDialectRegistry`).
- The IDE-side code each designer carries: GTK about 6,700 lines (its view content alone about 1,100), the WinUI/Uno
  add-in project about 8,100, MewUI about 1,400, Workflow about 2,800, MAUI about 3,300.

Most of that IDE-side code is the same shape in every designer: open a host client from the pool, keep a
`DesignerSessionState`, route selection through `DesignerSelectionController`, commands through
`DesignerCommandController`, feed the Toolbox/Outline/Properties pads, recover after a crash, flush on save, and expose
`od.<designer>.*` DevFlow actions. [designer-common.md](designer-common.md) records why this was not pulled into a base
class ("No GTK/MewUI view base class"): a base would have to derive from the IDE's view content and use the canvas, and
no shared assembly may reference both. That reason disappears if the view lives in the IDE itself.

## What does not change

- **Design hosts stay separate processes that talk to the IDE directly.** A design host must run the project's own
  runtime graph (runtime isolation, [designer-common.md](designer-common.md)); the add-in host runs the IDE's. Routing
  frames and hit tests IDE → add-in host → design host would double every round trip for no gain.
- **DDP stays our own protocol.** Visual Studio has no public designer extensibility in VisualStudio.Extensibility (its
  custom editors are in-process only, and its XAML designer is a built-in component with its own surface process). There
  is nothing to be compatible with, and a `.designtools.dll`-style SDK stays a non-goal.
- **The parent owns the file.** Dirty state, save and undo of the source stay in the IDE; the host never writes files.
- **Pool keys, document leases, generations and stale-version rules** stay as DDP defines them.

## The proposal

### 1. A `Designer` contribution

A `[Contribution]` static property of type `Designer` (namespace `OpenDevelop.Extensibility.Designers`), read at build
time from an uninitialized instance like every other contribution, so deciding which files a designer opens runs none
of its code:

```csharp
[Contribution]
public static Designer Gtk4 { get; } = new("ICSharpCode.GtkDesigner.Gtk4", "Design", ".ui") {
	Claim = DesignerClaim.XmlRoot("interface")
		.WithChild("requires", ("lib", "gtk"), ("version", "4*")),
	Host = DesignerHost.Bundled("Host/GtkDesigner.Host.dll").WithPoolKey("gtk4"),
	CodeBehind = typeof(GtkCodeBehindProvider),
	HostLauncher = typeof(GtkHostLauncher),
};
```

- Extensions (and an optional `FileNamePattern`), as `DocumentEditorConfiguration` takes them.
- `Claim`: a declarative predicate over the document: the XML root's local name, optionally its namespace, root
  attributes (`WithAttribute`) and root children with attribute patterns (`*` matches any run, `?` one character, so
  `?*` means "not empty"). It replaces `CanAttachTo` code and, for XML dialects, the runtime
  `XamlDialectRegistry.Register` call. The generator writes `DesignerClaim.Serialize()` into the codon; the IDE parses
  it back and evaluates `DesignerClaim.Matches(text)` on the editor's text. A claim that cannot be written this way
  needs `ClaimTest`, or for a declarative designer a host probe (`document/probe`, not implemented): the IDE must not start a process to decide which tab a
  file gets.
- `ClaimTest`: instead of `Claim`, an in-process add-in's own `DesignerClaimTest` type, for a claim that needs the
  document's language or project (the WinForms designer parses the class and its base type). `Matches(fileName, text)` runs
  on the main thread when the file opens, and again once the solution's projects are loaded.
- `Host`: how to start the design host.
  - `DesignerHost.Bundled(path)`: a host the add-in ships, run on the IDE's runtime (GTK, MewUI). A build for one
    platform under `<host folder>/<rid>/` beside the declared path wins over it on that platform. The folder has the name of
    the portable runtime identifier (`linux-arm64`, `linux-musl-x64`, `osx-arm64`, `win-x64`). A folder with the exact identifier
    of the machine goes first: the .NET of Ubuntu's own packages says `ubuntu.26.04-arm64`.
  - `DesignerHost.ProjectRuntime(path)`: a host started with `dotnet exec --runtimeconfig/--depsfile` of the build
    output of the project that contains the document (WPF, WinForms, Uno, MAUI, Workflow).
  - `DesignerHost.Executable(path)`: a native program that speaks DDP itself, for a framework that is not .NET (the Lazarus
    designer's host is a Pascal program). It gets `--port <port> --token <token>`, connects to that port on the loopback
    interface and answers JSON-RPC messages with `Content-Length` headers. It must answer `initialize` with its own process id,
    `DesignerProtocol.Version` and the session id it was sent. The path has no `.exe`; the per-platform folder works as for a
    bundled host. A native host that has to be built on the user's machine comes from the launcher's `PrepareAsync`, which
    returns the absolute path of the program to start, with `.exe` on Windows. It runs before each start, also the one after a
    crash, so it returns at once when the program is up to date. A host that depends on the document's project (Lazarus
    compiles the component packages of the project into it) overrides `GetVariantAsync(documentPath)` too: it returns a text
    that says what this document needs, `PrepareAsync(hostPath, variant)` gets it, and only documents with the same text
    share a process. macOS on Apple silicon starts only signed programs: sign the
    one for it, at least ad hoc. This kind of host is new in API 1.3 (OpenDevelop 6.0.1). The generated manifest asks for that
    version, so 6.0.0 refuses the add-in.
  - `PoolKey`: documents with the same key share one process (default: the designer's id); a project-runtime host is
    further partitioned by the project's runtime graph, and any host by its launcher's variant.
- The generator writes a secondary `DisplayBinding` codon whose class is the canvas add-in's
  `ContributedDesignerDisplayBinding`, with the declaration in `designerHost`, `designerRuntime`, `designerPoolKey` and
  `designerClaim` attributes, and gives the extension a preloaded dependency on `ICSharpCode.DesignerCanvas` and an
  import of its assembly. The IDE configures each binding instance from its codon
  (`ICodonConfiguredDisplayBinding`), so the extension contributes no binding class.

### 2. One generic design view in the IDE

`ContributedDesignerViewContent` (in the `DesignerCanvas` add-in) owns everything the designers now repeat:

- lease and recovery through `SharedDesignerHostBroker`/`SharedDesignerHostRecovery`, snapshots on load, accepted edit,
  designer mutation and flush;
- the `DesignSurface`, selection (`DesignerSelectionController`), standard commands (`DesignerCommandController`,
  `DesignerStandardCommands`), Toolbox/Outline/Properties pads;
- every feature on by **capability**, as the canvas already decides (`IDesignHostBounds`, `IDesignHostHitTesting`,
  `IDesignHostTheme`, ...);
- one DevFlow action set keyed by document (`od.designer.*`, with the designer id in the result), replacing the
  per-designer `od.gtk-designer.*`, `od.mewui-designer.*`, ... sets.

### 3. Framework-specific UI without IDE-side code

What a designer now does in its own view content has to come from the host instead:

| Today (IDE side, per designer) | Proposed |
|---|---|
| Property adapters (`GtkPropertyAdapter`, `WinUIXamlElementPropertyAdapter`) | the host's property descriptors name an **editor kind** from a fixed host catalogue (text, number, bool, enum, flags, color, brush, thickness, grid track, collection items, image path, event handler) |
| Extra verbs (GTK list-model and factory commands, WPF align/distribute, WinUI visual states) | host-supplied element verbs (`design/verbs` → `DesignerVerbMenuPlanner`), executed with `design/command` |
| Custom dialogs (`RichTextRunEditorDialog`, `WinUIGridTrackEditor`, GTK item editors) | **Remote UI served by the design host**: the host returns XAML plus a data context, mirrored with the same `DataContextMirror` the add-in host uses, and the IDE renders it with its own XAML reader |
| Toolbox items | host catalogue (already child-side for every designer) |

Remote UI is the meeting point of the two systems: the mirror and its wire shapes move to a shared assembly so a design
host can serve a dialog exactly as an extension does.

### 4. What stays in an extension, and where it runs

Some designer features act on the IDE's other documents, not on the design surface:

- code-behind (generate or navigate to an event handler, `GtkCodeBehind`, `WinUIXamlCodeBehind`);
- language services for the markup (GTK's GIR completion, the WinUI/Uno XAML language servers);
- project file nesting, translation sources.

These use the ordinary extension API: `FileType.UsesLanguageServer` for language servers, startup commands for the
rest, and two optional in-process parts a `Designer` names by type:

- `CodeBehind`, a `DesignerCodeBehindProvider` the generic view calls when an event is bound (`TryBindEventAsync`, for
  handlers that live outside the document, such as GTK composite templates), after every accepted change, undo, redo
  and save (`DocumentChangedAsync`), before a rename (`PrepareRenameAsync`: what the rename changes in the code, which the
  view applies, takes back and does again with that step of the host's history), and when it rebuilds the pads
  (`ReadBoundEvents`). Its context gives the file name, the
  document text, the host's own methods, a message line under the surface and "open this file at this line".
- `HostLauncher`, a `DesignerHostLauncher` that checks the machine before the host starts, sets up the child's
  environment (GTK's native library paths) and can build a native host first (`PrepareAsync`), one for each variant that
  `GetVariantAsync` names.

Both are plain classes today, so a designer that has one needs `RequiresInProcessHosting`. They need no live IDE
objects beyond what their context passes, so moving them behind `Editor()`/`Workspaces()` batches later would let a
designer extension run out of process.

A designer add-in then consists of: a manifest generated from its `Extension` class, the design host, and optionally an
out-of-process extension assembly and a language server.

### 5. One child-process foundation

Independent of the contribution, the two systems should share their process plumbing:

- **Transport:** a current-user named pipe (a Unix domain socket on macOS and Linux) for every local child. The pipe's
  access control replaces the DDP token. TCP stays as an option for hosts that run on a device (`MobileHost`, the iOS
  simulator and Android emulator hosts), still with the token.
- **Versioning:** DDP contracts described as `ServiceRpcDescriptor`s with a `ServiceMoniker` version, replacing the
  `ProtocolVersion` comparison; the additive-contract rule stays.
- **Supervision:** one restart policy type (restart limit, stable-after window, error state) used by tool windows, text
  view listeners and design host recovery. Pool keys and document leases stay in `Designer.Remote`.

## Migration

Each step ports one designer in a reviewed commit and keeps its integration suite green.

1. **API and generic view, proven by GTK 4.** GTK is a source-model designer with a bundled host and already uses
   `SourceModelHost`; its IDE-side features exercise most of section 3 (list models, factories, signals). Done when
   `GtkDesigner`'s IDE-side assembly holds only its code-behind provider, language service and startup command, and the
   GTK suites pass through `od.designer.*`.
2. **MewUI**, the other source-model designer.
3. **Workflow and MAUI**: their dialect registration becomes a `Claim` and a declared `XamlDialect`. Neither host is
   `ProjectRuntime` yet (see "Workflow and MAUI port"), and both keep their own views for now.
4. **WinUI/Uno**: the largest add-in; capability-gated features (visual states, themes, app resources) and two host
   families per dialect (Uno and Microsoft WinUI), which `Host` must express as alternatives chosen by the project.
5. **WPF** (core).
6. **WinForms stays an in-process extension.** Its host owns a live `DesignSurface`, its menus are designer verbs and
   `CommandID`s, and its source is CodeDom; the generic view gains little. Revisit only after step 5.

Stride Game Studio is not a DDP designer (it hosts the Stride editors) and is out of scope.

The shared child-process foundation (section 5: named pipes, monikers, one supervisor) can go first or in parallel;
it changes no designer's behavior.

## Implementation status (2026-12-08)

Compiled; nothing has been run in the IDE. The unit tests below cover the claims and the generator's codon; no
integration suite has been run through the new bindings.

- `OpenDevelop.Extensibility/Designers.cs`: `Designer` (with `CodeBehind`, `HostLauncher`, `XamlDialects`,
  `DialectHosts`, `View`),
  `DesignerHost` (`Bundled`, `ProjectRuntime`, `PoolKey`, `WithPoolKey`),
  `DesignerClaim` (`XmlRoot`, `AnyXmlRoot`, `InNamespace` with alternatives, `ExceptRoots`, `OrMalformed`,
  `WithAttribute`, `WithChild`, `Serialize`/`Parse`, `Matches`).
- `AddInManifestGenerator`: the `Designer` codon and the canvas dependency and import; a designer with a
  `XamlDialects` names `ContributedXamlDesignerDisplayBinding` instead (`designerXamlDialects="A,B"`,
  `designerDialectHosts="B=runtime|path|pool;..."`), and a `View` needs an in-process extension.
- `DisplayBindingDescriptor`: `ICodonConfiguredDisplayBinding`, called once after a codon's binding is created.
- `DesignerCanvas`: `ContributedDesignerDisplayBinding` (+ `ContributedDesignerDescriptor`, which resolves the launch),
  `ContributedDesignerHostClient` (one shared broker and recovery per pool key and runtime graph, shared document verbs
  only), `ContributedDesignerPropertyAdapter` (properties and events from the host's tree nodes) and
  `ContributedDesignerViewContent` (canvas, Outline/Properties/Toolbox, undo/redo/delete, copy/paste, move, rename,
  absolute-layout drag or sibling reorder, flush on save, recovery). The toolbox is the host's handshake catalogue.
- Host verbs: after each selection or document change the view asks `design/list-verbs` for the single selected
  element and appends the visible verbs to the canvas context menu (`verb:<index>`, enabled per `Enabled`);
  `design/invoke-verb` runs one as a tracked mutation. The call is optional: a host that answers "method not found" is
  not asked again until it is restarted.
- Suggestions: a `String` row with `SuggestedValues` is a text box with a drop-down (`ContributedSuggestionEditor`); other
  text may still be typed. A row whose `EditorKind` is `Suggestions` carries no values: the view asks
  `design/list-suggestions` (`elementId`, `propertyName`, answering a list of strings) each time the drop-down opens. Use
  it for long lists and for ones that change without a document edit. Typed text narrows the list.
- Theme switching: when the session reports `SupportsThemeSwitch` with a non-empty `DesignThemes`, the canvas shows its
  theme combo with exactly those names; a choice calls `design/set-theme` and is not a document edit (the file is not
  marked dirty).
- `ContributedDesignerDevFlowActions`: `od.designer.status`, `.tree`, `.select`, `.set-property`, `.reset-property`,
  `.suggestions`, `.add`, `.delete-selected`, `.invoke-verb`, `.set-theme`, `.restart-host`, all on the active contributed designer
  (or the only one open).

- Protocol v72 (all optional for a host): `DesignerSessionState.RenderPending` (the view then asks `design/render`),
  `DesignTheme`, a per-document `Toolbox`, `PreviewInputs` (files the view watches; a change redraws, or restarts the
  host for loaded code); `DesignerVerbInfo.Input` (a verb that takes a text, one line or a block) and submenu paths in
  verb text; `elementIds`/`argument` on `design/list-verbs`/`design/invoke-verb`; `design/plan-drop` (the view draws the
  host's indicator and passes the plan to `design/add-element`); `design/plan-source-drop` (toolbox drops onto the
  source pane); `DesignerCapabilities.ControlConcepts` (type to shared concept, so Toolbox categories and Outline glyphs
  need no IDE-side mapper). The generic view also duplicates, and treats a non-designable root as a wrapper.

### The UI thread never waits for the design host (2026-12-23)

Loads, edits, undo steps and clipboard commands of `ContributedDesignerViewContent` run one after another in its
`DesignerOperationQueue`; the UI stays free meanwhile. The rules are those of the WPF designer (see `wpf-designer.md`), with these
points of its own:

- `EditAsync` is the one way to make an edit. In its turn it takes over the file, calls the host, takes the new text, brings the
  code behind in step, and then shows the result. What depends on the design (bounds, selection, `state.Version`) belongs inside
  the callback, because an earlier edit can change it.
- A save writes the text that the last edit or load left, and asks the host for nothing. When the host failed before it returned
  that text, saving throws instead of writing an older one.
- `LoadInternal` returns at once. A later failure is shown with `ReportLoadError`, which also keeps the file's data for a save.
- The Properties grid is synchronous: a row shows the new value at once and the old one again when the host refuses it. While the
  user types in another row, the pad is bound again only when that row loses the focus.
- `DesignerCodeBehindProvider` and its context are asynchronous (`TryBindEventAsync`, `DocumentChangedAsync`, `InvokeHostAsync`),
  and so are the view's members that a designer's own DevFlow actions call. An add-in built for the older members must be updated
  and rebuilt. Actions await `WhenIdleAsync` before they read a result.
- `IToolboxSourceDropHandler` and `IToolboxDropTarget` are asynchronous too. When the source changes while the host plans the
  drop, the drop is planned again.

`od.designer.set-property-then` edits and does the next step (`undo`, `save`, `close`) in one UI turn, to test what comes before
the answer.

### GTK 4 port (step 1 of the migration)

The GTK add-in declares `Designer Gtk4` (claim: an `<interface>` that requires gtk 4; host `Host/GtkDesigner.Host.dll`
in pool `gtk4`; `GtkCodeBehindProvider`; `GtkHostLauncher`) and has no view, display binding, host client or property
adapter of its own any more.

- The host implements every v72 call. Its context-menu commands (align, grid span and tracks, notebook action buttons,
  list item factory and template, column sorting, list models, selection model, menu editing, wrap and unwrap) are
  host verbs; the toolbox and the control concepts are shared source files (`GtkToolbox.cs`, `GtkControlConcepts.cs`)
  compiled into the host and the add-in.
- Code behind: `GtkCodeBehindProvider` keeps `X.cs` and the generated `X.ui.cs` in step (a document change rewrites
  them only when its signals, window/app actions or signal factories changed, or the companion is missing; save
  always), opens a newly bound handler, and binds a composite template's signals in its C# class. A renamed object is
  renamed in `[Gtk.Connect]` with its field, or in `GetObject("id")` of a file that names only this `.ui` file (`GtkCodeRename`).
- Properties pad: the generic adapter took over what `GtkPropertyAdapter` did. Identity rows (`Class`, and `Id` from
  a host's `$id`), Boolean/Color/Number editors (integer or floating point by `TypeName`, GIR's or .NET's), CSS color
  text, .NET-style descriptor names for dashed and `prefix:` names with readable display names, exclusive enums versus
  free flags, `IPropertyGridEventSource`, and the shared items-collection editor committing through `design/set-items`.
- `od.gtk-designer.*` keep their names and run over the generic view's automation hooks, its verbs and the host's
  `gtk/*` methods. `terminate-host` kills the host (`ContributedDesignerViewContent.TerminateHost`) and the client
  recovers on its own, as before; `drop-plan` takes the dragged class
  (default `GtkButton`), because the host plans per class; status no longer reports render revisions or a host log.
- Building against an installed OpenDevelop older than these sources fails: the add-in needs this canvas, these
  contracts and protocol v72.

Left: the rest of the GTK suite (only the journeys under "What was run" were run); the Toolbox's "Containers first"
ordering; the output-channel messages; a GResource manifest added after opening.

### MewUI port (step 2 of the migration)

The MewUI add-in is now an OpenDevelop.Extensibility extension (`OpenDevelopUseExtensibility`, generated manifest)
declaring `Designer MewUI` (claim: a `<Window>` root with a non-empty `Class`; host `Host/MewUIDesigner.Host.dll`, or
`Host/<rid>/` when the package carries per-platform builds; pool `mewui`; code behind `MewUICodeBehindProvider`), a
`.mxaml` `FileType`, an `ITextMateGrammarProvider` that colors `.mxaml` with TextMate's XML grammar (the old
`MewUIXaml.xshd` SyntaxMode was dead: the editor no longer reads XSHD modes), and a startup command for the project
file nesting. Its own view, display binding, host client, property adapter, items editor, control mapper and the
empty DevFlow registration command are deleted.

- Host (`MewUIDesignerHostVerbs.cs`): the toolbox and control concepts in the handshake; alignment (both axes), Grid
  row/column units, wrap in StackPanel/Grid/Border and unwrap as host verbs with the shared submenu headers;
  `design/plan-drop` (the smallest named container under the point that takes another child, outlined) and
  `design/plan-source-drop` (the shared `XmlToolboxDropPlanner`, so the host references `ICSharpCode.Designer.Shell`).
  Nodes carry `IsDesignable`, `HasContentCollection` and `LayoutMode` (a Canvas child is `Absolute`, so the generic
  view's drag and resize handles position it), the identity row is `$id` (`$name` still accepted), and the fundamental
  properties the source does not set yet (Text, Content, Margin, ...) are published unset where the catalog supports
  them, which the old IDE-side adapter added on its own.
- Code behind: `MewUICodeBehindProvider` finds the control and event the bound handler is named by in the MXAML and
  creates or opens the method in `X.mxaml.cs` (`MewUICodeBehindHandlers`, unchanged); a known control/event pair
  without a known signature gets a notice under the canvas.
- Generic additions this needed: double-clicking an event that already has a handler goes to it (the adapter calls
  the provider with `EventBound`, the document unchanged); `MoveElement`/`ResizeElement`, `ShowNames`,
  `FrameFitsViewport`, `FrameSize` and `TerminateHost` automation hooks.
- `od.mewui-designer.*` keep their names and results; the suite's two type-name assertions now name the generic view
  and adapter. Status no longer reports a host log tail.
- Behavior differences: the toolbox follows the shared concept categories (no "Containers first" priority yet); the
  host-started/recovered/disposed messages no longer go to the MewUI output channel; a toolbox drop goes into the
  planned container instead of the one under the selection.

Left: the old MewUI suite (`MewUIDesigner.IntegrationTests`) starts an IDE without the packed add-in, so its actions answer
404; its journeys still have to move to `tests/IntegrationTests`, as Workflow's and MAUI's did.

### Workflow and MAUI port (step 3 of the migration)

Both add-ins are OpenDevelop.Extensibility extensions now (generated `ICSharpCode.WorkflowDesigner.addin` and
`ICSharpCode.MauiDesigner.addin`). Their display bindings, the autostart classes that registered the XAML dialect and
the empty DevFlow registration commands are deleted; the views, host clients and every feature stay as they were.

- `Designer Workflow`: `.xaml`, claim `XmlRoot("Activity").InNamespace(<WF activities namespace>)`, `XamlDialects =
  { "Workflow" }`, host `Host/WorkflowDesigner.Host.dll` in pool `workflow`, `View = WorkflowDesignerViewContent`. The
  canvas registers the dialect from the claim at startup, which is exactly the test the deleted
  `WorkflowDesignerDialect` made.
- `Designer Maui`: `.xaml`, claim `AnyXmlRoot().InNamespace(<MAUI namespace>, <Microsoft.Maui.Controls CLR
  namespace>)`, `XamlDialects = { "Maui" }`, host `Host/MAUIDesigner.Ddp.Host.dll` (the model-only host) in pool `maui`,
  `View = MauiDesignerViewContent`. The extension still registers the dialect itself (`MauiDesignerDialect`, from its
  startup command), because its test also accepts a file of a MAUI project whose markup is not readable yet, and the
  registration carries the source-editor toolbox and the language server; the canvas leaves an extension's own
  registration alone.
- Generic additions: `Designer.XamlDialect` (now `XamlDialects`, see step 4; the binding implements `IXamlDialectDisplayBinding`, so the workbench routes
  the dialect's files to it alone, as the built-in WPF/WinUI designers' files are routed; with no claim, the binding
  opens what the dialect's registration claims); `Designer.View` (the extension's own `IViewContent`, built with
  `(OpenedFile, ContributedDesignerDescriptor)` or `(OpenedFile)`; it needs `RequiresInProcessHosting`, and the declared
  host is then only metadata the view may use); `ContributedXamlDesignerDisplayBinding.RegisterDeclaredDialects`, run by
  the canvas's startup command; `DesignerClaim.AnyXmlRoot` and namespace alternatives (`ns=a|b`, with `%`, `;`, `|`
  and `=` percent-encoded, since a CLR namespace contains `;` and `=`). The integration suites' manifest names are
  updated (MewUI's too, which the MewUI port missed).
- Why their own views. Workflow draws an activity graph (nested blocks, flowchart connectors, breadcrumbs, overview,
  a layout side file, run and step debugging, arguments/variables/imports dialogs) in about 2,000 lines of WPF; the
  generic view has a single-frame canvas. MAUI chooses among four hosts (the native macOS app, the iOS Simulator and
  Android emulator hosts started with `simctl` and `adb`, and the model-only host) with device chrome and remembered
  preview targets; `ContributedDesignerHostClient` starts one .dll per pool. Moving either onto the generic view needs
  host-drawn graphs (or Remote UI) for Workflow, and alternative hosts per document for MAUI, the same need step 4 has
  for Uno and Microsoft WinUI.
- Why not `ProjectRuntime`. The Workflow host carries its own CoreWF and Roslyn closure and loads the project's activity
  assemblies itself; the MAUI hosts are native apps, not .dlls run with the project's runtime graph. Both stay
  `Bundled` until a host can run on the project's graph.

Left: both views on the generic view, as above; MAUI's iOS and Android journeys and its XAML language service.

### WinUI/Uno port (step 4 of the migration)

The WinUI/Uno add-in was already an OpenDevelop.Extensibility extension; its design tab was a
`HostContribution.DisplayBinding` of its own `WinUIXamlDesignerDisplayBinding` (deleted). It now declares
`Designer WinUIXaml`:

- `.xaml`, no claim, `XamlDialects = { WinUI, Uno }`. WinUI, Uno and WPF markup share one default namespace, so a claim
  cannot tell them apart: the IDE's own project-based detection (`XamlFrameworkDetector`, through
  `XamlDialectRegistry.ResolveDialect`) decides, as the deleted binding did. A claim-less dialect designer asks again
  when the parser service is ready (`ReattachWhenParserServiceIsReady`), which the deleted binding also did, for a
  project evaluated after the file opened. Built-in dialects are never re-registered from a claim.
- Hosts per dialect (`Designer.DialectHosts`, the "alternatives chosen by the project" this step needed): the default
  `Host` is the Surface host (`SurfaceHost/WinUIXamlDesigner.SurfaceHost.Child.dll`, bundled, pool `winui-surface`), and
  `Uno` runs `UnoHost/WinUIXamlDesigner.UnoHost.dll` as the first real `ProjectRuntime` host (pool `winui-uno`).
  `ContributedDesignerDescriptor.ForDialect` and `ResolveLaunch` pick the file's dialect's host.
- `View = WinUIXamlDesignerViewContent`, through a new `(OpenedFile)` constructor that detects the framework itself. The
  view still chooses the host at run time: the Experimental Features option (Surface or Microsoft), the project's
  runtime, architecture and Windows App SDK version for the Microsoft host. The declared hosts describe the defaults;
  the Microsoft host family is not declared, because its path depends on the project's CLR and Windows App SDK
  versions, which a declaration cannot name.
- Generic changes: `Designer.XamlDialect` became `XamlDialects` (a list; Workflow and MAUI declare one each), and
  `DialectHosts`; pool keys and host paths may not contain `;`, `|` or `=`, the manifest form's separators.
- Why the view stays: visual states, theme and app-resource previews, the grid track, margin, canvas-position and rich
  text editors, drop placement, the source-backed document editor and Hot Reload (2,760 lines in the view alone) have no
  counterpart in the generic view yet.

Left: the rest of the WinUI suites, above all the Surface and Microsoft hosts on Windows; moving the view onto the generic one (capability-gated visual states, themes and app
resources as host verbs or Remote UI, and the property editors as editor kinds).

### WPF port (step 5 of the migration)

The WPF designer (core, `WpfDesign.AddIn`) was already an in-process extension whose design tab was a
`HostContribution.DisplayBinding` of `WpfSecondaryDisplayBinding`. It now declares `Designer Wpf`; `WpfDisplayBinding.cs`
is deleted, including `WpfPrimaryDisplayBinding`, which nothing registered.

- `.xaml`, `XamlDialects = { Wpf }`, claim `AnyXmlRoot().ExceptRoots("ResourceDictionary", "Application",
  "Activity").OrMalformed()` (`root=*;notroot=ResourceDictionary|Application|Activity;malformed=yes`): the deleted
  binding's test exactly. A file of another dialect is routed away by the workbench; a file no dialect claims (outside
  the open solution) is still WPF's; markup that is not well-formed XML, or an empty file, still gets the tab, which
  shows the error. A view with no text editor gets no tab, as before.
- Host `Host/WpfDesign.SurfaceHost.dll` (LibreWPF, bundled, pool `wpf`); `View = WpfViewContent`, whose
  `(OpenedFile)` constructor already existed. The view still switches to the Microsoft WPF host (`MicrosoftHost/`) by the
  project and the option, and keeps its adorners, brush and rich-text editors, thumbnail pad and code-behind sync.
- Generic additions: `DesignerClaim.ExceptRoots` and `OrMalformed`; the binding no longer evaluates a claim when the view
  has no text editor (a claim that accepts malformed text would otherwise take it).
- The two WPF backends are one dialect, so `DialectHosts` cannot choose between them; a host choice by project and
  option would need a declared selector, which is not proposed.

Left: the rest of the WPF suites; the view on the generic one. WinForms (step 6) stays an in-process extension.

Not done elsewhere: editor kinds beyond enum/suggestion lists, Remote UI from the host, the transport changes of
section 5.

Unit tests (`tests/OpenDevelop.Base.Tests/DesignerClaimTests.cs`, 43 cases, passing): the claims each ported designer
declares (GTK 4, MewUI, Workflow, MAUI, WPF) against matching and non-matching documents, the same after a trip through
the manifest form, the documented `Serialize` form, namespace escaping (the MAUI CLR namespace, and `%`, `|`, `=`,
`;`), builder copies keeping exclusions and the malformed rule, glob `?`/`*` and multi-line values, `Parse` refusing
malformed claims, the separators `Designer` and `DesignerHost` refuse, and the `DisplayBinding` codon
(`AddInManifestGenerator.DesignerBinding`, extracted for the tests) for a plain and a dialect designer, with the errors
for a view outside process, a host of an undeclared dialect and a missing host. `AddInManifestGeneratorTests` (98) still
pass.

`tests/OpenDevelop.Base.Tests/ContributedDesignerDescriptorTests.cs` (13 cases, passing) covers the canvas's side, each
case starting from the generator's own codon (a real `Codon` of a test add-in): `FromCodon` reads every attribute
(claim with escaped namespaces, dialects, dialect hosts, view type found through the add-in's runtime) and fills the
defaults (title, pool key), and refuses a missing host, an unknown runtime and malformed dialect hosts; `ForDialect`
swaps only the host (case-insensitive dialect, everything else shared) and keeps the declared host for other dialects;
`ResolveLaunch` starts the host of the file's registered dialect, with the default pool key for a dialect host;
`HostDll` prefers `Host/<rid>/` for a bundled host only; `MatchesFile` checks the file name pattern, the claim and the
file's existence; `ContributedXamlDesignerDisplayBinding` declares its dialects and reattaches only without a claim;
`CreateView` refuses a view type with no file constructor.

### What was run

On macOS, one method at a time, from the packed add-ins of `opendevelop-addins` (`tests/IntegrationTests`), except WPF, which
runs from this repository's suite:

| Designer | Journeys |
|---|---|
| GTK | selection, pad edits, insert, undo, save; composite template; the full pads/toolbox/history journey with two documents and a host crash |
| MewUI | the shared `od.designer.*` actions: edit, insert, delete, save, host restart |
| Workflow | open, run, debug and edit an activity |
| MAUI | edit, toolbox drop, move, undo, clipboard, host crash and save in the native macOS host |
| WinUI/Uno | first open of a Uno page; toolbox, edit and undo |
| WPF | open with Toolbox and Outline; transform, brush and resize handle edits |

Not run: the other methods of these suites, the Windows-only hosts (Surface, Microsoft WinUI, Microsoft WPF), and MAUI's iOS
and Android hosts, which were only built.

Found and fixed on the way: the generic view lost edits made while another tab was in front when the document was saved, did
not reapply the chosen preview theme after a host restart, and never drew the window frame the host describes; the GTK host
did not mark containers, so a Toolbox insert was refused; the manifest generator did not see assemblies referenced by path.

## Risks

- **API surface.** A `Designer` contribution is bound by `ExtensibilityContract.Version`: once released, its shape can
  only grow in a minor version. Releasing it after the GTK and MewUI ports, not before, keeps early mistakes private.
- **Editor-kind catalogue.** Every property editor a designer needs that the catalogue lacks either becomes a Remote UI
  dialog (slower to use) or a catalogue addition in the IDE. The WinUI and WPF property pads will find the gaps.
- **DevFlow names.** Replacing `od.<designer>.*` with `od.designer.*` touches every designer suite; keep the old names
  as aliases while the suites move.
- **Declarative claims.** A claim the generator cannot express needs `AskHost`, which starts a process to decide which
  tab to show; the IDE must not do that for every `.xaml` file it opens. Built-in WPF/WinUI detection keeps its project
  rule first.

## Decisions

- **`Designer` is not public in API 1.0** (the owner, 2026-12-10). A public contribution would let third parties ship a designer
  with no IDE-side code, but it would also freeze its shape and the design host protocol, which still change. The types
  stay in `OpenDevelop.Extensibility.Designers` and are marked `[Experimental("ODEXT001")]`: using them is a compile error
  unless a project suppresses it, as this repository and `opendevelop-addins` do for our own designers, and they are outside
  the contract's compatibility promise ([How extensions work](https://opendevelop.net/extensibility/concepts#experimental-api)). They are not `internal`
  because the IDE and the designers are other assemblies, some of them in another repository. Making them public later
  only adds API, so it fits a minor version.

## Open questions

None of these blocks 1.0, because nothing here is public. They have to be answered before `Designer` is.

- Does a design host serve Remote UI on its DDP connection, or does the extension's add-in host serve the dialog and
  talk to the design host itself? The first is simpler; the second keeps Remote UI in one process type.
- Is the editor-kind catalogue a closed enum or an open string set with a fallback editor? Today
  only enum and suggestion lists exist.
- When the transport move (section 5) happens. It is independent of this design and changes no extension API, so it can go at any
  time; until then designers keep loopback TCP.
