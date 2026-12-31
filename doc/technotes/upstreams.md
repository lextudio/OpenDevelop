# Following our upstreams

OpenDevelop is built on forks and copies of other projects. This note says where each one stands, what it takes to move to
the next upstream version, and what we decided to keep, drop or leave out, so that the next step is a small one. Update it in
the commit that moves a pin or a base.

Numbers as of 2026-12-26. "Ahead" are our own commits, "behind" upstream's that we do not have.

## Where each one stands

| Part | Upstream | Our fork, branch | Based on | Ahead / behind | Used by OpenDevelop as |
|---|---|---|---|---|---|
| Debug adapter | MattParkerDev/sharpdbg `main` | lextudio/sharpdbg `opendevelop` | c4a7c53c4, 2026-12-15 | 73 / 0 | `LeXtudio.SharpDbg.*` packages |
| Text editor | icsharpcode/AvalonEdit `master` | lextudio/AvalonEdit `master` | ed0bd1490, 2025-12-04 | 61 / 0 | `ICSharpCode.AvalonEdit*.OpenAvalon` 6.3.1.143 |
| Docking | Dirkster99/AvalonDock `master` | lextudio/AvalonDock `opendevelop` | 77f7bd551, 2026-12-12 | 24 / 0 | `Dirkster.AvalonDock*` 5.2.0-opendevelop.14 |
| WPF | wieslawsoltes/LibreWPF `progpu-rendering-port`, itself a fork of dotnet/wpf | lextudio/LibreWPF `openavalon` | 27ac08073, 2026-12-25 (dotnet/wpf: not measured since) | 438 / 0 | `OpenAvalon.*`, pinned by `OpenAvalon.Sdk` in `global.json` |
| Windows Forms | wieslawsoltes/LibreWinForms `main`, itself a fork of dotnet/winforms | lextudio/LibreWinForms `openavalon` | e8067714e, 2026-09-30 (dotnet/winforms: 470812fec, 2026-07-08) | 317 / 0 (dotnet/winforms: 1028 behind) | the same |
| Graphics engine | wieslawsoltes/ProGPU `main` | lextudio/ProGPU `openavalon` | ed916d29f, 2026-12-25 | 34 / 0 | the same |
| Printing | wieslawsoltes/PrintingTools `main` | lextudio/PrintingTools `openavalon` | c96de6e42, 2026-03-10 | 28 / 0 | the same |
| Decompiler, engine | icsharpcode/ILSpy releases | none | 11.3.0.10298 | newest | `ICSharpCode.Decompiler`, `ICSharpCode.BamlDecompiler`, `ICSharpCode.ILSpyX` from nuget.org |
| Tree control | icsharpcode/ILSpy `ILSpy/Controls/TreeView` | a copy in `src/Libraries/SharpTreeView` | b72999543^, 2026-05-23, the last WPF state | not followed, see below | source |
| Memory dumps | microsoft/clrmd `main` | lextudio/clrmd `opendevelop` | d325a5c87, 2026-11-19 | 3 / 0 | `LeXtudio.Diagnostics.Runtime` |
| Terminal | jkelin/libghostty-net `master`; Ghostty's own libghostty-vt 1.1.0 | lextudio/libghostty-net `master` | 7c3149c09, 2026-08-02 | 17 / 0 | `LibGhostty.Net` 1.2.0 |
| Git of the iPad version | eclipse-jgit/jgit `master` | lextudio/ngit `master`, a fork of mono/ngit: JGit converted to C# by `gen/convert.ps1` | cb6e8e80e, 8.1.0-SNAPSHOT, 2026-12-28 | newest | `LeXtudio.NGit` 8.1.0-preview.7, `LeXtudio.EmbeddedGit` 0.4.0-preview.5 |
| Git of the Android version | git/git releases, with curl and Mbed TLS 4.1 | none: `sources.json` of lextudio/android-git `master` | 2.98.0, curl 8.24.0, Mbed TLS 4.1.2 | a patch / newest | `LeXtudio.AndroidGit` 2.98.0 |
| Git of the web version | git/git releases | none: `sources.json` of lextudio/web-git `master` | 2.98.0, with zlib 1.4 | a patch / newest | `LeXtudio.WebGit` 2.98.0 |
| F# language server | ionide/FsAutoComplete `main` | lextudio/FsAutoComplete `opendevelop` | f47e54f06, v0.88.3, 2026-12-18 | 3 / 8 | `LeXtudio.FsAutoComplete` |
| Razor language server | dotnet/roslyn | lextudio/roslyn | 5.13.0 | not measured | `LeXtudio.Roslyn.LanguageServer.<rid>` 5.13.0-opendevelop.8 |
| Visual Studio editor API | microsoft/vs-editor-api `main`, no commit since 2022 | lextudio/vs-editor-api `main` | 0209a13c5, 2022-08-31 | 11 / 0 | `Microsoft.VisualStudio.Text.*` 17.3.198.5 |
| Toolkit for WPF | xceedsoftware/wpftoolkit `master` | lextudio/wpftoolkit `openwpf` | 1e0b826e1, 2019-11-26 | 13 / 79, on purpose | `LeXtudio.Wpf.Toolkit` 3.7.5 |
| WPF designer | icsharpcode/WpfDesigner `master`, no commit since 2024 | lextudio/WpfDesigner `vscode` | 88127f79f, 2024-10-15 | 7 / 0 | submodule `externals/WpfDesigner` |
| Packaged WinUI launch | microsoft/WinAppVSCE `main` | lextudio/WinAppVSCE `main` | 437227350, 2026-12-14 | 13 / 45 | submodule `externals/winappvsce` |

