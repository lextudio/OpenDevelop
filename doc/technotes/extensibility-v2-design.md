# OpenDevelop.Extensibility: an async add-in API modelled on VisualStudio.Extensibility

Status: implemented (the dated sections record what was built and when); API version 1.0 has not been released yet, so
names may still change. The first sections are the original design of 2026-12-05.
Related: `addin-api-async.md` (the async twins already added to the `SD.*` services).

## Goal

Give add-ins an API that is async by construction, works the same in process and out of process, and never
hands an add-in a live IDE object. Follow the shape of Microsoft's second-generation Visual Studio extension
model (VisualStudio.Extensibility, VS 2022 17.9 and later) closely, so its design decisions and its lessons carry
over, while owning our own implementation and namespace.

## What we may and may not reuse

| Component | Licence | Use |
|---|---|---|
| `Microsoft.VisualStudio.Extensibility*` SDK packages | Microsoft proprietary ("Visual Studio Add-ons and Extensions"): use only with Visual Studio / VS Code | **Not usable.** No source is published; the binaries may not be shipped or used with another IDE. |
| `microsoft/VSExtensibility` repository | MIT | Docs pointers and ~200 samples only (no SDK source). Reference for API *shape*. Do not copy doc text into our XML docs. |
| `Microsoft.VisualStudio.Threading` (`microsoft/vs-threading`) | MIT | Use as a package. Already pinned (`Directory.Packages.props`, 17.13.2), not yet used in code. |
| `StreamJsonRpc` (`microsoft/vs-streamjsonrpc`) | MIT | Use as a package. Already pinned (2.25.29). |
| `Microsoft.ServiceHub.Framework` (`microsoft/vs-servicehub`) | MIT | Use as a package: `ServiceMoniker`, `ServiceRpcDescriptor`, `IServiceBroker` are the brokered-service layer the VS model is built on. |

### Submodule or package?

Experiment (scratchpad, 2026-12-05), answer: **package, not submodule.**

- Compiling `vs-servicehub/src/Microsoft.ServiceHub.Framework` from source still needs the same packages
  (vs-threading, StreamJsonRpc, Nerdbank.Streams, VS Composition) plus its build plumbing: the CsWin32 source
  generator (`NativeMethods.txt`), a `Strings.resx`, PolySharp, its own analyzer project, OptProf targets and SDK
  11.0.100. A submodule adds all of that and buys nothing the MIT package does not already give.
- A submodule is only worth it if we must patch one of these libraries; then fork it and publish to the lextudio
  feed, the same route as AvalonEdit.
- Building the cloned repository in place was not run: executing a downloaded repository's MSBuild targets was
  refused by the session's safety policy. The conclusion rests on reading its sources and project files.

Package experiment (a small console app of our own, `net11.0`, macOS arm64, `Microsoft.ServiceHub.Framework`
4.11.183 and `Microsoft.VisualStudio.Threading` 18.12.1), all observed:

1. A brokered-service contract (`ServiceJsonRpcDescriptor`, async methods, `CancellationToken` last) works over a
   duplex pipe: the call returns its result.
2. Cancelling the client token cancels the server call across RPC (`OperationCanceledException` at the caller).
3. `JoinableTaskFactory.Run` on a "main thread" whose dispatcher is never pumped completes, including a
   `SwitchToMainThreadAsync` back to that thread.
4. Control: the same wait written as `.GetAwaiter().GetResult()` deadlocks.

## The second-generation model, and what each part becomes here

Observed from the MIT samples in `microsoft/VSExtensibility` (`New_Extensibility_Model/Samples`).

### 1. Extension entry point

VS: one class deriving from `Extension`, marked `[VisualStudioContribution]`, returning `ExtensionConfiguration`
(id, version, publisher, display name). `InitializeServices(IServiceCollection)` registers the extension's own
services for constructor injection.

OpenDevelop: `OpenDevelop.Extensibility.Extension` with the same shape. Dependency injection through
`Microsoft.Extensions.DependencyInjection`. Replaces `SD.GetService` and static access inside new add-ins.

### 2. Contributions declared in code, compiled to metadata

VS: commands, tool windows, settings and so on are classes or static properties marked
`[VisualStudioContribution]`. The build turns them into static metadata so the IDE can show menus and evaluate
visibility **without loading the extension**.

OpenDevelop: the same attributes, and a build step in `OpenDevelop.Addin.Sdk` that writes the `.addin` manifest
(AddInTree codons) from them. The AddInTree stays the runtime registry, so lazy loading keeps working and legacy
add-ins coexist. This is the piece that makes "async by construction" pay off at startup.

### 3. Commands

VS: `Command` with `CommandConfiguration` (display name, `Placements`, `Icon`, `VisibleWhen`/`EnabledWhen` as
`ActivationConstraint`) and `Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)`.

OpenDevelop: the same. `ActivationConstraint` must be data the host evaluates (client-context keys, settings,
solution state), not code from the add-in, so it maps onto declarative AddInTree conditions. Today's
`ICommand.Run()` and code-based condition evaluators stay for legacy add-ins.

### 4. One entry object, area accessors

VS: `this.Extensibility` (`VisualStudioExtensibility`) with extension-method accessors per area:
`.Shell()`, `.Editor()`, `.Workspaces()`, `.Settings()`.

OpenDevelop: `this.Extensibility` (`OpenDevelopExtensibility`) with `.Shell()`, `.Editor()`, `.Workspaces()`,
`.Settings()`, `.Build()`, `.Debugger()`. No statics. Areas are extension methods so new areas ship without
changing the core type.

### 5. Async only, snapshots in, batches out

This is the core rule and the biggest change from today's API.

- Every member is `async`, takes `CancellationToken` last, and has no synchronous twin.
- Reads return **snapshots** chosen by a query, never live objects:
  `Workspaces().QueryProjectsAsync(p => p.Where(...).With(p => p.Path).With(p => p.Files.With(f => f.Path)), ct)`
  returns `IQueryResults<IProjectSnapshot>` containing only the requested properties.
- Writes are **batches** applied by the host:
  `Editor().EditAsync(batch => document.AsEditable(batch).Replace(range, text), ct)`,
  `Workspaces().UpdateProjectsAsync(query, project => project.AddFile(...), ct)`,
  `Settings().WriteAsync(batch => batch.WriteSetting(setting, value), description, ct)`.
  The host checks versions, so an edit based on a stale snapshot fails instead of corrupting state.
- Changes are delivered as subscriptions/events carrying new snapshots.

Because of this rule, the same API works over RPC. Today's `IProject`, `ISolution` and `IDocument` are live,
mutable, thread-affine objects; they are not exposed through the new API.

### 6. Client context

VS: `IClientContext`, passed to commands, gives the invocation's context (active text view, selection, document
content type) as async accessors, e.g. `context.GetActiveTextViewAsync(ct)`.

OpenDevelop: same. It replaces reading `SD.Workbench.ActiveViewContent` and similar globals inside a command.

### 7. UI

VS: a `ToolWindow` returns `Task<IRemoteUserControl> GetContentAsync(ct)`. The control is XAML plus a
`[DataContract]` data context (`NotifyPropertyChangedObject`, `IAsyncCommand`); the IDE renders the XAML in its
own process and binds to the data context over RPC. Prompts and dialogs are `Shell().ShowPromptAsync(...)`.

OpenDevelop: same pattern, rendered by LibreWPF in the IDE process. In-process add-ins may keep native WPF views
during the transition. Dialogs move to `Shell().ShowPromptAsync`/`ShowDialogAsync`, which subsume the
`IMessageService.*Async` twins.

### 8. Settings

VS: settings and categories declared as `[VisualStudioContribution]` static properties (`Setting.Boolean`,
`Setting.Enum`, ...), with an optional generated observer class; reads and writes are async; constraints can
reference settings.

OpenDevelop: same; backed by the property service, which then gets a documented threading contract (the reason
`IPropertyService` has no async twin today).

### 8a. File types

VS: languages and file extensions are declared statically (`DocumentTypeConfiguration`, TextMate grammars), not by
running extension code.

OpenDevelop: a `[Contribution]` static `FileType` property (`OpenDevelop.Extensibility.Documents`) names the extensions,
a display name and optionally a MIME type, a project browser icon (an IDE image resource) and an AvalonEdit highlighting
definition embedded in the extension (`SyntaxHighlighting(Name, Resource)`). The generator writes the legacy codons the
IDE already reads (`FileFilter` before "All files", `/Workspace/Icons` `Icon`, `SyntaxMode`), so nothing of the extension
runs; the generator fails when the named .xshd resource is missing. The IDE reads that resource from the extension
assembly when such a file is opened, which loads the assembly into the IDE without running its code, also for an
out-of-process extension. The .xshd's own name and extensions must match the declaration (`SyntaxModeDoozer` checks).

A language served by a language server sets `FileType.UsesLanguageServer`: the generator adds the IDE's own
`LspCodeCompletionBinding` and `LanguageServiceOutlineExtension` codons for its extensions (and imports
`:ICSharpCode.SharpDevelop`, where `AddIn.FindType` finds them). The extension finds the server program itself and calls
`Languages().RegisterLanguageServerAsync(LanguageServerRegistration(languageId, extensions, executable, arguments))`,
typically from a `RunAtStartup` command; the IDE registers the launch with the shared LSP client and the language
service registry for the rest of the session. The registration is plain data, so it crosses the add-in host connection
unchanged and an out-of-process extension can register a server too.

Files their extension does not tell (`Dockerfile`, `Dockerfile.dev`) are named by glob patterns:
`FileType.FileNamePatterns` for highlighting, completion and the outline, and `LanguageServerRegistration.FileNamePatterns`
for the server. They match as `DocumentFilter.FromGlobPattern` does. An extension something else claims always wins, so a
C# file named `Dockerfile.cs` stays C#. `FileType.TextMateLanguage` picks the grammar, by its VS Code language id, from
the editor's built-in TextMate package; it is a `TextMateLanguage` codon, so it works for an out-of-process extension too.
The Container Manager add-in (`../opendevelop-addins`) is the first user.

**Blueprint is the first language extension.** In process (its commands save the active editor and its `od.blueprint.*`
DevFlow actions are served by the IDE), it declares `.blp` as a `FileType` with its highlighting and
`UsesLanguageServer`, and a `RunAtStartup` command registers `blueprint-compiler lsp` once the compiler is found. The
generated manifest also adds a "Blueprint Files" filter to the file dialogs, which the legacy one did not have.

**Other add-ins' assemblies.** An in-process extension that uses an assembly another add-in ships (referenced with
`Private="false"`) names it in `$(OpenDevelopAddInImports)` as `AddInIdentity/Assembly.dll;...`. The generator then adds
a preloaded `Dependency` on that add-in and imports its copy (`$AddInIdentity/Assembly.dll`) ahead of the extension's
own assembly, as the hand-written manifests did, so one assembly identity is loaded once.

**CSS and HTML** follow it: in process (they find their servers with the IDE's `NpmLanguageServerLocator` and
`HtmlLanguageServerStatus`), one `FileType` each (`.css;.scss;.less`, `.htm;.html`) and a `RunAtStartup` command that
registers `vscode-css-language-server` per dialect (each needs its own LSP language id) and
`vscode-html-language-server`. Differences: the registry entry is made only when the server is found (before, it was
always made and resolved to nothing), and each gains a file dialog filter.

### 8b. Custom editors

VS: an extension can contribute a custom editor for a file type, shown in place of the text editor.

OpenDevelop: a `[Contribution]` `DocumentEditor` (`OpenDevelop.Extensibility.Documents`) is a document-area tool window
whose `DocumentEditorConfiguration` names a display name and the extensions it edits. The generator writes a
`DisplayBinding` codon (`/SharpDevelop/Workbench/DisplayBindings`, `fileNamePattern` built from the extensions) instead of
a pad, inserted before the text editor's binding so the extension's editor is the default for its files. The IDE resolves the codon's class to an `ExtensionDisplayBinding` (`DisplayBindingDescriptor.AddInTypeBindingCreator`,
set at startup), which opens the file in an `ExtensionEditorView`: the IDE keeps owning the file (load with its
encoding, dirty state, save), and the editor's content is created like any tool window's, in process or in the add-in
host. When the content's data context has string `FilePath`/`Text` properties (`TextDocumentModel` is the ready-made
one) the view sets them on load and rename, and a change of `Text` from the editor's side makes the file dirty; saving
writes that text. After each save the view sets the model's `SaveStamp` to a new value, which raises
`TextDocumentModel.Saved` in the extension: the place to update files the document drives (the Settings editor's
app.config). The sample's `.odsample` editor is exercised by
`ExtensibilitySampleTests.ExtensionDocumentEditor_OpensEditsAndSavesAFile`. A `Secondary` editor is not the file's editor but a tab
beside it (codon `type="Secondary"`; `ExtensionDisplayBinding` is also the `ISecondaryDisplayBinding`), sharing the file's
document; `FileNamePattern` replaces the pattern built from the extensions when an editor wants only some of those files.

### 8c. Custom tools (single-file generators)

VS: a project item's `Generator` metadata names a single-file generator that turns it into a dependent code file.

