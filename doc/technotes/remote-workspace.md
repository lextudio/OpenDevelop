# Remote workspaces: base infrastructure (design)

Status: **proposal, nothing implemented.** It details the 6.1 phase of [keystone-remoting.md](keystone-remoting.md) and
keeps that note's decisions: the UI/workspace split, path strings in the API that mean "a path on the workspace's
machine", and `ExtensionKind`. The goal is VS Code Remote: the window is local; files, builds, language services,
debug adapters, terminals, git and workspace-side extensions run on another machine.

This note covers only the base that every one of those features stands on: the connection, the server, its
services, and the seams inside the IDE. Remote debugging, testing and so on are consumers, listed under *Milestones*.

## 1. Decisions

| # | Decision | Why |
|---|---|---|
| D1 | **One window has one workspace machine.** It is local or one remote host, fixed when the window opens. | Path strings carry no host, so a window that mixed hosts could not tell two `/src/a.cs` apart. VS Code has the same rule. |
| D2 | **Run the tools remotely; do not mount the remote disk.** | SSHFS or a synced copy leaves MSBuild, the SDK, the NuGet cache and Roslyn on the wrong machine, with the wrong OS. |
| D3 | **A workspace server runs on the remote machine**, and the IDE talks to it, not to a set of `ssh` commands. | File watching, reconnecting and thousands of small reads are impractical with one SSH process per operation. |
| D4 | **The transport is the system `ssh`, carrying one multiplexed byte stream.** No TCP port is opened. | `~/.ssh/config`, keys, agents and jump hosts work unchanged, and authentication and encryption are not ours to write. |
| D5 | **Local windows use the same interfaces**, with an in-process implementation. | One code path, tested every day. A remote-only path would rot. |
| D6 | **The project model is evaluated on the server.** The IDE holds snapshots. | See section 6. This is the largest piece of work in the whole plan. |
| D7 | **Server and IDE versions match exactly.** | The server is deployed by the IDE, so compatibility ranges buy nothing. The designer protocol already works this way. |

## 2. Shape

```
user's machine                                  workspace machine
+----------------------------+                  +--------------------------------------------+
| OpenDevelop (UI)           |                  | od-server (one per user and version)       |
|  editor, pads, designers   |                  |  files, watch, processes, PTY, ports       |
|  UI-side extensions        |                  |  project model, build, git                 |
|                            |   ssh stdio      |                                            |
|  IWorkspaceHost            |<================>|  child processes                           |
|   - LocalWorkspaceHost     |  one mux stream  |   Roslyn.Host, LSP servers, AddInHost,     |
|   - RemoteWorkspaceHost    |                  |   SharpDbg, dotnet, shells                 |
+----------------------------+                  +--------------------------------------------+
```

**Two server processes.** `od-server` is a daemon listening on a Unix domain socket in a `0700` directory.
`od-server connect` is what `ssh` runs: it starts the daemon if needed, then copies stdin/stdout to the socket. The
daemon outlives a dropped SSH connection, which is what makes reconnecting possible (section 5). It exits by itself when
no client has been connected for a grace period and it has no detached work.

**One stream, many channels.** The SSH stream carries `Nerdbank.Streams.MultiplexingStream`, which already comes in
through StreamJsonRpc. Channels:

- `control`: StreamJsonRpc with the service contracts of section 4.
- One raw channel per process stream, PTY or forwarded port. Bulk bytes never go through JSON.

Per-channel flow control matters: build output must not delay a completion request.

**Transports.** SSH is one `IWorkspaceTransport`; its whole job is to return a duplex stream connected to
`od-server connect`. Containers (`docker exec -i`, `container exec -i`) and WSL (`wsl.exe`) are later implementations of the
same interface and change nothing above it.

## 3. Connecting and deploying

1. **Probe.** Run one POSIX `sh` script over `ssh` that prints OS, architecture, libc, home folder and whether this
   server version is installed. The script's output is framed by a marker, because login shells print banners.
2. **Deploy if missing.** The IDE uploads the payload over the same SSH connection. The client uploads, rather than the
   server downloading, so that hosts without internet access work. The IDE checks the payload against a SHA-256 built into
   the IDE, unpacks it to a temporary folder and renames it, so a broken upload never looks installed.
3. **Start.** `ssh host ~/.opendevelop/server/<version>/od-server connect`.
4. **Handshake.** Version, a feature list, OS, case sensitivity, home folder. A version mismatch is an error that
   offers to redeploy.

**Payload.** `~/.opendevelop/server/<version>/` holds the server, Roslyn.Host, AddInHost, the SharpDbg adapter and a
**private .NET runtime**. The helper processes are framework-dependent `net11.0` and are started today with the IDE's own
`dotnet`; the private runtime keeps that working on a host with no matching .NET.

The private runtime only runs our own processes. Restore, build, run and test use the SDK selected *for that host*, so
the rule in `AGENTS.md` that keeps the two SDK roles apart holds on both machines. The SDK option becomes per host.

**First targets:** linux-x64 and linux-arm64 with glibc. macOS hosts next. Alpine (musl) and Windows hosts are out of
scope until someone needs them; the probe must say so clearly instead of failing later.

