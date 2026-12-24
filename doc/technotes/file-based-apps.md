# C# file-based apps

.NET 10 runs a single C# file without a project: `dotnet run app.cs`. Directives at the top of the file stand in for the
project: `#!` (a shebang, so `chmod +x app.cs` and `./app.cs` work), `#:package`, `#:sdk`, `#:property`, `#:project`, and
from SDK 10.0.300 / .NET 11 also `#:include`, `#:exclude` and `#:ref`. The SDK builds an implicit project (net11.0, Exe,
ImplicitUsings, Nullable, `PublishAot=true`, `PackAsTool=true`) whose output is cached under
`~/Library/Application Support/dotnet/runfile/<name>-<hash>/` on macOS (the temporary folder on Windows). Only the entry file
is compiled unless `#:include` adds others. References: <https://learn.microsoft.com/dotnet/core/sdk/file-based-apps> and
`documentation/general/dotnet-run-file.md` in dotnet/sdk.

## What OpenDevelop does

- **What counts as an app** (`FileBasedApps.IsEntryPoint`, and `CSharpVBLanguageService.IsFileBasedProgram` for the editor): a `.cs`
  file that starts with `#!` or `#:` directives, after blank lines and `//` comments only; or a plain `.cs` file with top-level
  statements or a static `Main` when neither its folder nor one above holds a `.csproj` or `.shproj`, to which it would belong.
- **Folder workspace.** File > Open > Open Folder accepts a folder whose top level holds a file-based app and no project or solution. A folder with
  a `*proj`, `.sln` or `.slnx` is opened as that project instead: `dotnet run app.cs` would run the project there. The first
  app is the file Workspace Trust is established for. A folder can be both a JavaScript/TypeScript folder and a folder of
  apps (`FolderWorkspace`).
- **F5 and Ctrl+F5 in a folder workspace** (`FolderWorkspace.Start`), the same for every language: the file in the active
  editor starts when it runs by itself, as a C# app or with an extension's file runner (below); else F5 debugs the folder's
  `launch.json` configuration; else a JavaScript/TypeScript folder runs its Node start script or main file; else the only
  file at the top of the folder that runs by itself. With several and none active, the IDE asks the user to open the one to
  run. For a C# app:
  - Ctrl+F5 (`FileBasedAppRunner.TryRun`): `dotnet run --file <app>` in the integrated terminal, one tab per app.
  - F5 (`FileBasedAppRunner.TryDebug`): `dotnet build <app>` into the Build output, then
    `dotnet run-api` with `{"$type":"GetRunCommand","EntryPointFileFullPath":...}` on standard input, which answers with the
    built program (the apphost in the cache folder), its arguments, working directory and environment; that program starts
    under the debugger. The pdb names the original `.cs` path, so breakpoints bind in it.
  - Both use the SDK selected in Tools > Options > .NET SDK (or the startup SDK when nothing is selected) with
    `DotNetSdkService.GetEnvironmentVariablesFor`, never another SDK found on the machine, and both demand
    `TrustCapability.RunProgram`: `#:package` restores and `#:sdk` imports MSBuild logic.
- **Context menu.** Run and Debug File-Based App in the editor's context menu do the same for the active app, also with a solution or
  nothing open.
- **Build menu.** With an app in the active editor, Build > Build File-Based App runs `dotnet build <app>` (Rebuild adds
  `--no-incremental`) into the Build output, with the same SDK and trust rules as F5 (`FileBasedAppRunner.TryBuild`); one
  app build runs at a time. The items show only for an app (context key `OpenDevelop.ActiveFileBasedApp`). The build's
  errors and warnings go to the Error List (`FileBasedAppRunner.ParseBuildOutput` reads MSBuild's canonical
  `file(line,column): error CODE: text` lines from the console output), which comes to the front when there is an error;
  F5 does the same.
- **Arguments and environment.** The SDK reads `<name>.run.json` beside the app, a `launchSettings.json` whose first
  profile gives `commandLineArgs` and `environmentVariables`, for both `dotnet run --file` and `dotnet run-api`,
  so Ctrl+F5 and F5 pass them with no IDE setting of their own. Debug > File-Based App Launch Settings
  (`FileBasedAppRunner.TryEditLaunchSettings`) opens that file, writing a one-profile template named after the app first
  when there is none. SDK 11.0.100 accepts comments and trailing commas there, runs `Project` and `Executable` profiles
  (spelled exactly so; others are skipped), and ignores a `Project` profile's `workingDirectory`.
