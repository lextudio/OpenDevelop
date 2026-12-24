# Keystone Shell: standalone products on the OpenDevelop host

Status: **standard, draft 2 (2026-12-21), partly implemented**; "Keystone Shell" is a code name, like
[Keystone](keystone-remoting.md) itself.

| | State |
|---|---|
| Host: product file, branding, own folders, part filter | Done for the parts `options`, `themes`, `output`, `terminal`, `editor`, `folders`, `decompiler`, and for `workspace` `none` and `folder` |
| Packing: `build/pack-shell-product.ps1` | Done for macOS arm64 (`.app` with its own .NET). Written for the other platforms, not tried there |
| Addin SDK kind `ShellProduct`, `VerifyShellProduct`, host package | Not started |
| `ActivationConstraint.ShellPart` (a command shows only where its part is) | Done |
| `IsPartAvailableAsync`, the other parts | Not started |

A Keystone Shell product is the OpenDevelop host with its own name, its own icon and only the parts it needs, running one or more
Keystone extensions. It is what the Visual Studio isolated shell was to Visual Studio. The first product is OpenWharf, the container app: the
same `ContainerManager` add-in that the IDE loads, for people who do not use the IDE. The second is OpenDecompile, which opens
assemblies as projects to read; its product folder is `src/AddIns/DisplayBindings/AssemblyProjects/product`. The third is
OpenProbe, the Profiler add-in on its own (`../opendevelop-addins/Profiler/product`): it starts a program, or attaches to a running
one, to record it, and opens captures and dumps.

## Terms

| Term | Meaning |
|---|---|
| Host | The OpenDevelop workbench: window, docking, themes, options, add-in loading, Remote UI |
| Part | A named piece of the host's own UI that a product can turn on, for example `terminal` |
| Extension | An add-in written against `OpenDevelop.Extensibility` |
| Product | A host, a product file, and the extensions that ship with it |

## Rules

MUST, SHOULD and MAY are used as in RFC 2119.

1. **One extension, two homes.** A product's features MUST live in extensions that also load in the IDE unchanged. The product
   project holds no feature code. An extension MUST NOT ask which product it runs in; it asks whether a capability is there.
2. **Keystone only.** Extensions that ship in a product MUST use `OpenDevelop.Extensibility` only. AddInTree manifests and `SD.*`
   are not part of the standard, because they expose the host's internals and would freeze them. An add-in that ships with the
   host may stand behind a part instead (as AvalonEdit does for `editor`): it is the host's, and moves with it.
3. **Parts are opt-in.** A product shows the host UI it lists and nothing else. A part added to a later host is therefore off in
   existing products, and updating the host never adds a menu to them.
4. **Part names are the contract.** Products name parts, never AddInTree paths or class names. The host maps a part to its
   menus, tool windows, toolbars and options pages, and may move those freely.
5. **No shared state.** A product MUST have its own settings folder, single-instance identity, temporary folder and macOS bundle
   identifier. It never reads or writes OpenDevelop's settings.
6. **No fallback branding.** Every user-visible name and icon comes from the product file. A build with a missing one fails.
   The About box MUST name OpenDevelop as the host and include its licence and third-party notices.
7. **A pinned host.** A product is built from an exact, published host package, never from whichever IDE is installed on the
   build machine.

## The product file

`product.json`, in the application's root folder. The host reads it before anything else, the splash included. Without the file
the host is OpenDevelop, exactly as today.

```json
{
  "schema": 1,
  "id": "com.lextudio.openwharf",
  "name": "OpenWharf",
  "version": "1.0.0",
  "publisher": "LeXtudio",
  "icon": "product.png",
  "workspace": "folder",
  "parts": [ "editor", "folders", "terminal", "options", "themes" ],
  "extensions": [ "ICSharpCode.ContainerManager" ],
  "userExtensions": false,
  "updates": "https://api.github.com/repos/OWNER/REPO/releases/latest"
}
```

| Field | Required | Rule |
|---|---|---|
| `schema` | yes | The host refuses a number it does not know, with a message that names the product |
| `id` | yes | Reverse DNS. Settings folder, single-instance identity and bundle identifier derive from it, so it never changes |
| `name`, `version`, `publisher`, `icon` | yes | Title bar, macOS menu, message boxes, About, `Shell().GetProductInfoAsync` |
| `workspace` | no | `none` (default), `folder` or `solution`: the largest workspace the product can open. The host refuses `solution` for now |
| `parts` | no | Default none. An unknown name, or one this host does not implement yet, stops the start with a message |
| `extensions` | yes | Exactly the extensions that load. Anything else found in the folder is ignored and logged. May be empty, or left out, when a part brings the features (`decompiler`) |
| `userExtensions` | no | Default false. True enables the AddIn Manager for the user's own add-ins |
| `updates` | no | Absent means no update check at all; OpenDevelop's own feed is never used |

