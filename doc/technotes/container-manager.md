# Container Manager add-in

> Moved: the Container Manager add-in, its unit tests and its integration test now live in `../opendevelop-addins`
> (`ContainerManager`, `tests/IntegrationTests/ContainerManagerTests.cs` and `ContainerHotReloadTests.cs`). Paths below refer to its
> former location here; the add-in-host mirroring test was dropped (Chat and RegExpTk still cover that host path).

## Why

macOS 26 ships the Containerization framework, and Apple's open-source `container` tool
(github.com/apple/container) runs each Linux container in its own lightweight VM on Apple silicon, with OCI
image support. OpenDevelop users who build ASP.NET Core, Node or other server projects need to run those
projects' dependencies (databases, brokers) and sometimes the projects themselves in Linux. The Container
Manager add-in is the IDE surface for that runtime. It does not bundle a runtime and does not talk to a
daemon over a private protocol.

## Decisions

| Question | Decision | Reason |
|---|---|---|
| How do we reach the runtime? | Spawn the `container` CLI with an argument list (never a shell string) and parse `--format json`. | The framework is Swift-only and its XPC service is private. The CLI is the supported, versioned surface and is what users already type. |
| Which runtimes? | Apple `container` on macOS, WSL Containers on Windows, and Docker and Podman on all three systems, behind one engine contract ("Engines" below). One is in use at a time. | One pad and one service for every engine; the windows hide what an engine cannot do. |
| Where does it load? | An OpenDevelop.Extensibility extension `ICSharpCode.ContainerManager`, under `src/AddIns/Misc/ContainerManager`, preinstalled, hidden from the Add-In Manager. It runs in the add-in host process; its window and dialogs are Remote UI (`Views/*.xaml`). | It only starts child processes (or loads the WSL SDK), which the add-in host does as well as the IDE, and a crash there cannot take the IDE down. It was an in-process add-in until the migration to the new API. |
| Interactive shells and logs | Delegated to the Terminal through `Shell().OpenTerminalAsync(TerminalRequest)`. | A PTY is already solved there. `container exec -it <id> sh` and `container logs -f <id>` are plain executables with arguments. |
| No engine | The add-in loads everywhere; without any engine it reports `Unavailable`, with what to install on this system. | The same product payload ships on Windows and Linux; the pad must say why it is empty instead of failing. |
| Unverified CLI output | JSON parsing is tolerant (case-insensitive keys, several candidate names, missing fields become null). | The CLI is young and its JSON is not a documented contract. See "Risks". |

## Scope

### v1 (this change)

1. System: detect the `container` binary and version; show `container system status`; start and stop the
   system service (`container system start|stop`).
2. Containers: list (all, including stopped), start, stop, kill, delete, inspect (raw JSON), logs
   (follow, in a Terminal tab), open a shell (exec, in a Terminal tab).
3. Images: list, pull, delete (with a confirmation), tag reference and size.
4. Run: a form that builds a `container run -d` command from image, name, published ports, environment
   variables, volume mounts and CPU and memory limits, with the exact command line shown before it runs.
5. Build: `container build` for a Containerfile or Dockerfile chosen from the project tree (Project Browser
   context-menu entry is a follow-up; v1 has the pad button and the DevFlow action), output streamed to
   the Output pad category.
6. Surfaces: a tool window each for containers, images, volumes and networks (bottom, as tabs), the container engine (version,
   service, host, disk usage) and the details of the selection (right), all over one shared `ContainersData`.
   `Tools > Container Manager...` shows them; until then the IDE only opens Containers. In OpenWharf's layout the engine is in
   the center, beside the open Dockerfiles and Compose files, and the others are around it.
   The integration suite drives it with the generic `od.extension-tool-window.*` actions; the in-process
   `od.containers.*` DevFlow actions went away with the move to the add-in host.

### Added since

