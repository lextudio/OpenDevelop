# The browser launcher

Runs the IDE in a web page (WebAssembly, Chrome and Edge). It is not part of the solution, of `build.ps1` or of CI.

```
./build.ps1 all                      # the desktop build, in the repository's folder
pwsh ./build-site.ps1                # the site, Page/out/wwwroot; -Aot compiles it ahead of time
pwsh ./serve.ps1                     # http://localhost:5320/
node Tests/run.mjs                   # the tests
```

`build-site.ps1` runs the steps that the sections below describe one by one. `serve.ps1` is for this computer only. In the page, `/ide/samples` has
small programs to start with (`Samples`). The scripts need PowerShell 7.5 or later and the .NET SDK, nothing else.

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

The worker that runs programs also gets a `System.Console` (`Runtime/Console`), as the browser's own one refuses colors, positions,
keys and lines. It sends a terminal's escape sequences and reads its keys. What .NET supports only on Windows throws here too.

Build one with `dotnet build Runtime/<folder> -c Release`; all go to `Runtime/bin`. `Runtime.targets` puts them in place of the files
of the same name in the runtime pack, for the page and its workers. They have the version of the original assembly but no public key;
the runtime of a browser accepted that, interpreted and compiled ahead of time.

## CSharp

The C# and VB service (`Roslyn.Host`, a process of its own on the desktop) in a web worker. It uses the assemblies in the `RoslynHost`
folder of the last desktop build unchanged; only the connection differs: `Port/PortStream.cs` makes a stream of the messages between
the page and the worker.

```
./build.ps1 all                                                 # the desktop build, in the repository's folder
dotnet build Runtime/Process -c Release                         # likewise Runtime/FileVersion and Runtime/Watcher
dotnet publish CSharp/CSharpWorker.csproj -c Release -o CSharp/out
```

The page starts `CSharp/out/wwwroot/worker.js` as a module worker. The worker's first message is empty and says that the service
listens; after that every message of bytes is a piece of the JSON-RPC stream, and every text a line for the page's log.
The worker has a file system of its own. Before a project goes to it, the page sends the files that the project names and that are new or have
changed: source files, references, analyzers and `.editorconfig` files (`RoslynHostProcessTransport.FilesOf`).
`-p:RunAOTCompilation=true` compiles it ahead of time, which takes about five minutes.

With a page that is interpreted too, opening a C# file can keep the page busy for longer than the 30 seconds that the IDE waits for
the service, which is then started again. That page is for development only; one compiled ahead of time is idle again after one to
three seconds.

## DesignHost

The IDE's own WPF design host (`WpfDesign.SurfaceHost`) in a web worker. Its assemblies come from the last desktop build and lie in `ide.tar`
at their usual place. The worker (`Page/wwwroot/design-worker.js`) starts the page's runtime a second time, so nothing more is downloaded, and
gets the host's folder and the user's files from the page. `DesignLauncher` in Page takes the place of `IdeLauncher` there.

One thread cannot wait for the GPU, so the host draws on the worker's canvas, which a script can copy at once, and leaves hit tests to WPF.
ProGPU's `main.js` is made for a page; the worker gives it as much of one as it asks for.

Only projects of OpenAvalon can be designed, as on macOS and Linux. An Expander that opens for the selection may be drawn before its
animation ends.

```
dotnet build DesignHost/DesignHost.csproj -c Release
```

It needs the page and the desktop build.

## FormsHost

The IDE's own Windows Forms design host (`FormsDesigner.Host`) in a worker of its own (`forms-worker.js`), as above. What differs:

- The host draws a form into a bitmap and reads it back. The worker loads `openavalon-dialogs.js`, so that a call can wait for the GPU. The browser goes
  on meanwhile, and `HostTurns` keeps the next request until the call has ended.
- Windows Forms asks `LibrePlatform` for windows. Nobody sees those of the host, so `HiddenWindows` has none.
- Windows Forms, Roslyn and other large libraries are among the IDE's own files. `pack-ide.ps1` leaves them out of the host's folder and writes their names
  into its `shared.txt`; the worker gets them from there.

```
dotnet build FormsHost/FormsHost.csproj -c Release
```

## Services