- **Launch profiles.** Debug > File-Based App Launch Profile lists the runnable profiles and checks the one in use: the
  first until the user picks another, a choice kept per app file in the IDE's properties
  (`FileBasedApps.LaunchProfiles`). Ctrl+F5 passes it as `dotnet run --file <app> --launch-profile <name>`. `run-api`
  takes no profile and always describes the first one, so F5 swaps the chosen profile into its answer
  (`FileBasedAppRunner.ApplyLaunchProfile`): the arguments, the variables (the first profile's are dropped and
  `DOTNET_LAUNCH_PROFILE` names the chosen one) and, for an `Executable` profile, its program and working directory.
  When the first profile is an `Executable` one, `run-api`'s program is not the app, which F5 then reads with
  `dotnet build <app> -getProperty:RunCommand` (an evaluation; it builds nothing). `$(...)` expressions in profile
  values are not expanded on that path.
- **Files of other languages** (`FileRunners`). An extension runs single files of its kinds with a `[Contribution]`
  `FileRunner` (`OpenDevelop.Extensibility.Shell`, experimental) whose `FileRunnerConfiguration` names the extensions, such as
  `.ps1`; `.cs` stays the IDE's. The IDE demands `TrustCapability.RunProgram`, saves the documents, reads
  `<name>.run.json` and calls `StartAsync(FileRunContext, ct)` with the file, the folder to run in, whether to debug, and
  the chosen profile's arguments and variables. `Arguments` is null without a profile, so the runner can use a default of
  its own; settings that do not parse stop the run with a message. Debug > File-Based App Launch Settings and Launch Profile
  show for these files too (context key `OpenDevelop.ActiveRunnableFile`); `Executable` profiles are not offered, and a
  profile's `workingDirectory` is honoured. Files of one name share their settings: `build.cs` and `build.ps1` both read
  `build.run.json`. The extension's own Run and Debug commands call `Shell().StartFileAsync(path, debug, ct)`, which takes
  the same way, also with a solution or nothing open. Path: `FileRunner` codon (`/SharpDevelop/Workbench/FileRunners`,
  attribute `extensions`, written by the manifest generator), `ExtensionFileRunner.StartFactory`, `ExtensionCommandFactory`,
  `IExtensionProcessRpc.StartFileWithAsync`. In a folder with a project or solution a script starts only when it is
  the active file. The PowerShell Binding in `../opendevelop-addins` is the first user.
- **New File.** The bundled item template "C# File-Based App" (`src/Main/SharpDevelop/Templates/Bundled/FileBasedApp`,
  short name `od-fileapp`) writes `<name>.cs` with a `#!/usr/bin/env dotnet` line, a comment on directives and a hello
  world; the SDK ships no such item template.
- **Convert to Project.** Build > Convert File-Based App to Project (also in the editor's context menu,
  `FileBasedAppRunner.TryConvertToProject`) runs `dotnet project convert <app>` into the Build output with the same SDK and
  trust rules as a build. The SDK writes `<name>/<name>.csproj` with the directives turned into properties and items and a
  copy of the code, and keeps the app file; it refuses when `<name>/` exists, which the IDE checks first. It leaves
  `<name>.run.json` behind, so the IDE copies it to the project's `Properties/launchSettings.json` (its profile already
  has the project's name), then asks whether to open the project, which replaces the folder workspace.
- **Editor analysis.** A loose `.cs` file that is an app (the same rule, checked on the editor's text, in
  `CSharpVBLanguageService.FileBasedPrograms.cs`) gets a Roslyn project of its own instead of joining the shared ad-hoc
  "OpenDevelop C#" library: an executable with the `FileBasedProgram` parser feature, nullable annotations and the SDK's
  implicit usings, holding the app alone. So the directives, top-level statements and `Console` are not errors
  (they were CS9314, CS9298, CS8805 and CS0103). Typing or deleting the first directive or statement moves the file between the two
  projects; when the document is removed (a project adopts the file, or the solution around it closes) its
  project goes too.
- **References from the build.** Once the SDK has built the app (Build File-Based App or F5 here, or `dotnet build`/`dotnet run` anywhere), its
  project compiles as that build did: the Roslyn host reads the `csc.rsp` the SDK leaves in the app's build folder
  (`<runfile>/<name>-<SHA-256 of the upper-cased full path>`, where `<runfile>` is `dotnet/runfile` under the temporary
  folder on Windows and the local application data folder elsewhere) and takes its references (what `#:package`,
  `#:project` and `#:sdk` brought in), defines, options, analyzers and generators with their configuration, and the
  sources the build generated (`CSharpVBLanguageService.ApplyFileBasedProgramBuild`). It looks again whenever the editor
  asks about the app, so a newer build is picked up. The host never builds or restores the app itself: that would run
  MSBuild logic and download packages, which belongs to the IDE side (the selected SDK, Workspace Trust).

`dotnet run-api` is the SDK's hidden JSON interface for editors (also `GetProject`, which returns the implicit project's
text). It is undocumented, so `FileBasedAppRunner.ParseRunCommand` reports the SDK's own `Error` message when the answer is
not a `RunCommand`.

## Not done yet

- Before its first build an app sees only the .NET the Roslyn host runs on: its `#:package` types are errors until it is
  built, and an edited directive is picked up at the next build.
