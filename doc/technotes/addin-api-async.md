# Async add-in API inventory and plan

## Scope

`OpenDevelop.Addin.Sdk` (`src/SDK/OpenDevelop.Addin.Sdk`) is an MSBuild deployment SDK. It has no C# API.
The API an add-in calls is the host's service layer, reached through the `SD.*` facade
(`src/Main/Base/Project/Services/SD.cs`). This note inventories that layer and ranks what should become async.

Inventory taken on 2026-12-05 from the `public interface` declarations (method counts, including overloads).

## Current state

| Service | Methods | Already `Task` |
|---|---|---|
| `IFileService` | 26 | 0 |
| `IParserService` | 22 | 4 (`ParseAsync`, `ParseFileAsync`, `ResolveAsync`, ...) |
| `IMessageService` | 13 | 0 |
| `IProjectService` | 13 | 1 (`OpenSolutionOrProjectAsync`) |
| `IWinFormsService` | 13 | 0 |
| `IMessageLoop` | 11 | 3 (`InvokeAsync`) |
| `IWorkbench` | 8 | 0 |
| `IBookmarkManager` | 8 | 0 |
| `IStatusBarService`, `IDisplayBindingService`, `IPropertyService`, `IClipboard` | 7 each | 0 |
| `IAssemblyParserService` | 5 | 0 |
| `IBuildService` | 5 | 4 (`BuildAsync`, `BuildInBackgroundAsync`) |
| `IFileSystem` | 4 | 0 |
| `IGlobalAssemblyCacheService`, `ILanguageService`, `IAddInTree`, `IShutdownService`, `IUIService`, `IEditorControlService` | 2-3 each | 0 |

`IBuildService` is the model to follow. `IParserService` and `IProjectService` already have partial async
entry points next to their synchronous ones.

## Priorities

### P0: slow or cross-process work that is still synchronous

- `IProjectService`: `OpenSolution`, `LoadProject`, `LoadSolutionFile`, `CloseSolution`, `UnloadProject`.
  Complete and unify around the existing `OpenSolutionOrProjectAsync`.
- `IFileService`: `GetFileContent*`, `GetFileContentFromDisk`, the `OpenFile` family.
- `IFileSystem`: `Delete`, `CopyFile`, `OpenWrite`.
- `IAssemblyParserService`: `GetAssembly`, `GetAssemblyModel`, `RefreshAssembly`.
- `IParserService` remainder: make the existing `*Async` members the preferred path; demote `Parse`, `ParseFile`,
  `Resolve`, `GetCompilation*`.

### P1: can block the UI or wait for the user

- `IMessageService`: `AskQuestion`, `ShowCustomDialog`, `ShowInputBox`, `ChooseSaveError` return `Task<T>`.
- `IUIService`: the three `Show*Dialog` methods.
- `IWinFormsService`: `Print`, `PrintPreview`.
- `IPropertyService`: `Save`, `LoadExtraProperties`, `SaveExtraProperties` (file I/O).
- `IClipboard`: some platforms require asynchronous access.

### P2: stay synchronous

Status bar, bookmarks, `IAddInTree`, `ILanguageService`, `IDisplayBindingService`, view and pad operations of
`IWorkbench`, GAC lookups. They are in-memory or must run on the UI thread; async adds noise only.

## Conventions to settle before changing signatures

1. Name `XxxAsync`, always with a trailing `CancellationToken`.
2. Progress through `IProgress<T>`. Decide whether `IProgressMonitor` (and `IStatusBarService.CreateProgressMonitor`)
   stays, or is bridged to `IProgress<T>`.
3. Continuation context: state whether a member resumes on the UI thread. `IMessageLoop.InvokeAsync` is the tool
   for explicit marshalling.
4. No sync-over-async wrappers (`.GetAwaiter().GetResult()` deadlocks on the UI thread). Keep the old synchronous
   member as is, mark it `[Obsolete]` when its async twin exists, and remove it only after a deprecation period.
5. New members are async first; changing a published signature is a breaking change for external add-ins
   (CoreWF, Stride, MAUI Designer), so add rather than replace.

## Compatibility: async added next to sync

Both are supported in the short term; nothing is removed or re-signatured.

