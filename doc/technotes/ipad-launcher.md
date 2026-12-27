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
- Compiling ahead takes about 15 minutes, and the iOS SDK does it again in every build. The libraries of the second runtime take one minute more
  (`Invoke-Crossgen`).
- The application has the version of the IDE, and the number of commits as its build number. `make-icon.ps1` makes the icon, and the pieces of
  the logo for the start picture, from the web version's start page. `build.ps1 -Store` makes the package for the App Store: without the DevFlow
  agent, for iPads with an M1 or better and iPadOS 26. It is not signed for the store, and has not been uploaded.
- Only `Microsoft.iOS` is trimmed. Whole, it would link all of Apple's frameworks, also those for which an application has to ask the user. Everything
  else stays as it is, because the IDE's files use parts that no compiler sees here. A newer library of the .NET SDK takes the place of one from a
  package (`obj/Libraries`).
- `sign.ps1 -BundleId <id>` gives the application the id of the profile. It makes and renews nothing: a profile has to be made in Xcode first.
- `run.ps1 -NoInstall OD_TEST_MODE=1 DEVFLOW_ENABLE=1` starts the installed application with settings of the IDE. While it runs, the DevFlow agent
  is reachable at `localhost:9299`, or at another port with `-Port`. The iPad has to be unlocked.

## What is where

| Part of `OpenDevelop.app` | Contents |
|---|---|
| the application | WPF (OpenAvalon) and Roslyn, compiled ahead; `IdeLauncher.cs`, `IdeFiles.cs` |
| `OpenDevelop.iPad.Ide.dll` | the launcher's half that uses the IDE's types (`Ide/`). The application's project does not refer to them |
| `ide` | the IDE: assemblies, `data`, `AddIns`, collected by `../Shared/stage-ide.ps1`. Add-ins are loaded by path, so they are files |
| `dotnet` | the managed part of the .NET SDK and the packages of a project with WPF or Windows Forms, collected by `../Shared/Sdk/pack-sdk.ps1` |
| `programs` | what a program of the user gets for itself: a console, and `Programs/`, which runs it |
| `licenses` | our licence and the notices, which **Help > Web** opens |
| `runtime` | the framework of a second .NET runtime for these programs, and in `runtime/wpf` OpenAvalon and what shows its windows (`Windows/`) |
| `Frameworks` | native libraries: those of the application, the second runtime (`ProgramRuntime`), the compiled code of its libraries (`ProgramCode`) and its debugger. The App Store takes them only as frameworks |

The bundle is read-only. The settings are in `Library/OpenDevelop` of the application's data, packages that a project restores in `Library/nuget`, and
the user's files in `Documents`, which the Files app and a computer on the cable can see. `Documents/Logs` has the log of this run and of the one before,
with the memory that was used: iPadOS ends an application that takes too much, without a message. The status bar warns when less than 400 MB are left
(`Ide/MemoryUse.cs`).

## What differs from a desktop

iPadOS starts no other program and compiles no code at run time. Everything runs in one process, and what is not part of the application is
interpreted.

- **Start.** `IdeLauncher` is what OpenAvalon's entry point creates as the application. `Ide/Starter.cs` prepares the process, and
  `../Shared/Ide/IdeStart.cs` starts the IDE.
- **The start picture** covers the IDE until its window no longer changes (`Starter.WhenReady`). The launch screen can only be a still picture, so it is a
  plain colour (`LaunchScreen.storyboard`), from which the web version's animation starts (`StartPicture.cs`). Core Animation moves it outside the process,
  while the start keeps the thread of the user interface busy.
- **`dotnet`.** `Ide/DotnetInProcess.cs` gives the IDE `build`, `restore`, `clean` and `msbuild` through a stream to `../Shared/Ide/BuildHost.cs`, which
  runs the packed SDK's MSBuild in the IDE's process. MSBuild takes the console while it runs, so
  the IDE's log goes to the console of the start (`Starter.SeparateLog`).
- **Programs that were built** run in the IDE's process too, if they are console programs or have windows of WPF or Windows Forms; anything else fails with "cannot start". The code is the web
  version's (`../Browser/Services`, `../Browser/Build/ProgramRun.cs`), which has a process for each program. What the iPad has in its place:
  - `Ide/ProgramRuntime.cs` starts a second .NET runtime in the process with the first program, because a debugger stops every thread of a runtime. It is
    a copy of `libcoreclr` with another name: the system loads a library once. The libraries that .NET itself calls (`libSystem.*`) are there once
    for both. A runtime cannot start twice, so it stays. The two talk through pipes, and
    `Programs/Host.cs` is the other end.
  - A runtime writes into its compiled code, so the second one has its own: `build.ps1` compiles the framework and OpenAvalon once more, into
    `ProgramCode`, and `Ide/CompiledCode.cs` hands it to the runtime. The iOS SDK leaves out the debug information of what it compiles, and then a
    debugger sees no call stack; this code has it. A program itself is interpreted.
  - `Programs/ProgramContext.cs` is a load context for one run. The framework is there once; the program, its libraries, a console
    (`../Browser/Runtime/Console`) and what runs it (`Programs/`) are loaded anew, so their static members belong to the run. The contexts stay in
    memory until the IDE ends.
  - `Programs/ProgramWeaver.cs` changes the program with Mono.Cecil and writes it, with its symbols, to a folder of the run: a debugger reads symbols
    from files, and the runtime would give an old file again after the next build. The folder goes with the run, or the breakpoints of the next one
    would go to the old copy, which is still loaded. No thread can be ended from outside, so methods and loops of the user's code ask
    whether the program has ended, and get an exception then. `Programs/ProcessMembers.cs` stands in for `Environment.Exit`, `AppContext.BaseDirectory`
    and the like.
  - An exception that nobody catches ends the program and not the IDE (`ExceptionHandling.SetUnhandledExceptionHandler`). A stack overflow, or a crash
    outside of .NET, ends both; unsaved text comes back.
  - The environment belongs to the runtime, but the current folder to the process. So one program runs at a time, starting another one ends it, and a
    build waits for its end and says so (`BuildHost.TakeTurn`).