A `layout.xml` beside it is the first window layout, in the format of `data/layouts`. Without one the host's own layout applies.

## Parts, version 1

| Part | What it adds | Needs `workspace` |
|---|---|---|
| (always) | Window, status bar, the menus File > Exit, View, Window, Help > About | |
| `options` | Tools > Options with the pages of the enabled parts and extensions | |
| `themes` | The theme choice; without it the product follows the system | |
| `terminal` | The Terminal pad and `OpenTerminalAsync` | |
| `output` | The Output pad and output channels | |
| `editor` | Text documents: File > New, Open, Save, the Edit, Format and Search menus, find and replace | |
| `properties` | The Properties pad | |
| `errors` | The Error List and Task List | |
| `folders` | Open Folder, the Folder View and Workspace Trust. Needs the part `editor` | `folder` |
| `projects` | Solutions, the Projects pad, Build, NuGet | `solution` |
| `debugger` | Debug menu, breakpoints, debugger pads | `folder` |
| `decompiler` | Assemblies and NuGet packages open as projects to read: the tree shows them, the editor their C# code, and the C# language service answers Go To Definition and Find References. Needs the part `editor` | |

A menu with no items is not shown. An extension's own menu items appear whenever the menu's top level exists, and a top-level
menu of the host (such as Analysis) shows in a product whose extension puts items in it.

Files and folders on a product's command line open at start, a folder only with the part `folders`.

