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
process id as JSON after its own build output. The debugger then attaches to that process (`IDebuggerService.Attach`). A run
without the debugger only starts it.

Packaged starts are serialized (`PackagedAppLauncher.startGate`): with several startup projects two `winapp run` builds would
write the same outputs at once.

## Symbols

winapp stages the package in an `AppX` folder beside the build output. It holds the assemblies but not their PDBs, and the
modules run from it, so the debugger reported "Cannot find or open the PDB file." and breakpoints in user code could not bind.
The adapter does not send `symbolsNeeded` for such a module, so answering that event does not help (tried, and it changed
nothing). Instead, before attaching, `LooseLayoutSymbols.StagePdbs` copies the build output's PDB for every assembly in the
`AppX` folder. Afterwards the modules report "Symbols loaded." and a breakpoint in `Program.cs` registers healthy.

## Limits

- A hit of a breakpoint was not exercised: the app has run `Main` by the time the debugger attaches. Catching startup code needs
  `IPackageDebugSettings.EnableDebugging` or `winapp create-debug-identity`, which are not used.
- A packaged app started without the debugger is not tracked by Stop.
- Hot Reload is not offered for these projects.
- `winapp run` builds with `dotnet` from PATH; only the SDK root is steered, nothing else of the project's build settings.
- The messages are English literals.
- Not done: the packaged WinUI project templates (see below), and `winapp` is not bundled, so it is one more install.

## New projects

There is no WinUI project template in `data/templates`. `winapp new` only wraps `dotnet new` and the official template pack,
and New Project already runs on `Microsoft.TemplateEngine`, the engine `dotnet new` uses, with
`TemplateDiscoveryService.InstallTemplatePackageAsync(<NuGet id>)` for installing a pack.
So no winapp call is needed to create a project: install `Microsoft.WindowsAppSDK.WinUI.CSharp.Templates` (the official pack;
at the time of writing a preview) and the templates appear under Desktop, which already filters on the `WinUI` tag. Whether
the engine instantiates them correctly was not tried.
