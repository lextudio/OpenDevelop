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
| the package | WPF (OpenAvalon), precompiled by `Precompile.targets`; the two activities, the four services; `libdotnet.so` |
| `files/app/OpenDevelop.Android.Ide.dll` | the launcher's half that uses the IDE's types (`Ide/`). The package cannot: it has the IDE's assemblies only in the archive |
| `files/app/ide` | the IDE: assemblies, `data`, `AddIns`, collected by `../Shared/stage-ide.ps1`. Add-ins are loaded by path, so they are files |
| `files/app/dotnet` | the managed part of the .NET SDK and the packages of a WPF project, collected by `../Shared/Sdk/pack-sdk.ps1` |
| `files/app/program` | `System.Console` for the programs that the user runs, from `../Browser/Runtime/Console` |
| `files/app/licenses` | the licenses and notices of the IDE; in `libraries`, by `../Shared/pack-licenses.ps1`, those of the .NET runtime and of every package and project in the application. The script stops the build when it does not know where an assembly comes from or finds no license. Those of the SDK are in `dotnet` |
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
  the process of `ProgramService` runs one program that was built (`dotnet Program.dll`), and that of `TestService` the tests
  of one project. Killing `dotnet` cancels the work. Only the build's process always runs. An idle one takes about 100 MB, so `dotnet` asks the IDE to start
  the others (`OD_BELL`, `Ide/WorkerBell.cs`), and they end with their work.