Extensions in [opendevelop-addins](https://github.com/lextudio/opendevelop-addins):

| Extension | Upstream | Our fork, branch | Based on | Ahead / behind |
|---|---|---|---|---|
| Stride Game Studio | stride3d/stride | lextudio/stride `opendevelop-4.5` | 506175021, 2026-12-20, releases/4.5.12-beta | 2 / 0 |
| Workflow Designer | UiPath/CoreWF `develop` | lextudio/CoreWF `develop` | bc3fc2f18, 2026-11-06 | 27 / 0 |
| MAUI Designer | GMPrakhar/MAUI-Designer `main` | lextudio/MAUI-Designer `main` | 6264ea48c, 2026-09-20 | 23 / 32 |
| Code Coverage | ademanuele/VSMac-CodeCoverage `master`, no commit since 2021 | lextudio/VSMac-CodeCoverage `master` | ff58134a7, 2021-08-03 | 0 / 0 |

Not followed: SharpDevelop and MonoDevelop, where much of the source comes from, are no longer developed.

## Which upstream to follow, and how closely

| Upstream | Rule |
|---|---|
| Stride | Every release, previews included. Never upgrade a user's game without asking, whatever version we are on. |
| ILSpy | Engine: every stable release. Views: not followed since 2026-12-24. |
| sharpdbg, FsAutoComplete, clrmd | Rebase onto upstream's main branch when it brings something we use, before our own next publish. |
| LibreWPF, LibreWinForms, ProGPU | Decided in the openavalon repository; its `AGENTS.md` names the patches and their fate. |
| Toolkit for WPF | Not beyond the last version under the Ms-PL. Upstream now has a licence for non-commercial use only. |
| Others | When a defect or a feature asks for it. |

## The way to do it

1. Measure: which upstream commits are missing, and which of ours are left.

   ```bash
   gh api 'repos/lextudio/sharpdbg/compare/MattParkerDev:main...lextudio:opendevelop' --jq '"ahead \(.ahead_by) behind \(.behind_by) base \(.merge_base_commit.sha[:9])"'
   ```

2. Read upstream's release notes, and its licence and notice files again. Ours change with them
   ([licensing-audit.md](licensing-audit.md), `THIRD-PARTY-NOTICES.md`).
3. Rebase; do not merge. A branch that is pushed is not rewritten without the user's explicit instruction: put our commits on a new branch
   from upstream's tag and keep the old one.
4. For each commit of ours decide: still needed, taken over by upstream (drop it), or offered upstream (name the pull request). Few and
   small commits are what makes the next step cheap. Prefer a seam that upstream accepts to a patch in the middle of its code.
5. Build, run the fork's own tests and the journeys here that use it. Name the platforms nobody tried.
6. Publish the fork's package, move the pin, and update the tables above and the log below in the same commit.

The forks' own notes: `AGENTS.md` in sharpdbg (what stays fork-only and why, what is offered upstream), openavalon (ProGPU
patches). AvalonDock's branch begins with our open upstream pull request, Dirkster99/AvalonDock#735; the former branch is kept as
`backup-opendevelop-5.0.8`.

## Stride

