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
project file. Until the first publish, a local build may point the add-in at the sibling checkout's `Sdk/` folder.

## The IDE

All in the TypeScriptBinding add-in (in process), except what already exists in Base:

- A `ProjectLanguage("Node", "Node Project Files", {3DE54B07-0B80-49DB-AA9F-D3A7E376647A}, ".nodeproj", ".js", ".mjs", ".cjs", ".jsx", ".ts",
  ".mts", ".cts", ".tsx")` without a binding class: the IDE loads the project as a plain MSBuild project
  (`MSBuildProjectBinding`), and gets the Open Solution filter, the Projects pad entry and the solution's type GUID.
- Editing: nothing new. The TS/JS language server already roots at the folder holding the `.nodeproj`.
- Build: the IDE's normal MSBuild build. Before it starts, the IDE sets the global property `NodeToolsPath` to the
  folder of the Node its locator finds, because a macOS app started from the Dock has no shell `PATH` (nvm, Homebrew).
- Run/Debug: a `ProjectLauncher` for `OpenDevelop.Node.Sdk` that hands the project folder to `NodeScriptRunner`:
  `.vscode/launch.json` first (node or browser configuration), then `StartupCommand`, then the start/dev/server
  script. F5 debugs what can be debugged (as the folder workspace does), Ctrl+F5 runs. Multiple startup projects
  (ASP.NET Core server + Vite client) work through the existing `StartMultiple`.
- A project template (phase 2): an empty `.nodeproj` and `package.json`. Templates that run `npm create vite` need a
  download and are left out.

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
- One integration journey: open a hand-made solution with a `.csproj` and a `.nodeproj`, check the project tree (no
  `node_modules`, no `dist`), build with a fake package manager, and Ctrl+F5 starts the startup command.

## Decisions

- IDE-only for now (2026-12-18): the SDK is not published to nuget.org, so a `.nodeproj` builds inside OpenDevelop.
  Publishing later lets projects write `Sdk="OpenDevelop.Node.Sdk/<version>"` or pin it in `global.json`.
- The language id is `Node`.
- The SDK lives in its own repository, `lextudio/opendevelop-node-sdk` (local checkout `../opendevelop-node-sdk`).
