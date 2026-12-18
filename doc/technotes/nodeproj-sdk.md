# Node projects (`.nodeproj`) in OpenDevelop

Status: design; the SDK is implemented in its own repository, the IDE side is not.

Visual Studio's `.esproj` needs `Microsoft.VisualStudio.JavaScript.Sdk`, which is closed source and licensed for use
solely with Visual Studio or VS Code, so OpenDevelop neither ships nor runs it; the older `.njsproj` needs targets that
exist only inside Visual Studio. OpenDevelop supports its own MIT project type instead: the `.nodeproj` and its MSBuild
SDK, `OpenDevelop.Node.Sdk`, which live in their own repository (`../opendevelop-node-sdk`; its README describes the
project file, its properties and the SDK's targets). This note covers what the IDE does with it.

## How the IDE gets the SDK

Like SharpDbg: the SDK repository publishes an `OpenDevelop.Node.Sdk` package to lextudio GitHub Packages,
`sync-openavalon-feed.ps1` downloads the pinned version into `artifacts/openavalon-feed`, and the TypeScriptBinding
add-in copies the package's `Sdk/` folder into its output as `Sdks/OpenDevelop.Node.Sdk/Sdk`. The add-in SDK mechanism
(`AddInMSBuildSdks`, `OPENDEVELOP_ADDIN_SDKS`, `OpenDevelopAddinSdkResolver`) then resolves `Sdk="OpenDevelop.Node.Sdk"`
for the IDE's evaluations and for the builds it starts with the Options-selected .NET SDK. No version is needed in the
project file.

The pin is `OpenDevelopNodeSdkVersion` in `Directory.Packages.props`; the SDK repository's `publish.yml` prints the
version of each run (`0.1.0-preview.<run>.<attempt>`). While the pin is empty (nothing published yet) the sync skips
the package and the add-in copies the sibling checkout's `../opendevelop-node-sdk/src/OpenDevelop.Node.Sdk/Sdk/`
instead, or warns that `.nodeproj` projects will not build when there is none (CI). `OpenDevelopNodeSdkSource` (a
folder with `Sdk.props` and `Sdk.targets`) overrides both, to try an SDK change before it is published.

## The IDE

All in the TypeScriptBinding add-in (in process), except what already exists in Base:

- A `ProjectLanguage("Node", "Node Project Files", {3DE54B07-0B80-49DB-AA9F-D3A7E376647A}, ".nodeproj", ".js", ".mjs", ".cjs", ".jsx", ".ts",
  ".mts", ".cts", ".tsx")` without a binding class: the IDE loads the project as a plain MSBuild project
  (`MSBuildProjectBinding`), and gets the Open Solution filter, the Projects pad entry and the solution's type GUID.
- A folder opened with a `package.json` and no solution or `.nodeproj` gets "Create <folder>.nodeproj" in the Projects
  pad's Switch Views (`FolderProjectFile`, doc/technotes/solution-explorer.md): `<Project Sdk="OpenDevelop.Node.Sdk" />`
  beside the manifest, so the same folder opens as a folder or as a project.
- Editing: nothing new. The TS/JS language server already roots at the folder holding the `.nodeproj`.
- Build: the IDE's normal MSBuild build. Before it starts, the IDE sets the global property `NodeToolsPath` to the
  folder of the Node its locator finds, because a macOS app started from the Dock has no shell `PATH` (nvm, Homebrew).
- Run/Debug: a `ProjectLauncher` for `OpenDevelop.Node.Sdk` that hands the project folder to `NodeScriptRunner`:
  `.vscode/launch.json` first (node or browser configuration), then `StartupCommand`, then the start/dev/server
  script. F5 debugs what can be debugged (as the folder workspace does), Ctrl+F5 runs. Multiple startup projects
  (ASP.NET Core server + Vite client) work through the existing `StartMultiple`.
- New Project's "Node Project" (`TypeScriptBinding/Templates/NodeProject`, a `dotnet new` template declared by
  `NodeProjects.Templates`): a `.nodeproj`, a `package.json` named after the project in lower case with a `start`
  script, `index.js` and a `.gitignore`. Its TypeScript variant (`Templates/NodeProjectTypeScript`, the same
  `groupIdentity`, so the dialog offers one entry with a Language choice) has `src/index.ts` and a `tsconfig.json`
  that compiles `src` into `dist` with source maps; `package.json` builds with `tsc`, and its `main` and `start` name
  `dist/index.js`, so F5 debugs the compiled file and breakpoints in the `.ts` sources bind through the maps. The
  first build runs `npm install` for `typescript` and `@types/node`. Templates that run `npm create vite` need a
  download and are left out. The `.slnx` writer gives the new project its `Type` (the binding's GUID), which MSBuild's
  solution parser needs.

## Phases

1. The IDE's language, launcher and `NodeToolsPath`.
2. Template; `GetCopyToPublishDirectoryItems` so publishing an ASP.NET Core server takes the client's `dist` into
   `wwwroot`; an "Open .esproj as .nodeproj" conversion command.

## Dependencies

The add-in SDK work in `3be6745485` (`AddInMSBuildSdks`, the resolver change, `MSBuildProjectBinding`, a
`ProjectLanguage` without a binding counting as startable when a `ProjectLauncher` applies). This feature uses it and
does not change it.

## Tests

- The SDK's own tests live in its repository (`../opendevelop-node-sdk`, `tests/OpenDevelop.Node.Sdk.Tests`).
- `tests/OpenDevelop.Base.Tests`: the add-in's language registration and launcher command choice.
- `tests/OpenDevelop.Base.Tests/NodeProjectStartTests.cs`: what F5 and Ctrl+F5 start, and the published `NodeToolsPath`.
- One integration journey (`ScriptDebuggingIntegrationTests.NodeProject_InASolution_...`): open a hand-made solution
  with a `.csproj` and a `.nodeproj`, check the project tree (no `node_modules`), build it with the real npm (offline,
  no dependencies), F5 stops at a breakpoint in the `package.json` "main" file and then, once a `.vscode/launch.json` is
  added, in the program its node configuration names (through `LaunchJsonDebugging`), and Ctrl+F5 runs the start script
  in the terminal. It is skipped when the SDK is not deployed beside the add-in.

## Decisions

- IDE-only for now (2026-12-18): the SDK is not published to nuget.org, so a `.nodeproj` builds inside OpenDevelop.
  Publishing later lets projects write `Sdk="OpenDevelop.Node.Sdk/<version>"` or pin it in `global.json`.
- The language id is `Node`.
- The SDK lives in its own repository, `lextudio/opendevelop-node-sdk` (local checkout `../opendevelop-node-sdk`).