- Details: `StrideGameStudio/src/Stride.OpenDevelop.AddIn/stride-game-studio.md` in opendevelop-addins.
- On releases/4.5.12-beta since 2026-12-24, with two small commits of ours instead of 38: the IDE runs the restores and builds of a game,
  and Stride's caches are in the user's folder instead of beside the program. 4.5 has its editor split into parts without a UI toolkit
  (`Stride.Core.Assets.Editor`, `Stride.Assets.Editor`, `Stride.Editor`) and views for WPF and Avalonia. We take the parts and have a view
  of our own. The branch before, `librewpf-port`, stays as it is.
- Upstream recommends the WPF editor on Windows; the Avalonia one is what it ships for Linux and macOS. Both use the same
  view models, so following the shared parts serves us whichever one they keep.
- Known limit of 4.5: a game made with 4.4 has no scene editor until it is upgraded.

## ILSpy

- Upstream removed its WPF views on 2026-05-23 (`b72999543`), before 11.0, and has Avalonia only, so there is nothing to rebase. Our copy had been
  taken into the repository in `f3a7a412f0` from lextudio/ILSpy `dbc380d51`. That branch stands on 11.0 (`cdeae656f`), but its views are the
  WPF ones from before the removal, with two dialogs of 11.0 ported (Open from process, Set target framework).
- **The views are not followed any more** (decided on 2026-12-24), only the engine packages. Our own [decompiler](decompiler.md), which opens an
  assembly as a project, replaces ILSpyAddIn; the copy of the views stays until all its functions are connected to the decompiler.
- The upstream interface was read up to tag v11.3, `fd0a28d0f` (2026-12-12), before that decision.
- [ilspy-upstream-tracking.md](ilspy-upstream-tracking.md) has the tables: each fix and feature with its upstream commit, whether we have it, and
  why something is left out. It stays as a source of ideas for the new add-in.
- Ported of 11.0 to 11.3: the two dialogs, and three fixes against hostile assemblies and packages (names of exported projects, names of extracted
  files, links). Their rules hold for the new add-in too.
- Ours has what upstream does not: breakpoints and stepping in decompiled code
  ([decompiled-debugging.md](decompiled-debugging.md)).
- Security, from the notes of 11.3: do not decompile an assembly that may be malicious as a whole project on Windows, and do
  not open the result in an IDE that might run something from it.

## Next steps, by distance

1. LibreWinForms: level with its direct upstream, but 1028 commits behind dotnet/winforms.
2. MAUI Designer (32), WinAppVSCE (45) and FsAutoComplete (8).

## Log

| Date | Part | From, to | Result |
|---|---|---|---|
| 2026-12-24 | all | | First measurement; this note. |
| 2026-12-28 | Wpf.Toolkit | 3.7.4 to 3.7.5 | The Wizard follows the system colours, so it can be read in the dark theme. No upstream base moved. |
| 2026-12-26 | OpenAvalon, TextCore, AvalonEdit | 12.0.0-preview.223 to 225, 1.4.3 to 2.0.0, 6.3.1.135 to 6.3.1.136 | One step, since OpenAvalon 225 and AvalonEdit 6.3.1.136 both need TextCore 2.0. Drag and drop with other programs, the clipboard from LeXtudio.UI.DataTransfer, title bar colors on Linux, more Windows Forms controls outside Windows. No upstream base moved. |
| 2026-12-25 | OpenAvalon, Wpf.Toolkit | 12.0.0-preview.220 to 223, 3.7.3 to 3.7.4 | Clipboard repairs for Windows; the name column of the property grid resizes only from its rows. No upstream base moved. |
| 2026-12-25 | ProGPU, LibreWPF | ProGPU preview.73, LibreWPF's branch of the same day | Rebased, in OpenAvalon 12.0.0-preview.220. |
| 2026-12-24 | AvalonDock | e3f5f2cfe to 77f7bd551 | Started again on our upstream pull request with the 8 commits upstream lacks. DevFlow suite on Windows and Linux; docking in the IDE on macOS; dragging on a real iPad. |
| 2026-12-24 | ILSpy, views | 2026-05-23 to 11.3 | The interface commits gone through and sorted; what concerns us is listed, nothing ported yet. |
| 2026-12-24 | ILSpy, views | 11.3 | Three security fixes ported, then stopped: the views are not followed any more, only the engine. |
| 2026-12-24 | ILSpy, views | | Deleted, replaced by our own decompiler. |
| 2026-12-24 | ILSpy, views | | Restored as they were deleted, until our own decompiler has all their functions. Still not followed. |
| 2026-12-24 | Stride | before 4.4 to 4.5.12-beta | Two small commits instead of 38; the scene is drawn inside the document. Tried on macOS only. |
