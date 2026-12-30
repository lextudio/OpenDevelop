# OpenDevelop

[![Downloads](https://img.shields.io/github/downloads/lextudio/OpenDevelop/total?label=downloads)](https://github.com/lextudio/OpenDevelop/releases)

**OpenDevelop is a free, open-source IDE for C# and .NET on Windows, macOS and Linux, with visual designers for WPF and Windows Forms.** It continues SharpDevelop on current .NET, with Roslyn for C# and Visual Basic, the ILSpy decompiler, and a debugger based on [SharpDbg](https://github.com/MattParkerDev/sharpdbg). MIT licensed.

[Website](https://opendevelop.net) • [Download](https://github.com/lextudio/OpenDevelop/releases/latest) • [User manual](https://opendevelop.net/manual/) • [Your first project](https://opendevelop.net/manual/first-project) • [Write an add-in](https://opendevelop.net/extensibility/getting-started) • [22 languages](#in-your-language)

![The WPF designer of OpenDevelop, with the Properties pad](images/wpf-designer.png)

## Download and run

You need the [.NET 11 runtime](https://dotnet.microsoft.com/download/dotnet/11.0) to run OpenDevelop, and a .NET SDK to build projects. The .NET 11 SDK covers both.

| System | Get |
|---|---|
| Windows, x64 and ARM64 | [`OpenDevelop-setup.exe`](https://github.com/lextudio/OpenDevelop/releases/latest/download/OpenDevelop-setup.exe) installs, updates and removes it. Or extract [`OpenDevelop-win.7z`](https://github.com/lextudio/OpenDevelop/releases/latest/download/OpenDevelop-win.7z). [Help for Windows](WINDOWS.md) |
| macOS, Apple silicon | [`OpenDevelop-macos.dmg`](https://github.com/lextudio/OpenDevelop/releases/latest/download/OpenDevelop-macos.dmg), signed and notarized by Apple |
| Ubuntu 26.04 or newer, x64 and ARM64 | [x64](https://github.com/lextudio/OpenDevelop/releases/latest/download/OpenDevelop-linux-x64.tar.xz) or [ARM64](https://github.com/lextudio/OpenDevelop/releases/latest/download/OpenDevelop-linux-arm64.tar.xz) archive: extract it and run `OpenDevelop`. [Help for Linux](LINUX.md) |

These systems are officially supported. Other Linux distributions are [best effort](https://opendevelop.net/manual/installation#supported-systems).

To look around first, open the [web version](https://opendevelop.net/manual/web) in Chrome or Edge. It is a preview. Versions for Android tablets and iPad are coming soon.

New here? **Help > Walkthroughs** has more than 30 short guides, from the first C# program to publishing.

## What it does

**Design**

- [WPF](https://opendevelop.net/features/wpf-designer) and [Windows Forms](https://opendevelop.net/features/windows-forms-designer) designers on all three systems, with one [Properties pad](https://opendevelop.net/features/properties-pad) for both. The WPF design follows the XAML while you type.
- Microsoft's WPF and Windows Forms run only on Windows. For macOS and Linux, a project uses [OpenAvalon](https://opendevelop.net/openavalon/), our distribution of LibreWPF, LibreWinForms and related open-source projects together with our own design work and patches. For many programs the change is one line in the project file.

**Write**

- Completion, navigation, quick fixes and refactorings: Roslyn for C# and Visual Basic, language servers for F#, TypeScript, HTML, XAML and others.
- SDK-style projects, `.slnx` solutions, [NuGet](https://opendevelop.net/manual/packages), folders without a solution, and [single C# files](https://opendevelop.net/features/csharp-scripts) that run without a project.
- [C# and F# Interactive](https://opendevelop.net/manual/interactive) in the Terminal pad, and the Codex, Claude Code and OpenCode command line tools in the [Chat](https://opendevelop.net/manual/chat) window, if you install them.

**Debug and test**

- [Breakpoints](https://opendevelop.net/features/debugging) with conditions, hit counts and messages, values beside the code, several programs at once, and memory dumps.
- A library without source opens as a [decompiled project](https://opendevelop.net/features/decompiler) that you search and step through like your own code.
- [Android and iOS apps](https://opendevelop.net/features/mobile), also on an iPhone or iPad from a Mac, [ASP.NET Core and Blazor](https://opendevelop.net/manual/web-projects), and Node.js programs through `launch.json`.
- [Unit tests](https://opendevelop.net/manual/unit-testing) through Microsoft.Testing.Platform, started and debugged from the editor.

**Share**

- [Git](https://opendevelop.net/manual/git) with a commit graph, and [cloning from GitHub](https://opendevelop.net/manual/github).
- [Publish…](https://opendevelop.net/manual/publishing) makes a `.dmg`, `.msix`, `.deb`, an Android app or a folder for a web server from OpenAvalon and some other kinds of projects, and has pages for signing.
- [Workspace Trust](https://opendevelop.net/manual/workspace-trust): OpenDevelop asks before it runs code from a folder that is new to it.

More pictures are in the [gallery](doc/screenshots.md).

### Add-ins

[Extra add-ins](https://opendevelop.net/manual/extra-addins) are downloaded separately and are less mature: designers for WinUI and Uno, MewUI, GTK 4 and Windows Workflow Foundation, a profiler, code coverage, class diagrams, C++ projects, containers and more.

You can [write your own](https://opendevelop.net/extensibility/) with `OpenDevelop.Extensibility`.

### What to expect

OpenDevelop is under active development and does not replace Visual Studio or Rider for every project. The [manual](https://opendevelop.net/manual/) says what was tried and what was not.

## In your language

The user interface and the [manual](https://opendevelop.net/manual/) come in English and 21 more languages: Chinese (Simplified and Traditional), Czech, Dutch, Finnish, French, German, Hungarian, Italian, Japanese, Korean, Norwegian, Polish, Portuguese (Portugal and Brazil), Romanian, Russian, Spanish (Spain and Mexico), Swedish and Turkish.

The foundation comes from people: SharpDevelop's volunteers translated 20 of these languages, and thousands of their texts are still in the IDE. AI helped with the texts that are new since then, and with the manual. Volunteers carry on today: thanks to [Buger2008](https://github.com/Buger2008) (Simplified Chinese), [johnprox](https://github.com/johnprox) (Russian), [s-honda0](https://github.com/s-honda0) (Japanese), [thtsdaniel](https://github.com/thtsdaniel) (Romanian) and [willowform-studio](https://github.com/willowform-studio) (Korean), and to [angting-ai](https://github.com/angting-ai), an AI agent run by a person in Taiwan (Traditional Chinese).

Do you speak one of them? Every language has [an issue for corrections](https://github.com/lextudio/OpenDevelop/issues?q=is%3Aissue+label%3Afeature%3Alocalization+%22Translation+feedback%22), and one wrong word is worth a comment. To do more, [open the translations in OpenDevelop](https://opendevelop.net/manual/translation-projects).

## Coming from SharpDevelop?

OpenDevelop is a fork of SharpDevelop with its full history. See [what stayed and what changed](https://opendevelop.net/features/sharpdevelop) and [how it got here](https://opendevelop.net/history/).

## Help out

- **Translate:** correct or complete [your language](#in-your-language).
- **Report:** open an [issue](https://github.com/lextudio/OpenDevelop/issues) with your OS, the version from **Help > About**, the project type and the steps. Questions are welcome there too.
- **Build:** you need the .NET SDK of [global.json](global.json), Git with submodules, PowerShell 7 and access to the pinned GitHub Packages. The solution is `OpenDevelop.Mvp.slnx`. Start with [CONTRIBUTING.md](CONTRIBUTING.md) and [Build from source](doc/technotes/build-from-source.md); the [integration tests](tests/OpenDevelop.IntegrationTests/TESTING.md) have a guide of their own.
- **Read the design:** the [technical notes](doc/technotes/) explain, among others, the [out-of-process designers](doc/technotes/designer-common.md), [decompiled-source debugging](doc/technotes/decompiled-debugging.md) and the [Visual Studio Editor API](doc/technotes/vs-editor-api.md).

## License and credits

OpenDevelop is licensed under the [MIT License](LICENSE); incorporated projects and dependencies keep their own licenses. It builds on decades of work from the SharpDevelop, MonoDevelop, Visual Studio for Mac, ILSpy, AvalonEdit, AvalonDock, LibreWPF, LibreWinForms, ProGPU, Roslyn, SharpDbg and wider .NET open-source communities.

- Copyright © 2002–2016 AlphaSierraPapa for the SharpDevelop team.
- Copyright © 2026 LeXtudio Inc.

Development of OpenDevelop is supported by Anthropic through the [Claude for Open Source](https://claude.com/contact-sales/claude-for-oss) program.
