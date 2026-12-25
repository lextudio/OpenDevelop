# Third-party notices

OpenDevelop is MIT-licensed. Its distributions also contain independently
licensed third-party components. This file identifies the principal components
that are copied into a released payload; it does not change their licenses.

## Terminal

`LibGhostty.Net` is MIT-licensed. Its native assets include Ghostty's terminal
engine and, on Windows, Windows Terminal's `conpty.dll` and `OpenConsole.exe`.
The LibGhostty.Net package supplies their complete notices under
`THIRD-PARTY-NOTICES/`; release packaging must preserve that directory beside
the application payload.

## Debugger

The bundled `SharpDbg.Cli` debug adapter is MIT-licensed. Its license is
included as `THIRD-PARTY-NOTICES/SharpDbg-LICENSE.txt` in every release
payload.

The desktop adapter and the Android debug agent implement the Debug Adapter
Protocol with SharpDbg's own MIT-licensed `SharpDbg.DapProtocol`, generated from
the DAP specification (MIT for the code, CC BY 4.0 for the documentation).
Microsoft's `Microsoft.VisualStudio.Shared.VSCodeDebugProtocol` and the
`OmniSharp.Extensions.*` packages are no longer bundled.

## UI framework and editors

OpenDevelop consumes LibreWPF, LibreWinForms, ProGPU, AvalonEdit and AvalonDock
as NuGet packages. Their exact versions and sources are pinned in
`Directory.Packages.props` and constrained by `NuGet.config` package-source
mappings. Distribution packaging copies package-contained LICENSE, COPYING,
and NOTICE files into `THIRD-PARTY-NOTICES/NuGet/`, with a catalog generated
from the exact resolved package graph.

## Theme of Windows Presentation Foundation

`src/AddIns/DisplayBindings/WpfDesign/WpfDesign.SurfaceHost/SystemThemes/Aero2.NormalColor.xml` is an unchanged copy of
`Aero2.NormalColor.xaml` from https://github.com/dotnet/wpf, embedded in the design hosts of the WPF designer.
Copyright (c) .NET Foundation and Contributors, MIT License:

> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation
> files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy,
> modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the
> Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
> WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
> COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
> OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Toolkit for WPF

`LeXtudio.Wpf.Toolkit` (version 3.7.3, from the `lextudio/wpftoolkit` fork, published to the
lextudio GitHub Packages feed) is the Community Edition of the open-source Toolkit for WPF
originally published by Xceed Software Inc., licensed under the Microsoft Public License
(Ms-PL); the package carries the license text (`license.md`) and the sources keep their
copyright notices. It is not affiliated with or endorsed by Xceed Software Inc.; the Xceed
name is a trademark of its owner, and the package id does not use it. The assembly is still
named `Xceed.Wpf.Toolkit` for compatibility with existing code. The license text is
copied from the package as `SOURCE-LICENSES/Toolkit-for-WPF-Ms-PL.txt`.

## Visual Studio editor API

`Microsoft.VisualStudio.CoreUtility`, `Microsoft.VisualStudio.Text.Data`,
`Microsoft.VisualStudio.Text.Logic` and `Microsoft.VisualStudio.Text.UI` are
built from the MIT-licensed `microsoft/vs-editor-api` sources by the
`lextudio/vs-editor-api` fork and consumed as the NuGet packages it publishes
to the lextudio GitHub Packages feed under the same ids (version 17.3.198.5),
not from Microsoft's NuGet packages. The upstream license is copied from the
package as `SOURCE-LICENSES/vs-editor-api-MIT.txt`.

## Typography

`OpenMono` and `OpenMono Nerd` 1.001 (Anomaly, built on Iosevka) are licensed under the SIL Open
Font License 1.1. The font files and their upstream `OFL.txt` ship under `data/fonts/` (from the
`LeXtudio.Fonts.*` packages, which carry the unmodified upstream release files);
`data/fonts/OpenMonoNerd/licenses/` carries the 16 notices for the Nerd Fonts icon sets. Release
staging copies the two OFL texts and the Nerd icon licences into `SOURCE-LICENSES/` as well.

`Maple Mono CN` 7.9 (Maple Mono Project Authors), used as a CJK fallback, is licensed under SIL
Open Font License 1.1. Its CJK source is Resource Han Rounded (Cyano Hao), derived from Source Han
Sans (Adobe). The Maple release's OFL and copyright (its `LICENSE.txt`), plus the upstream Resource Han Rounded and
Source Han Sans licence and copyright notices, ship in `data/fonts/MapleMonoCN/` and
`SOURCE-LICENSES/`. This is the non-Nerd CN release.

## Icons

The Python logo (`src/Main/ICSharpCode.Core.Presentation/Resources/VS2026/PythonLogo`) is the
16x16 `python.svg` of Visual Studio Code's `theme-modern-icons` extension, Copyright (c) Microsoft
Corporation, licensed under the MIT License. The logo itself is a trademark of the Python Software
Foundation, used to mark Python environments.

## Microsoft components

Microsoft Windows App SDK, .NET runtime components and Windows SDK assets are
governed by the license metadata and notices shipped with their exact packages;
so are the native SQL Server SNI and Management Infrastructure runtimes pulled
in by `Microsoft.Data.SqlClient` and `Microsoft.PowerShell.SDK`. They must not be
treated as MIT merely because they are Microsoft packages.

## Release requirement

A releasable Windows ZIP or macOS application must include this file, the root
`LICENSE`, the generated third-party package manifest, and all notices required
by native assets copied into that payload. Distribution staging validates
their presence before archiving, and the Windows ZIP is validated afterwards.

The source-linked-submodule audit, including the exact files rather than only
repository-level licenses, is maintained in `doc/technotes/licensing-audit.md`.