- **`git`** is git itself: the package `LeXtudio.AndroidGit` (<https://github.com/lextudio/android-git>) has it as programs that Android installs, and
  `files/app/git`, first on the PATH, has links to them beside git's scripts. `Ide/GitPrograms.cs` sets the variables that it needs, such as the file with
  the system's certificates. Everything of the Git add-in works as on a desktop. For GitHub it gets the token of the GitHub add-in's sign-in from a credential helper
  `git-credential-opendevelop`, one more link to `libdotnet.so`, which asks the IDE at the socket `OD_CREDENTIAL_SOCKET`. For other servers it asks in the terminal.
  A hook runs if it is a script for a shell: a change to git gives it to the system's shell, as Android does not let the application start it.
- **Secrets**, such as that sign-in, are files in `files/config/secrets`, encrypted with a key that Android keeps (`Secrets.cs`, `Ide/SecretStore.cs`).
  The IDE knows only `ISecretStore`, for which `SystemSecretStore` uses the stores of the other systems.
- **Programs that were built.** Run Without Debugging shows them in the Terminal pad (`Ide/ProgramStarter.cs`); `dotnet Program.dll` in a terminal does
  the same. `Ide/ProgramHost.cs` loads the program into its process with the framework and the WPF of the package.
  - A console program reads straight from the terminal of the `dotnet` that waits for it, which the process finds through the socket
    (`Ide/ProgramConsole.cs`). So editing a line, the echo and Ctrl+C are the terminal's.
  - A WPF program gets a screen of its own (`ProgramActivity`). Back closes it as it closes the program's window. The application object is made from
    the class of App.xaml, because Android's loop runs it, not `Main`.
  - A Windows Forms program gets the same screen. What Windows Forms asks of an operating system comes from the web version
    (`Launchers/Browser/WindowsForms`, copied to `program/`), which draws all forms on one surface. `ProgramHost.CreateForms` calls the
    program's `Main` on the main thread, inside a WPF application of its own; the loop of `Application.Run` handles Android's messages like
    a dialog's. `ProgramActivity.StartForms` registers Android's fonts and moves the forms below the status bar, where their input is. Back
    presses the close button of the form in front. The program uses the IDE's Windows Forms, not the one in its folder.
  - **ASP.NET Core** is packed with its SDKs and its framework (`pack-sdk.ps1 -Web`). A web server is a console program that finds the framework in
    `dotnet/shared`. The IDE starts it with `dotnet run`, which `Native/dotnet.c` makes of three steps: build, ask MSBuild for `TargetPath`, run that.
  - Android freezes an application about a minute after another one, such as the browser with the server's page, has covered it. So while a program
    without a screen runs, `ProgramService` is a foreground service with a notification, and is bound to the IDE's process. Android 13 and later show the
    notification only if the user allows it, which nothing asks for; the service works without.
- **Debugger.** SharpDbg's adapter runs in the IDE's process (`Ide/DebugSession.cs`, which the IDE starts as `dotnet SharpDbg.Cli.dll`) and attaches to
  the program's process, one of the same application.
  - `OD_DEBUG_SOCKET` tells the program to wait before it is loaded. It sends its process id and the address of its runtime (`Ide/DebugChannel.cs`),
    with which `Ide/ProgramDebugger.cs` creates the debugging interface of `libmscordbi.so`. That library and `libmscordaccore.so` are in the
    package. They reach the runtime through its pipes in the cache folder, whose names contain the time at which the process started. Android hides
    that time from the application's other processes, unless a process allows it with `PR_SET_DUMPABLE`.
  - The framework comes from the package and not from files, so SharpDbg reads it from the program's memory.
  - An unhandled exception stops the debugger where it is thrown, because nothing around `Main` catches it, and `Main` is not called by reflection.
  - A WPF program and the IDE cover each other. `Ide/ProgramScreen.cs` shows the IDE at a stop, and the program when it has run for a moment. While the
    program is bound to `IdeService`, Android does not freeze the covered IDE, and the launcher's part of the activity (`Activity.cs`) handles WPF's
    messages, which OpenAvalon does only for a visible window.
  - Android ends a process that does not answer the events of its window for 5 seconds, and a stopped program answers nothing. So at a stop the
    debugger evaluates `ProgramHost.LeaveScreen()` on the stopped thread. If that is the main thread, Android's messages are handled there until the
    program's screen is gone, but not those of the program's dispatcher. Otherwise the main thread runs meanwhile (`ThreadBesideEvaluation`).
  - OpenAvalon lets the program handle messages inside of Android's calls such as `onResume`. A stop there would leave Android with a wrong state of the
    screen, which then stays blank, so a debugged program gets that part after the call (`ProgramActivity.Change`).
- **Unit tests.** The Unit Tests pad starts `dotnet exec Tests.dll --server ...` to find or run the tests of a project, and talks to it through a TCP port.
  `Ide/TestHost.cs` runs that in a process of its own, so a program of the user can run meanwhile. The tests of several projects wait for
  each other. Debugging a test uses the program's process.
  xUnit.net v3 refuses to build without a program file of its own; `../Shared/Sdk/InProcess.targets` gives it the value it wants during its check only.
- **Signatures of packages.** NuGet uses the root certificates of the SDK (`trustedroots`) on Linux and macOS only, and .NET on Android reports a chain
  with an expired certificate as one without a root. `Ide/PackageSignatures.cs` gives NuGet these certificates, in the IDE's process and the build's, and
  builds such a chain again for the time before the certificate expired. It uses internal types of NuGet; when they change, a line in the log tells it, and
  NuGet refuses packages that their authors signed. NuGet's switch `DOTNET_NUGET_SIGNATURE_VERIFICATION` has no effect on Android by itself, so
  `BuildHost.TakeSignatureCheck` passes on what the user chose in **Tools > Options > Package Management > General**.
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
- WPF programs only with the `Main` that is made from App.xaml. The first picture took about 6 seconds on an emulator.
- A WPF program cannot also open forms of Windows Forms. On a screen as narrow as a phone's, the exception dialog of Windows Forms is cut off.
- `Console.KeyAvailable` is always false, and a console program does not learn that its terminal has another size, as in the web version.
- A WPF program covers the IDE, and Android ends an IDE whose main thread does not answer for 5 seconds at that moment; the next start restores the
  session. It happened once, while a solution was loading. Opening a solution's files again and creating the first editor and designer block the
  thread for 1 to 3 seconds each, longer while the program's process starts too. Run therefore waits for the files (`Ide/ProgramStarter.cs`); what
  they start later can still coincide, for up to 3 seconds on an emulator. A program started from a terminal does not wait.
- A debugged WPF program that the user leaves while it is stopped, or whose main thread waits for another stopped thread, can still be ended by Android.
- Git has no Git LFS, no SSH, no editor, and no hooks that are not for a shell.
  The user has to set a name and an address in a terminal before the first commit, as git says then.
- No F# projects, no other language servers, no other design hosts.
  `build.sh` leaves out the add-ins for them, and `hide-unsupported.ps1` the menu entries, pads, options (`hidden-entries.txt`) and templates that cannot
  work. What starts to work has to be taken out of these lists. Disassembly is hidden because its library does not exist for Android; Registers work.
- No extensions that run in a process of their own; Chat and the Start Page are left out for that reason. The IDE opens the Start
  Page at a normal start, but not with `OD_TEST_MODE=1`, so an error there shows only in a start without test mode.
- `Precompile.targets` uses item lists of the Android SDK that are not public. It fails the build when they are empty.
- `BuildHost.PrepareConsole` fills private fields of `System.Console`; a new runtime may need another look. It writes a line to the log
  when it knows too few of them.

## State and open steps

Checked on an Android 16 emulator without `adb root`: installation, the first
start, an unpacking that is stopped half way, an update that keeps the user's files, too little storage, the terminal, and console and WPF
programs that are built, run and debugged. Nothing has been tried on a real tablet, and no package has been published.

- **SharpDbg.** Evaluating an expression, and with it a stop in a WPF program for more than 5 seconds, needs SharpDbg 1.0.0-lextudio.52106026992.1 or later,
  which is pinned.
- **Git.** Checked: `tests/device.sh` of the package's repository in the terminal, a clone from the GitHub add-in's window, and the Git Workbench and Git Changes
  with a diff and a commit. Not tried: a sign-in at GitHub, and with it private repositories and a push.
- **Unit tests.** Checked with xUnit.net v3 3.2.2 and MSTest 4.0.2. Not tried: NUnit, and tests that use WPF or Windows Forms.
- **Real tablet.** It needs a 64-bit ARM processor, Android 11 or later, about 1.2 GB of free storage and USB debugging.
- **Size.** 186 MB in 387 of the unpacked files are second copies. Links could replace them, if the SDK's resolvers and assembly loading do not take the
  folder of the link's target for the file's own.
- **Free storage at an update.** The old files are deleted before the free storage is checked. When it is too little even then, the IDE does not start
  until there is room; the user's files are not affected.