OpenDevelop: a `[Contribution]` `CustomTool` (`OpenDevelop.Extensibility.Workspaces`) names its generator and input
extensions (`CustomToolConfiguration`) and implements `GenerateAsync(CustomToolInput, ct)`: it gets the input path and
text, the namespace (`CustomToolNamespace`, else the project's default for the folder), the project language and its
code file extension, and returns a `CustomToolOutput(FileNameSuffix, Text)`. Text in, text out: no project object
crosses, so the tool runs the same in process or in the add-in host (`IExtensionProcessRpc.RunCustomToolAsync`). The
generator writes a `CustomTool` codon (`/SharpDevelop/CustomTools`); the IDE's `CustomToolsService` resolves its class
through `AddInTypeToolCreator` (set at startup) to an `ExtensionCustomTool`, which runs it when the item is saved or the
tool is run, and on the main thread writes the output beside the input (the item's `LastGenOutput` when it has the
same suffix), adds it as an auto-generated `DependentUpon` item and records `LastGenOutput`. `CustomToolInput.CustomToolNamespace`
is the item's own metadata alone (empty when unset), for tools whose output also names the namespace elsewhere (the
Settings class's app.config section). `CustomToolConfiguration.DefaultForNewFiles` makes the tool the `Generator` of a file
with its extensions that the New File dialog adds to a project, as Visual Studio's item templates set it.
`CustomToolInput.ProjectFilePath`/`SolutionFilePath` give the tool the paths behind `$(ProjectDir)`-style placeholders. An
extension asks the IDE to run an item's custom tool itself with `Workspaces().UpdateAsync(batch =>
batch.RunCustomTool(project, file))`, as the project browser's "Run custom tool" does (a file outside the project, or an
item naming no tool, is skipped). It refuses to overwrite a
project file that was not generated from the input. The sample's `OdSampleGenerator` is exercised in the add-in host
by `ExtensionProcessHostTests.Factory_RunsACustomTool_InTheAddInHost` and in the IDE by
`ExtensibilitySampleTests.ExtensionCustomTool_GeneratesCodeWhenTheItemIsSaved`.

### 8c-2. Project launchers and project sessions

VS: `IDebugLaunchProvider`/`IVsDebuggableProjectCfg` decide how F5 starts a project; Aspire support runs several at once.

OpenDevelop: a `[Contribution]` `ProjectLauncher` (`OpenDevelop.Extensibility.Workspaces`) names NuGet packages or SDKs
(`ProjectLauncherConfiguration`). After the IDE's own build, F5 and Ctrl+F5 on a startup project that has one of them call
`LaunchAsync(ProjectLaunchContext, ct)` with the project, whether to debug, and the projects that hold breakpoints.
Returning false leaves the start to the IDE; an exception is shown to the user. A multiple-startup run
asks for each project it starts; *Start Hot Reload* does not ask. The generator writes a `ProjectLauncher` codon (`/SharpDevelop/Workbench/ProjectLaunchers`), which the IDE reads as an
`ExtensionProjectLauncher`; `LaunchFactory` (set at startup) runs the class in process or in the add-in host
(`IExtensionProcessRpc.LaunchProjectWithAsync`).

A launcher can name kinds of launch profile instead (`ProjectLauncherConfiguration.ForLaunchProfiles("Docker")`, the profile's
`commandName`; attribute `launchProfiles` of the codon). The launch-target drop-down then lists such profiles beside the
`Project` ones, and only a start with one selected asks the launcher, ahead of those that go by package or SDK;
`ProjectLaunchContext.LaunchProfile` is its name and `OutputAssemblyPath` the built assembly. `Project` cannot be claimed. A
launcher that runs a .NET program in a container or another environment debugs it with `Shell().StartDotNetDebuggingAsync`
(`debugging.md`, "Programs in another environment"), and `Shell().AttachDotNetDebuggerAsync` attaches to one that already runs
there. All are for evaluation (`ODEXT003`).

`Workspaces().StartProjectSessionAsync(ProjectSessionRequest, IProgress<ProjectSessionOutput>, ct)` starts a project of the
solution as it was built, with a launch profile, arguments and an environment (which wins over the profile's), under the
debugger or not. The `ProjectSession` has the process id, a `Completion` with the exit code, and `StopAsync`. It needs trust to
run programs. In the IDE, `ProjectSessions` holds them: all live sessions are one run, registered as an external debug session, so F5 does
not start a second run, and Stop, closing the solution or the end of the add-in host ends them all. A program without the
debugger is asked to end (SIGTERM) and killed after ten seconds, on Windows at once; only that program, because what it started may
clean up after it. Several sessions can be debugged at once, each with a debug adapter of its own (`IDebuggerService.StartProcessAsync`;
`doc/technotes/debugging.md`, "Several programs at once"). Restart ends the whole run and starts the startup project again.

Tests: `ExtensionProcessHostTests`, `ExtensibilityRemotingTests` and `AddInManifestGeneratorTests` (with the sample's
`SampleProjectLauncher`), `StartWithoutDebuggingInfoTests` for the start information. The Aspire add-in in
`../opendevelop-addins` is the first user, and its `AspireJourneyTests` run both in the IDE.

### 8c-3. Debug configuration providers (launch.json types)

VS Code: an extension's `contributes.debuggers` claims launch.json `"type"` values, and F5 hands it the chosen configuration.

OpenDevelop: the debugger itself reads `.vscode/launch.json` of a folder workspace (`LaunchJsonDebugging`, in
`ICSharpCode.SharpDevelop.Debugging`). F5 picks the selected configuration, else the first one a provider debugs, checks the
RunProgram trust, and hands it to that provider; without one, F5 falls back to the folder's own start (its Node script or C#
file-based app), and a C# file-based app in the active editor still runs first. `node` and `chrome`/`msedge` are built in
(they use the TypeScript add-in's `NodeDebug`/`BrowserDebug` starters) and are asked first, so an extension cannot take
them. An extension adds a type with a `[Contribution]` `DebugConfigurationProvider` (`OpenDevelop.Extensibility.Shell`)
whose `DebugConfigurationProviderConfiguration` names the types. `LaunchAsync(DebugConfigurationContext, ct)` gets the
workspace folder, name, type, request and the whole entry as JSON with `${workspaceFolder}`, `${workspaceFolderBasename}`,
`${env:NAME}` and `${/}` expanded in every string, and usually calls `Shell().StartDebugAdapterAsync` (`RunDebugAdapterAsync` is the same, but waits for the end of the session); an exception is
shown to the user. The generator writes a `DebugConfigurationProvider` codon (`/SharpDevelop/Workbench/DebugConfigurationProviders`,
attribute `types`), which the IDE reads as an `ExtensionDebugConfigurationProvider`; `LaunchFactory` (set at startup)
runs the class in process or in the add-in host (`IExtensionProcessRpc.LaunchDebugConfigurationWithAsync`). The `.nodeproj`
launcher still reads launch.json for its own `node`/`chrome` configurations only.

Tests: `LaunchJsonDebuggingTests` (choice, provider order, what a provider is given), `AddInManifestGeneratorTests`, and
`ExtensionProcessHostTests` with the sample's `SampleDebugConfigurationProvider`. The Firefox Debugger add-in in
`../opendevelop-addins` (`"type": "firefox"`) is the first user.

Single files that need no project (scripts) have a contribution of the same shape, `FileRunner`; see
`file-based-apps.md`, "Files of other languages".

### 8d. Templates

VS: an extension ships item and project templates that the New Item and New Project dialogs list.

OpenDevelop: the New File and New Project dialogs list only `dotnet new` templates (`TemplateDiscoveryService`, the
template engine `dotnet new` uses); the legacy `.xft`/`.xpt` `TemplateFile` codons feed nothing they show. So a
`[Contribution]` static `Templates(id, folder)` property (`OpenDevelop.Extensibility.Documents`) names a folder relative
to the add-in folder whose subfolders each hold a `.template.config/template.json`; the extension copies it to its
output. The generator writes a `Template` codon (`/OpenDevelop/Extensibility/Templates`, `path`), and template discovery
installs every such existing folder into the engine with the SDK's packages, as it does for the bundled T4 template.
Purely declarative: none of the extension's code runs. The sample's "Extensibility Sample File" item template is
exercised by `ExtensibilitySampleTests.NewFileDialog_ListsAnExtensionsTemplate`.

**Projects that are not .NET.** New Project expects a template to make a project that a solution can hold. A project template with
the tag `"opens": "folder"` makes any other: no solution is written, the dialog hides the solution's fields and offers to put the
files into the location itself, and the new project opens as a folder. Such templates are not listed while a project is added to
an open solution. An item template can run a command of its extension on the new file, to add it to such a project, with the post
action `6F0B8E0B-3C0D-4B0E-9B57-7D1C2E5A9F34` and the arguments `addIn` (the identity of the extension) and `command` (the full
name of the class).

**The IDE's own templates.** `src/Main/SharpDevelop/Templates/Bundled/` holds the templates OpenDevelop ships itself, one
folder each, copied beside the application; `TemplateDiscoveryService.BundledTemplateFolders` installs them all. Besides the
T4 template these are the ones for writing extensions: the "OpenDevelop Extension" project (one `[Contribution]` command in
the Tools menu) and the "OpenDevelop Extension Command", "Tool Window" and "Options Page" items. They replace the
SharpDevelop add-in `.xpt`/`.xft` templates. The project uses `Microsoft.NET.Sdk` and imports the Addin SDK from the
OpenDevelop it finds (`OpenDevelopHostBin`, `OPENDEVELOP_APP_PATH`, the IDE that runs the build through
`OpenDevelopRunningHostBin`, then the default install locations), so it needs no SDK resolver and also builds with a plain
`dotnet build`. A development build carries the SDK in `Sdks/` as an installed IDE does. Exercised by
`NewProjectDialogIntegrationTests.ExtensionTemplates_CreateAnExtensionThatBuildsAndRuns`.

### 8e. First port on these: the Settings editor

The legacy Settings editor (`src/AddIns/DisplayBindings/SettingsEditor`) is now an in-process extension using 8a-8d
together: a `.settings` file type, a `DocumentEditor` (a settings grid with an add/remove toolbar and a details form over
a `TextDocumentModel`, whose `Saved` handler keeps the project's App.config in step through `Workspaces()`), the
`SettingsSingleFileGenerator` (default for new `.settings` files) and `PublicSettingsSingleFileGenerator` custom tools,
generating C# or VB through CodeDom, and a "Settings File" `dotnet new` item template replacing `EmptySettingsFile.xft`.
It stays in process only because CodeDom generation and the settings types it offers (`System.Drawing`) come from the
host's framework; of the old host it still uses only Base's XML indentation helpers and Core's logging. Covered by `SettingsEditorExtensionTests` and
`WorkbenchTests.SettingsEditor_AddsASetting_AndGeneratesTheClassAndAppConfig`.

**Text Templating (T4)** followed, out of process: a file type with the T4 highlighting (the editor still mixes in the
template's languages), the `TextTemplatingFileGenerator` (default for new `.tt`/`.t4` files, replacing the IDE's hard-coded
default) and `TextTemplatingFilePreprocessor` custom tools, and a Tools menu command that runs every template's custom tool
through `RunCustomTool`. Templates now compile and run in the add-in host process, so their assemblies no longer stay
loaded in the IDE (doc/technotes/t4-templating.md). An out-of-process add-in carries every library it needs, including
ones the IDE also ships (`OpenDevelopAlwaysCopy`): the add-in SDK otherwise trims those, and the add-in host does not load
from the IDE's folder. Covered by `TextTemplatingExtensionTests` and the two `T4IntegrationTests`.

**Translations** followed, in process: the gettext file type (its in-process `PoLanguageService` registered on the IDE's
registry by a startup command, with `FileType.CompletionTriggerCharacters` for gettext's `#,` flags and quotes), Tools >
Update Translations, and the translator as a `Secondary` document editor for `.po` and culture `.resx` files
(`FileNamePattern`). Its DevFlow actions find the translator's tab and read its model and grid. Covered by the four
translation tests in `GtkDesignerTests`.

### 9. Hosting: one API, in process or out

VS: extensions run out of process by default, talking to the IDE through brokered services; an extension can opt
into in-process hosting with the same API.

OpenDevelop:

- **In process first.** The API ships in process, implemented over the existing services. This is the migration
  path and needs no new process.
- **Out of process next.** The same contracts exposed as brokered services (`Microsoft.ServiceHub.Framework` +
  `StreamJsonRpc`, proven by the experiment above) to an add-in host process, alongside the designer child
  processes we already run. An add-in crash then no longer takes the IDE down.

### 10. Threading foundation

VS relies on vs-threading throughout. OpenDevelop adopts it in the host:

- One `JoinableTaskContext` bound to the UI thread, exposed to host code as `SD.JoinableTaskFactory`.
- `SD.MainThread.InvokeAsync` reimplemented on `SwitchToMainThreadAsync`; new code never calls
  `Dispatcher.Invoke`.
- `JoinableTaskFactory.Run` is the only allowed synchronous wait on async work; the VSTHRD analyzers (already on,
  ~230 warnings today) become errors for new projects.
- New-API add-ins never see JTF: they are async end to end and get no main-thread access, which is what makes
  out-of-process hosting possible.

## Relation to the async twins already added

The `*Async` members added to `SD.*` services (`addin-api-async.md`) are the equivalent of Visual Studio's
first-generation async work: they make the legacy in-process API less blocking. They stay, as the layer the new
API is implemented on in process, and remain supported for legacy add-ins. Their `Task.Run` and
`Dispatcher.InvokeAsync` implementations move to JTF in phase 0.

## Phase 0 (done 2026-12-05)

- One vs-threading assembly: `Microsoft.VisualStudio.Threading` moved from 17.13.2 to 17.14.15, the version of the
  `Microsoft.VisualStudio.Threading.Only` package StreamJsonRpc and Nerdbank.Streams already brought in. Before,
  two packages shipped an assembly with the same name.
- `IMessageLoop.JoinableTaskContext` (default member that throws, so fakes keep compiling) and
  `SD.JoinableTaskFactory`. `DispatcherMessageLoop` creates the single context on the dispatcher thread.
- `DispatcherMessageLoop.InvokeAsync`: the overloads without a priority and those with `DispatcherPriority.Normal`
  run as joinable tasks (`SwitchToMainThreadAsync(alwaysYield: true, token)`, so the callback is still queued when
  the caller is on the main thread, as `Dispatcher.InvokeAsync` did). JTF posts through the dispatcher's
  synchronization context at Normal priority, so other priorities stay plain dispatcher operations; the
  `IMessageLoop` docs say those must not be waited for with `JoinableTaskFactory.Run`.
- `FileService.GetFileContentAsync` switches with `SwitchToMainThreadAsync` and back with
  `await TaskScheduler.Default`; `WpfMessageService`'s async dialogs go through `IMessageLoop.InvokeAsync` (joinable)
  when their dispatcher is the IDE's.
- VSTHRD analyzers on for Base (full package reference): 77 findings in existing code, left as warnings.
  `DispatcherMessageLoop` disables VSTHRD001 file-wide: it is the dispatcher adapter.

Verified: SharpDevelop builds with 0 errors; `AsyncDefaultMembersTests` pass; the IDE started in test mode on
macOS, opened `tests/fixtures/DebugTestApp` (background solution load), opened `Program.cs` and read output
through DevFlow, with no exception in the log. On the real dispatcher: the DevFlow probe `od.threading.jtf-run-probe` runs
`SD.JoinableTaskFactory.Run` on the UI thread over work that goes to the thread pool and back through
`SD.MainThread.InvokeAsync` (no priority, Normal, Normal with a token) and `SD.FileService.GetFileContentAsync`;
`WorkbenchTests.MainThread_JoinableTaskFactoryRunWaitsForMainThreadWorkWithoutDeadlock` asserts it returns within
60 s with every hop on the expected thread (passed, macOS). Not verified: that the same probe deadlocks on the
pre-phase-0 code (no in-place revert was made to show it); whether 17.14.15 reports more VSTHRD001 findings in
`SharpDevelop.csproj` than 17.13.2 did (no baseline build without submodules).

## Phase 1 progress (2026-12-05)

First slice, in process:

- `src/Main/Extensibility/OpenDevelop.Extensibility` (net11.0, no IDE or UI reference): `Extension`
  (+ `ExtensionConfiguration`, `ExtensionMetadata`, `InitializeServices`), `[Contribution]`, `ExtensionPart`
  (`Extensibility`, `InitializeAsync`), `Commands.Command` (`CommandConfiguration`, `CommandPlacement.KnownPlacements`,
  `ExecuteCommandAsync(IClientContext, CancellationToken)`), `OpenDevelopExtensibility` with the `Shell()` area
  (`ShowPromptAsync` with `PromptOptions.OK`/`OKCancel`), and `Hosting.IExtensibilityHost` for the IDE side.