The services that the IDE asks for instead of starting processes itself, and its start (`BrowserStartup`). Compiled against the
assemblies of the last desktop build: `dotnet build Services/Services.csproj -c Release`.

| Interface | In the page |
|---|---|
| `IProgramProcessStarter` | `dotnet` and what it built, in workers: builds, the debug adapter, the user's programs. Anything else is "not found" |
| `ITerminalProcessStarter` | a small command line (`help` lists its commands) and the terminals of programs |
| `IDesignerHostStarter` | the C# service and the design hosts of WPF and Windows Forms, in workers |
| `ISystemOpener` | links in a new tab. Nothing outside the page can show its files and folders: a sentence says so |
| `IFileDownload` | the browser's download, for the decompiled source of an assembly (Source > Download Source) |
| `IExtensionProcessStarter` | extensions in the page itself, over streams in memory |
| `IFileWatcherSource` | changes in folders of the computer that the user opened, reported by the page |

They call functions of the page's `globalThis.shell`, see `Page/wwwroot/start.js`. The page has one thread, so a
call that has to wait for a result uses a nested dispatcher frame (`PageWait`).

The command line has no pipes, no input files and no background commands.

`FileDialogs` (in `../Shared`, also for Android) are the IDE's file dialogs, over the files in the page, with a button that opens a folder of the computer.

`BlockingCalls` stand for calls that block their thread, see Patcher.

## Page

The web page: .NET, OpenAvalon's WPF, fonts and the terminal's engine. The IDE itself is not compiled into it but arrives as
files, because the IDE loads its add-ins by path.

```
dotnet publish Page/Page.csproj -c Release -f net11.0-browser -o Page/out
```

`Page/out/wwwroot` is the site. The page needs more files beside it:

| File in the site | Contents |
|---|---|
| `ide.tar` | the IDE, see below |
| `sdk.tar` | the .NET SDK, unpacked to `/usr/local/share/dotnet`, see below. It is downloaded when a project opens or `dotnet` runs |
| `sdk-outline.tar` | the names in the SDK's folder that the IDE asks for when it starts, and the templates of File > New, less than 1 MB. Only templates whose programs run in a page are there |
| `csharp/` | `CSharp/out/wwwroot` |
| `build/` | `Build/out/wwwroot` |
| `git/` | `git`, from the package `LeXtudio.WebGit` |
| `debugger/`, `forms/` | `TabDebugger`, and `WindowsForms` with OpenAvalon's Windows Forms, for the tabs of programs that need them |

The server has to send `Cross-Origin-Opener-Policy: same-origin` and `Cross-Origin-Embedder-Policy: require-corp`, as the page shares
the SDK's memory with its workers.

Before it downloads the archives, the page checks what it needs (`requirements.js`): a screen larger than a phone's, WebGPU with an adapter, JSPI and shared
memory. When something is missing, it says so in one sentence, with links to the desktop version and to the comparison on the website, and stops.
Otherwise it draws a pixel with WebGPU and reads it back, in the page and in a worker (`drawing-check.js`): a browser on a computer without a working
graphics driver may draw without showing anything. As the check may be wrong, the button `Start anyway` goes on.

Until the first frame, `start-progress.js` shows the step that runs: `page`, `checks`, `ide`, `files`, `runtime`, `start`; the console has them with their
times. The start has failed when a download gives up or an error ends it, and stands still when nothing moves for 60 seconds, however long it takes in all.
Then the page loads again by itself, once in a tab until a start succeeds, and after that it says what is wrong, with a button. Nothing is written in the
files that the browser keeps. `index.html` says so when a script does not arrive. The texts are in `start-texts.js`, in English and in simplified and traditional Chinese.

| Address | |
|---|---|
| `/open/<owner>/<repository>` | clones the repository from GitHub and opens it, see Git. A branch may follow: `/open/<owner>/<repository>/tree/<branch>` |
| `?open=/a/b.sln;/c.cs` | opens these files |
| `?test=1` | lets scripts call the IDE's named actions, see Tests |

Files that change in the page stay in the browser (IndexedDB) and are there again after a reload. A folder of the computer, chosen in
a dialog or dropped on the page, is `/folders/<name>`: changes go both ways, and a file that changed on both sides stays as it is
until the user has chosen. To forget all of them, clear the site's data in the browser: no address does that, since other pages could link to it. `bin`, `obj` and folders such as `.git` are not exchanged.

