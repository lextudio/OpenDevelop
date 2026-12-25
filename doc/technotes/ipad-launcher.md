# The iPad launcher

`src/Main/Launchers/iPad` starts the IDE on an iPad (iPadOS 17 or later). It is an experiment: built by hand, not part of the solution, the CI
or a release. What it shares with the [Android launcher](android-launcher.md) is in `../Shared`.

## Build and run

```bash
export ShouldUnsetParentConfigurationAndPlatform=false
./build.ps1 sln -Configuration Release        # the desktop build, whose files are used
src/Main/Launchers/iPad/build.ps1             # artifacts/ipad/OpenDevelop.app
src/Main/Launchers/iPad/sign.ps1              # signs it with an installed provisioning profile
src/Main/Launchers/iPad/run.ps1               # installs and starts it on the iPad on the cable, and shows its log
```

- `build.ps1` needs a Mac with the iOS workload of the .NET SDK and the Xcode that goes with it, but no certificate. It stops when a part of the IDE
  was built for Debug: .NET 11.0.1's interpreter takes the wrong `catch` block in methods that were compiled without optimization. The variable
  above is for that: without it a solution build compiles the projects that the solution does not list for Debug. `-IdeSource` takes the
  desktop build of another checkout.
- Compiling ahead takes about 15 minutes, and the iOS SDK does it again in every build.
- `sign.ps1 -BundleId <id>` gives the application the id of the profile. It makes and renews nothing: a profile has to be made in Xcode first.
- `run.ps1 -NoInstall OD_TEST_MODE=1 DEVFLOW_ENABLE=1` starts the installed application with settings of the IDE. While it runs, the DevFlow agent
  is reachable at `localhost:9299`, or at another port with `-Port`. The iPad has to be unlocked.

## What is where

| Part of `OpenDevelop.app` | Contents |
|---|---|
| the application | WPF (OpenAvalon) and Roslyn, compiled ahead; `IdeLauncher.cs`, `IdeFiles.cs` |
| `OpenDevelop.iPad.Ide.dll` | the launcher's half that uses the IDE's types (`Ide/`). The application's project does not refer to them |
| `ide` | the IDE: assemblies, `data`, `AddIns`, collected by `../Shared/stage-ide.ps1`. Add-ins are loaded by path, so they are files |
| `dotnet` | the managed part of the .NET SDK and the packages of a WPF project, collected by `../Shared/Sdk/pack-sdk.ps1` |

The bundle is read-only. The settings are in `Library/OpenDevelop` of the application's data, packages that a project restores in `Library/nuget`, and
the user's files in `Documents`, which a computer on the cable can see.

## What differs from a desktop

iPadOS starts no other program and compiles no code at run time. Everything runs in one process, and what is not part of the application is
interpreted.

- **Start.** `IdeLauncher` is what OpenAvalon's entry point creates as the application. `Ide/Starter.cs` prepares the process, and
  `../Shared/Ide/IdeStart.cs` starts the IDE.
- **`dotnet`.** `Ide/DotnetInProcess.cs` gives the IDE `build`, `restore`, `clean` and `msbuild` through a stream to `../Shared/Ide/BuildHost.cs`, which
  runs the packed SDK's MSBuild in the IDE's process. Starting anything else fails with "cannot start". MSBuild takes the console while it runs, so
  the IDE's log goes to the console of the start (`Starter.SeparateLog`).
- **One version of each library.** The IDE and the SDK have about 40 libraries in common. The process can have only one of each, so `build.ps1` keeps the
  newer one. It also stops when a library that was compiled ahead is not the one in the IDE's folder, because .NET would end the application, and when
  the SDK's compiler needs a newer Roslyn than the IDE has.
- **Roslyn's index** stays in memory (`RoslynHostServices` in the C# service), because iOS does not tell the main module of a process.
- **XAML's language server** runs in the IDE's process as on Android (`../Shared/Ide/XamlServer.cs`). Its `dotnet msbuild` commands go to
  `DotnetInProcess` through the server's `DotnetCommand.Run`, so they wait while a build runs. .NET for iOS has no named pipes
  (`PlatformNotSupportedException`), so `Starter.cs` switches on `InMemoryLanguageServers`, which connects the IDE to an extension's
  `LanguageServerProvider` without one.
- **Links** open in the browser. **File dialogs** are the IDE's own (`../Shared/FileDialogs.cs`) over `Documents`.
- **Unsaved text** is kept as on Android (`../Shared/LastSession.cs`): iPadOS may end an application in the background.
- **Add-ins and entries that cannot work** are not in the bundle. `build.ps1` names the add-ins that are left out, with the reason; the menu entries, pads and
  settings of the others are in `../Shared/hidden-entries.txt`, which the web version uses too, and `iPad/hidden-entries.txt`. An entry that no longer
  exists stops the packing. Add-ins from the settings folder are not loaded, and there is no AddIn Manager: an application of the App Store may
  not install code that changes it. The status bar says why a form or the first XAML file opens as text (`../Shared/DesignerNotice.cs`).
- **Programs and libraries of macOS** are left out of the bundle: iPadOS refuses an application that holds them.

## Sizes

Release, OpenAvalon 12.0.0-preview.220, .NET SDK 11.0.101:

| Part | MB |
|---|---|
| compiled ahead (`Frameworks`) | 371 |
| the same assemblies as IL | 85 |
| `ide` | 355 |
| `dotnet` | 260 |
| the application | 1076 |
| compressed (zstd -10) | 272 |

The workbench is there 2.0 seconds after the launcher's first line, 2.6 at the first start after an installation. The first completion list takes 1 second,
the next ones 0.3, a first build of a small console project 3 seconds. In XAML the first list needs about 10 seconds, because the server reads the
project first, and the next ones 0.6 (iPad with 4 GB, iPadOS 17).

## Limits

- No program that was built can be run or debugged, and there is no terminal, no Git, no designer, no test run, and no language server but the one for XAML.
- Files of other applications cannot be opened. Files get into `Documents` over the cable.
- `BuildHost.PrepareConsole` fills private fields of `System.Console`; a new runtime may need another look.