- Host (`src/Main/Base/Project/Extensibility`): `ExtensionCommandFactory` builds one service provider per extension
  assembly from its single `Extension` class and creates commands with constructor injection;
  `ExtensionCommandAdapter` is the WPF command the AddInTree menu runs: it captures the client context on the UI
  thread and runs `ExecuteCommandAsync` as a joinable task on the thread pool, reporting exceptions.
  `SDExtensibilityHost` implements the host over `SD.MessageService`.
- `CommandWrapper.AddInTypeCommandCreator`: a `MenuItem` codon whose `class` is not an `ICommand` is handed to the
  factory, so lazy loading, conditions, shortcuts and analytics of the existing menu system apply unchanged.
  `CallHelper` installs it.

Contributions are generated, not hand-written: `src/Main/Extensibility/OpenDevelop.Extensibility.Build` is a small
tool that an extension project runs after its build by importing `OpenDevelop.Extensibility.Build.targets` (and
referencing the tool project with `ReferenceOutputAssembly="false"`). It loads the built assembly in its own
`AssemblyLoadContext` (sharing the contracts), and writes `$(TargetDir)$(AssemblyName).addin`: identity and name from
the `[Contribution]` `Extension`'s `ExtensionMetadata` (the assembly name without one), a `<Runtime>` import of the
assembly, and one `MenuItem` per `[Contribution]` `Command` placement, with `id` and `class` set to the type's full
name and `label` to `CommandConfiguration.DisplayName`. As in VisualStudio.Extensibility, the configuration properties
are read from an uninitialized instance, so they must not depend on constructor state or injected services. The IDE
still loads the extension lazily from that manifest. `CommandConfiguration.Shortcuts` (VS's name; `Shortcut` is the
one-entry form, and setting both is an error), each a `CommandShortcut` (modifiers and a WPF `Key` name, optionally a
second stroke for a chord), and `Icon` (an IDE image resource name) become the MenuItem's `shortcut`
(`Control|Shift|R, Control|C; Alt|F8`, several separated by ';') and `icon` attributes, so every shortcut is bound, the
first is shown in the menu, and they are listed under Tools > Options > Keyboard Shortcuts like a built-in command's
(`ExtensibilitySampleTests.ExtensionCommand_RunsFromEachOfItsKeyboardShortcuts`). A placement whose `IsToolBar` is true
(`KnownPlacements.StandardToolBar`) becomes a `ToolbarItem` with the icon (required) and the display name as its
tooltip; toolbar buttons create their command through the same `CommandWrapper` hook, so it runs out of process too
(`ExtensionCommand_RunsFromItsToolbarButton`, through the new `od.toolbar.click`). Only the first placement carries
the shortcut, so a command has one key binding. `$(OpenDevelopAddInAttributes)` (`name=value;...`) adds
attributes to the root `AddIn` element, such as `addInManagerHidden=preinstalled` for a shipped add-in.

The first proof was RegExpTk (`src/AddIns/Misc/RegExpTk`, now in the opendevelop-addins repository): a `[Contribution]` Tools menu command opens a floating
Remote UI tool window (pattern, options, input, replacement, a quick-insert menu and a match list), and Show Groups
opens a dialog through `Shell().ShowDialogAsync`. Its `.addin` is generated, its code runs in the add-in host, and the
portable `RegexToolkitEvaluator` is unchanged. One Remote UI limit it found: `{core:Localize}` produces a binding, so
it cannot be a `TargetNullValue`; use a style trigger instead.

API areas beyond `Shell()`, following VisualStudio.Extensibility's names:

- `Documents()`: `OpenDocumentAsync(path)`, `GetOpenDocumentPathsAsync()` (full paths, untitled documents excluded) and
  `GetDocumentTextAsync(path)`, a string snapshot of the editor text (unsaved changes included) or else the file on
  disk. Paths must be fully qualified; no live document or buffer object is handed out.
- `Views().Output.CreateOutputChannelAsync(displayName)`: an `OutputChannel` whose `Writer` (a `TextWriter`, any
  thread, in order) appends to the Output pad category of that name; disposing it stops writes and keeps the text.

The host implements them in `SDExtensibilityHost` over `SD.FileService` and `SD.OutputPad`.
`ExtensibilitySampleTests.ExtensionCommand_ReadsDocumentsAndWritesToTheOutputPad` runs the sample's second command end to end.

Command state: `CommandConfiguration.EnabledWhen` and `VisibleWhen` take an `ActivationConstraint`, data rather than
code as in VisualStudio.Extensibility: `ClientContext(ClientContextKey.Shell.ActiveEditorFileName, regex)`,
`SolutionState(SolutionState.Exists)`, and `And`/`Or`/`Not` (also `&`, `|`, `!`). The generator writes them into
the manifest as native AddInTree conditions around the `MenuItem`: `<ComplexCondition action="Disable">` for
`EnabledWhen`, `action="Exclude"` for `VisibleWhen`, with `<Condition name="ExtensionClientContext" key=".."
pattern=".."/>` (a new evaluator in Base, case-insensitive regex, unknown keys never match) and the existing
`SolutionOpen`. The IDE therefore decides a command's state without loading the extension, and the menu's usual
requery applies. `ExtensibilitySampleTests.ExtensionCommand_EnabledWhenDecidesFromTheActiveEditor` checks that a `.vb`-only
command is disabled and does not run while a `.cs` file is active.

Placements: `CommandPlacement.KnownPlacements` covers the File, Edit, View, Project, Tools and Help menus, the text
editor's context menu (`/SharpDevelop/ViewContent/AvalonEdit/ContextMenu`, the one `CodeEditor` builds), the document
tab's context menu and the Solution Explorer file and project node menus. `AddInManifestGeneratorTests` checks that
every one names a path the IDE's own manifests define (including menus nested as `MenuItem type="Menu"`).

