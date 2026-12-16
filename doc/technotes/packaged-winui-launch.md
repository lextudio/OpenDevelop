# Starting packaged (MSIX) WinUI projects

Status (2026-12-15): implemented for F5 and Ctrl+F5 on Windows; checked end to end on Rebound.Shell.

## Why a plain process start fails

A WinUI project that has a `Package.appxmanifest`, uses `UseWinUI` or `EnableMsixTooling`, and does not set
`WindowsPackageType=None` is a packaged app. It expects package identity, which a process started from its apphost or managed
dll does not have. Rebound.Shell showed both symptoms, one behind the other:

1. `COMException 0x80040154 (REGDB_E_CLASSNOTREG)` from the Windows App SDK's `DeploymentManagerAutoInitializer`, which
   runs in a module constructor, so before `Main`.
2. With `WindowsPackageType=None` that is gone, and `Main` stops at `AppInfo.Current` with
   `COMException 0x80073D57 (The process has no application identity)`, because the app unlocks a limited-access feature with
   its package family name. An app like that cannot be run unpackaged at all.

Neither message names the cause, so F5 now does something else for such a project.

## What F5 does

`DefaultProjectBehavior.StartCore` asks `PackagedAppLauncher.TryStart` first. It returns false for anything that is not a
packaged project, and the start goes on as before. For a packaged project, in this order and before any build:

1. The Windows App Development CLI (`winapp`, winget id `Microsoft.WinAppCli`) must be found (PATH, then
   `%LOCALAPPDATA%\Microsoft\WindowsApps`) and be at least `WinAppCli.MinimumVersion` (0.8.0, the version checked). A version
   that cannot be read does not block. Message: how to install or upgrade it.
2. Developer Mode must be on (`AppModelUnlock\AllowDevelopmentWithoutDevLicense = 1`; unreadable counts as on). Windows
   refuses to register the loose-layout development package without it.

Both messages also name the way out: set `WindowsPackageType` to `None` and use the Project launch profile. That only works
for an app that does not itself need identity, so the IDE says so and never applies it.

When both hold, `winapp run <project> --arch <platform> --configuration <cfg> --detach --json` runs with the SDK selected in
Tools > Options first on PATH and as `DOTNET_ROOT` (the IDE's inherited host variables are removed, as in
`DotNetStartBehavior`). winapp builds the project, registers the output as a development package, activates it and prints the
process id as JSON after its own build output. A run without the debugger stops there.

Under the debugger the app is started suspended instead, so startup code (`Main`) can be debugged:

1. `winapp run ... --no-launch --json` only builds and registers, and prints the app user model id.
2. `PackagedAppActivation` calls `IPackageDebugSettings.EnableDebugging(<package full name>, "cmd.exe /c <generated attach.cmd>")`.
   Windows then creates the app's process with its single thread suspended and runs that command line with
   `-p <pid> -tid <tid>` appended; the process stays suspended after the command exits (checked on Rebound.Shell: one thread,
   `Wait/Suspended`). The batch file only writes its arguments to a temp file, which the IDE polls.
3. `ActivateApplication` starts it, the PDBs are staged, and `IDebuggerService.AttachToStoppedProcess(process, threadId)` attaches,
   passing the thread as `resumeThreadId` in the attach request. The SharpDbg adapter registers for runtime start-up and only
   then resumes that thread (`ManagedDebugger.StartAttach`), so nothing at startup is missed.
4. The debug setting is cleared right after the attach request (or on any failure), because Windows keeps it until it is cleared; a
   normal start of the package afterwards is not suspended (checked).

The sparse-package route (`winapp create-debug-identity`) was tried and rejected: it needs the manifest's assets and resource
languages in place and failed on Rebound (`x-generate` resource language, then a missing splash image).

Packaged starts are serialized (`PackagedAppLauncher.startGate`): with several startup projects two `winapp run` builds would
write the same outputs at once.

## Symbols

winapp stages the package in an `AppX` folder beside the build output. It holds the assemblies but not their PDBs, and the
modules run from it, so the debugger reported "Cannot find or open the PDB file." and breakpoints in user code could not bind.
The adapter does not send `symbolsNeeded` for such a module, so answering that event does not help (tried, and it changed
nothing). Instead, before attaching, `LooseLayoutSymbols.StagePdbs` copies the build output's PDB for every assembly in the
`AppX` folder. Afterwards the modules report "Symbols loaded." and a breakpoint in `Program.cs` registers healthy.

## Limits

- A packaged app started without the debugger is not tracked by Stop.
- Hot Reload is not offered for these projects.
- `winapp run` builds with `dotnet` from PATH; only the SDK root is steered, nothing else of the project's build settings.
- The messages are English literals.
- Not done: the packaged WinUI project templates (see below), and `winapp` is not bundled, so it is one more install.

## New projects

The official WinUI 3 templates are the NuGet pack `Microsoft.WindowsAppSDK.WinUI.CSharp.Templates`, not part of the .NET SDK.
`winapp new` only wraps `dotnet new` and this pack, and New Project already runs on `Microsoft.TemplateEngine`, so no winapp
call is needed.

- While no installed template is a WinUI one (`WinUITemplatePack.IsInstalled`), the New Project dialog shows "Get WinUI
  templates". It installs the pack through `TemplateDiscoveryService.InstallTemplatePackageAsync`, with the version named
  (`WinUITemplatePack.PackageVersion`, 0.0.8-alpha): every published version is a prerelease, which the engine skips when no
  version is given. Raise the pin when a newer one ships. Checked in the IDE: the template count went from 49 to 60.
- The templates leave Microsoft.WindowsAppSDK and its build tools out of the project file and add them by "add reference" post
  actions. The engine only reports post actions, so `TemplatePostActions` runs that one kind after creation
  (`dotnet add <project> package <id>` with the SDK selected in Tools > Options); a failure becomes a warning, not a failed
  creation. Without it the new project had 12 `Microsoft.UI.Xaml` compile errors. Other post actions are still ignored.
- Checked end to end: WinUI Blank App created from the dialog builds with 0 errors and starts through the packaged launch above
  with the debugger attached.
- Not covered: the other templates of the pack (MVVM, NavigationView, TabView, unit test, the experimental Reactor ones) were
  not created; the pack is a preview, so its template parameters may change.

## Where the code lives

The packaged start is a separate unit, like the Android and iOS ones: `src/AddIns/Debugger/Debugger.AddIn/Service/PackagedApp/`
(namespace `Debugger.AddIn.PackagedApp`), contributed by `DebuggerExtension.PackagedAppBehavior` as a `ProjectBehavior`
(`PackagedAppProjectBehavior`) for Windows target frameworks. The behavior decides whether the project is packaged and passes every
other one to the behaviors behind it, so the Base project holds nothing WinUI-specific and uses only public API
(`DotNetStartBehavior.RemoveHostBuildEnvironment` became public for it). The folder can move to the WinUI add-in as it is.

The one general piece is `IDebuggerService.AttachToStoppedProcess(process, resumeThreadId)`: attach to a process that was created
suspended, and let the debugger resume that thread once it is registered for runtime start-up. It is SharpDbg's `resumeThreadId`
attach option (Windows only, like `continueStoppedProcess` on macOS); the base service does not support it.