`start.js` sets `MONO_INTERPRETER_OPTIONS=-precise`, as .NET 11.0.1's garbage collector can hang without it: about one page in four that was compiled ahead of
time stopped for good in its first build. It costs no measurable speed: decompiling a class of 87,000 characters took 1.2 s with and without it. Take it out again
when a servicing release of .NET has fixed the hang; to see whether it has, open a project in some thirty new pages and press Ctrl+F5 at once.

Delete `Page/obj` after a move to another OpenAvalon, and between an interpreted page and one compiled ahead of time: a publish keeps files of
the one before, and such a page may not start. `build-site.ps1` does it.

### Git

`git` is git itself, a program of its own in a worker (`git.js`, `git/worker.js`): <https://github.com/lextudio/web-git> says how it runs there and what it lacks. The Terminal pad,
the Git add-in with its views and the signs in the Projects pad use it. It has the GPL 2: the page and the IDE only send it messages, and the page of licenses says where its source is. It has a file system of its own. A command gets the files of its repository that
have changed, and what it changes comes back when it ends, so one that is stopped leaves no trace.

`/open/<owner>/<repository>` (`clone.js`) clones while the IDE loads, with its submodules, into `/home/repos/<owner>/<repository>`. `Services/OpenRepository.cs` then opens the solution, else a
project or the README nearest to the top, after the question whether to trust the folder. A clone that is there already is opened as it is.

GitHub does not answer pages of other sites, so the requests go through the site's own server: `/github/<owner>/<repository>.git/...`. `Site/server.js`, a Cloudflare Worker,
does that for the published site, `serve.ps1` on this computer. Both take only what git asks for, and the Worker only from its own pages and for users who have signed in. What differs from the desktop:

- Only repositories of github.com over HTTPS. An address for SSH is taken as one for HTTPS.
- No hooks, no editor (a message comes with `-m`) and no Git LFS, as nothing but git can start.
- The published site needs a sign-in for everything that goes to GitHub, also to clone a public repository (`sign-in.js`). That needs a GitHub App with the permission "Contents: Read and write", the redirect URI
  `https://<site>/github/signed-in` and expiring tokens. The Worker has its client ID and secret as `GITHUB_APP_ID` and `GITHUB_APP_SECRET`, and the last part of its address as `GITHUB_APP_NAME`.
  The button of the GitHub add-in (`src/AddIns/VersionControl/GitHubAddIn`) signs in here too, through `Services/PageSignIn.cs`; Git and the add-in share the token.
  The token is only in the page's memory, for eight hours at most. Without the app, and with `serve.ps1`, there is no sign-in, and public repositories can be read.
- A folder of the computer has no git here, as its `.git` stays out of the page.
- Everything has to fit into the browser's memory. Cloudflare's free plan takes 100 MB for one push.

### Large files

`pwsh ./split-site.ps1 Page/out/wwwroot` replaces the files of more than 25 MiB, which is Cloudflare's limit, with parts: `ide.tar`, `sdk.tar` and the two
`dotnet.native.*.wasm` that are compiled ahead of time. It comes after `build-site.ps1` and before `stamp-site.ps1`. The .NET SDK compresses them (`compress.cs`). The server has to
send the folder `parts` with `Content-Encoding: zstd`, as `serve.ps1` does. `parts.js` puts the parts together. Measured with three visits in one profile: a second
visit takes about 7 s with parts and without them.

### Versions, and the end of .NET

`pwsh ./stamp-site.ps1 Page/out/wwwroot`, the last step before a site is published, moves everything but `index.html` and `licenses` into a folder named after the content,
and adds `Site/_headers`, which tells Cloudflare's server the headers and what browsers may keep, and `Site/server.js`.
A page never mixes files of two versions that way, and browsers may keep that folder for good; `index.html` has to be asked for each time. The page looks for a newer version when it is shown again after an hour, and
says so (`release.js`). Files in `/ide` and in the SDK are always the site's own: the browser keeps no changes of them, only samples, projects and settings.