`IClientContext.GetSelectedPathAsync` (VisualStudio.Extensibility has the same member) returns the item a command
was invoked on. The menu passes its caller as the command parameter; `ExtensionCommandAdapter` hands it to the client
context factory on the UI thread, and `SDExtensibilityHost.SelectedPathOf` maps a Solution Explorer node (which
implements Base's `ISelectedPathSource`) to its path and a text editor to its file; any other caller falls back to the
active document. `ExtensibilitySampleTests.ExtensionCommand_SeesTheSolutionExplorerNodeItWasInvokedOn` clicks the sample's
command in the real Solution Explorer context menu of Program.cs while another file is active.

`Settings()`: an extension declares `Setting.Boolean`, `Setting.String` or `Setting.Integer` with a dotted id it
prefixes with its own name, and reads (`ReadEffectiveValueAsync`, the default when nothing or nothing parseable is
stored) and writes (`WriteValueAsync`) it. The host stores the invariant text in the PropertyService under
`OpenDevelop.Extensibility.Settings.<id>`, writing on the main thread because PropertyChanged listeners include WPF
bindings. Settings declared as `[Contribution]` static properties (as in VisualStudio.Extensibility) get one Tools >
Options page per extension: the generator writes an `OptionPanel` codon (`<id>.Settings`, labelled with the
extension's display name) whose `extensionSettings` attribute lists each setting's id, kind, display name and
default, and `OptionPanelDoozer` turns it into an `ExtensionSettingsPanel` the IDE renders itself (a check box for a
Boolean, a text box otherwise), so the extension is not loaded to show the page. The page shows and saves the same
stored text `Settings()` reads, leaves untouched defaults unstored, and refuses to save an integer field that holds
no whole number. `ExtensibilitySampleTests.ExtensionCommand_ReadsAndWritesItsSettings` runs the sample's run counter twice,
reads the count on the sample's page (`od.options.extension-page`, which builds the page from the AddInTree as the
dialog does), saves a new count there (`od.options.extension-page-save`) and sees the extension continue from it.

## Phase 2 progress (2026-12-05): snapshots and batches

`Editor()` follows VisualStudio.Extensibility's editor model in a reduced form:

- `GetActiveTextViewAsync(IClientContext)` returns a `TextViewSnapshot` of the editor showing the document that was
  active when the command was invoked (not whatever is active by the time the command asks): an immutable
  `TextDocumentSnapshot` (path and text), the selection (`TextRange`) and the caret offset; null when that document
  is not open in a text editor.
- `EditAsync(batch => ...)` collects `Replace`/`Insert`/`Delete` edits whose offsets refer to their snapshot, so they
  need no adjusting for each other. The contracts reject overlapping ranges, two insertions at one offset, ranges
  outside the snapshot and two snapshots of one file in a batch. The host (`SDExtensibilityHost.ApplyEditsAsync`)
  checks on the main thread that every document still has its snapshot's text before changing any, throws
  `DocumentChangedException` otherwise, and applies each document's edits in descending order as one undo group.

`Editor().SubscribeAsync(ITextViewChangedListener, filterRegex)` reports text changes of open text editors
(VisualStudio.Extensibility's ITextViewChangedListener, reduced): the IDE watches every text editor's document on the
main thread and reports each file once per burst of changes (the notification is posted at background priority, so
typing or one edit batch becomes one), with only the path crossing the process (`textChanged`). The extension side
takes a `TextViewSnapshot` when it delivers the change (`TextViewChangedArgs.After`, null once the file is closed),
so a snapshot may already include later edits; the listener compares it with what it saw before. It reports no
edit ranges. `ExtensibilitySampleTests.ExtensionCommand_ReceivesTextChanges` types into a scratch file under the sample's
listener.

`ExtensibilitySampleTests.ExtensionCommand_EditsThroughSnapshotsAndBatches` runs the sample's edit command on a scratch file:
insert, a rejected stale batch, and a restoring delete.

`Workspaces().GetRecentSolutionsAsync()` lists the recently opened solutions and projects (most recent first) and
`OpenSolutionAsync(path)` opens one in place of the open solution, returning whether it opened; the host starts the
load on the main thread through `SD.JoinableTaskFactory`. The load posts its own main-thread work, so a caller that
blocks the main thread on the command never sees it finish: `ExtensibilitySampleTests.ExtensionCommand_OpensTheMostRecentSolution`
starts the sample's command with `od.menu.start-path`, as a menu click does, not `od.menu.invoke-path`.

`Workspaces().SubscribeAsync(ISolutionEventsListener)` reports a solution opened or closed and a project added to or
removed from the open solution (`SolutionEventArgs`: kind, solution path, project path). The host follows
`SD.ProjectService.CurrentSolutionChanged` and the current solution's `Projects` collection on the main thread; the
events are delivered in order on the thread pool by the same queue as document events (`OrderedEventSubscription`),
and cross the process as the `solutionEvent` notification. A listener takes a new snapshot to see the solution as it
is. `ExtensibilitySampleTests.ExtensionCommand_ReceivesSolutionEvents` closes and reopens the fixture solution under the
sample's listener; `ExtensionCommand_ReceivesProjectRemovedAndAdded` unloads and reloads the fixture project, which replaces it in the
solution's `Projects` collection, and sees it removed, then added.

`Workspaces().GetSolutionAsync()` returns a `SolutionSnapshot` (file path and `ProjectSnapshot`s with name, file
path, language, assembly name and file items with their MSBuild item type), copied on the main thread from
`SD.ProjectService.CurrentSolution`, or null without a solution. This settles the query-API open question for now:
fixed snapshot DTOs first; an expression-based projection like VisualStudio.Extensibility's project query can be added
later on top without breaking them. `ExtensibilitySampleTests.ExtensionCommand_ReadsTheSolutionSnapshot` lists the fixture
solution's project.

Workspace updates: `Workspaces().UpdateAsync(batch => batch.AddFile(project, file, itemType).RemoveFile(project, file), ct)`
takes full paths. The host (`SDExtensibilityHost.UpdateWorkspaceAsync`) validates the whole batch before changing
anything (`PlanWorkspaceChanges`: unknown project, a missing file to add, and the removal of a file an SDK-style
project's implicit globs include - any file under its directory - all throw; no-ops are dropped), then adds or removes
the items on the main thread and saves each touched project once. Removing an explicit item outside an SDK-style
project's directory works; writing a `Remove` directive for a globbed file is not supported.
`ExtensibilitySampleTests.ExtensionCommand_UpdatesTheWorkspaceThroughBatches` adds and removes a file on an isolated copy of the
sample app and checks a globbed removal is rejected.

Change subscriptions: `Documents().SubscribeAsync(IDocumentEventsListener, filterRegex)` (VisualStudio.Extensibility's
listener shape, reduced to opened, closed and saved, with default interface members so a listener implements only
what it needs) returns an `IDisposable`. The host forwards `Workbench.ViewOpened`/`ViewClosed` and
`FileUtility.FileSaved` to a sink without waiting; the contracts filter (case-insensitive regex on the full path),
queue and deliver them on the thread pool one at a time per subscription, in order, and hand a listener's exception to
`IExtensibilityHost.ReportError` (logged) without dropping later events. `ExtensibilitySampleTests.ExtensionCommand_ReceivesDocumentEvents`
opens, saves and closes a scratch file and checks the three events arrive in that order.
Later (2026-12-07) the listener gained the rest of VS's members: `SavingAsync` (`FileUtility.FileSaving`, raised by
`ObservedSave` before it writes), `RenamedAsync` with `RenamedDocumentEventArgs(FilePath, OldFilePath)`
(`FileService.FileRenamed` for files; a rename passes the filter when either name matches), and `ShownAsync`/`HiddenAsync`
(the workbench's active view content: the previous document is hidden, then the new one shown). The host sink gained an
overload with the old path (`SubscribeDocumentEventsAsync(Action<kind, path, oldPath?>)`, a default member forwarding to
the old one, so other hosts keep compiling), carried by the `documentEvent` notification. A contributed text view
listener sees a rename as the old view closing and the new one opening. The integration test now also checks saving,
shown and hidden; renames are checked over the wire in `ExtensibilityRemotingTests`.

Verified: SharpDevelop builds with no new warnings in these files; `ExtensionCommandFactoryTests` (5) pass:
injection, single initialization, client context, prompt through the host, exception reported, WPF command path.
End to end: `tests/OpenDevelop.ExtensibilitySample.AddIn` is a test-only add-in on the new API (one `Extension`
with a service, one `Command` that reads the active document and shows two prompts), loaded by the integration
fixture with `-addindir` for that class only. `ExtensibilitySampleTests.ExtensionCommand_RunsFromTheMenuThroughTheNewApi` runs its `MenuItem`
through `CommandWrapper` (DevFlow `od.menu.invoke-path`, which waits with `JoinableTaskFactory.Run` on the UI thread)
and checks the recorded prompts (`od.test.suppressed-dialogs`): passed on macOS. Not covered: a real mouse click on
the menu item (the run used the same command creation, not the WPF menu).

## Phases

0. **Threading foundation.** `JoinableTaskContext` in the host, `SD.JoinableTaskFactory`, `SD.MainThread` on JTF,
   VSTHRD errors for new code. Re-base the async twins on it.
1. **In-process `OpenDevelop.Extensibility`.** `Extension`, DI, `[Contribution]` attributes and manifest
   generation in `OpenDevelop.Addin.Sdk`, `Command` + `ActivationConstraint`, `Shell()` prompts, `Settings()`.
   Port one small in-repo add-in as the proof. (Done: RegExpTk.)
2. **Snapshots and batches.** `Workspaces()` query/update API over the project service; `Editor()` edit batches
   with version checks; change subscriptions.
3. **Out-of-process host.** Brokered-service contracts for phases 1-2, an add-in host process, crash isolation.
4. **Remote UI.** Tool windows as XAML plus a data context rendered by the IDE.

## Phase 3 progress (2026-12-05): the transport

`OpenDevelop.Extensibility.Remoting` serves `IExtensibilityHost` over StreamJsonRpc. In the IDE,
`ExtensibilityHostServer.Start(host, stream)` exposes the real host through `IExtensibilityHostRpc`; in the extension
process, `RemoteExtensibilityHost.Connect(stream)` is an `IExtensibilityHost` that forwards every call, so the API
areas run unchanged. Live objects become ids: an output channel is an id plus one-way `WriteOutput` notifications; a
document subscription uses an id the extension picks and registers first, events come back as the `documentEvent`
notification, and the IDE disposes every subscription when the connection drops. The documented exceptions
(`DocumentChangedException`, `FileNotFoundException`, `NotSupportedException`, `ArgumentException`) travel as error
code -32050 with an `ExtensibilityRpcFault` and are thrown again as the same type; cancellation uses StreamJsonRpc's
own. `ExtensibilityRemotingTests` runs the areas across an in-memory duplex stream.

The add-in host process: `ExtensionProcessHost.StartAsync(hostExecutable, extensionAssembly, host)` creates a
current-user named pipe, starts `OpenDevelop.Extensibility.AddInHost --pipe <name> --assembly <path>`, and serves the
IDE's host on the connection (a process that exits before connecting fails the start with its exit code). The process
loads the extension into the default load context, so it shares the host's copy of the contracts, and
`ExtensionProcess` serves `IExtensionProcessRpc.ExecuteCommandAsync(commandType, activeDocumentPath, selectedPath)` on
the same connection: one service provider from the assembly's `Extension`, each command created through it once and
initialized before its first run, and a client context of the values the IDE captured at invocation. A crash ends
`Completion` and fails pending calls without touching the IDE. `ExtensionProcessHostTests` starts the real process on
the sample extension.

A platform that cannot start processes registers an `IExtensionProcessStarter` among the IDE's services before the
command factory is created. It starts a host its own way, for example `ExtensionProcess.RunAsync` in a web worker, and
returns `ExtensionProcessHost.Connect(stream, host, owner)`. Its `CanStart` replaces the check that the add-in host is
deployed next to the IDE.

Activation: like VisualStudio.Extensibility, an extension runs out of process unless its
`ExtensionConfiguration.RequiresInProcessHosting` is true (read from an uninitialized instance, so deciding runs none
of its code). The IDE still resolves the command's type from the generated manifest, but `ExtensionCommandFactory`
then hands an out-of-process command to the add-in host: one process per extension assembly, started on its first
command with the running runtime's `dotnet` and started again on the next command after it exits or crashes; the
client context is captured as values at invocation. `SharpDevelop.csproj` deploys the host to `ExtensibilityHost/`
next to the IDE, as it does `RoslynHost/`; without it extensions run in process and the log says so.
The host calls a remote command makes arrive on JSON-RPC threads, outside the command's joinable task, so the IDE runs
them through `JoinedExtensibilityHost` (a `JoinableTaskCollection`) and joins that collection while the command runs:
a caller that blocks the main thread on the command (DevFlow's `od.menu.invoke-path` uses `JoinableTaskFactory.Run`)
would otherwise deadlock on the first call that needs the main thread. The sample now runs out of process, so every
`ExtensionCommand_*` integration test exercises this path; `od.menu.invoke-path` reports `hosting`.

## The IDE's own add-ins use tool windows (2026-12-10)

The add-ins' pads are `[Contribution]` `ToolWindow`s now and `HostContribution.Pad` is obsolete (`OD0001`); only the IDE's
own pads still use it. What made that possible:

- `ToolWindowConfiguration.Icon` and `Category` ("Main" lists it in the View menu, "Debugger" in Debug > Windows).
- `WpfControlWrapper.InitiallyFocusedControl`, and `ExtensionToolWindowPad.GetService` asks the wrapped control, so the
  edit commands reach a wrapped control that implements the IDE's clipboard or undo interfaces.
- `PadPaneModel`: every `<Pad>` without a tool pane of its own is a pane of `DockWorkspace`, so an extension's tool window
  is saved and restored with the layout. `AvalonPadContent`, which docked pads beside the workspace, is gone. Its content id
  is the class name; a saved layout with the old short id ("CallStackPad") still finds it. An old pad class that adds its own
  `ToolPaneModel` through `IPaneModelHost` replaces the pane.

The content of a migrated tool window is a plain class with an `Instance` (`WatchPadViewModel`, `TerminalPaneModel`,
`UnitTestsPadContent`), which the add-in's commands use directly. They no longer cast `PadDescriptor.PadContent`.

## Document editors over streams (2026-12-10)

The add-ins' own display bindings became `DocumentEditor` contributions, and `HostContribution.DisplayBinding` is obsolete
(`OD0001`). What they needed:

- `UsesStreams` (in process only): the editor's control, wrapped by `WpfControlWrapper`, implements Base's
  `IDocumentStreamControl` (`Load`, `Save`, `Changed`) instead of working on the document's text. For binary files and for
  controls that own their model (hex, resource, icon-like editors, the XML tree, the report designer). A `Load` that throws
  shows its error instead of the control, and saving then writes the bytes back unchanged.
- `IsDefault = false` with `DocumentEditorConfiguration.AnyFile`: the editor is only offered by Open With.
- `ExtensionEditorView` forwards `GetService` to the wrapped control, so undo, clipboard, toolbox and property handlers on
  the control work. Commands find the active control with `SD.GetActiveViewContentService<T>()`; the active view type in the
  client context is the editor class's full name.

Still under the pragma: the IDE's own views and bindings in `WorkbenchContributions`, `AvalonEditExtension`, and ILSpy's
assembly binding, which hands the file to the hosted ILSpy instead of showing a document. `AbstractViewContent` is not
obsolete: it is the in-process base of a `Designer.View`.

## The static services are obsolete (2026-12-10)

The static classes `MessageService`, `PropertyService`, `FileService` and `ProjectService` only forwarded to the services
behind `SD`, and an extension has a better entry point for each, so they are obsolete (`OD0001`):

| Static class | In an extension | In code that runs in the IDE's process and has no `Extensibility` |
|---|---|---|
| `MessageService` | `Extensibility.Shell().ShowPromptAsync` | `SD.MessageService` |
| `PropertyService` | a `[Contribution] Setting` and `Extensibility.Settings()` | `SD.PropertyService` |
| `FileService` | `Extensibility.Documents()` | `SD.FileService` |
| `ProjectService` | `Extensibility.Workspaces()` | `SD.ProjectService`, `project.Items` |

The IDE and the add-ins moved to the `SD` services, which are the in-process service layer (what `IVs*` services are to an
in-process VisualStudio.Extensibility extension) and stay. The assemblies below `ICSharpCode.SharpDevelop` (Core.WinForms,
Core.Presentation, Designer.Presentation) cannot reach `SD` and still use the static classes.

## Workspace updates, builds and launches (2026-12-11)

`Workspaces()` covers what VS's project query API (`Microsoft.VisualStudio.ProjectSystem.Query`) offers an extension, in its own
shape: snapshots to read, one `UpdateAsync` batch to change, and methods for what runs (`BuildAsync`, `RebuildAsync`,
`CleanAsync`, `RunAsync`, `DebugAsync`, `ReloadProjectAsync`, `UnloadProjectAsync`). The types are in `WorkspaceActions.cs` and
`Workspaces.cs`; the IDE's side is `SDExtensibilityHost.Workspace.cs`.

- A batch is checked whole (`PlanWorkspaceChanges`, then `WorkspaceUpdate.Check`) before the first change. The check sees the
  solution as it is before the batch; only launch profiles and added or removed files are followed through it. A failure of the
  disk during the second half is not rolled back.
- A new file is written first, then the project is evaluated again, and an item is added only when no wildcard includes the file.
- Removing and renaming projects comes last in a batch, because the project object is replaced.
- Builds and launches ask for workspace trust and fail while a build or a debug session runs; they do not ask the user to stop it.
- `SolutionEventKind.ProjectChanged` is raised once per project when the main thread is idle, however many items changed. It
  refreshes `TrackProjectsAsync`.
- The command classes `BuildProject`, `Build`, `Rebuild`, `Clean`, `Execute` and their variants are obsolete (`OD0001`) as a way
  to build or start something. They remain the IDE's own menu items.
- A snapshot describes the active configuration. `GetProjectConfigurationAsync` evaluates another configuration, platform or
  target framework on request, because each of them costs an MSBuild evaluation.
- A batch can change one configuration. `SetConfigurationProperty` edits only the property groups of that configuration or
  platform (`MSBuildBasedProject.SetPropertyIn`); the older `SetProperty` overloads move a property between storage locations,
  which can lose a value that another configuration has. `SetFileMetadata` writes an `Update` item for a file that a wildcard
  includes.
- An SDK-style project has the configurations and platforms of its `Configurations` and `Platforms` properties, or the SDK's
  defaults, and those its conditions name. Adding or removing one writes these properties.
- Snapshots also give the solution's and solution folders' GUIDs, the files outside a project's directory, the launch profile
  types the IDE can start (only `Project`), and where an assembly reference was found. `Resolved` looks at the hint path and the
  project folder only, without a build, so a framework assembly reads as unresolved.
- When an SDK-style project declares no `Configurations` or `Platforms` itself, the evaluated value is used, so a
  `Directory.Build.props` that sets them counts.
- `IProjectSnapshot.PropertyPages` describes properties in VS's format: pages, categories, types, allowed values, storage. The
  .NET SDK does not ship the XAML rules of VS's own pages, so the IDE keeps its own in `data/projectrules`, one per Project
  Options page, written from the properties those pages edit; the IDE does not build its pages from them, so a page that
  starts editing a new property needs the rule updated too. A project adds its `PropertyPageSchema` items whose `Context`
  includes `Project` (the Razor SDK's, for example). Parsed rules are cached by file and time. Visibility conditions,
  `DependsOn` and editors are not read.
- References of every `ReferenceType` are in `AssemblyReferences`: COM references with their type library, and native
  (manifest) references; `AddComReference` and `AddNativeReference` add them, `RemoveAssemblyReference` removes any of them.
  A COM reference added in a session is a plain item until the project loads again, so the snapshot reads its metadata.
- Launch profiles are described by `data/launchprofilerules/<commandName>.xaml` (only `Project`), which lists the keys the IDE
  and the ASP.NET Core page read. `RuleResults` lists the evaluated items of each rule whose data source names an item type;
  there is no design-time build, so target results are not included.
- Members that are constant in OpenDevelop say so rather than being left out: `IsDeployable` (no deploy step),
  `IsMiscellaneousFilesProject` (no such project), `IsProjectFileSearchable`.
- `vs-extensibility-apigap` reports ProjectQuery at 100 %.

## Phase 4 progress (2026-12-05): Remote UI tool windows

A `[Contribution]` `ToolWindow` (VisualStudio.Extensibility's shape) has a `ToolWindowConfiguration` (title and a
`ToolWindowPlacement`: Left, Right, Bottom or Floating) and returns a `RemoteUserControl`: a XAML string plus a data
context. The generator turns each tool window into a `<Pad>` codon (a floating one gets `defaultPosition="Right,
Floating"`; `DefaultPadPositions.Floating` is new and makes `PadPaneModel` float the pad after docking it, so it
returns to the right when docked again). `PadDescriptor.AddInTypePadCreator` lets the IDE create the pad's content:
`ExtensionToolWindowPad` asks `ExtensionCommandFactory.CreateToolWindowAsync` for a session off the UI thread, then
parses the XAML with the IDE's own XAML reader (so only framework types are allowed and no extension code is loaded)
and binds it. `Shell().ShowToolWindowAsync<T>()` shows it; the workbench cannot show a pad without activating it.

Data contexts are `NotifyPropertyChangedObject`s with `AsyncCommand`s; the contracts stay free of WPF
(`INotifyPropertyChanged`, `ICommand`). In process, the XAML binds to the extension's object. Out of process,
`DataContextMirror` in the add-in host copies the data context as an object graph (`CreateToolWindowAsync`): value
properties (strings, numbers, booleans), nested `INotifyPropertyChanged` objects, `INotifyCollectionChanged` lists and
command names, each object and collection under its own id (a later reference to a known one sends only the id). It
applies the IDE's writes to an object's value properties without echoing them (`SetDataContextValueAsync`), runs
commands (`InvokeDataContextCommandAsync`) and reports the extension's own changes (`dataContextChanged` for a
property, with a full description of a replacing object; `dataContextCollectionChanged` for an add, remove, replace,
move or reset; `dataContextCommandChanged` when the extension sets an `AsyncCommand.CanExecute`, a settable property as
in VisualStudio.Extensibility; the description lists the disabled ones in `DisabledCommands`). A command's button is
disabled while the extension disables it and while an execution runs. The IDE binds to `RemoteDataContext.RemoteObject`s, property bags exposed through
`ICustomTypeDescriptor`, and to `ObservableCollection`s it keeps in step. Not an `ExpandoObject`: WPF binds to dynamic
objects only through its optional PresentationFramework-SystemCore assembly, which the LibreWPF payload does not ship,
so such bindings render empty without an error. Closing the pad closes the remote tool window. When the add-in host
process ends (`ToolWindowSession.Ended`), the pad creates the tool window again, which starts a new host; after
`ExtensionToolWindowPad.MaxRestarts` restarts in a row, each within `StableAfter` (30 s) of rendering, it shows an
error instead. The new tool window starts from a fresh data context: state the old process held is lost. A command
parameter crosses as a `RemoteValue`: a plain value, or an object or collection of the data context by id, which the
command receives as the extension's own instance (`CommandParameter="{Binding Details}"`); anything else, such as a UI
element, arrives as null.
`ToolWindowPlacement.Document` puts a tool window in the document area, as a tab beside the open files (the Start
Page's place). The generator lists it as a `DocumentWindow` codon under `/OpenDevelop/Extensibility/DocumentWindows`
instead of a pad; `ShowToolWindowAsync` falls back to that list and opens an `ExtensionDocumentView` (selecting the
open one if there is one), a view content that owns an `ExtensionToolWindowPad` as its renderer, so the content,
commands, restart and the DevFlow actions are the same (`od.extension-tool-window.read` reports `document`).
`ExtensibilitySampleTests.ExtensionCommand_ShowsADocumentWindow` shows the sample's page twice and runs its command.
Dialogs use the same rendering: `Shell().ShowDialogAsync(content, title, DialogOption, ct)` returns a `DialogResult`
(`OKCancel`: OK, or Cancel when the window is closed; `Close`: None). `ExtensionDialog` is a modal window owned by the
main window with the extension's XAML above the dialog's own buttons (`OKButton`, `CancelButton`, `CloseButton`).
Out of process the extension's data context stays in the add-in host: `RemoteExtensibilityHost` mirrors it under a new
id, sends its description with the `ShowDialogAsync` call, and releases it when the call returns; the IDE binds a
`RemoteDataContext` that `ExtensionCommandFactory` installs as the connection's `DialogDataContextFactory`.
`ExtensibilitySampleTests.ExtensionCommand_ShowsADialog` starts the sample's dialog command without waiting for it
(`od.menu.start-path`), types into the dialog, runs a data context command and clicks OK through DevFlow
(`od.extension-dialog.read/click/set-text`), then reads the result from the Output pad.
`ExtensibilitySampleTests.ExtensionCommand_ShowsARemoteUiToolWindow` shows the sample's floating tool window, clicks its button
(checking a nested object and a list it updates), types into its text box, checks that Reset is enabled only while the
count is not 0, passes a nested object as a command parameter, then ends the add-in host and checks that a fresh tool window
replaces it through DevFlow (`od.extension-tool-window.read/click/set-text`).

## Migrating every legacy add-in (decided 2026-12-05)

The owner decided that all legacy add-ins move to `OpenDevelop.Extensibility`. RegExpTk and StartPage are done. The inventory
below (2026-12-05) counts the AddIn-tree codons each manifest declares; it decides the order, because an add-in can
move only when the API covers every extension point it uses.

**Scope.** 36 manifests belong to add-ins that `OpenDevelop.Mvp.slnx` builds. 18 more are in `src/AddIns` but not
built (CodeAnalysis, MachineSpecifications, the Profiler front end, SourceAnalysis, AspNet.Mvc, CppBinding, VBBinding,
WixBinding, DesignerCanvas, HexEditor, ResourceEditor, AddinScout, AndroidDeviceManager, AndroidSdkManager,
FiletypeRegisterer, HelpViewer, Reporting, UsageDataCollector). The owner decided to leave those alone: they are
neither migrated nor deleted, and the migration covers the 36 built (modernized) add-ins.

**Extension points the API lacks**, each a new area (VisualStudio.Extensibility's counterpart in brackets):

| Codon | Used by | Plan |
|---|---|---|
| `Class` under `/Autostart`, `Service` | DeviceManager, Terminal, Debugger, UnitTesting, ... | activation on startup or on an event (`ActivationConstraint` on the extension) |
| `OptionPanel` with custom UI | most | Remote UI options pages; `Settings()` already covers plain values |
| `Pad` with native controls | Terminal, Debugger, Chat, ContainerManager | Remote UI where the content is data; in-process hosting with a native control otherwise |
| `DisplayBinding` (custom editors) | designers, ILSpy, IconEditor, SettingsEditor, ClassDiagram | an editor provider contribution (VS: custom editors are in-process only) |
| `LanguageBinding`, `ProjectBinding`, `Parser`, `CodeCompletionBinding`, `TextEditorExtension`, `SyntaxMode` | CSharp, Xaml, Xml, Css, Html, TypeScript, Blueprint, FSharp bindings | `LanguageServerProvider` (VS: LSP) for language features; syntax modes and TextMate grammars as declarative contributions |
| `FileFilter`, `TemplateFile`, `CustomTool`, `TestFramework`, `BrowserSchemeExtension`, `SchemaFileAssociation` | several | declarative contributions, one at a time |

**Order.** (1) Add-ins that need only commands, tool windows, dialogs and settings: StartPage, CodeQuality,
SearchAndReplace's commands, Chat, ContainerManager. (2) Autostart/activation, then DeviceManager and the Android
managers' successors. (3) Options pages with Remote UI. (4) Language servers: the small bindings (Css, Html,
TypeScript, Blueprint) first. (5) Editor providers and in-process hosting for the designers, ILSpy, AvalonEdit,
CSharpBinding, Debugger and UnitTesting, which are the IDE's own features and stay in process
(`RequiresInProcessHosting`). Each step ports one add-in in a reviewed commit with its tests, as RegExpTk did.

**StartPage (done).** The page is a `ToolWindowPlacement.Document` tool window. View > Start Page is a command with
`RunWhenNothingIsLoaded`, which the IDE also runs at startup when nothing opens. The page's solution listener closes
it through `Shell().CloseToolWindowAsync` as soon as a solution starts to load (`OpeningAsync`), as in Visual Studio. A file
or solution opened while the page's process is still starting cancels the startup command, so the page does not cover it. Open/New Solution go through
`Shell().ExecuteCommandAsync`, a recent entry is forgotten through `Workspaces().RemoveRecentSolutionAsync`, and the
containing folder opens in the system file manager from the add-in host. Images an extension ships work in Remote UI:
the data context gives each one as a `file:///` URI of a file next to the add-in, and the IDE on the same machine loads
it. It must be a URI, not a path: on macOS and Linux a path such as `/Users/...` is taken as a relative URI into the
IDE's own resources and shows nothing. Differences from the legacy page:
- the menu item is placed at the end of the View menu, with no separator (the generator has no `insertafter`);
- the unbuilt UsageDataCollector's `/SharpDevelop/ViewContent/StartPage/Items` extension path is gone;
- the recent list's columns are not sortable;
- recent names are not links: an entry opens on double-click or Enter.

**Remote UI selection.** A binding can set an object property of the data context to another of its objects, or to
null, such as `SelectedItem="{Binding SelectedChoice}"` on a list. The mirror lists such properties in
`RemoteObjectDescription.References`: writable, and neither a plain value, a list nor a command. The IDE sends the
chosen object's id (`SetDataContextReferenceAsync`), and the extension receives its own instance. Chat's session list
needs this.

**Startup activation (step 2).** `CommandConfiguration.RunAtStartup` runs a command once at every startup. It stands
in for a legacy `/SharpDevelop/Autostart` codon. The generator lists the command under
`/OpenDevelop/Extensibility/Startup`, and `WorkbenchStartup` runs that path once the main window has rendered. It is
not `/SharpDevelop/Autostart` itself, because that path runs in `CoreStartup` before the workbench and its main-thread
message loop exist, and the extension command factory needs both. `RunWhenNothingIsLoaded` (the Start Page) is the
same mechanism under `/SharpDevelop/Workbench/AutostartNothingLoaded`.

**After the Start Page, step 1 has no add-in left.** The other candidates turned out to need more than commands and
Remote UI windows:
- SearchAndReplace has an `/SharpDevelop/Autostart` class, which step 2 now covers.
- SearchAndReplace adds result-pad factories and text editor extensions.
- CodeQuality draws its dependency matrix itself (`OnRender`, `IScrollInfo`) and uses `SharpTreeView`, which is step 5
  (in-process hosting with native controls).

**Chat is an extension.** `src/AddIns/Misc/Chat` is a `net11.0` extension running in the add-in host, where it
starts the OpenCode, Codex and Claude Code CLIs. It needed these IDE features first, each added to the API:
- `{core:MarkdownConverter}` and `core:ScrollBehavior` (StickToEnd, ItemIndex), so the view has no code-behind;
- clipboard, terminal, folder picker and workspace trust (`Shell()`, `Workspaces().IsTrustedForAsync`);
- Remote UI selection (above).

The view model holds only mirrorable types: `AsyncCommand`s with `CanExecute` recomputed from predicates,
INotifyPropertyChanged rows that expose strings, and observable collections. Grouping by project is a
`CollectionViewSource` in the XAML. The view is laid out like VS Code's chat view (icon tool bar, history hidden until
toggled, prompt box with send and stop) and ships as an embedded XAML resource. Differences from the legacy pad:
- its settings moved from `Chat.*` properties to extension settings (`OpenDevelop.Extensibility.Settings.Chat.*`), so
  the chosen provider and the all-projects choice start from their defaults once;
- it follows the solution through `ISolutionEventsListener` (Opened, Closed), not `CurrentSolutionChanged`, so a
  change of the current project alone no longer moves it;
- the menu item has no `insertbefore` and the pad has no category or default hidden state (the generator has neither);
- the CLIs start with `System.Diagnostics.Process` instead of the IDE's `ProcessRunner`.

Known issue: showing the history with about a hundred sessions trips a ProGPU PathAtlas overflow in LibreWPF
0.1.0-preview.69.92.1 (a renderer bug, fixed separately in openavalon).

**Container Manager is an extension.** Its code-built pad became a Remote UI window (`Views/ContainersView.xaml`): the
pad tool bar is a `ToolBar` of icon buttons bound to `AsyncCommand`s that enable with the selection, the two lists
are a `TabControl` with icon tabs, the rows' state icon is a `DataTrigger`, and the selected container and image are
Remote UI references. The New Container, Pull and Build forms are one Remote UI dialog (`FormData`, with the
live command preview), Inspect is a read-only dialog, and Delete Image asks through `ShowPromptAsync`. Differences:
- the `od.containers.*` DevFlow actions are gone (they ran in the IDE process); tests use `od.extension-tool-window.*`;
- the menu item sits in `/SharpDevelop/Workbench/MainMenu/Tools` rather than the included `/SharpDevelop/Workbench/Tools`
  list, and the window has no hidden-by-default state;
- Build's context directory starts at the solution's folder, not the current project's, and the build output is no
  longer written to the IDE log;
- shells and log followers start in the user's home folder.

**Device Manager is the first in-process extension** (`RequiresInProcessHosting = true`). Its dialog is a WPF window
from Designer.Presentation, owned by the main window, and it shares `DeviceService.Default` with the designers, so it
stays in the IDE process and keeps its project references (with `Private="false"`). Tools > Device Manager is a
`Command` that shows the dialog on the main thread, and a `RunAtStartup` command replaces the Autostart codon that
loaded the assembly so DevFlow finds the `od.devices.*` actions, which are unchanged. To load such an extension's types,
the manifest generator also resolves assemblies from the project's `ProjectReference` outputs (passed by the build
targets in `OPENDEVELOP_EXTENSION_REFERENCES`); framework and package reference assemblies are left out, as they
cannot be loaded for execution. Like Container Manager, its menu item moved to `/SharpDevelop/Workbench/MainMenu/Tools`.

**Android SDK Manager** follows the same pattern: an in-process extension whose Tools command shows its WPF window on
the main thread, with a `RunAtStartup` command that loads the assembly for the unchanged `od.androidsdk.*` actions.

**Android Device Manager** is in process too: its only contribution is a `RunAtStartup` command that registers the
Android provider with `DeviceService.Default`. It now runs once the main window has rendered rather than with the
legacy Autostart codons, which is still before any startup solution or file opens.

**Language bindings, ILSpy and Package Management are in-process extensions.** These ports added several host
contributions:
- `FileType.UsesRoslyn`;
- `HostContribution.Service`, `Parser`, `UrlDisplayBinding`, `TextEditorExtension`,
  `ProjectTemplateCommand` and `OptionsPanel`;
- `ProjectLanguage.TemplateSubcategories`;
- toolbar `order` and `separatorBefore`;
- the read-only `ClientContextKey`s for projects and solutions.

Each one covers a host extension point that the add-in used to fill through its own `.addin`.

### Extension points owned by add-ins (decided 2026-12-06)

Most add-ins still to port (ResourceToolkit, UnitTesting, Debugger, XmlEditor, AvalonEdit.AddIn and, through
UnitTesting, CodeCoverage) do more than fill the IDE's extension points. They define their own: AddIn-tree paths that
other add-ins extend (UnitTesting's test frameworks, which MachineSpecifications fills), doozers, and condition
evaluators. The API has no concept for any of these.

VisualStudio.Extensibility has none either. Its documentation shows the following design (checked 2026-12-06):
- **Fixed contribution kinds.** An extension contributes only the kinds the SDK defines. Nothing lets an extension
  declare a contribution kind or placement for other extensions to fill.
- **Self-contained menus and toolbars.** A `MenuConfiguration` or `ToolbarConfiguration` lists its whole content in
  `Children`, in display order, nested menus included. It is placed on the host's known placements, and no other
  extension can insert into it.
- **Host-defined constraints only.** `ActivationConstraint` is built from the host's factories (`ClientContext` with a
  key and a regex, `SolutionState`, ...) combined with `And`, `Or` and `Not`. An extension cannot register an
  evaluator. Any other state is checked by the command when it runs.
- **Sharing between extensions goes through service contracts.** The SDK's dependency injection is private to one
  extension. Extensions share functionality through brokered services: an interface assembly, typically shipped as a
  NuGet package, that the provider implements and the consumer acquires through a service broker, with
  `ServiceAudience` limiting who sees it.
- **Mixed mode for everything else.** In-process extensions keep using the old SDK's MEF exports and imports, which is
  how the editor's deep extension points (taggers, classifiers) are still provided.

The migration follows that design:
1. **No API for extension-owned extension points, doozers or condition evaluators.** Using a raw AddIn-tree path in
   an extension would undo what the API is for.
2. **Add-ins that provide deep IDE extension points stayed legacy at first.** These were Debugger, XmlEditor and
   AvalonEdit.AddIn, the counterpart of VS keeping MEF for the editor. A closer look found that nothing else extended
   their paths, so ResourceToolkit, XmlEditor, AvalonEdit.AddIn and the Debugger were ported on 2026-12-06; their paths
   became lists in their code, context menus they own, or a service contract where other extensions are meant to
   contribute.
3. **Collaboration between add-ins becomes an in-process service contract.** One example is a test framework
   contributed to UnitTesting:
   - the owner publishes an interface;
   - other extensions contribute implementations of it;
   - the owner discovers those implementations.

   This is planned as a new contribution, modelled on brokered services but limited to the IDE process. UnitTesting's
   test frameworks are its first user; CodeCoverage and MachineSpecifications follow.
4. **Custom conditions become `ClientContextKey`s.** When several add-ins need the same state, the IDE adds a
   `ClientContextKey` for it (as it did for read-only projects). Otherwise the command checks the state when it runs.

**Forms Designer is an in-process extension (2026-12-06).** Its manifest declared menu paths of its own, but they were
private: only its designer view showed them. VS has the same split. A menu's content is declared with its owner, and
commands that act on the IDE's objects stay in process. The port added these:
- `CommandPlacement.ContextMenu(id)`: a context menu the extension owns and shows itself (under
  `/OpenDevelop/Extensibility/ContextMenus/<id>`). It is not an extension point for others.
- `CommandPlacement.KnownPlacements.MainMenu`, and these optional `Submenu` parameters: `insertBefore`,
  `insertAfter`, `visibleWhen`, `order` and `separatorBefore`. Together they give a top-level menu shown only for
  one view, such as Format.
- `ClientContextKey.Shell.ActiveViewType`: the full type name of the active view. It replaces the `WindowActive`
  condition.
- `HostContribution.MenuCommand`: a WPF `ICommand` of the IDE's model, so it can enable itself. With `checkBox` it
  is an `ICheckableMenuCommand`.
- `HostContribution.MenuItemBuilder`: an `IMenuItemBuilder` whose items are known only at run time, such as
  designer verbs.
- `HostContribution.HostCommandItem`: the IDE's own Cut, Copy, Paste and Delete commands in an extension's menu.

The generator now sorts every menu and submenu, not just toolbars, by the items' Order. A submenu takes its own
`order`.

Differences from the legacy add-in:
- The side bar's Customize Side Bar item is gone. Its class was already excluded from the build.
- The options group has no `insertafter`. It is listed with the other extension groups.

**Unit Testing and Code Coverage are in-process extensions (2026-12-06).** CodeCoverage had to move with UnitTesting:
it used UnitTesting's `RunningTests` condition, and an unknown condition name fails the whole add-in tree. The port
added these:
- `HostContribution.ServiceContract(contract, implementation)`: the extension implements a public interface as an
  IDE service (`/SharpDevelop/Services`, resolved by `SD.GetService`). This is how other extensions reach
  `ITestService`.
- `HostContribution.ContractImplementation(contract, implementation)`: one implementation of a contract that another
  extension owns. The owner reads them with `ContractImplementationsPath(contract)`. UnitTesting reads its
  `ITestFramework`s this way; the `TestFramework` doozer and its descriptor are gone.
- `HostContribution.TreeNodeFactory(type)`, and `Pad(..., toolPane:)`. The tool pane model is named on the pad's
  codon because a startup command runs after the pads are laid out.
- `MenuCommand` on a toolbar (an icon is required), with `enabledWhen`, `insertBefore` and `insertAfter`.
  `MenuItemBuilder` also takes the insert ids.
- `CommandPlacement.ToolBarDropDown`: a drop-down button whose items are menu commands.
- `KnownPlacements.UnitTestsToolBar`, `TestMenu` and `EntityContextMenu`. Unit testing is part of the IDE, so the
  menus other extensions add test commands to are known placements, like `UnitTestsContextMenu`.

The `RunningTests` condition became a runtime check. Each test command overrides `IsEnabled` (the
`RunningTests.IsRunning` helper), and the IDE re-queries it as it did the condition. The generator emits every `MenuCommand` with
`loadclasslazy="false"`: a lazy command reads as enabled until it first runs (`CommandWrapper.CanExecute`), which
left Stop Tests enabled with no run going.

Differences from the legacy add-ins:
- The pad's id is its class name. Its tool pane `ContentId` is still `UnitTestingPad`, so saved layouts keep it.
- CodeCoverage's Edit/Format and DefaultTextEditor items are dropped. Neither path is shown anywhere.

**The Resource Toolkit is an in-process extension (2026-12-06).** Its own AddIn-tree paths (resolvers, resource file
readers, finders and search locations) had no other contributors, so they are now lists in its code. The port added:
- `HostContribution.TextEditorToolTipProvider(type, insertAfter)`: a tooltip provider of the text editor.
- `HostContribution.CodeCompletionBindingForAllFiles(type)`: a completion binding with no extension filter.
- `KnownPlacements.TextEditorContextMenu`: the items every text editor's context menu includes.

Differences from the legacy add-in:
- Its completion bindings had `insertbefore` ids (`C#-Roslyn`, `VB-Roslyn`) that no binding has any more, so they
  already came after the language bindings; they still do.
- The Unused Resource Keys view builds its one toggle in code. Its custom condition always held, and its list's context
  menu path was never shown, so both are gone.
- The ProjectActive and WindowOpen/WindowActive conditions became `IsEnabled` checks on the commands.

**The XML Editor is an in-process extension (2026-12-06).** Its schema associations, file extensions and the XML
tree's two context menus are its own, so the first two are lists in its code and the menus are owned
`CommandPlacement.ContextMenu`s. The port added:
- `ClientContextKey.Shell.ActiveEditorContentType` (first named `ActiveEditorLanguage`, renamed to VS's key): the
  language id of the active text editor, for the XML menu.
- `MenuCommand(..., visibleWhen:, shortcut:)`. `visibleWhen` hides the item (the legacy `action="Exclude"`), while
  `enabledWhen` only disables it.
- `FileType.InFileDialogs`: false lists the extensions as XML without adding a file dialog filter.
- `KnownPlacements.EditFormatMenu`.
- `AbstractMenuCommand` now takes the `CanExecute` parameter as its `Owner`, so a context menu command's `IsEnabled`
  reads the control it was opened on. The tree commands' `Ownerstate` conditions became such checks
  (`XmlTreeViewContainerControl.OwnerHasSelected`), and `StylesheetAssigned` became `OpenStylesheetCommand.IsEnabled`.

Differences from the legacy add-in:
- The Edit/Format item no longer names `ShowCodeCoverage` as its neighbour; that item is gone.
- The XML tree context menu's enablement is not covered by an integration test yet; the XML menu and the tree view
  are (`WorkbenchTests.XmlEditor_XmlMenu_ShowsOnlyForXmlDocuments`, `FixtureSolutionPath_XmlTreeViewChecks`).

**The text editor (AvalonEdit.AddIn) is an in-process extension (2026-12-06).** It keeps its identity
`ICSharpCode.AvalonEdit`, which other add-ins import its assembly by, and its display binding ids `Text` and
`TextWithEncoding`, which other bindings insert before. The port added:
- `HostContribution.RoutedCommandItem(owner, commandName, ...)`: a menu item running a WPF `RoutedCommand` held in a
  static property, such as `AvalonEditCommands.ConvertToUppercase` (the legacy `command=` attribute). The generator
  imports the owner's assembly from the IDE's folder (`:ICSharpCode.AvalonEdit`); it does the same for the interface of a
  `ServiceContract` that the IDE defines, such as `IEditorControlService`.
- `DisplayBinding(..., insertBefore:, id:)`.
- `ClientContextKey.Shell.TextEditorActive` (the `WindowActive activewindow="ITextEditor"` condition) and
  `Shell.SymbolKindAtCaret` (the `SymbolTypeAtCaret` condition, read through
  `SymbolTypeAtCaretConditionEvaluator.SymbolKindOf`).
- `KnownPlacements.EditInsertMenu`.
- `ITextMateGrammarProvider`, a contract of the editor. Its own grammars are a list in code
  (`TextMateGrammarRegistrations`); another extension adds grammars by contributing an implementation with
  `ContractImplementation`. The `TextMateGrammar` doozer and its path are gone.

The IDE now owns two nodes the add-in used to create: the Text Editor page of Tools > Options (`TextEditorOptions`,
`OptionsCategory.TextEditor`) and the editor's context menu (`KnownPlacements.EditorContextMenu`, which includes the
default text editor menu). Extensions already placed items in both.

Differences from the legacy add-in:
- The snippet element providers are a list in code. The `Highlighter` and `ContextActionOptionPanel` doozers had no
  users and are gone, so `CreateHighlighter` returns a highlighter without add-in highlighters.
- Find Derived and Find Base on the entity context menu now hide for a local or namespace, as the condition did, through
  `Shell.SymbolKindAtCaret`.
- `WorkbenchTests.AvalonEdit_EditMenus_EnableTheirCommandsInATextEditor` covers the Folding and Format menus.

**The Debugger is an in-process extension (2026-12-06).** It keeps its identity `ICSharpCode.Debugger`. Its own paths
became code: the visualizers are a list (`VisualizerDescriptors`), the Call Stack menu and the value tooltips' menus are
owned `CommandPlacement.ContextMenu`s, and the console pad reads the IDE's common console toolbar directly. Its six
condition evaluators became keys. The port added:
- `ClientContextKey.Debugger.IsDebugging`, `IsProcessRunning` (the `IsProcessRunning` condition) and
  `BreakpointAtCaret` (`enabled`, `disabled` or empty; the `IsBreakpointSet` and `IsBreakpointActive` conditions).
- `ClientContextKey.Shell.IsTextSelected`, `Shell.OperatingSystem`, `Project.TargetFrameworks` and
  `Solution.StartupProjectTargetFrameworks`. The iOS and Android conditions are regexes over the target frameworks
  (.NET 11 or later, iOS on macOS only).
- `HostContribution.LaunchTargetDeviceSource(type)`.
- `HostCommand.ToggleBreakpoint`: the Debug menu's Toggle Breakpoint, included in another menu.
- `KnownPlacements.DebugMenu`, `BreakpointsPadToolBar` and `ClassBrowserToolBar`.

Differences from the legacy add-in:
- The pads' ids are their class names; their tool pane `ContentId`s (`BreakPointsPad`, ...) are unchanged.
- Tools > Options > Debugging is an extension options group, listed after the IDE's nodes rather than before Text Editor.
- The text editor menu shows one separator before Insert Logpoint, also while debugging (the legacy menu had a second
  one after Run to cursor).
- `DebuggerFeatureIntegrationTests.EditorContextMenu_ShowsTheBreakpointItemsForTheCaretLine` covers the breakpoint
  items. The iOS and Android menus and project behaviors have no integration test here; their constraints were checked
  only against sample target framework lists.

## Designers (draft, 2026-12-08)

The out-of-process visual designers (DDP) are planned as a declarative `Designer` contribution served by one generic
design view in the IDE, the way language servers are declared: see [designer-extensibility.md](designer-extensibility.md).

## Open questions

- Query API: build our own expression-based projection like VS's project query, or start with fixed snapshot DTOs
  and add projection later? Decided 2026-12-05: fixed snapshot DTOs first (`Workspaces().GetSolutionAsync`).
- Contract versioning: `ServiceMoniker` carries a version; decide the compatibility rule for add-ins built
  against an older contract. Decided 2026-12-05: the API has its own
  version, `ExtensibilityContract.Version` (1.0 up to 6.0.0-rc9, 1.1 from 6.0.0-rc10, 1.2 from 6.0.0), separate from the product version the assembly carries. A minor
  version only adds API; a major version may remove or change it. The IDE declares it as the add-in identity
  `OpenDevelop.Extensibility` in `ICSharpCode.SharpDevelop.addin`, and every generated manifest declares
  `<Dependency addin="OpenDevelop.Extensibility" version="<major>.<minor>-<major>.2147483647"/>` (the add-in manager
  parses both ends as `System.Version`, so the upper end needs a minor part). An extension built against a newer
  minor or another major is therefore disabled by the add-in manager's existing dependency check, with its message,
  before any of its code loads. The generator's incremental inputs include the contracts, so a version bump
  regenerates every manifest.
- Do we want source compatibility with VisualStudio.Extensibility extensions? Matching the shape does not give
  it, and aiming for it would tie us to a proprietary API's evolution. Current answer: no, shape only.
- How a legacy add-in and a new-API add-in share state (for example, both listening to solution changes) during
  the transition. Current answer: through the IDE, not each other. Both observe the same IDE state (the new API's events and
  snapshots are views of `SD.ProjectService`, `SD.Workbench` and the property service, and settings use the same
  stored keys), so neither needs the other's objects; a legacy add-in that must offer data to new extensions does it
  by changing IDE state the API already exposes.

## Changing the API

What 1.x promises to extension authors is in [How extensions work](https://opendevelop.net/extensibility/concepts#versions) on the documentation website.
The build keeps it:

- Every public member of `OpenDevelop.Extensibility` is listed in `PublicAPI.Shipped.txt` (released) or `PublicAPI.Unshipped.txt`
  (not yet) beside the project. Microsoft's `PublicApiAnalyzers` fails the build when a member is not listed (RS0016) or a listed
  one is gone or changed (RS0017), so CI reports any change to the API, and a review sees it as a change to these files.
  The 4090 names of `ImageMoniker.KnownValues` are generated and left out; `ImageMonikerTests` checks them.
- **Adding:** build, copy the symbol from the RS0016 message into `PublicAPI.Unshipped.txt` (an IDE's code fix does it), and raise the
  minor part of `ExtensibilityContract.Version` if the last release had the current one.
- **Removing or changing** a line of `PublicAPI.Shipped.txt` breaks extensions and needs a new major version. Add a new member and
  mark the old one `[Obsolete]` instead. Lines of `PublicAPI.Unshipped.txt` may still change.
- **At a release:** move the lines of `PublicAPI.Unshipped.txt` to `PublicAPI.Shipped.txt`. Until 6.0 ships, everything is unshipped.
- **The IDE's side** is not part of the promise. Types the IDE implements or calls go into the `Hosting` namespace and folder, which
  is not listed (`.editorconfig`); single members that must stay on a public type are listed with the prefix `[ODEXT002]`. Both
  carry `[Experimental(ExtensibilityContract.HostDiagnosticId)]`. The designer types carry `ODEXT001`.
  OpenDevelop-only API (no VisualStudio.Extensibility counterpart) carries `ODEXT003`; see
  [keystone-remoting.md](keystone-remoting.md).
  `Directory.Build.props` suppresses all three for this repository, and the sample extension puts them back, so it is compiled as an
  author's project would be.

**Read through before 1.0 (2026-12-10).** Changed while nothing is released yet:
- one name each: `ProjectSnapshot.Path` and `Guid` and `SolutionSnapshot.Path` (were also `FilePath` and `ProjectGuid`),
  `ToolWindowPlacement.DocumentWell` (was also `Document`), `ShowOpenFolderDialogAsync` (was also `ShowFolderPickerAsync`);
- icons are an `ImageMoniker` everywhere, named `Icon` (dynamic commands took a text `IconName`, which only
  `DynamicCommand` still has, as in VS); text still converts to one;
- `SettingCategory.Tags` holds `SettingTag` values like `Setting.Tags`, `CustomToolConfiguration.Extensions` is a read-only list, and
  `GetOpenDocumentsAsync`, which returned paths, is `GetOpenDocumentPathsAsync`;
- `ProjectCapability` names only capabilities the IDE can report; `ProjectCapability.Custom` takes any other. A name that never
  holds would leave an extension silently disabled, and a missing one can be added in a minor version.

## Progress after the first phases

**Closer to VisualStudio.Extensibility (2026-12-06).** A comparison with VS's command and constraint API added the
pieces that map onto IDE state this host already has:
- `CommandConfiguration.TooltipText`, VS's name; a toolbar button shows it in place of the display name, a menu item
  as its tooltip. (`Icon` was an IDE image resource name then; it is an `ImageMoniker` since the catalogue was added.)
- `Shell.ActiveEditorContentType` replaces `Shell.ActiveEditorLanguage`; its values are the IDE's language ids, not
  VS content type names. New `Shell.ActiveSelectionPath` and `Shell.ActiveSelectionFileName`: the Solution Explorer
  node a context menu was opened on, else the active editor's file.
- `SolutionState` gains VS's `FullyLoaded` (the same as `Exists`: a solution is loaded before it is reported open),
  `Building`, `Empty`, `SingleProject` and `MultipleProject`. Only `Exists` keeps its own manifest condition
  (`SolutionOpen`); the others are written as client context constraints on the new `Solution.IsBuilding` and
  `Solution.ProjectCount` keys.
- `ActivationConstraint.ProjectAddedItem(regex)` over the new `Project.ItemPaths` key, the one key with many values:
  the constraint holds when any item's full path matches.
Then the two pieces first left out:
- `CommandConfiguration.Shortcuts`. The key binding service now holds a list per command (`ShortcutGesture.TryParseList`:
  `Ctrl+Y; Ctrl+Shift+Z`, in a manifest's `shortcut` attribute and in `KeyBindings.xml` alike), binds every entry (the
  chords through the chord router), shows the first on a menu item, and gives the editor, terminal and designer matchers
  every single stroke (`ResolveStrokes`, `ManagedBindings.Rebuild` with one binding per gesture). The Keyboard page lists
  a command's shortcuts in one cell, has an Add button beside Assign (Assign replaces them, Add keeps them), refuses two
  shortcuts of one command where one's stroke starts the other's chord, and a reassign takes from another command only
  the shortcuts that overlap. See doc/technotes/keyboard-shortcuts.md.
- `ActivationConstraint.ActiveProjectCapability(expression)`, VS's expression syntax (names with `&`, `|`, `!` and
  parentheses), over a new `Project.Capabilities` key. The IDE derives the capabilities, named as VS names them
  (`ProjectCapability`): `CSharp`, `VB`, `FSharp`, `Managed` from the language; `CPS` for an SDK-style project;
  `TestContainer` for `Microsoft.NET.Test.Sdk` or the MSTest SDK; `AspNetCore` for `Microsoft.NET.Sdk.Web`. The
  expression is turned into And/Or/Not of client context constraints at declaration, so the manifest needs no new
  condition.

**Second group of VS alignments (2026-12-06).**
- `MenuConfiguration` and `ToolbarConfiguration`, [Contribution] static properties as in VS, list their `Children`
  in order: `MenuChild.Command<T>()`, `MenuChild.Separator`, `MenuChild.Menu(...)` (a submenu) and `MenuChild.Group(...)`
  (items set apart by separators). A menu is placed by its `Placements` (with `VisibleWhen`, `InsertBefore/After`,
  `Order`); a toolbar becomes a main-window toolbar. Its id, and so its AddInTree path segment, is the declaring type
  and property name (`OpenDevelop.ExtensibilitySample.SampleMenus.Menu`). The listed commands need no placement of their
  own; they keep their `EnabledWhen`/`VisibleWhen`, and their shortcuts go on the first item the command gets. Before
  this, an extension built a menu from `CommandPlacement.Submenu` plus each command's `SeparatorBefore` and `Order`, which
  still works. `ExtensibilitySampleTests.ExtensionMenu_RunsACommandItLists` runs a listed command out of process.
- `TextViewExtensionConfiguration.AppliesTo` takes `DocumentFilter`s as in VS: `DocumentFilter.FromGlobPattern("**/*.xaml")`
  or `DocumentFilter.FromDocumentType(...)`. The build writes a filter's extensions into the codon's `extensions` and a
  glob as a regular expression in `fileNamePattern` (`**/` any directories, `*` and `?` within one path segment).
  `TextEditorExtensionDoozer.CanAttach` matches that pattern against the file's full path, with '/' separators and case
  ignored. A configuration with neither attaches to every file, as before. `XamlOutlineExtension` uses a glob.
- `ToolWindowConfiguration` takes `Title` as a property (`new() { Title = ... }`; the constructor form still works) and
  adds VS's `DockDirection` (Left/Right/Top/Bottom, overriding the side `Placement` names), `AllowAutoCreation` (false
  writes `Hidden` into the pad's `defaultPosition`, so it stays closed until shown) and `VisibleWhen`. A VisibleWhen pad
  is wrapped in its condition and marked `visibleWhen="dynamic"`: `PadDoozer` builds it anyway and keeps the conditions
  in `PadDescriptor.VisibleWhen` (any other pad is still excluded when its conditions fail), and `WpfWorkbench` re-evaluates
  them when the active content, current project or solution changes, hiding the pad and showing again a pad it hid.
- Localized strings as in VS: a text that is exactly `%Key%` (a command, menu, tool window or setting name) becomes
  `${res:Key}` in the manifest. The strings come from the project's `.vsextension/string-resources.json`, with
  translations in culture folders beside it (`.vsextension/zh-Hans/string-resources.json`); the build targets copy them
  beside the assembly, and the generator then adds `<StringResources file=".vsextension/string-resources.json"/>`.
  The IDE registers a `.json` StringResources file as a `JsonStringResourceManager`, which follows the IDE language
  through its parent cultures to the neutral file. Prefix keys with the extension id: the IDE's own strings win a clash.
  The sample's Tools menu uses one (`ExtensibilitySampleTests.ExtensionMenu_RunsACommandItLists` reads its header).

**Third group of VS alignments (2026-12-06).**
- Debugger visualizers: a `[Contribution]` `DebuggerVisualizerProvider` (as in VS) gives a
  `DebuggerVisualizerProviderConfiguration(displayName, targetTypes...)` and creates a `RemoteUserControl` for a
  `VisualizerTarget` (name, type name and value text, as the DAP debugger reports them; no object source). The manifest
  lists it under `/OpenDevelop/Extensibility/DebuggerVisualizers` as a `DebuggerVisualizer` codon; the debugger's
  `VisualizerDescriptors` adds one descriptor per codon after its own three, offered when a target type equals the value's
  type or names its generic type (`System.Collections.Generic.List` for `List<int>`). Choosing it opens a window that
  renders the content as a tool window's (`ExtensionToolWindowPad`), in process or through the add-in host
  (`IExtensionProcessRpc.CreateDebuggerVisualizerAsync`; closing the window disposes it). The sample has one for strings.
- Services: `BrokeredServiceConfiguration(contract, implementation)`, a `[Contribution]` static property named as in VS,
  is written exactly as `HostContribution.ServiceContract` (a `Service` codon; in-process extensions only). It stays an
  object in the IDE process, not an RPC proxy behind a moniker (one with a name and a version is, since 2026-12-10; see below). UnitTesting, AvalonEdit and the Debugger use it; their
  generated manifests are unchanged.
- Text view margins: a `[Contribution]` `TextViewMarginProvider` (VS's `ITextViewMarginProvider`) gives a
  `TextViewMarginProviderConfiguration` (`MarginContainer`, only `Left` so far, and `AppliesTo` document filters) and
  creates a `RemoteUserControl` for a `TextViewMarginTarget` (the editor's file path). Unlike a `TextViewExtension` it may
  run out of process. The manifest writes a `TextEditorExtension` codon with `margin="Left"`; `TextEditorExtensionDoozer`
  then creates an `ExtensionTextViewMargin` instead of the class, which renders the content as a tool window's in AvalonEdit's
  `TextArea.LeftMargins` and removes and disposes it when the editor detaches
  (`IExtensionProcessRpc.CreateTextViewMarginAsync` out of process). `ExtensibilitySampleTests.ExtensionMargin_ShowsInACSharpEditor`
  finds the sample's margin. Not aligned yet: VS's other margin containers. (A provider that also implements
  `ITextViewChangedListener` is told about edits; see the text view listeners below.)
- Taggers: a `[Contribution]` `TextViewTaggerProvider` (VS's `ITextViewTaggerProvider`, marker tags only) gives
  `AppliesTo` document filters and returns `TextMarkerTag`s (range, `TextMarkerKind` Error/Warning/Suggestion/Highlight,
  tooltip) for a `TextViewTaggerTarget` (path and whole text). Unlike VS's push model (a tagger raising tag changes for
  requested ranges), the IDE pulls here (a tagger that lives with its editor came on 2026-12-10, see below): `ExtensionTextViewTagger` asks when the editor opens and 500 ms after the last edit,
  drops an answer for a text that changed meanwhile, and replaces its previous markers in the document's
  `ITextMarkerService`. One provider instance per type serves every editor, in process or in the add-in host
  (`IExtensionProcessRpc.GetTextViewTagsAsync`, tags as `RemoteTextMarkerTag`). The codon is a `TextEditorExtension` with
  `tagger="true"`. `od.editor.extension-tags` lists the markers; `ExtensibilitySampleTests.ExtensionTagger_MarksTodosInACSharpEditor`
  checks the sample's TODO tagger before and after an edit. Suggestions draw a solid underline, not `DottedUnderline`:
  LibreWPF's ProGPU fails its native stroke query on that dashed pen while hit testing and the IDE crashes (a LibreWPF bug,
  also reachable through CSharpBinding's IssueManager). Not aligned: classification (coloring) tags, and CodeLens, which
  the IDE drives from its language servers.
- Tool window toolbars: `ToolWindowConfiguration.Toolbar = new ToolWindowToolbar(SomeToolbar)`, as in VS, where
  `SomeToolbar` is usually a `[Contribution]` static `ToolbarConfiguration`. The build writes its items under the pad's
  toolbar path `/SharpDevelop/Pads/{tool window type}/ToolBar` (`ExtensionToolWindowPad.ToolBarPath`) and does not also
  make that `[Contribution]` a main-window toolbar (recognised by its name and items). `ExtensionToolWindowPad` builds the
  toolbar above the content with the pad as the commands' caller, also in the document area, and refreshes its items'
  state when the pad is shown. `ExtensibilitySampleTests.ExtensionToolWindow_ShowsTheToolbarItsConfigurationNames` checks the
  sample's.
- Text view listeners: a `[Contribution]` `ExtensionPart` implementing `ITextViewOpenClosedListener` (VS's
  `TextViewOpenedAsync`/`TextViewClosedAsync`) and/or `ITextViewChangedListener`, optionally with
  `ITextViewExtensionConfigurationProvider` (`AppliesTo` filters, as in VS), is activated at startup: the build lists it as
  a `Class` codon under `/OpenDevelop/Extensibility/Startup`, and the IDE's command creator hands it to
  `ExtensionCommandFactory.ActivateTextViewListenerAsync` (in process, or `IExtensionProcessRpc.ActivateTextViewListenerAsync`
  in the add-in host) instead of running it. `ExtensibilityHosting.ActivateTextViewListenerAsync` subscribes to the existing
  document and text change events, filters them, and tells the listener in one ordered queue: views already open, then
  each text view opened (a document that is not a text editor is skipped), edited and closed. A close carries the last
  snapshot the listener was given. When an add-in host process that holds listeners is lost (not ended by the IDE), the
  factory starts a new one at once and activates them again, which tells them about the open views again; after
  `MaxListenerRestarts` quick losses in a row it reports an error and leaves them inactive.
  As in VS, there is one instance per part type: `ExtensionCommandFactory` (in process) and `ExtensionProcess` (in the add-in
  host) create margin providers and listeners through one shared, once-initialized instance per type, so a margin
  provider that is also a text view listener (VS's WordCountMargin shape) hears about the views of the margins it made.
  The sample margin counts its file's lines that way; `ExtensibilitySampleTests.ExtensionMargin_ShowsInACSharpEditor` watches the
  count follow an edit. `ExtensibilitySampleTests.ExtensionTextViewListener_IsToldWhenAMarkdownViewOpensChangesAndCloses` checks the
  sample's.

- Diagnostics reporter (VS's `Languages().GetDiagnosticsReporter`, as in the MarkdownLinter sample):
  `DiagnosticsReporter.ReportDiagnosticsAsync` adds `DocumentDiagnostic`s (full path, zero-based line and column,
  message, `ErrorCode`, `Severity`, `ProviderName`; `DocumentDiagnostic.Create` takes a snapshot and a `TextRange`) to
  what the reporter shows for each file, `ClearDiagnosticsAsync` removes a file's or all of them, and `Dispose` clears
  everything. The reporter keeps each file's set and sends it whole through `IExtensibilityHost.SetDiagnosticsAsync`
  (reporter name, file, set; empty clears), so the host only replaces. `SDExtensibilityHost` turns each diagnostic into
  a `TaskService` task, which the Error List and `ErrorPainter`'s squiggles both follow. A build's
  `TaskService.ClearExceptCommentTasks` clears these too, until the reporter reports again. The sample's
  `SampleMarkdownLinter` flags each "TODO" in a Markdown view; `ExtensibilitySampleTests.ExtensionDiagnosticsReporter_ListsAMarkdownViewsTodosInTheErrorList`
  checks it in the Error List.

- `CommandConfiguration.DisableDuringExecution` (VS's property of the same name): the factory reads it from an
  uninitialized instance, as the manifest generator reads the configuration, and the command's
  `ExtensionCommandAdapter` then reports `CanExecute` false while a run is going (menus and toolbars ask it when they
  update) and ignores an invocation that arrives meanwhile, such as a repeated shortcut. It applies in process and in
  the add-in host alike, since both run through the adapter. `ExtensionCommandFactoryTests` checks it.

- Margin containers beyond Left (VS's `ContainerMarginPlacement`): `TextViewMarginContainer` gains Right, Top, Bottom
  and BottomRightCorner. AvalonEdit has only left margins, so `CodeEditor` offers an `ITextViewMarginHost` in each text
  view's services; the first margin in another container wraps the text editor in a DockPanel at its grid cell (top,
  right, and a bottom row whose right end is the corner), and an editor without such margins keeps its plain layout.
  `ExtensionTextViewMargin` adds a non-left margin through that host and skips an editor that has none. The sample's
  `SampleCornerMargin` sits in the corner; `ExtensibilitySampleTests.ExtensionMargin_ShowsInACSharpEditor` finds it.

- Project queries (VS's `Workspaces().QueryProjectsAsync`): `ProjectSnapshot` gains `TargetFrameworks` (the evaluated
  `TargetFrameworks`, else `TargetFramework`) and `ProjectReferences` (full paths) as init members, so older snapshot
  constructors keep working and both cross the RPC. `QueryProjectsAsync(projects => ..., ct)` runs a LINQ query over the
  solution snapshot and returns an empty list without a solution. Unlike VS's query language it is evaluated in the
  extension over a copy, not in the IDE, and it has no tracking/subscription. `ExtensibilityRemotingTests` and
  `ExtensibilitySampleTests.ExtensionCommand_ReadsTheSolutionSnapshot` (SampleApp=net10.0) check it.

**HostContribution.MenuCommand is removed (2026-12-09).** Every in-process add-in's menu and toolbar items, those of
the add-ins in `opendevelop-addins` included, are now `[Contribution]` `Command` and `ToggleCommand` classes. A command
whose state depended on its menu's owner follows that state itself through events and `SetEnabledState`/`IsChecked`,
and reads the owner with `SDExtensibilityHost.CallerOf` when it runs. The escape hatch's kind and its `CheckBox` and
`VisibleWhen` members went with it. A placement can carry its own position, `CommandPlacement.WithInsertPosition(
insertBefore, insertAfter)`, which holds in that placement only and replaces the command's `InsertBefore`/`InsertAfter`
there; it is how a command is positioned on a toolbar, where the command's own anchors (menu item ids) do not apply.
A `MenuConfiguration` and a dynamic command anchor take a placement's position the same way. Code Coverage's Run with
Code Coverage button uses it to sit between the Unit Tests pad's Run and Stop buttons again.

**The AddIn-tree API is obsolete (2026-12-09).** `AbstractCommand`, `AbstractMenuCommand`, `AbstractCheckableMenuCommand`,
`ICheckableMenuCommand`, `IMenuItemBuilder`, `IConditionEvaluator` and `IDoozer` carry `[Obsolete]` with the diagnostic
id `OD0001` (a warning). ICSharpCode.Core, which defines and runs the AddIn tree, suppresses it. Every other use is a
caller still to move to OpenDevelop.Extensibility, the IDE's own menus and conditions included; a build lists them.

**Menu items for what was clicked (2026-12-09).** A `DynamicCommandAnchor` of an in-process extension can override
`CreateMenuItems(IClientContext)`, an OpenDevelop addition that replaces `IMenuItemBuilder`: the IDE calls it on its UI
thread each time the menu opens, and it returns `DynamicMenuCommand`, `DynamicSubmenu`, `DynamicMenuItem.Separator` and
`DynamicMenuItem.CommandsAt(placement)` (the commands extensions placed in another menu) instead of WPF controls. A
command's callback runs off the UI thread, as `ExecuteCommandAsync` does. The manifest generator refuses the override in
an extension without `RequiresInProcessHosting`. `DynamicCommandAnchorConfiguration` gained `Order` and
`SeparatorBefore`. The Unit Tests, Android device, iOS simulator, designer verb and resource key menus use it;
`HostContribution.MenuItemBuilder` and its kind are
removed. A project template's command is now any `ICommand`, run with the template's result as its parameter.

**The IDE's own commands are contributions too (2026-12-09).** `ICSharpCode.SharpDevelop.dll` carries an in-process
extension of its own, `ShellExtension`; its build runs the same manifest generator, with
`$(OpenDevelopAddInHostAssembly)`, so the manifest imports `:ICSharpCode.SharpDevelop`, and writes
`AddIns/ICSharpCode.SharpDevelop.Commands.addin`. All of the IDE's commands are there since 2026-12-09, and nothing in the
IDE or its add-ins derives from the obsolete command classes (OD0001) any more. `MainThreadCommand` is the base of a command that works on the IDE's model. Keep a ported command's class name:
it is the key of the user's own shortcut. The items one manifest adds to a menu keep their declared order, so `Order` is
an item's place in the whole menu even when it also names an insert position. `ICSharpCode.SharpDevelop.addin` still
declares the menus themselves, their separators and WPF's own commands (Print, Cut, Undo). Four additions serve the
port, for add-ins too: `CommandConfiguration.ItemId` keeps the id other add-ins anchor on, `CommandPlacement.WithPriority`
(VS's name) orders a command per placement, and `CommandPlacement.AtPath` names a menu `KnownPlacements` does not.
`CommandPlacement.WithVisibleWhen` hides a command in one placement only, so a toolbar can drop a button its menu
merely disables. State that only the IDE's menus depend on (unsaved documents, debugger features) is read through
`ShellContextKey`. In a label "&&" is now a literal "&". The workbench's assembly has its own extension,
`WorkbenchExtension`, and manifest, `AddIns/OpenDevelop.Commands.addin`. `MainThreadToggleCommand` is the base of a check
box for a state a pad holds: it asks the pad that shows it, so two consoles can differ. `DynamicMenuItem.CommandsAt` takes
an optional owner, so a submenu can show another object's commands (a member's menu shows its declaring type's).
The Project Browser's commands read their node through `SDExtensibilityHost.CallerOf(context)`, and
`ShellContextKey.OwnerActions` says which of them (cut, paste, browse, ...) the node offers.
`HostContribution.EmbeddedTemplates` carries the IDE's own `.xft`/`.xpt` templates for an extension without a project
language (SharpDevelop Reports).

**One hand-written manifest is left (2026-12-10).** The IDE's pads, options pages, toolbar controls, display bindings,
file icons, project behaviors and other registrations are `[Contribution]` properties in `ShellContributions` and
`WorkbenchContributions`. `ICSharpCode.SharpDevelop.ProjectBrowser.addin` is merged into `ICSharpCode.SharpDevelop.addin`,
which keeps only what the generated manifests build on: the manifest identities, condition evaluators, doozers, the IDE's
own services, the file filters and options nodes others anchor on, and the menus and toolbars with their separators,
includes and WPF commands. Four methods of `HostContribution` serve the port, for add-ins too: `WithId` (a pad's id is the
key of the user's shortcut, and other items anchor on ids), `WithOrder`, `WithInsertPosition` and, for a pad,
`WithShortcut`. `HostContribution.MSBuildLoggerFilter` is removed: the engine that read its path is not compiled, so the two
filters registered there never ran.

**Metadata, install limits, the extension's life and feature flags (2026-12-10).** The parts of VisualStudio.Extensibility
first left out as "for the Marketplace" or "for VS's own flags":

- `ExtensionMetadata` takes `License`, `MoreInfo`, `ReleaseNotes`, `Icon`, `PreviewImage`, `Tags` and `Preview`. They become
  root attributes of the manifest (`license`, `url`, `releaseNotes`, `icon`, `previewImage`, `tags`, `preview`), which an older
  IDE ignores, and the AddIn manager shows them. `MoreInfo` is a web address, pictures are files of the package, and the
  other two can be either. A package is shown before anyone trusts it, so the manager opens only `http`/`https` addresses and
  documents inside the package's folder.
- `InstallationTargetArchitecture` (x64, Arm64) is checked like the operating systems, when installing and when loading.
  `InstallationTargetVersion` (`6.1` or `[6.1,7.0)`) becomes a `Dependency` on the IDE's own identity, `SharpDevelop`, which
  every IDE version already checks.
- `Extension` has `OnInitializedAsync`, `ShutdownToken`, `ServiceProvider` and `Dispose(bool)`. `OnInitializedAsync` runs once on
  the thread pool; contributions do not wait for it. At shutdown the token is cancelled first. An extension in its own process
  then has its parts, itself and its services disposed. In process, only the extension is disposed, because the workbench may
  still hold its parts.
- `[Contribution] static FeatureFlag` declares a preview feature. The manifest lists it under `/SharpDevelop/FeatureFlags`, and
  Tools > Options > General > Preview Features shows the flags of all extensions, off by default. A flag is stored as a Boolean
  setting of its name, so reading it, its changes and its use in a condition need nothing new between the processes.
  `ActivationConstraint.FeatureFlag`, `SettingRule.FeatureFlag`, `Setting<T>.AlternateDefault` and
  `Settings().IsFeatureFlagEnabledAsync` take the name, as VS's do.
- `[Contribution] static Walkthrough` declares a guide of a few steps, as VS Code's `contributes.walkthroughs`. The manifest
  lists it under `/SharpDevelop/Workbench/Walkthroughs`, so the IDE shows it without loading the extension. A step's
  `CompletedWhen` and the state of its command are conditions written as XML text into the attributes `donewhen` and
  `actionwhen`, because a condition around the codon would hide the step. `WalkthroughService` in the IDE keeps the user's
  progress under the extension's id, the walkthrough's id and the step's id; the user's own mark goes before the condition.
  Conditions count only for the walkthrough that is open in the pad.
  The Walkthroughs pad (`src/Main/Base/Project/Workbench/Walkthroughs`, **Help > Walkthroughs**) shows them beside the editor,
  under the headings of `WalkthroughGroup`: the IDE's, then those of extensions, and one for walkthroughs without a group.
  The Start Page has cards for the first three that are not finished. The IDE's own ones are in `ShellWalkthroughs.cs`; those for Git,
  GitHub, the debugger, mobile apps (Device Manager), publishing and Chat are in their add-ins, with their texts in the add-in's
  `.vsextension/string-resources.json`. Lines of code are the same in all languages. The first key typed
  completes a step with lines to write, so the pad keeps such a step (one without a button) open until the next one is done.
- A client context has `Extensibility`, and `TextRange` has `StartsWith`, `EndsWith`, `IndexOf` and `LastIndexOf`.

**Taggers that live with their editor, and services shared between processes (2026-12-10).** Two more parts of
VisualStudio.Extensibility first left out as plumbing:

- A `TextViewTaggerProvider` overrides one of two methods. `GetTagsAsync` is the simple one: all tags of the whole text,
  again 500 ms after the last edit. `CreateTaggerAsync` returns a `TextViewTagger` for the editor, as in VS. The IDE sends it
  the text once and after that only the edits, at most every 50 ms. The tagger answers with `UpdateTagsAsync(ranges, tags)`,
  which replaces only the tags overlapping those ranges; the others stay and follow the text. Every text has a version
  number, so an answer about an older text is moved to the current one by the editor's own change history.
  `TextViewTaggerSession` runs the tagger in either process. It calls it once at a time, and edits that arrive meanwhile are
  handed on as one change. A tagger whose process ended is created again at the next edit, at most three times in a row
  without an answer.
- OpenDevelop requests the whole document when the editor opens, not the visible part as VS does, because the scroll bar
  shows the errors and warnings of all of it. `NormalizedTextRangeCollection` has VS's members. `TextViewChangesAggregator`
  joins changes for a slow `ITextViewChangedListener`; a tagger does not need it. A failure of its callback is thrown from
  the next `TextViewChangedAsync`.
- `BrokeredServiceConfiguration(name, version, implementationType)` shares a service between processes, for any extension.
  The two-type constructor still offers an object in the IDE process. The manifest lists the service as a `BrokeredService`
  codon under `/OpenDevelop/Extensibility/BrokeredServices`, and a client calls
  `Extensibility.Services().GetServiceAsync<T>(name, version, ct)`. It gets the highest version with the same major version
  that is at least the one asked for, or null.
- `GetServicesAsync<T>(name, version, ct)` gets every such service instead: many extensions offer the same service, each adding
  something of its own, and the manifests alone say which, so none of them has to run or register anything at start-up. An
  extension that does not start is logged and left out. The Chat add-in finds the agents of other extensions this way. VS has
  no counterpart; its broker gives one service for a moniker.
- The IDE finds the service and starts its extension if needed, then passes the client the name of a pipe. Calls go straight
  between the two processes over StreamJsonRpc (`BrokeredServicePipe`, current user only). Each client has an instance of its
  own, created with the extension's services and disposed with the client's proxy. An extension in the IDE process uses the
  same pipe, so a service behaves the same wherever it runs.
- `Microsoft.ServiceHub.Framework` is not used. Its descriptors, monikers and audiences configure a broker that spans
  machines and Live Share, while here the transport is fixed and every service is local. `ServiceAudience`,
  `ServiceDescriptor` and `ServiceMoniker` therefore have no counterpart.

The condition evaluators and doozers that remain serve the manifests themselves, generated ones included;
new code states its conditions as an `ActivationConstraint`.

### Retiring the in-process editor and UI contracts

The contracts a `HostContribution` points at are retired one kind at a time: the counterpart gets what the add-ins still
need, the add-ins move, then the old contract is obsolete (`OD0001`).

- Lenses (2026-12-10): `IOpenLensProvider` -> `ICodeLensProvider`. The test, Git and coverage lenses moved. Two additions
  VisualStudio.Extensibility does not have came with them: `MenuCodeLens` (a click opens a menu of `DynamicMenuCommand`s) and
  `CodeLensProviderConfiguration.CreateWhenVisible` (a lens is created when its element is shown, for labels that start a
  process). `Editor().InvalidateCodeLenses<TProvider>()` asks a provider again, also for elements it gave no lens. The C# and
  Visual Basic elements are named `Type.Method(Int32)`, without the namespace. The IDE still renders every lens through
  `IOpenLensProvider`, and the language bindings' anchor providers stay.
- Options pages (2026-12-10): `HostContribution.OptionsPanel` (and with it `IOptionPanel`/`OptionPanel`) -> `OptionsPage`, or
  `Setting`/`ExternalSettingsProvider` when the page is a list of options. `KnownSettingCategories` (General, Coding, Text
  Editor, Tools) names the IDE's own nodes as a page's `ParentCategory`, and `Order` sorts one extension's pages under a
  node. Two helpers in `ICSharpCode.SharpDevelop.Extensibility` serve in-process add-ins: `InProcessSettings` binds an
  external setting to a property the add-in already stores (so the stored keys did not change), and `WpfControlWrapper`
  (VisualStudio.Extensibility's name) shows an existing WPF control as the content of an options page, tool window or
  document editor. The IDE's own pages still use `OptionPanel`, and project options pages have no counterpart yet.
- Editor parts (2026-12-10): `CodeCompletionBinding`(`ForAllFiles`) -> `CompletionSource`, or a `FileType` with
  `UsesLanguageServer` when the extension serves the language itself; `TextEditorToolTipProvider` -> `QuickInfoSource`;
  `TextEditorExtension` -> `TextViewExtension`. The two sources are OpenDevelop's own: VisualStudio.Extensibility leaves
  completion and tooltips to language servers, but an extension has one server and a file has one language, so an add-in
  that adds to a language someone else serves (resource keys in C# strings) needs them. They are named after the VS
  editor's `IAsyncCompletionSource` and `IAsyncQuickInfoSource` and run in or out of process.
  - The IDE never waits for them. `ExtensionCompletionBinding` asks beside the other bindings, claims no key, and shows
    the list only if no other list is open and what was typed meanwhile continues the word. Tooltips use
    `ToolTipRequestEventArgs.AddAsyncContent`, which the language's own tooltips use as well now: hovering no longer
    blocks the UI thread for up to 300 ms, and a slow server's answer is shown when it comes.
  - Sources that touch the IDE's main thread switch to it with `SD.JoinableTaskFactory`.
  - The XML editor, the Resource Toolkit and the missing-package action moved. The Resource Toolkit's completion and
    tooltips had stopped working in earlier ports; they complete `${res:` in any file and the key of
    `ResourceService.GetString("` in C#. A `ResourceManager`'s own resource file is still not resolved.
  - The IDE's own tooltips (debugger, text markers, language) keep the in-process contract: they show WPF content.

## References

- VisualStudio.Extensibility overview: https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio.extensibility/visualstudio-extensibility
- Samples (MIT): https://github.com/microsoft/VSExtensibility (`New_Extensibility_Model/Samples`)
- vs-threading (MIT): https://github.com/microsoft/vs-threading
- vs-streamjsonrpc (MIT): https://github.com/microsoft/vs-streamjsonrpc
- vs-servicehub (MIT): https://github.com/microsoft/vs-servicehub
- Announcement: https://devblogs.microsoft.com/visualstudio/visualstudio-extensibility-17-9/
- Menus and toolbars: https://learn.microsoft.com/visualstudio/extensibility/visualstudio.extensibility/command/menus-and-toolbars
- Activation constraints: https://learn.microsoft.com/visualstudio/extensibility/visualstudio.extensibility/inside-the-sdk/activation-constraints
- Dependency injection (per extension): https://learn.microsoft.com/visualstudio/extensibility/visualstudio.extensibility/inside-the-sdk/dependency-injection
- Brokered services: https://learn.microsoft.com/en-us/visualstudio/extensibility/use-and-provide-brokered-services