**Sign-in.** `ssh` asks through `SSH_ASKPASS`, which points at a small helper that shows an IDE dialog. Passwords go
straight to `ssh` and are never stored or logged. An unknown host key is shown to the user; it is never accepted
automatically.

## 4. Services

`IWorkspaceHost` is what IDE code asks for; it is the only new thing most call sites see.

```csharp
public interface IWorkspaceHost
{
    WorkspaceHostInfo Info { get; }              // id, display name, OS, architecture, path rules, home
    WorkspaceConnectionState State { get; }      // Connected, Reconnecting, Disconnected
    event EventHandler StateChanged;

    IWorkspaceFileSystem Files { get; }
    IWorkspaceProcesses Processes { get; }
    IWorkspacePorts Ports { get; }
}
```

| Service | Contract | Notes |
|---|---|---|
| **Files** | stat, list, read, write, create, move, copy, delete, watch, find | Async only. Writes take the expected version (mtime and size, or a hash) and fail on a conflict. Writes are atomic: temporary file, then rename, keeping the mode bits. `Find` runs on the server, because walking a tree by RPC is too slow. |
| **Watch** | Subscribe to a tree with excludes; batches of changes | An overflow is an explicit *rescan* event, not silence. Linux inotify limits must produce a readable warning. |
| **Processes** | Start (program, argument list, folder, environment, optional PTY); streams; signal; exit code | An argument *list*, never a command line, so no quoting across shells. The server kills the whole process tree. |
| **Ports** | Forward a remote loopback port to a local one | For ASP.NET URLs and Hot Reload. Listens on local loopback only. |

Higher services (project model, build, git, search) are separate contracts on the same `control` channel and are added by
the milestone that needs them.

**Language servers need no service of their own.** A language server or debug adapter is a process with stdin and stdout.
`LspLanguageService` and `DapSession` take their streams from `Processes` instead of `Process.Start`, and the protocols run
unchanged. `RoslynHostProcessTransport` and the designer hosts dial back to a loopback port today; Roslyn.Host needs a
stdio mode.

**Extensions.** `ExtensionProcessHost` talks over a named pipe. For `EffectiveKind == Workspace` in a remote window, the
server starts the AddInHost beside the workspace and carries its pipe as a mux channel. `UI` extensions stay local.

`SD.FileSystem` (`IFileSystem`) exists but is not enough: it is synchronous and has no watch, move or versions, and only
about 19 files use it. It stays for local IDE files and is not stretched over the network.

## 5. Losing the connection

SSH drops when a laptop sleeps. The rule is: **work on the server goes on, and nothing the user typed is lost.**

- **Processes** belong to the daemon. Each output stream has a sequence position and a bounded replay buffer. After
  reconnecting, the client names the last position it received and gets the rest. When the buffer is full, the server
  stops reading the process's output, so the process waits instead of losing bytes; a protocol stream such as LSP cannot
  survive a gap. Terminals are the exception: they drop the oldest output and say so.
- **Input** to a process is numbered and acknowledged in the same way, so it is neither lost nor sent twice.
- **RPC calls** in flight fail with `WorkspaceDisconnectedException`. Reads may be retried. Writes are retried only with
  their expected version, which makes a repeated write detectable.
- **Documents** live in the IDE. Editing continues while disconnected; saving reports that it is waiting. Reconnecting
  compares versions before any write.
- **Debugging:** the adapter survives the grace period. When that runs out, a launched program is ended and an attached
  one is detached and continues.

## 6. The project model

This is where the IDE differs from VS Code, and where the real cost is. `MSBuildBasedProject` holds live
`Microsoft.Build.Evaluation` objects in the IDE process, and the `IProject` surface hands them out. Evaluation reads the
SDK, the NuGet cache, `Directory.Build.props` and environment variables of the machine it runs on.

| Option | Verdict |
|---|---|
| Evaluate locally over a virtual file system (`MSBuildFileSystemBase`) | Rejected. Every import becomes a network read, and property functions, SDK resolvers and the environment would still see the local machine. The result is *silently* wrong. |
| Copy the project files and evaluate locally | Rejected for the same reason: the SDK is missing. |
| **Evaluate on the server, send snapshots, send edits back as operations** | Chosen. |

`ProjectSnapshot`, `SolutionSnapshot` and `ProjectChange` in Keystone and the Roslyn host's project snapshots show that
the data already has serializable forms. The migration:

1. Move the evaluation behind an `IProjectModelService` that returns snapshots and takes edits, still in process.
2. Move readers of `IProject` that need only data to snapshots, one feature at a time.
3. Run the service in the server. In a remote window, code that still asks for live MSBuild objects gets a clear
   *not supported in a remote window* error, never a local evaluation of a remote path.

Until then a remote window opens **folders**, not solutions. The IDE's folder workspace, `FolderWorkspace`, recognises
JavaScript/TypeScript folders and folders of C# file-based apps but reads the local file system directly, so M1 moves it
onto `IWorkspaceHost`; that is useful locally too.

## 7. Paths