- CPU and memory use, volumes, networks, disk usage and clean-up.
- **CodeLens** in Dockerfiles and Compose files. An image says whether it is pulled, its size and how many containers use it; a
  Compose service says the state and ports of its containers. A click offers start, stop, shell, logs, New Container (filled in
  from the service's ports, environment and volumes), pull and build. `ContainerFiles` finds the names, filling in `ARG` defaults
  and the variables of the `.env` file beside a Compose file. It reads the usual shape of these files, not all of YAML, and starts
  no Compose project. A service's container is one named `container_name`, else `<project>-<service>-<n>` as Compose names them.
  The lists are read again when a file opens or is edited; a container changed outside OpenDevelop shows after the next refresh.
- The standalone product also has the editor and Open Folder, so the files can be changed where the lenses are
  ([Keystone Shell](keystone-shell.md)).

- **.NET projects in a container** (`ContainerProjectLauncher`). A launch profile with `"commandName": "Docker"`, the one Visual
  Studio writes, starts the project in a new Linux container that is removed when it ends: F5 debugs it, Ctrl+F5 runs it in the
  Terminal. **Add Container Launch Profile** in the project's context menu writes one.
  - No image is built. The IDE's own build output runs in Microsoft's `runtime` or `aspnet` image of the version in the
    program's `runtimeconfig.json`, or in the profile's `"image"`. A missing image is downloaded after a question.
  - The project folder, the output and the static web asset folders are mounted at their own paths on macOS, so what the build
    wrote down holds in the container. A Windows path gets the form `/c/...` (not tested yet, nor are static web assets there).
  - A web project's port is published to 127.0.0.1 only: `"httpPort"`, or a free one, which the session's name shows.
    `"ports"` publishes more; `"launchBrowser"` and `"launchUrl"` work as in Visual Studio.
  - The debugger is the IDE's own adapter, mounted read-only ([debugging.md](debugging.md), "Programs in another environment").
    It runs on .NET 10 and later; an older target is refused with that reason before anything starts. C# edits are applied to the
    running program as in a local session (Hot Reload).
  - Refused: self-contained programs and frameworks other than .NET and ASP.NET Core.
- **Attach Debugger** on a running container (`ContainerAttach.cs`; toolbar and context menu of the container list). A script run by
  the container's `sh` finds its .NET programs, by the debugger pipes the runtime opens in `/tmp`; with several, the user gives the
  process id. The first time the debug adapter (some 34 MB) is copied to `/opt/opendevelop/debugger-<version>-<random>`, not to `/tmp`:
  a `tmpfs` there would hide the copied files. It then runs in the container as the program's user
  ([debugging.md](debugging.md), "Programs in another environment").
  - Refused, with the reason: an image without a shell or without .NET 10 or later, and a program whose diagnostics are off
    (`DOTNET_EnableDiagnostics=0`) or whose `/tmp` is not writable.
  - Hot Reload for a C# project: start the container with `-e DOTNET_MODIFIABLE_ASSEMBLIES=debug` and the build that is in the project's
    output folder here. Without one of them the Debug output says so, and only debugging works.
  - Not with `wslc`: no command of it that copies into a container has been tried yet.

### Later, in this order

1. Node projects in a container, and port discovery that feeds the Blazor and script debuggers.
2. Dev containers: read `.devcontainer/devcontainer.json` and open the solution's tools in the container.
3. `container builder` management, registry login, push and tag.
4. Default CPU and memory on the options page.

Non-goals: a Compose engine, Kubernetes, bundling or installing the runtime, GPU passthrough.

## Engines

`src/Engines/ContainerEngineContract.cs` (namespace `OpenDevelop.Containers`) is all the windows, F5, attaching, CodeLens and the chat
tools know of an engine. It is internal to the extension for now; it is written so that it can cross processes later.

- An `IContainerEngineSource` finds engines and names each by an id, such as `opendevelop.docker:desktop-linux`. An engine says in its
  `EngineState` which operations, commands, resources and options it has, and the windows show nothing else.
- What the IDE runs itself (shell, logs, the debugger's connection, a preview) is a command line that the engine gives.
- The brokered services of Keystone write enums as numbers, so the contract's enums have fixed numbers, `Unknown` is 0, and new values
  are only added at the end. `ContainerEngineContractTests` sends the contract through the real pipe.

| Engine | One per | Found by |
|---|---|---|
| Apple's `container` | computer | "Layering" below |
| WSL containers | computer | "Windows: WSL Containers" below |
| Docker | `docker context` | `docker` on `PATH`, then the installers' folders; it must be able to say its version |
| Podman | `podman system connection`, or one local engine without any | the same; a `docker` that is Podman counts as Podman |
| Added by hand | row of the table in Tools > Options > Containers | the program of the row; one that says it is Podman counts as Podman, any other as Docker |

Docker Desktop, OrbStack, Colima and Rancher Desktop are Docker contexts, not engines of their own.

**Added by hand** (`AddedEngines.cs`): a name, a program (a full path or a name on `PATH`) and an environment, such as
`DOCKER_HOST=ssh://me@build`. For a tool that takes Docker's commands, such as `nerdctl`, or a server without a context. The IDE builds the
page from the setting `ICSharpCode.ContainerManager.AddedEngines`, which is plain text and no place for a password. Every command of the
engine gets the environment: the add-in's own, those in the Terminal, and the debugger's (`ToolEnvironment`,
[debugging.md](debugging.md)). An engine whose program is missing is listed and says so.

**The choice** (`EngineSelection`). With more than one engine, each window has a list of them. The choice is kept per solution or opened
folder, in the setting `ICSharpCode.ContainerManager.Engines`; the last one made counts for those without their own. Without any, the
engine of the system goes first, then Docker's current context, then Podman. A chosen engine that is gone stays chosen and says so:
another one would show other containers under the same names. Refresh looks for engines again. An operation runs on the engine that was
in use when the user asked for it.

Limits:

- An engine on another computer (an `ssh` or `tcp` address that is not this one) has no folders of this computer, so F5 in a container
  is refused there; its published ports are opened at its address.
- Windows containers have no `sh`, so there is no shell and no attaching.
- F5 with Docker and Podman adds `--security-opt label=disable` to the project's temporary container, for systems with SELinux. The
  alternative, `:z`, would relabel the user's own files.
- Docker and Podman have no command that starts or stops their service in a way common to all of them, so the windows offer none.

What was checked, and what was not:

- Podman 4.9.3 and Docker 29.1.3 on Linux: every operation (`LiveEngineTests`, run with `OD_LIVE_CONTAINER_ENGINES=1`), and in the IDE on
  macOS, through a wrapper that runs that tool in a Linux container: choosing the engine, F5, the debugger and Hot Reload
  (`ContainerHotReloadTests` with `OD_CONTAINER_ENGINE=Podman` or `Docker`). The parsers are tested against their recorded output.
- Not tried: Docker Desktop, OrbStack and the others as they are installed on a user's computer, Podman connections (`podman machine`),
  engines on another computer, Windows containers, a system with SELinux, and the engines of Windows since `wslc` was put behind the
  contract (its unit tests pass).

## Windows: WSL Containers

Windows uses the `Microsoft.WSL.Containers` package (microsoft/WSL, "WSL Containers SDK", 3.0.5 when this was written) plus the `wslc`
CLI that ships with WSL.

What the package is: a native library (`wslcsdk.dll`, C API in `wslcsdk.h`, x64 and ARM64) with a WinRT surface
and a C#/WinRT projection (`wslcsdkcs.dll`, built for `net8.0-windows10.0.19041.0`). It is session-based: a `Session` (name plus
storage path) owns containers and images. Containers are opened by name, id or id prefix, whoever created them.
It has no call that lists containers (only images and networks).

Design, implemented in `WslcRuntime` over the `IWslcSdk` seam:

- The SDK does lifecycle (start, stop, kill, delete, inspect), run, pull, delete image and list images.
- The CLI, pointed at the SDK's session with `wslc --session <name> <command>`, lists containers, builds images, and provides the
  shell and log commands the Terminal pad runs (the SDK cannot hand the Terminal an executable). `--session` is a global option
  of `wslc`: it goes before the first command word, and `wslc` rejects it after a subcommand.
- `wslc --session` only finds a session that exists, so the SDK creates its session before the first CLI command that names it.
- `wslc` also works alone: with no SDK binding supplied, every operation goes through the CLI.
- CPU and memory are session settings in the SDK, so New Container rejects them rather than ignoring them.
- Sessions: the SDK can only create one, never attach. The session is named `opendevelop`; when that name is already live (a
  second IDE, or a CLI process still holding the session of one that exited) creation fails with `ERROR_ALREADY_EXISTS`, and the
  IDE uses `opendevelop-<pid>` instead. Each name keeps its storage in `%LOCALAPPDATA%\OpenDevelop\wslc\<name>`. The session is
  not persistent: it ends when the last process holding it lets go. Stop terminates it through the SDK, and the status then
  reports it stopped (a refresh does not reopen it) until Start.
- `wslc`'s own default session (`wslc-cli-<user>`, reserved: `WslcCreateSession` refuses it with `WSLC_E_SESSION_RESERVED`) is
  not shown; the CLI-only mode (no SDK binding) works in it.

What was checked against microsoft/WSL's source and the 3.0.5 package, without a running WSL:

- `WslcNative` matches `wslcsdk.h` 3.0.5 (and 3.1.0): settings sizes 80/152/72 with 8-byte alignment, the port, volume, pull
  and image-info layouts, enum values and signatures. `WslcNativeLayoutTests` pins the sizes.
- The SDK keeps the caller's pointers (strings, port, volume and argv/env arrays, the init process settings) until
  `WslcCreateSession`/`WslcCreateContainer` returns, so they are allocated in unmanaged memory that lives across that call.
- `errorMessage`, the inspect string and the image array are `CoTaskMemAlloc`ed and freed by the add-in.
- Environment variables are `KEY=VALUE` strings; a container with no command runs the image's own entry point.
- The CLI verbs and flags, and the JSON Lines output of the list commands (`ContainerModel.h`, `ImageModel.h`, `VolumeModel.h`,
  `NetworkModel.h`); `container prune` and `network prune` take no `--all`.

Still open, needing a Windows machine with WSL Containers:

1. One end-to-end run: status, pull, run (ports, volume, environment), list, shell and logs in the Terminal, stop, delete, build.
2. The CLI JSON samples in the tests are shaped from the sources, not captured live.
3. A session ended from outside (for example `wslc --session opendevelop session terminate`) leaves the add-in holding a dead
   handle until Stop or a restart; whether the SDK reports that with a specific HRESULT the add-in could recover from is not
   known.

## Layering

```
ContainerToolWindow, one subclass per window (Remote UI: ContainersData + Views/*View.xaml)      Tools menu command
        |                                                                          |
        +--------------- ContainerService (UI-neutral facade, snapshot + change events)
                                |
              ContainerEngineClient (the engine in use, set by EngineSelection)
                                |
                     IContainerEngineSource  <---- CliEngineSource
                                                         |
                          AppleContainerRuntime, WslcRuntime, DockerRuntime, PodmanRuntime
                                                         |
                                         ICommandRunner (process spawn; fake in tests)
                                                         |
                                                  `container ...`
```

- `ContainerCliLocator`: `OD_CONTAINER_CLI` override, then `PATH`, then `/usr/local/bin/container` (the
  installer's location) and `/opt/homebrew/bin/container`. It returns null off macOS. It never uses Homebrew's
  .NET or any dotnet; this is unrelated to the SDK roles in `AGENTS.md`.
- `ICommandRunner.RunAsync(exe, args, cancellationToken)` returns exit code, stdout and stderr. Arguments are an
  `IReadOnlyList<string>`, so image names, paths and environment values cannot inject shell syntax.
- `AppleContainerRuntime` maps each operation to one command line and parses the result. Every failure
  (non-zero exit, unparseable JSON) becomes a `ContainerOperationException` carrying stderr; nothing is
  swallowed and the pad shows it.
- `RunOptions.ToArguments()` is the single place that turns the Run form into arguments, and the same
  list is shown to the user and executed.

### Identifiers

Containers are addressed by the CLI's container id (its name when `--name` was given). The window and the
Terminal launch use that same id; images are addressed by their full reference
(`docker.io/library/alpine:latest`). Do not display a shortened form as an argument.

## Commands used

Those of Apple's `container`. Docker and Podman take the same but for `ls`, `rm` and `cp`, `--cpus`, and what `DockerRuntime.cs` says.

| Operation | Command |
|---|---|
| version | `container --version` |
| system status | `container system status` |
| start / stop system | `container system start` / `container system stop` |
| list containers | `container list --all --format json` |
| start / stop / kill / delete | `container start <id>` / `stop <id>` / `kill <id>` / `delete <id>` |
| inspect | `container inspect <id>` |
| logs (follow) | `container logs -f <id>` (Terminal tab) |
| shell | `container exec -it <id> sh` (Terminal tab) |
| attach the debugger | `container exec <id> sh -c <script>`, `container copy <folder> <id>:<folder>`, `container exec -i -u <uid> <id> dotnet ...` |
| list / pull / delete images | `container image list --format json` / `image pull <ref>` / `image delete <ref>` |
| run | `container run -d [--name n] [-p h:c]... [-e K=V]... [-v h:c]... [-c cpus] [-m mem] <image> [cmd...]` |
| build | `container build -t <tag> -f <file> <context>` |

## Risks

- The parsers were checked against real output of `container` 1.7.1 on macOS 27 (arm64): the state is
  `status.state`, the address `status.networks[].ipv4Address`, an image's name `configuration.name` and its size
  `variants[0].size`. `RealCliSampleTests` holds those samples. Other versions may differ; the parsers stay
  tolerant. Not yet exercised against the live CLI: the pad itself, shell/logs through the Terminal pad, and build.
- The CLI is pre-1.0; flags may change. All command lines live in `AppleContainerRuntime` only, so a flag
  change is a one-file fix.
- Requires macOS 26 and Apple silicon. Everything else degrades to the "unavailable" state.
- Long-running `pull` and `build` must not block the UI thread; they run through the async runner and report
  completion through the service's change event.

## Tests

In `../opendevelop-addins`, `ContainerManager/tests` (xunit v3, fake `ICommandRunner`): JSON parsing of containers and images,
tolerance of missing fields, `RunOptions.ToArguments` ordering and injection safety, command mapping per
operation, locator precedence, and unavailable-state reporting. Run:

```bash
./build.sh ContainerManager/tests/ContainerManager.Tests.csproj -c Debug
ContainerManager/tests/bin/Debug/net11.0/ContainerManager.Tests
```

The integration tests in `tests/IntegrationTests` run it in the installed IDE; those that need a real engine ask for
`OD_CONTAINER_INTEGRATION=1`, a Mac and Apple's `container`.
