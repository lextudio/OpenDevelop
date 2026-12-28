# OpenDevelop

[![Downloads](https://img.shields.io/github/downloads/lextudio/OpenDevelop/total?label=downloads)](https://github.com/lextudio/OpenDevelop/releases)

**OpenDevelop is a free, open-source IDE for C# and .NET on Windows, macOS and Linux, with visual designers for WPF and Windows Forms.** It continues SharpDevelop on current .NET, with Roslyn for C# and Visual Basic, the ILSpy decompiler, and a debugger based on [SharpDbg](https://github.com/MattParkerDev/sharpdbg). MIT licensed.

[Website](https://opendevelop.net) • [Download](https://github.com/lextudio/OpenDevelop/releases) • [User manual](https://opendevelop.net/manual/) • [Your first project](https://opendevelop.net/manual/first-project) • [Write an add-in](https://opendevelop.net/extensibility/getting-started) • [简体中文](https://opendevelop.net/zh-hans/) • [繁體中文](https://opendevelop.net/zh-hant/)

![OpenDevelop WPF designer](images/wpf-designer.png)

## Download and run

Download a package for your platform from [GitHub Releases](https://github.com/lextudio/OpenDevelop/releases). Check the release notes for the runtime requirement, platform availability and known issues; a particular release may omit a platform.

- **Windows 11:** run `OpenDevelop-setup.exe`. It downloads the latest release, asks where to install it, and can update or remove it later; a folder in your user profile needs no administrator rights. Prefer a manual install? Extract `OpenDevelop-win.7z` and run `OpenDevelop.exe` (x64) or `OpenDevelopARM64.exe` (ARM64). See [Windows prerequisites and troubleshooting](WINDOWS.md), including how to run with a portable .NET runtime.
- **macOS ARM64:** open the DMG and copy OpenDevelop to Applications. The disk image is signed and notarized by Apple from 6.0 on; the release notes of older versions describe the quarantine step they need.
- **Linux x64 / ARM64:** extract the matching `OpenDevelop-linux-<architecture>.tar.xz` and run `OpenDevelop` inside it. See [Linux prerequisites and troubleshooting](LINUX.md).

Packages are framework-dependent. The current release template calls for the **.NET 11 runtime**; older releases may need a different runtime. Building projects also requires a suitable .NET SDK, selected in **Tools > Options > .NET SDK**.

New to OpenDevelop? Read the [user manual](https://www.opendevelop.net/manual/). The user manual and all other documentation (guides, extension development, history) are on the documentation site, [www.opendevelop.net](https://www.opendevelop.net).

## Features

This list describes version 6.0, which is available as a release candidate.

In the box:

- **Visual designers:** [WPF](https://opendevelop.net/features/wpf-designer) and [Windows Forms](https://opendevelop.net/features/windows-forms-designer) on Windows, macOS and Linux. Outside Windows they need projects that use LibreWPF or LibreWinForms; for many programs the change is one or two lines in the project file.
- **Debugging:** breakpoints with conditions, hit counts and log messages, stepping, watches, attaching to a process, and several programs at once. ILSpy can provide decompiled source when symbols are unavailable. [More about debugging](https://opendevelop.net/features/debugging).
- **Web and mobile:** ASP.NET Core and Blazor, with breakpoints in Blazor WebAssembly code through a Chromium browser, and [Android and iOS apps](https://opendevelop.net/features/mobile) in an emulator or simulator.
- **XAML Hot Reload:** for running WPF programs.
- **Editing:** completion, navigation, quick fixes, refactorings and inlay hints, from Roslyn for C# and Visual Basic and from language servers for other languages.
- **Projects:** SDK-style projects, `.slnx` solutions, multiple startup projects and NuGet package management.
- **Testing:** test discovery, running and debugging through Microsoft.Testing.Platform.
- **Everyday tools:** Git, an integrated terminal, and ILSpy assembly browsing and decompilation.

As [separate add-ins](https://opendevelop.net/manual/extra-addins), which are less mature:

- **More designers:** WinUI/Uno, .NET MAUI, MewUI, GTK 4 and Windows Workflow Foundation.
- **Diagnostics:** CPU profiling, managed heap snapshots, code coverage and class diagrams.
- **Cloud and containers:** Aspire, and Container Manager for Apple `container` on macOS and WSL Containers on Windows. See its [technical note](doc/technotes/container-manager.md) for requirements and limitations.

You can [write your own add-ins](https://opendevelop.net/extensibility/) for commands, tool windows, editors, languages and project features.

OpenDevelop is under active development. Support and maturity vary across features and platforms; it is not yet a complete replacement for Visual Studio or Rider. See the [designer capability matrix](doc/technotes/designer-common.md#product-experience-parity-matrix-reviewed-2026-10-28) and the [technical notes](doc/technotes/) for details and limitations.

## Screenshots

| WinUI designer | Code coverage |
| --- | --- |
| ![WinUI designer](images/winui-designer.png) | ![Code coverage in the editor](images/code-coverage.png) |

See the [screenshot gallery](doc/screenshots.md) for more designers, profiling and code exploration, including separately distributed add-ins.

## Coming from SharpDevelop?

OpenDevelop is a fork of SharpDevelop with its full history. See [what stayed and what changed](https://opendevelop.net/features/sharpdevelop).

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