**Capabilities.** An extension that uses an absent part gets `ExtensibilityUnavailableException` with the part's name, never a
silent no-op. Keystone gains one query, `Extensibility.Shell().IsPartAvailableAsync(part)`, so that it can hide a button instead.
A command does so today with `VisibleWhen = ActivationConstraint.ShellPart("projects")`: the constraint reads the client context
key `Shell.AbsentParts` (the standard's parts the product leaves out), so it holds in the IDE and on a host older than the key.
In the IDE every part is available.

**Dependencies on the host's add-ins.** An extension may still declare one on an add-in that belongs to a part, as the Profiler
does on Unit Testing for its Profile Selected Tests command. In a product without that part, the host loads the extension without
it and leaves out the runtime imports that point at it (`ShellProduct.Waives`); the commands that need it must be hidden by
`ShellPart`. In the IDE nothing changes.

## The SDK

Products are built by the Addin SDK, as a third `OpenDevelopAddinKind`:

```xml
<Project Sdk="Microsoft.NET.Sdk;OpenDevelop.Addin.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OpenDevelopAddinKind>ShellProduct</OpenDevelopAddinKind>
    <KeystoneShellVersion>6.0.0</KeystoneShellVersion>
  </PropertyGroup>
  <ItemGroup>
    <KeystoneProductExtension Include="../src/ContainerManager.csproj" />
  </ItemGroup>
</Project>
```

- `dotnet build` checks `product.json` against the schema, the part list and the extensions' manifests.
- F5 starts the product with an experimental settings folder, as it does for an add-in.
- `dotnet build -t:PackShellProduct` writes `<name>-macos.dmg`, `<name>-win.7z` and `<name>-linux-<arch>.tar.xz`. Each platform
  is packed on its own operating system, as OpenDevelop's releases are.
- Signing takes identities from properties; the SDK never stores a certificate or a password.

**The host package.** An OpenDevelop release also publishes `KeystoneShell-<platform>`: the host and the add-ins behind the
parts, without languages, designers, the debugger or templates. The SDK adds a part's add-in only when the product lists the part.

## Compatibility

- `product.json` changes within a `schema` number only by adding optional fields.
- A part keeps its name and meaning within a major version. Removing one takes a deprecation in one minor release first.
- An extension's Keystone contract range is checked at build time and again at start.
- During 6.x the standard is experimental, under a diagnostic of its own, as the evaluation parts of Keystone are.

## Conformance

A product conforms when these pass on each platform it ships. The SDK provides them as one target, `VerifyShellProduct`:

1. It starts with an empty settings folder, no errors in the log, and shows the windows of `layout.xml`.
2. The top-level menus and tool windows are exactly those of the listed parts and extensions.
3. "OpenDevelop" appears in About and the notices, and nowhere else in the UI.
4. Started beside OpenDevelop, both run, and OpenDevelop's settings folder is unchanged afterwards.
5. The same extension package installs and works in the IDE.

## How the host does it

- `ShellProduct` (ICSharpCode.Core) reads and checks the product file; `ShellProduct.Current` is null in OpenDevelop, and every
  difference in the host is behind that or `ShellProduct.SupportsProjects`.
- `ShellProductParts` maps parts to add-in tree paths. `AddInTree` skips add-ins the product does not load and codons it does not
  show. Only the three add-ins of the host itself are filtered: what an extension adds is its own business. A part may stand for add-ins
  of its own (`AddInsOf`): `editor` loads the AvalonEdit and Search & Replace add-ins, without their commands that query a project's types.
- Two sources bypass the add-in tree: tool panes exported through MEF (`DockWorkspace.LoadProductPanes`) and `data/layouts/*.xml`,
  which the packing script replaces with the product's `layout.xml`.
- **Size comes from what never loads.** .NET loads an assembly when a method that uses it is compiled, so a host without projects
  needs no Roslyn, MSBuild or NuGet as long as no startup path touches them. Two rules keep it so: a startup service that needs
  them goes into a method of its own behind `SupportsProjects`, and a scan of all types of an assembly tolerates
  `ReflectionTypeLoadException`. Windows Forms works the same way (`WindowsFormsStartup`): a product has none.
- The part `decompiler` is `src/AddIns/DisplayBindings/AssemblyProjects`. The host adds what that add-in uses in the IDE, too: the
  Projects pad (titled Assemblies when the product has no folders) and the C# language service, whose Roslyn runs in the process
  `RoslynHost/`, on the product's .NET. The host process itself still never loads Roslyn (`SupportsDecompiledProjects`).
- The packing script copies the assemblies reachable from the entry points, and stops at that excluded list.
- The executable looks for a private .NET first (`AppHostRelativeDotNet`). The extension process runs on the same one.

To pack one, from a published host whose folder has `data/` and `AddIns/` in it or above it:

```bash
pwsh build/pack-shell-product.ps1 -HostRoot <host> -Product ../opendevelop-addins/ContainerManager/product \
  -Extension ../opendevelop-addins/ContainerManager/src/bin/Release -Rid osx-arm64 -Output OpenWharf.app \
  -Runtime /usr/local/share/dotnet -Bundle
```

OpenProbe is packed the same way, with `-Product ../opendevelop-addins/Profiler/product -Extension
../opendevelop-addins/Profiler/src/AddIn/bin/Release`. OpenDecompile has no `-Extension`: `-Product src/AddIns/DisplayBindings/AssemblyProjects/product`. The part `decompiler` copies the
add-in, ICSharpCode.Decompiler and `RoslynHost/`. Build `AssemblyProjects.csproj` first.

## Size

OpenWharf, OpenDecompile and OpenProbe on macOS arm64. "Compressed" is `xz -6` of the whole folder; the products come from a Debug build of the host.

| | Unpacked | Compressed | .NET runtime |
|---|---|---|---|
| OpenDevelop.app | 922 MB | 377 MB (rc7 DMG) | not included |
| The same, trimmed by hand to the two add-ins | 445 MB | 124 MB | not included |
| **Keystone Shell product**, parts `terminal`, `options`, `themes` | **180 MB** | **47 MB** (DMG 58 MB) | included |
| **The same with `editor` and `folders`** | **191 MB** | **49 MB** | included |
| **OpenDecompile**, parts `decompiler`, `editor`, `options`, `themes` (52 MB of it is `RoslynHost/`) | **239 MB** | **61 MB** | included |
| **OpenProbe**, parts `options`, `themes` and the Profiler (TraceEvent, ClrMD) | **180 MB** | **48 MB** | included |
| A separate WPF app around the same view (prototype, since removed) | 168 MB | 42 MB | included |

About 24 MB of the 47 is the .NET runtime. Nothing is trimmed inside an assembly: the host finds types by name from manifests and
XAML, so neither the IL linker nor Native AOT applies.

## What is left

1. **Other platforms.** Pack and check on Windows and Linux; the Windows launcher does not know the product's name or icon.
2. **SDK.** The `ShellProduct` kind with build checks, F5, `PackShellProduct` and `VerifyShellProduct`, and the host package.
3. **Freeze** schema 1 once a second, different product has been built on it.
