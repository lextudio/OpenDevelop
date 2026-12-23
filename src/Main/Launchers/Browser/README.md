# The browser launcher

Runs the IDE in a web page (WebAssembly, Chrome and Edge). It comes into the repository in parts and is not complete yet; it is
not part of the solution, of `build.ps1` or of CI.

## Runtime

In a browser's .NET every member of `ProcessStartInfo`, `Process`, `FileVersionInfo` and `FileSystemWatcher` throws, also those
that only hold data, and so do the events of a watcher. The IDE and MSBuild use them before they reach a service that the launcher
replaces. `Runtime` has small sources of these three assemblies:

| Assembly | What works | What does not |
|---|---|---|
| `System.Diagnostics.Process` | `ProcessStartInfo`; the page as the current process | a start fails with "not found" (`Win32Exception` 2); there are no other processes |
| `System.Diagnostics.FileVersionInfo` | the version and texts of a managed assembly, from its attributes | other files have none |
| `System.IO.FileSystem.Watcher` | the events' data | a watcher never reports; the IDE asks the launcher's `IFileWatcherSource` |

Programs, terminals and file changes come from the launcher's services, not from here.

Build one with `dotnet build Runtime/<folder> -c Release`; all go to `Runtime/bin`. `Runtime.targets` puts them in place of the files
of the same name in the runtime pack, for the page and its workers. They have its assembly version but no public key;
the runtime of a browser accepted that, interpreted and compiled ahead of time.

## CSharp

The C# and VB service (`Roslyn.Host`, a process of its own on the desktop) in a web worker. It uses the assemblies in the `RoslynHost`
folder of the last desktop build unchanged; only the connection differs: `Port/PortStream.cs` makes a stream of the messages between
the page and the worker.

```
./build.ps1                                                     # the desktop build, in the repository's folder
dotnet build Runtime/Process -c Release                         # likewise Runtime/FileVersion and Runtime/Watcher
dotnet publish CSharp/CSharpWorker.csproj -c Release -o CSharp/out
```

The page starts `CSharp/out/wwwroot/worker.js` as a module worker. The worker's first message is empty and says that the service
listens; after that every message of bytes is a piece of the JSON-RPC stream, and every text a line for the page's log.
`-p:RunAOTCompilation=true` compiles it ahead of time, which takes about five minutes.

With a page that is interpreted too, opening a C# file can keep the page busy for longer than the 30 seconds that the IDE waits for
the service, which is then started again. That page is for development only; one compiled ahead of time is idle again after one to
three seconds.

## Services

The services that the IDE asks for instead of starting processes itself, and its start (`BrowserStartup`). Compiled against the
assemblies of the last desktop build: `dotnet build Services/Services.csproj -c Release`.

| Interface | In the page |
|---|---|
| `IProgramProcessStarter` | `dotnet` and what it built, in workers: builds, the debug adapter, the user's programs. Anything else is "not found" |
| `ITerminalProcessStarter` | a small command line (`help` lists its commands) and the terminals of programs |
| `IDesignerHostStarter` | only the C# service; the designers' hosts do not run in a page |
| `IExtensionProcessStarter` | extensions in the page itself, over streams in memory |
| `IFileWatcherSource` | changes in folders of the computer that the user opened, reported by the page |

They call functions of the page's `globalThis.shell`, see `Page/wwwroot/start.js`. The page has one thread, so a
call that has to wait for a result uses a nested dispatcher frame (`PageWait`).

The command line has no pipes, no input files and no background commands.

`FileDialogs` are the IDE's file dialogs, over the files in the page, with a button that opens a folder of the computer.

`BlockingCalls` stand for calls that block their thread, see Patcher.

## Page

The web page: .NET, OpenAvalon's WPF, fonts and the terminal's engine. The IDE itself is not compiled into it but arrives as
files, because the IDE loads its add-ins by path.

```
dotnet publish Page/Page.csproj -c Release -o Page/out
```

`Page/out/wwwroot` is the site. The page does not start with this alone. `sdk.tar`, `build/` and samples come in later parts:

| File in the site | Contents |
|---|---|
| `ide.tar` | the IDE, see below |
| `sdk.tar` | the .NET SDK, unpacked to `/usr/local/share/dotnet` |
| `csharp/` | `CSharp/out/wwwroot` |
| `build/` | the worker for builds, programs and the debugger |

The server has to send `Cross-Origin-Opener-Policy: same-origin` and `Cross-Origin-Embedder-Policy: require-corp`, as the page shares
the SDK's memory with its workers.

| Address | |
|---|---|
| `?open=/a/b.sln;/c.cs` | opens these files |
| `?reset=1` | forgets the files that the browser kept |

Files that change in the page stay in the browser (IndexedDB) and are there again after a reload. A folder of the computer, chosen in
a dialog or dropped on the page, is `/folders/<name>`: changes go both ways, and a file that changed on both sides stays as it is
until the user has chosen. `bin`, `obj` and folders such as `.git` are not exchanged.

After a move to another OpenAvalon, delete `Page/obj`: a publish has kept assemblies of the version before (seen from 206 to 208).

## The IDE's files

```
./build.ps1                                                     # the desktop build, in the repository's folder
dotnet build Services/Services.csproj -c Release
dotnet build Patcher/Patcher.csproj -c Release
python3 pack_ide.py Page/out/wwwroot/ide.tar                    # after the page's publish, which replaces its folder
```

`pack_ide.py` collects the managed files of the desktop build in `artifacts/browser/ide` (`../Shared/stage_ide.py`), adds `Services`,
runs the Patcher and packs them, without the assemblies that the page's runtime has itself.

The Patcher changes copies of some assemblies in one respect: a call that blocks its thread until a task ends goes to `BlockingCalls`,
which waits in a nested dispatcher frame. `Patcher/blocking-calls.txt` names the assemblies, and with a reason the methods for which
the page is known to need this. When one of them is gone or does not block any more, the Patcher ends with an error and changes
nothing. It reports every method that it changed. A method that awaits needs no patch, so the list should get shorter.