When .NET ends or the browser loses the graphics device, the page starts again by itself, and for a new version when the user agrees. After a second
loss without a minute of drawing in between it waits for the user. What was open is
open again then, also text that was not saved: `../Shared/LastSession.cs` keeps copies of it, every second, in `/config/session`. If .NET ends again within
three minutes, the page stops and offers to start with nothing open; unsaved text is then in `/home/unsaved-<time>`. The next visit also brings back the text
of a page that was closed, or stopped for good, with unsaved text. While .NET holds the page's thread, nothing in the page can say anything: the browser then offers to leave it.
A private window cannot be told from others; its files are gone when it closes.

### Deployment

`.github/workflows/web-deploy.yml`, started by hand, puts the site of a run of `web.yml` on Cloudflare, or goes back to the version before. Its first lines
list the secrets. `deploy-site.ps1` prepares the files and checks what the server sends:

- Each deployment replaces all files, and for a while some places send the new ones and others the old ones. So the first one adds the folder of the new version and leaves the page as
  it is; when the server sends every file of it right, the second one brings the new page.
- The folders of earlier versions stay: always the one before, and those that were replaced in the last 14 days. A tab asks for a newer version when it is shown again after an hour,
  or when a file is missing, so only one that has slept for longer can need more. The files come from the server itself, whose `versions.json` has their hashes.
- It deploys files only, without `Site/server.js`, so `/open` and Git's requests do not work there. <https://github.com/lextudio/opendevelop-web> has both.
- The way back is one deployment with the earlier page, as all its files are still there.
- Browsers keep files of `/v-*` for a year, and would keep the answer that one is missing, too. So the rule is written once for each version that is there.

`pwsh Tests/deploy-site-test.ps1` tests it with small sites, also with Cloudflare's local server (`WRANGLER`).

## The IDE's files

```
./build.ps1 all                                                 # the desktop build, in the repository's folder
dotnet build Services/Services.csproj -c Release
dotnet build Patcher/Patcher.csproj -c Release
pwsh ./pack-ide.ps1 Page/out/wwwroot/ide.tar                    # after the page's publish, which replaces its folder
```

`pack-ide.ps1` collects the managed files of the desktop build in `artifacts/browser/ide` (`../Shared/stage-ide.ps1`), takes the
menu entries, pads and options pages of `hidden-entries.txt`, here and in `../Shared`, out of the add-ins' manifests
(`../Shared/hide-entries.ps1`), adds `Services`
and `Samples`, runs the Patcher and packs them, without the assemblies that the page's runtime has itself.

The Patcher (`Patcher ide`) changes copies of some assemblies in one respect: a call that blocks its thread until a task ends goes to `BlockingCalls`,
which waits in a nested dispatcher frame. `Patcher/blocking-calls.txt` names the assemblies, and with a reason the methods for which
the page is known to need this. When one of them is gone or does not block any more, the Patcher ends with an error and changes
nothing. It reports every method that it changed. A method that awaits needs no patch, so the list should get shorter.

## Build

The worker of `dotnet build`, `restore`, `clean` and `msbuild`: the command line of the SDK's MSBuild, on .NET's multithreaded runtime.
The same files make the workers of programs and of the debugger, one for each run.

```
dotnet build Runtime/Console -c Release                         # and the three others
dotnet publish Build/BuildWorker.csproj -c Release -o Build/out
```