- **A program with WPF or Windows Forms** has its own window of iPadOS beside the IDE, which the user can move and size like any other. `ProgramWindow.cs` opens it and sends the
  mouse and the keyboard as messages; `Windows/Surface.cs` draws in it from the second runtime, on the thread of the program.
  - OpenAvalon is loaded once for all programs, in the default load context, because only there its compiled code is used. A program so gets the
    OpenAvalon of the IDE, whatever version its project names. What WPF keeps of a program is taken away before the next one
    (`Surface.ForgetProgram`, through private fields: a new OpenAvalon needs another look, and a field that is gone stops the start with its name).
  - The next message goes out when the program has taken the one before. A program that the debugger has stopped takes none, and the pipe would
    fill up and hold the IDE.
  - When a window beside the IDE closes, iPadOS may show the home screen and pause the IDE. `ProgramWindow.Close` has the order that prevents it.
- **Windows Forms** asks a platform for everything that an operating system does. OpenAvalon has one for desktops only, so programs get the web version's
  (`../Browser/WindowsForms`): the window of iPadOS is their screen, and each form has a title bar of its own on it, to move, resize, maximize and minimize it.
  `Surface.StartForms` puts it in the place of the desktop's, which the start code of the program registers. It also
  - gives ProGPU the fonts of iPadOS, whose folder it does not know (`FontApi.GetSystemFontDirectories`),
  - sets `Application.StartupPath` and `ExecutablePath` to the program's, because Windows Forms would take the IDE's,
  - handles `Application.ThreadException` with the usual dialog, whose Quit would otherwise end the IDE's process. `Surface.Turn` brings the errors of input there, which does not come as
    messages of a window. In the debugger neither happens, so that it stops at the error.

  `Surface.ForgetForms` takes away what Windows Forms keeps of a program, also through private fields.
- **The debugger** is SharpDbg, as on a desktop, and not the web version's. The IDE starts `dotnet SharpDbg.Cli.dll`, and `Ide/DebugSession.cs` answers with
  SharpDbg's adapter in the IDE's runtime. It debugs the second runtime through the .NET debugging libraries, which are frameworks too
  (`ProgramRuntime.CreateCorDebug`); instead of starting a process it orders a run (`IInProcessProgram` of SharpDbg). What differs:
  - An exception that nobody catches stops the program where it is thrown in `Main`, a thread or the thread pool. That of an `async void` method has only
    code of the framework on the stack by then, so it is sent once more through a method that the weaver adds (`ProgramRun.ShowToDebugger`).
  - The setting to decompile while debugging is off until the user turns it on. A stop in the framework would decompile CoreLib, which takes minutes here.
  - There is no attaching, dump, disassembly or registers, and no change of code while the program runs.
- **Paths** start with `/private/var`, not with the link `/var` that iPadOS gives: the compiler writes the real path into the symbols.
- **One version of each library.** The IDE and the SDK have about 40 libraries in common. The process can have only one of each, so `build.ps1` keeps the
  newer one. It also stops when a library that was compiled ahead is not the one in the IDE's folder, because .NET would end the application, and when
  the SDK's compiler needs a newer Roslyn than the IDE has.
- **Roslyn's index** stays in memory (`RoslynHostServices` in the C# service), because iOS does not tell the main module of a process.
- **XAML's language server** runs in the IDE's process as on Android (`../Shared/Ide/XamlServer.cs`). Its `dotnet msbuild` commands go to
  `DotnetInProcess` through the server's `DotnetCommand.Run`, so they wait while a build runs. .NET for iOS has no named pipes
  (`PlatformNotSupportedException`), so `Starter.cs` switches on `InMemoryLanguageServers`, which connects the IDE to an extension's
  `LanguageServerProvider` without one.
- **Links** open in Safari, also a page of the user's own web server: the App Store has refused applications that show generated programs inside themselves.
  When Safari covers the IDE, iPadOS pauses the server and the debugger after about half a minute (`IdeLauncher.KeepServing`), so the status bar asks
  to put the two side by side.
