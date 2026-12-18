# C# file-based apps

.NET 10 runs a single C# file without a project: `dotnet run app.cs`. Directives at the top of the file stand in for the
project: `#!` (a shebang, so `chmod +x app.cs` and `./app.cs` work), `#:package`, `#:sdk`, `#:property`, `#:project`, and
from SDK 10.0.300 / .NET 11 also `#:include`, `#:exclude` and `#:ref`. The SDK builds an implicit project (net11.0, Exe,
ImplicitUsings, Nullable, `PublishAot=true`, `PackAsTool=true`) whose output is cached under
`~/Library/Application Support/dotnet/runfile/<name>-<hash>/` on macOS (the temporary folder on Windows). Only the entry file
is compiled unless `#:include` adds others. References: <https://learn.microsoft.com/dotnet/core/sdk/file-based-apps> and
`documentation/general/dotnet-run-file.md` in dotnet/sdk.

## What OpenDevelop does

- **Folder workspace.** File > Open > Open Folder accepts a folder whose top level holds a file-based app (a `.cs` file
  starting with `#!` or `#:` directives, after blank lines and `//` comments only) and no project or solution. A folder with
  a `*proj`, `.sln` or `.slnx` is opened as that project instead: `dotnet run app.cs` would run the project there. The first
  app is the file Workspace Trust is established for. A folder can be both a JavaScript/TypeScript folder and a folder of
  apps (`FolderWorkspace`).
- **F5 and Ctrl+F5 in a folder workspace.** The app in the active editor runs; else a JavaScript/TypeScript folder runs its
  Node start script or main file; else the folder's only app. With several apps and none active, the IDE asks the user to
  open the one to run.
  - Ctrl+F5 (`FileBasedAppRunner.TryRun`): `dotnet run --file <app>` in the integrated terminal, one tab per app.
  - F5 (`FileBasedAppRunner.TryDebug`): `dotnet build <app>` into the Build output, then
    `dotnet run-api` with `{"$type":"GetRunCommand","EntryPointFileFullPath":...}` on standard input, which answers with the
    built program (the apphost in the cache folder), its arguments, working directory and environment; that program starts
    under the debugger. The pdb names the original `.cs` path, so breakpoints bind in it.
  - Both use the SDK selected in Tools > Options > .NET SDK (or the startup SDK when nothing is selected) with
    `DotNetSdkService.GetEnvironmentVariablesFor`, never another SDK found on the machine, and both demand
    `TrustCapability.RunProgram`: `#:package` restores and `#:sdk` imports MSBuild logic.
- **Editor analysis.** A loose `.cs` file that is an app (the same `#!`/`#:` rule, checked on the editor's text, in
  `CSharpVBLanguageService.FileBasedPrograms.cs`) gets a Roslyn project of its own instead of joining the shared ad-hoc
  "OpenDevelop C#" library: an executable with the `FileBasedProgram` parser feature, nullable annotations and the SDK's
  implicit usings, holding the app alone. So the directives, top-level statements and `Console` are not errors
  (they were CS9314, CS9298, CS8805 and CS0103). Typing or deleting the first directive moves the file between the two
  projects; when the document is removed (a project adopts the file, or the solution around it closes) its
  project goes too.

`dotnet run-api` is the SDK's hidden JSON interface for editors (also `GetProject`, which returns the implicit project's
text). It is undocumented, so `FileBasedAppRunner.ParseRunCommand` reports the SDK's own `Error` message when the answer is
not a `RunCommand`.

## Not done yet

- References beyond the .NET the Roslyn host runs on: `#:package`, `#:project` and `#:sdk` (for example the web SDK's
  implicit usings) are unknown to the editor. Planned: after a build, read the cached `csc.rsp` (references, analyzers,
  defines, features) into the app's project.
- Script arguments, `<app>.run.json` launch profiles, a New File template and Convert to Project (`dotnet project convert`).