- Only add members. Callers are source and binary compatible.
- Adding a member to a public interface breaks *implementers*. The service interfaces here have one host-owned
  implementation (`SDProjectService`, `FileService`), so members are added directly. An interface that add-ins
  implement gets a default interface member instead (`IProjectService` already uses them).
- Exactly one side is the real implementation. Where the work is real I/O, the async member is genuinely
  asynchronous (`GetFileContentFromDiskAsync` uses `File.ReadAllBytesAsync`). Where the synchronous member is
  documented thread-safe, the async member may be a `Task.Run` default (`LoadSolutionFileAsync`,
  `LoadProjectAsync`); this is a thread-pool move, not true async, and is only valid for thread-safe members.
- Never implement a synchronous member as `.GetAwaiter().GetResult()` of the async one: it deadlocks on the UI thread.
- Both entry points must give the same result, events and exception types.
- `[Obsolete]` on the synchronous members comes only after the in-repo callers have moved, one or two releases later.

## Status

First slice (2026-12-05), additive, synchronous members unchanged:

- `IFileService.GetFileContentAsync`, `GetFileContentFromDiskAsync` (implemented in `FileService`).
- `IProjectService.LoadSolutionFileAsync`, `LoadProjectAsync` (default interface members).

Second slice, all default interface members (mocks of `IFileSystem` in three test/add-in projects keep compiling):

- `IFileSystem.DeleteAsync`, `CopyFileAsync`, `CreateDirectoryAsync` (thread-pool defaults) and the extension
  `IReadOnlyFileSystem.ReadAllTextAsync` (asynchronous reads). `OpenWrite` returns a stream, so it has no twin.
- `IAssemblyParserService.GetAssemblyAsync` (thread-pool default; `GetAssembly` already runs on background threads).
- `IParserService.GetCompilationAsync`, `GetCompilationForFileAsync`. `Parse`/`ParseFile`/`Resolve` already had
  async twins; the remaining `Resolve(ITextEditor, ...)` overloads are editor/UI bound and stay synchronous.

Deliberately not done: `IAssemblyParserService.RefreshAssembly` (raises an event; its threading contract is not
documented) and `GetAssemblyModel` (not documented as thread-safe). Decide those after reading their callers.

Third slice (P1), default interface members:

- `IMessageService.AskQuestionAsync`, `ShowCustomDialogAsync`, `ShowInputBoxAsync`, `ChooseSaveErrorAsync`.
  Defaults run the synchronous member on the caller's thread (`Core` cannot reach `SD.MainThread`);
  `WpfMessageService` overrides them with `Dispatcher.InvokeAsync`, so a background caller no longer blocks
  while the dialog is open. Test fakes and `TextWriterMessageService` keep the default.
- `IUIService.ShowNewFileDialogAsync`, `ShowNewProjectDialogAsync` (`SD.MainThread.InvokeAsync`).

Deliberately not done: `IPropertyService.Save`/`*ExtraProperties` (no documented or visible locking, so a
`Task.Run` twin would not be safe), `IClipboard` (needs the UI thread/STA), `IWinFormsService.Print*`
(UI-bound). Revisit once their threading contracts are written down.

Tests: `tests/OpenDevelop.Base.Tests/AsyncDefaultMembersTests.cs` covers the default members of `IFileSystem`
(delegation, off-thread run, exception through the task, cancelled token, `ReadAllTextAsync`) and
`IMessageService` (result, argument forwarding, a synchronous exception faults the task instead of throwing at
the call). Not covered: `FileService`, `WpfMessageService`, and the `IProjectService`/`IParserService`/
`IAssemblyParserService`/`IUIService` defaults. `FileService` and `WpfMessageService` are internal to the
`SharpDevelop` assembly, which `OpenDevelop.Base.Tests` does not reference; the other interfaces are too wide
for a hand-written fake (a `DispatchProxy` fake would intercept the default members, so it cannot test them).
Run: `dotnet test --project tests/OpenDevelop.Base.Tests/OpenDevelop.Base.Tests.csproj -c Debug -- --filter-class '*AsyncDefaultMembersTests'`.

## Suggested order

1. Agree the conventions above (no code).
2. `IProjectService` and `IFileService` (largest gain, most callers).
3. `IAssemblyParserService`, `IFileSystem`, remaining `IParserService`.
4. P1 items.
5. Migrate in-repo and external add-ins, then add `[Obsolete]` to the synchronous twins.
