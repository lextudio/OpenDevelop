# The Android launcher

`src/Main/Launchers/Android` starts the IDE on an Android tablet (arm64, Android 11 or later). It is an experiment: built by hand,
not part of the solution, the CI or a release.

## Build and run

```bash
./build.ps1                                   # the desktop build, whose files are used
src/Main/Launchers/Android/build.sh           # artifacts/android/OpenDevelop.apk, with everything in it
src/Main/Launchers/Android/run.sh             # installs and starts it; no `adb root` needed
src/Main/Launchers/Android/Tests/run.sh       # builds projects as the tablet does, on this computer
```

`build.sh` lists what it needs. `run.sh OD_TEST_MODE=1 DEVFLOW_ENABLE=1` passes settings to the IDE; the DevFlow agent is then
reachable after `adb forward tcp:9299 tcp:9299`. The log is in `adb logcat` under the tag `DOTNET`, with `[launcher]`, `[build]`,
`[designer]` and `[program]` in front.

## What is where

| Part | Contents |
|---|---|
| the package | WPF (OpenAvalon), precompiled by `Precompile.targets`; the two activities, the three services; `libdotnet.so` |
| `files/app/OpenDevelop.Android.Ide.dll` | the launcher's half that uses the IDE's types (`Ide/`). The package cannot: it has the IDE's assemblies only in the archive |
| `files/app/ide` | the IDE: assemblies, `data`, `AddIns`, collected by `../Shared/stage-ide.ps1`. Add-ins are loaded by path, so they are files |
| `files/app/dotnet` | the managed part of the .NET SDK and the packages of a WPF project, collected by `../Shared/Sdk/pack-sdk.ps1` |
| `files/app/program` | `System.Console` for the programs that the user runs, from `../Browser/Runtime/Console` |
| `files/config`, `files/home` | the settings and the home folder, with the packages that the user restores (`.nuget/packages`) |

The package holds `files/app` as one archive (`PackedFiles.cs`), because the IDE needs real files. The first start of each version unpacks it
(`SetupActivity.cs`; about 700 MB, some seconds on an emulator) and writes `files/app/stamp` last. Without the package's own stamp the folder is
deleted and unpacked again, so an interrupted unpacking and an update need nothing else. The user's files are outside of it.

Until the IDE has a window, `StartScreen.cs` shows the start of the web version. `make-start-logo.ps1` makes Android's animation and the icon from
that page's picture. Android plays it on its render thread, so it goes on while the start keeps the main thread busy. It costs about half a second of
the start on an emulator with a GPU, and several seconds on one without.

## What differs from a desktop

Android lets an application start only programs that were installed with its package, and that program cannot be .NET.

- **Start.** `IdeLauncher` is what OpenAvalon's entry point creates as the application. `Ide/Starter.cs` prepares the process, and
  `../Shared/Ide/IdeStart.cs` uses `HostedStartup`, in two steps, so that Android gets answers to its events in between.
- **`dotnet`.** The IDE starts `files/app/dotnet/dotnet`, a link to `libdotnet.so` (`Native/dotnet.c`). It passes its folder, arguments and
  environment through a socket to a process of the application and copies back the output (`../Shared/Ide/WorkerProtocol.cs`). The process of
  `BuildService` runs MSBuild for `build`, `restore`, `clean` and `msbuild`; the process of `DesignerService` runs one WPF design host;
  the process of `ProgramService` runs one program that was built (`dotnet Program.dll`). Killing `dotnet` cancels the work.
- **Programs that were built.** Run Without Debugging shows them in the Terminal pad (`Ide/ProgramStarter.cs`); `dotnet Program.dll` in a terminal does
  the same. `Ide/ProgramHost.cs` loads the program into its process with the framework and the WPF of the package.
  - A console program reads straight from the terminal of the `dotnet` that waits for it, which the process finds through the socket
    (`Ide/ProgramConsole.cs`). So editing a line, the echo and Ctrl+C are the terminal's.
  - A WPF program gets a screen of its own (`ProgramActivity`). Back closes it as it closes the program's window. The application object is made from
    the class of App.xaml, because Android's loop runs it, not `Main`.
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

- One program at a time; a second one ends with a message. Its libraries come from its folder, but the framework and WPF are always those of the package.
- WPF programs only with the `Main` that is made from App.xaml, and no Windows Forms. The first picture took about 6 seconds on an emulator.
- `Console.KeyAvailable` is always false, and a console program does not learn that its terminal has another size, as in the web version.
- A WPF program covers the IDE, and Android ends an IDE whose main thread does not answer for 5 seconds at that moment; the next start restores the
  session. It happened once, while a solution was loading. Opening a solution's files again and creating the first editor and designer block the
  thread for 1 to 3 seconds each, longer while the program's process starts too. Run therefore waits for the files (`Ide/ProgramStarter.cs`); what
  they start later can still coincide, for up to 3 seconds on an emulator. A program started from a terminal does not wait.
- Nothing can be debugged. Android lets no other process attach to the program's, so a debugger would have to work inside it, as the agent
  of `../sharpdbg` for Android applications does. Nothing of that has been tried.
- No Git, no other language servers, no other design hosts.
- No extensions that run in a process of their own; Chat and the Start Page are left out for that reason. The IDE opens the Start
  Page at a normal start, but not with `OD_TEST_MODE=1`, so an error there shows only in a start without test mode.
- NuGet refuses packages that their authors signed, such as Newtonsoft.Json: it does not use the SDK's root certificates on Android, and .NET
  reports an expired certificate there as a missing chain (`PartialChain`: NU3012, NU3028). The way around it is to turn the check off in
  **Tools > Options > Package Management > General**. NuGet's own switch, `DOTNET_NUGET_SIGNATURE_VERIFICATION`, has no effect on Android by
  itself, so `BuildHost.TakeSignatureCheck` passes it on. The terminal inherits the variable too.
- `Precompile.targets` uses item lists of the Android SDK that are not public. It fails the build when they are empty.
- `BuildHost.PrepareConsole` fills private fields of `System.Console`; a new runtime may need another look. It writes a line to the log
  when it knows too few of them.

## State and open steps

Work stopped on 2026-12-25; the next version may take it up again. Checked on an Android 16 emulator without `adb root`: installation, the first
start, an unpacking that is stopped half way, an update that keeps the user's files, too little storage, the terminal, and console and WPF
programs that are built and run. Nothing has been tried on a real tablet, and no package has been published.

- **Real tablet.** It needs a 64-bit ARM processor, Android 11 or later, about 1.2 GB of free storage and USB debugging.
- **Signatures.** Repair the check instead of turning it off: give NuGet the root certificates of the SDK's `trustedroots`, and build the chain of an
  expired certificate for a time at which it was valid. NuGet's `X509TrustStore` has internal setters for its chain factories.
- **Size.** 186 MB in 387 of the unpacked files are second copies. Links could replace them, if the SDK's resolvers and assembly loading do not take the
  folder of the link's target for the file's own.
- **Free storage at an update.** The old files are deleted before the free storage is checked. When it is too little even then, the IDE does not start
  until there is room; the user's files are not affected.
