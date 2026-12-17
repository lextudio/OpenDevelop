# OpenDevelop

[![Downloads](https://img.shields.io/github/downloads/lextudio/OpenDevelop/total?label=downloads)](https://github.com/lextudio/OpenDevelop/releases)

**OpenDevelop is an open-source, cross-platform IDE for C# and .NET.** It builds on SharpDevelop, AvalonEdit, AvalonDock and LibreWPF, and integrates tools including Roslyn, SharpDbg and ILSpy.

![OpenDevelop WPF designer](images/wpf-designer.png)

## Download and run

Download a package for your platform from [GitHub Releases](https://github.com/lextudio/OpenDevelop/releases). Check the release notes for the runtime requirement, platform availability and known issues; a particular release may omit a platform.

- **Windows 11:** run `OpenDevelop-setup.exe`. It downloads the latest release (or the newest pre-release, if you tick the box), asks where to install it, and can update or remove it later; a folder in your user profile needs no administrator rights. Prefer a manual install? Extract `OpenDevelop-win.7z` and run `OpenDevelop.exe` (x64) or `OpenDevelopARM64.exe` (ARM64). See [Windows prerequisites and troubleshooting](WINDOWS.md), including how to run with a portable .NET runtime.
- **macOS ARM64:** open the DMG and copy OpenDevelop to Applications. The release notes describe the quarantine step if macOS blocks the app.
- **Linux x64 / ARM64:** extract the matching `OpenDevelop-linux-<architecture>.tar.xz` and run `OpenDevelop` inside it. See [Linux prerequisites and troubleshooting](LINUX.md).

Packages are framework-dependent. The current release template calls for the **.NET 11 runtime**; older releases may need a different runtime. Building projects also requires a suitable .NET SDK, selected in **Tools > Options > .NET SDK**.

New to OpenDevelop? Read the [user manual](https://www.opendevelop.net/manual/). The user manual and all other documentation (guides, extension development, history) are on the documentation site, [www.opendevelop.net](https://www.opendevelop.net).

## Features

- **Editing:** AvalonEdit-based source editing, syntax highlighting, navigation and language services, including Roslyn for C# and Visual Basic.
- **Projects:** SDK-style .NET projects, `.slnx` solutions and NuGet package management.
- **Debugging:** managed breakpoints, stepping, call stacks, locals and watches through SharpDbg and DAP; ILSpy integration can provide decompiled source when symbols are unavailable.
- **Visual design:** WPF, Windows Forms, WinUI/Uno, MewUI and GTK designers, with capabilities varying by framework and platform.
- **Testing and diagnostics:** test discovery and execution, code coverage, CPU profiling and managed heap snapshots. The profiler is designed for Windows, macOS and Linux; Windows is the platform verified so far.
- **Code exploration:** ILSpy assembly browsing and decompilation, plus class diagrams.
- **Containers:** the separately distributed Container Manager add-in provides a tool window for managing containers and images. It supports Apple `container` on macOS and WSL Containers on Windows; runtime availability and capabilities vary. See the [Container Manager technical note](doc/technotes/container-manager.md) for requirements and limitations.
- **Extensibility:** add-ins for commands, pads, editors, project features and other IDE services.

OpenDevelop is under active development. Support and maturity vary across features and platforms; it is not yet a complete replacement for Visual Studio or Rider. See the [designer capability matrix](doc/technotes/designer-common.md#product-experience-parity-matrix-reviewed-2026-10-28) and the [technical notes](doc/technotes/) for details and limitations.

## Screenshots

| WinUI designer | Code coverage |
| --- | --- |
| ![WinUI designer](images/winui-designer.png) | ![Code coverage in the editor](images/code-coverage.png) |

See the [screenshot gallery](doc/screenshots.md) for more designers, profiling and code exploration, including separately distributed add-ins.

## Build and contribute

To build the current checkout, use the .NET SDK pinned by [global.json](global.json), Git with submodules, PowerShell 7 and access to the pinned GitHub Packages dependencies. The main solution is `OpenDevelop.Mvp.slnx`.

See [Build from source](doc/technotes/build-from-source.md) for package synchronization, platform prerequisites and build commands, and [the integration test guide](tests/OpenDevelop.IntegrationTests/TESTING.md) for its test runner. [CONTRIBUTING.md](CONTRIBUTING.md) explains how to contribute. When reporting an issue, include your OS, SDK version, project type and reproduction steps.

## Architecture and background

OpenDevelop grew from SharpDevelop and its workbench and AddInTree; the [history](https://opendevelop.net/history/) tells how. It combines that foundation with modern .NET project services, language tooling and protocol-based debugging, while developing compatibility layers and out-of-process designers.

- [Decompiled-source debugging](doc/technotes/decompiled-debugging.md)
- [Visual Studio Editor API compatibility](doc/technotes/vs-editor-api.md) and its [measured API gap](doc/technotes/vs-editor-api-gap.md)
- [Out-of-process designer architecture and protocol](doc/technotes/designer-common.md)

## License and credits

OpenDevelop is licensed under the [MIT License](LICENSE); incorporated projects and dependencies retain their own licenses. It builds on decades of work from the SharpDevelop, MonoDevelop, Visual Studio for Mac, ILSpy, AvalonEdit, AvalonDock, LibreWPF, Roslyn, SharpDbg and wider .NET open-source communities.

- Copyright © 2002–2016 AlphaSierraPapa for the SharpDevelop team.
- Copyright © 2026 LeXtudio Inc.

## Acknowledgments

Development of OpenDevelop is supported by Anthropic through the [Claude for Open Source](https://claude.com/contact-sales/claude-for-oss) program.