- **File dialogs** are the IDE's own (`../Shared/FileDialogs.cs`) over `Documents` and the folders that the user has
  picked in the system's dialog, which a button opens. Bookmarks keep the access to those folders for the next run (`SystemFileDialogs.cs`).
- **Paths change** with every update of the application, because its folder gets another name. `Ide/MovedFolders.cs` changes them in the settings before the
  IDE reads these, and renames the settings of solutions and projects, whose names are made of the paths. It also deletes the `obj` folders, which are full of
  paths that a build would keep.
- **Changes of files** by other applications: .NET for iOS has no `FileSystemWatcher`. `Ide/FileWatchers.cs` asks for the times of the files every two
  seconds, or less often in large folders. The template engine does without (`TEMPLATE_ENGINE_DISABLE_FILEWATCHER`).
- **Templates** whose projects cannot be built are removed by `build.ps1`: F#, extensions, and those that start a program (Playwright, gRPC, Node).
- **ASP.NET Core** is packed with its SDKs and its framework (`pack-sdk.ps1 -Web`). A web server is a console program: its framework is loaded for each
  run, and what it listens to is closed when it ends (`ProcessMembers.Listen`), because the port would stay in use.
- **The terminal** has the web version's command line (`../Browser/Services`), as no shell can be started: `dotnet`, and commands for files. Its engine is
  LibGhostty, linked into the application as a static library by the package `LibGhostty.Net`.
- **`git`** is libgit2 in the IDE's process, from the package `LeXtudio.EmbeddedGit`, linked like the terminal's engine: <https://github.com/lextudio/embedded-git> says
  what it can do. `Ide/DeviceGit.cs` runs each command on a thread of its own, one after the other, for the terminal and for the add-ins; the part that the
  web version has too is in `../Browser/Services/Dotnet.cs`. `Library/git/git`, first on the PATH, is an empty file that only shows the IDE that there is one.
  It is not `Git.IsComplete`, so the Git Workbench and Git Changes only say that they need the full git, and the commands of the Projects pad show git's own
  output. Commit asks for a message and takes all changes. The settings of a user are in `Documents/.gitconfig`.
- **GitHub** gets the token of the GitHub add-in's sign-in, which the keychain keeps. On a tablet that is the sign-in of the GitHub App "OpenDevelop Mobile", which may
  write to the repositories that the user has chosen for it; the app of a desktop only reads. Other servers are asked without a sign-in.
- **Unsaved text** is kept as on Android (`../Shared/LastSession.cs`): iPadOS may end an application in the background.
- **Add-ins and entries that cannot work** are not in the bundle. `build.ps1` names the add-ins that are left out, with the reason; the menu entries, pads and
  settings of the others are in `../Shared/hidden-entries.txt`, which the web version uses too, and `iPad/hidden-entries.txt`. An entry that no longer
  exists stops the packing. Add-ins from the settings folder are not loaded, and there is no AddIn Manager: an application of the App Store may
  not install code that changes it. The status bar says why a form or the first XAML file opens as text (`../Shared/DesignerNotice.cs`).
- **Programs and libraries of macOS** are left out of the bundle: iPadOS refuses an application that holds them.

## Sizes

Release, .NET SDK 11.0.101, OpenAvalon 12.0.0-preview.230:

| Part | MB |
|---|---|
| compiled ahead (`Frameworks`), the second runtime's code included (188) | 531 |
| the libraries of the second runtime (`runtime`) | 66 |
| the same assemblies as IL | 58 |
| `ide` | 341 |
| `dotnet` | 348 |

The workbench is there 2.0 seconds after the launcher's first line, 2.6 at the first start after an installation. The first completion list takes 1 second,
the next ones 0.3, a first build of a small console project 3 seconds. In XAML the first list needs about 10 seconds, because the server reads the
project first, and the next ones 0.6 (iPad with 4 GB, iPadOS 17).

A small WPF program shows its window about one second after its start, and draws a picture in 11 to 26 ms when it goes on drawing. The IDE uses about
150 MB more memory with it.

## Limits

- Only console programs, web servers and programs with WPF or Windows Forms run. The window of a program has no input method, so there is no Chinese or Japanese text
  to type, and no soft keyboard. There is no designer, no test run, and no language server but the one for XAML.
- Git has no rebase, stash, tag, hooks, Git LFS and SSH.
- An application in the background is paused, and a web server with it. Beside Safari on the screen it goes on.
- Hot Reload is off. The runtime accepts a change (`MetadataUpdater.IsSupported` is true), but its interpreter goes on with the old method, and the programs
  that are started afterwards end at once. Tried on 2026-12-25 with .NET 11.
- All forms of a program are in its one window of iPadOS. A form that is larger than the window is cut off, and has to be moved or maximized. The file
  dialogs of Windows Forms answer Cancel at once. A `MessageBox` of Windows Forms is not in the middle of its form but at the lower right: OpenAvalon
  12.0.0-preview.230 takes the form's device pixels for units of 96 DPI.
- The IDE is not offered for opening a file in the Files app: OpenAvalon does not pass on the access to such a file.
- `BuildHost.PrepareConsole` fills private fields of `System.Console`; a new runtime may need another look.