A path string in a remote window is a path on the other machine. `FileName` breaks that in two ways today:

- `FileUtility.NormalizePath` rewrites separators to the IDE machine's `Path.DirectorySeparatorChar`. On Windows
  `/home/me/a.cs` becomes `\home\me\a.cs`.
- `FileName.Equals` ignores case everywhere, so `Makefile` and `makefile` on a Linux host are one file.

**Design:** `WorkspacePathRules` (separator, case sensitivity, root syntax) comes from the handshake. `FileName` and
`DirectoryName` take the rules of the window's workspace, which D1 makes a single value for the process: an IDE process has exactly one
main window (`WorkbenchStartup` creates the only `WpfWorkbench`). Opening a remote workspace starts a new process.
`SingleInstanceHelper` forwards files to a running instance, and must not hand a local path to a remote window.

Local IDE files (settings, caches, decompiled sources) must not go through these types in a remote window. They
keep `System.IO` with plain strings, or an explicit `LocalFileName`. That boundary is the most likely source of bugs:
a local path sent to the server may exist there and be the wrong file.

Never use `System.IO.Path` on a workspace path: it applies the IDE machine's rules.

## 8. Security

- **No listening TCP port** on the remote host; the socket folder is `0700` and the server checks its owner.
- **The remote host is not trusted by the IDE.** A compromised host must not gain the user's machine. Calls from the
  server to the IDE are an allow list with no local process start and no local file access. URLs opened at the server's
  request are limited to http and https.
- **Workspace Trust is per host and path.** Trusting `/src/app` on one machine says nothing about another. The server
  starts no workspace code for a restricted folder, and the check is made on the server as well as in the IDE.
- **Credentials stay local** unless the user forwards an agent in their own SSH configuration. Logs never contain
  environment values or prompts.

## 9. Changes inside the IDE

A count of non-test sources under `src` (2026-12-15, matching files, not call sites):

| Pattern | Files | Where most are |
|---|---|---|
| `File.*` | 237 | Base 42, ILSpy 11, WinForms designer 10 |
| `Directory.*` | 123 | Base 26, ILSpy 11 |
| Starting processes | 71 | Base 10, Debugger 8 |
| MSBuild evaluation | 12 | Base 6, NuGet 3 |
| `FileSystemWatcher` | 6 | Base 4, Git 1, DesignerCanvas 1 |

The watchers have a seam since: `FileWatchers.Create` takes them from a registered `IFileWatcherSource`, by default from the
system.

Not all of these touch the workspace. They are sorted into *workspace* (must move), *local IDE file* (stays) and
*UI only* (stays). An analyzer then reports new `System.IO` and `Process` use in workspace code, as `ODEXT100` does for
`SD.*`. Nobody converts 237 files in one go: a milestone converts what it makes work remotely.

The first seams are few: `OpenedFile` and `FileService` (document reads and writes), `FileChangeWatcher`,
`TerminalSession.StartAsync`, `LspLanguageService` and `DapSession.LaunchAdapter`.

## 10. Milestones

| | Result the user sees | Infrastructure |
|---|---|---|
| **M0** | None; a command-line client against a Linux container | Server, SSH transport, mux, handshake, files, processes, reconnect. Tests only. |
| **M1** | Open a remote folder, edit and save, use a terminal | `IWorkspaceHost` in the IDE, a general folder workspace, deployment, path rules, sign-in, connection status |
| **M2** | Completion and diagnostics from LSP servers; attach the debugger to a remote process | LSP and DAP over `Processes`, port forwarding |
| **M3** | Open a remote solution; build, run, test, C# language service | Project model on the server, Roslyn.Host over stdio |
| **M4** | Workspace extensions, git, search, NuGet; containers and WSL | AddInHost on the server, more transports |

M0 comes first because it settles the riskiest parts (reconnecting without losing bytes, deployment, flow control)
without touching the IDE. The project-model split of section 6, step 1, is useful locally and can start in parallel.

**Out of scope for 6.1:** designers on a remote workspace (they need both sides at once), profiler, mobile devices.

## 11. Tests

- **Server contract tests** run the same cases against `LocalWorkspaceHost` and `RemoteWorkspaceHost`.
- **Linux container tests** cover the probe, deployment and SSH, on a developer Mac with Apple's `container` and in CI on
  Linux.
- **Fault tests** cut the connection at random positions while a process writes a known byte sequence, and compare the
  received bytes exactly. This is the acceptance test of M0.
- **Cross-OS path tests** run Windows and macOS path code against Linux rules.
- **Latency:** M1 and M2 suites also run with 100 ms of added delay. A UI thread that waits for an RPC call fails the
  test.

## 12. Open questions

1. **Payload size.** The private runtime and Roslyn.Host have not been measured. The SharpDbg adapter is about 22 MB
   unpacked, and its package already carries `libdbgshim.so` for linux-x64, linux-arm64 and the musl variants. If the
   total is large, Roslyn.Host could be uploaded on first use.
2. **6.0 API.** Whether a public extension member still assumes a shared machine should be checked once more against this
   design before 6.0 ships, since it cannot change later.