The page and the worker have a file system each. A run brings the files that changed in the page, and its end the files that
changed in the worker (`Page/wwwroot/changes.js`, which the worker loads from the page's folder, as `filesystem.js`).

A worker builds a small project before it takes runs, which makes the first real build faster. Should its runtime end meanwhile, the page
starts another one. A build that is interrupted later starts again once, and so does a compiler that throws (`../Shared/InProcessCsc`).

The wasm-opt of .NET 11.0.1 takes the memory barriers out of a runtime with threads (WebAssembly/binaryen#9369), also out of the one in
.NET's own package. One worker of eight ended in its first build then ("NIY encountered in method"). `Build/BuildWorker.csproj` links the
runtime without the passes that do so. `wasm-dis -all dotnet.native.*.wasm -o - | grep -c atomic.fence` must not print 0.

`dotnet Program.dll` runs a console program: arguments, environment, input, exit code, unhandled exceptions, threads and files work. It
ends with its worker, so it can be stopped at any time. It differs from a program on the desktop:

- No other frameworks (Windows Desktop, ASP.NET), processes, sockets or culture data.
- `Console.KeyAvailable` is false until the program waits for a key, so a loop that only asks for it gets none.
- `Environment.GetCommandLineArgs` has no arguments; those of `Main` are right.
- The program ends when `Main` returns, also if a foreground thread still runs. `Console.CancelKeyPress` is never raised.

A program with windows of WPF or Windows Forms (`Port/ProgramWindows.cs`) gets a tab of its own, `program.html`, with the page's runtime once more: `ProgramLauncher` in Page calls its `Main`. The page's
OpenAvalon draws its windows, not the version that the project names. `program-tab.js` stands for the worker in `build.js`; both pages talk over a `BroadcastChannel`.

- A browser opens a tab only soon after a click or a key. After a longer build the sign of the program has a link instead, "Show ...".
- All windows are on the tab's one canvas, as on a tablet. The program ends with its last window or with the tab, and files that it has changed come back then, not when it is stopped.
- A tab in the background gets no frames from the browser. The IDE goes on with a timer while a program has a tab; a program that is not debugged stands still while nobody sees it.
- There is no input from the terminal.
- For a project in F#, OpenAvalon.Sdk starts a program that makes F# of the XAML. `Sdk/InProcessFsc/Exec.cs` runs it within the build.

Windows Forms asks the services of `LibrePlatform` for everything that an operating system does. OpenAvalon has them for desktops only. `WindowsForms` has them for
the tab: `ProgramLauncher` lets the program's start register the desktop's, which do nothing before the first window, and `FormsPlatform` then takes their place.
The tab is the screen. A WPF window fills it and gets the input (`Desktop`); each form is a visual in a layer of OpenAvalon's renderer above it with a title bar of its own, to
move, resize, maximize and minimize it (`DesktopWindow`). The tab uses the Windows Forms of the page's OpenAvalon version, not the one that the project names. What differs:

- Nothing can be dragged into the program from outside, or out of it. Within it, drag and drop works.
- A form cannot be moved out of the tab. `Screen` has one screen, the tab, and no taskbar; copying from the screen does not work.
- In a program with windows of both kinds, the forms are on a layer that covers the WPF windows while one is open. `WindowsFormsHost` was not tried.

### The debugger

A browser's .NET has no debugger that a page can use, so the program debugs itself. The IDE's debugger add-in is unchanged: it starts
`dotnet SharpDbg.Cli.dll` and speaks the debug adapter protocol, and the worker answers as that process (`Build/Debugging`).

- `Weaver` changes the assemblies that have a `.pdb` when they are loaded (Mono.Cecil): a method hands over the addresses of its variables at its
  start, and says before each statement where it is. The files on disk stay as they were.
- `Execution` stops the program: the thread that stops answers the IDE's requests itself, the others wait at their next statement.
- `Expression` evaluates C# with the operators and overloads of C#'s run-time binder, also private members, assignments and extension methods.

Breakpoints (condition, hit count, log message, function, column), steps (also through `await`, iterators, lambdas), pause, threads, variables,
`DebuggerDisplay` and type proxies, changing values and exceptions work, for C#, VB and F#. It differs from the desktop:

- Code without a `.pdb`, such as the framework, is not in the call stack and cannot be stepped into. "Step out" stops at the caller's next statement.
- No Set Next Statement, Edit and Continue, Hot Reload, memory, disassembly, attaching or dumps; no lambdas, queries or patterns in expressions.
- An exception in a task counts as unhandled only when it reaches the code that waits for it.

A program with windows is debugged in its tab, which opens as a window of its own, so that the IDE beside it can be seen. The worker answers until "launch" names such a program
(`PageDotnet`); then the tab takes its place, with the same `Build/Debugging` in `TabDebugger`, which only such a tab downloads. The page has one thread. A stopped
program waits in its statement for the IDE's requests with OpenAvalon's wait for modal dialogs, while `frames.js` holds back the browser's frames and a cover keeps the
input away. Both pages go on with a timer while they are hidden. It differs from a console program: only the page's thread exists, and Break All stops at the next
statement of the program, so not before something in its window happens.

Packages bring libraries for desktop systems in `runtimes/<system>/native`, which nothing in a page can load. A build leaves them out of `bin` (`Sdk/Browser.props`), and the
worker does not hand them over to the page, nor the packages' archives. For a WPF project that is 43 instead of 254 MB in `bin`, and 191 instead of 577 MB of packages.

### What a run may reach

A program, a build and a design host run code that the user may have from somebody else. `Services/WorkFolders.cs` says which folders each of them gets: the open solution's and
those of its projects, for a build also the packages and what MSBuild reads from the folders above, which it cannot change. The page sends no other files, and takes no
others back, whatever the worker says; the output names what was not kept. So neither the IDE's files and settings nor other projects can be changed that way.
A project directly in `/home` or `/folders` does not build, as those folders hold several projects.

The browser's storage is open to all JavaScript of the site's address, also to that of a program. So the page takes no files of the IDE or the SDK and no paths with `..`
from it, and loads no add-ins that a user could install. Such JavaScript can still read and change the other files and the settings there; only an address of its own
for programs would prevent it.

## The .NET SDK

```
dotnet build Patcher/Patcher.csproj -c Release
pwsh ./pack-sdk.ps1 Page/out/wwwroot/sdk.tar
```

`pack-sdk.ps1` collects the managed files of the SDK that the repository uses in `artifacts/browser/sdk`, without those that a build never
needs. `Sdk/Browser.props` makes it start the C#, VB and F# compilers in its own process (`../Shared/InProcessCsc`, `Sdk/InProcessFsc`).
`Patcher methods` then changes what calls the C library or sets what a browser decides itself. `Patcher/sdk-changes.txt` and
`Patcher/shared-changes.txt` list the methods with the reasons, and the Patcher fails when one is gone. Nothing depends on the SDK's version
except these lists. The IDE has a NuGet of its own, for the package dialog: `pack-ide.ps1` makes the changes of `shared-changes.txt` there too.

NuGet's packages come from the feeds, through the browser, so a feed has to allow requests of other pages (CORS), as nuget.org does.

### What does not work yet

- Tests of a test project do not run, so File > New has no templates of them: the Unit Tests pad talks to the test program through a local TCP port, which a page does not have.
- The AddIn Manager lists the extensions but cannot install them: GitHub does not let another page download a release's files. An extension that
  is in `/config/AddIns` works and is there again after a reload.

## Licenses

```bash
pwsh ./pack-licenses.ps1 Page/out/wwwroot    # last, when the site is complete
```

`pack-licenses.ps1` writes `licenses/` into the site: an `index.html` with every part of the site, and the texts. The NuGet packages go through
`build/export-spdx-sbom.ps1`, as in the desktop's payload. The tablets use the same code (`../Shared/licenses.ps1`). It starts from the assemblies and fonts that are in the site, and fails when it does not
know where one comes from or finds no text of its license. A site without `licenses/` must not be published. The usual causes:

- An assembly is left over in `AddIns/` or `bin/` from an earlier build. Remove it and pack the IDE again.
- A new package does not name its license. Look for it, and add it to `$knownLicenses` in `../Shared/licenses.ps1`.
- A new font is not in `$fontTexts` there.

## Tests

`node Tests/run.mjs` starts a server and a headless browser of its own and goes through the IDE as a user does: open, build with an error, cancel a build,
type with an input method, run with input, stop at a breakpoint and step, save and reload, work in a folder of the computer, decompile, update a package. It takes about six minutes, and
the last one needs nuget.org; `node Tests/run.mjs breakpoint` runs the tests with that word in
their name. It needs Node 22 or later, and Chrome or Edge (`BROWSER_PATH`, if it is not in a usual place). A failed test leaves a screenshot and the page's log in `Tests/out`.

Keys and clicks are real ones of the browser. What a test reads, and some of what it does, goes through the named actions (`od.*`) that a Debug build of the
IDE has for DevFlow: `shell.testActions.run("od.solution.status")` in the page's console, with `?test=1`.

The folder is not one of the disk but one that the browser keeps itself (OPFS), dropped on the page: nothing can answer a headless browser's question
whether a page may write to the disk. So this question, and the disk's own behavior, are left to a test by hand, and so is touch.

`Tests/github.mjs` stands for GitHub, with the git of this computer, and `Tests/worker.mjs` runs `Site/server.js`.

The browser itself plays the input method, with the events of a real one but without its window of candidates.

The tests run on an interpreted page and on one compiled ahead of time.
