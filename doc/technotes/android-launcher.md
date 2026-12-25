# The Android launcher

`src/Main/Launchers/Android` starts the IDE on an Android tablet (arm64, Android 11 or later). It is an experiment: built by hand,
not part of the solution, the CI or a release.

## Build and run

```bash
./build.ps1                                   # the desktop build, whose files are used
src/Main/Launchers/Android/build.sh           # artifacts/android/OpenDevelop.apk and artifacts/android/files
src/Main/Launchers/Android/run.sh             # installs and starts it on an emulator with `adb root`
src/Main/Launchers/Android/Tests/run.sh       # builds projects as the tablet does, on this computer
```

`build.sh` lists what it needs. `run.sh OD_TEST_MODE=1 DEVFLOW_ENABLE=1` passes settings to the IDE; the DevFlow agent is then
reachable after `adb forward tcp:9299 tcp:9299`. The log is in `adb logcat` under the tag `DOTNET`, with `[launcher]`, `[build]` and
`[designer]` in front.

## What is where

| Part | Contents |
|---|---|
| the package | WPF (OpenAvalon), precompiled by `Precompile.targets`; the activity, the two services; `libdotnet.so` |
| `files/OpenDevelop.Android.Ide.dll` | the launcher's half that uses the IDE's types (`Ide/`). The package cannot: it does not have the IDE's assemblies |
| `files/ide` | the IDE: assemblies, `data`, `AddIns`, collected by `../Shared/stage-ide.ps1`. Add-ins are loaded by path, so they are files |
| `files/dotnet` | the managed part of the .NET SDK and the packages of a WPF project, collected by `../Shared/Sdk/pack-sdk.ps1` |
| `files/config`, `files/home` | the settings and the home folder |

## What differs from a desktop

Android lets an application start only programs that were installed with its package, and that program cannot be .NET.

- **Start.** `IdeLauncher` is what OpenAvalon's entry point creates as the application. `Ide/Starter.cs` prepares the process, and
  `../Shared/Ide/IdeStart.cs` uses `HostedStartup`, in two steps, so that Android gets answers to its events in between.
- **`dotnet`.** The IDE starts `files/dotnet/dotnet`, a link to `libdotnet.so` (`Native/dotnet.c`). It passes its folder, arguments and
  environment through a socket to a process of the application and copies back the output (`../Shared/Ide/WorkerProtocol.cs`). The process of
  `BuildService` runs MSBuild for `build`, `restore`, `clean` and `msbuild`; the process of `DesignerService` runs one WPF design host.
  Killing `dotnet` cancels the work.
- **C# service.** It runs in the IDE's process (`../Shared/Ide/HostStarter.cs`).
- **XAML language service.** It runs in the IDE's process as well (`../Shared/Ide/XamlServer.cs`, `XamlLanguageServers.StartInProcess`), with the
  IDE's Roslyn. It reads a project through the `dotnet` above, so it waits while a build runs. Members made by source generators are missing: they
  need a program of their own.
- **Compilers.** The packed SDK runs them in its own process (`../Shared/InProcessCsc`, `../Shared/Sdk/InProcess.props`).
- **Terminal.** `/system/bin/sh` in a pseudo-terminal of LibGhostty.Net (`Ide/TerminalStarter.cs`).
- **Links** open in the browser (`../Shared/Ide/LinkOpener.cs`). Other applications cannot read the IDE's files, so opening a file or folder
  outside the IDE ends in a message.
- **File dialogs** are the IDE's own (`../Shared/FileDialogs.cs`) over `files/home`, because Android gives no path to a folder that the user picks
  and hands over a solution without its projects. A button opens Android's picker for a single document of another application.
- **Back** hides the keyboard first. In the main window it then puts the IDE into the background.
- **Unsaved text.** Android may end a process in the background. `../Shared/LastSession.cs`, also used by the web version, keeps the names of what is
  open and copies of unsaved text in `files/config/session`, every second and whenever the IDE leaves the screen, and the next start brings them back.
  Text whose file has changed meanwhile, or that was open in two starts that failed, is not put into the file: it becomes a new document, or a
  file in `files/home/unsaved-<time>`.

## Limits

- No program that was built can be run or debugged on the tablet; no Git, no other language servers, no other design hosts.
- No extensions that run in a process of their own; Chat and the Start Page are left out for that reason. The IDE opens the Start
  Page at a normal start, but not with `OD_TEST_MODE=1`, so an error there shows only in a start without test mode.
- A device without `adb root` needs another way to receive `files`; there is none yet.
- `Precompile.targets` uses item lists of the Android SDK that are not public. It fails the build when they are empty.
- `BuildHost.PrepareConsole` fills private fields of `System.Console`; a new runtime may need another look. It writes a line to the log
  when it knows too few of them.
