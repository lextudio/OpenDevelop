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

`dotnet run-api` is the SDK's hidden JSON interface for editors (also `GetProject`, which returns the implicit project's
text). It is undocumented, so `FileBasedAppRunner.ParseRunCommand` reports the SDK's own `Error` message when the answer is
not a `RunCommand`.

## Not done yet

- Semantic analysis: a loose `.cs` still joins the shared ad-hoc "OpenDevelop C#" project, a library without implicit usings
  or the `FileBasedProgram` feature, so an app shows false errors (CS9314, CS9298, CS8805, CS0103). Planned: give each app
  its own executable project with that feature, then take references from the cached `csc.rsp` after a build.
- Script arguments, `<app>.run.json` launch profiles, a New File template and Convert to Project (`dotnet project convert`).
