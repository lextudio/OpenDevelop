# ILSpy upstream tracking

**Closed on 2026-12-24.** The interface of ILSpy is not followed any more, only its engine packages. Our own
[decompiler](decompiler.md) replaced ILSpyAddIn on the same day, and the copy was deleted. The tables stay as a source of ideas for the new
add-in: "open" means "was not in the old add-in", not "planned".

What we did, or decided not to do, with every change ILSpy made to its user interface after we took our copy.

`ilspy.md` explains how the old add-in worked, and `upstreams.md` how we follow all our upstreams; this file only records what came from
ILSpy.

## Where we stand

| What | Value |
|---|---|
| Our copy of the WPF interface, until 2026-12-24 (`src/AddIns/DisplayBindings/ILSpyAddIn/ILSpy/`) | upstream `b72999543^`, the last commit before the WPF interface was removed (2026-05-23), plus two dialogs ported by the lextudio fork (`e063faccd0`), taken in with `f3a7a412f0` |
| Engine (`ICSharpCode.Decompiler`, `ICSharpCode.ILSpyX`) | NuGet 11.3.0.10298, pinned in `Directory.Packages.props` |
| Interface changes looked at up to | **tag v11.3, `fd0a28d0f` (2026-12-12)** |
| Next range to look at | none; "After 11.3" is what was seen of it |

Upstream's interface is Avalonia now, so nothing can be merged: a change is ported by hand, or done the IDE's own way.
There are about 850 interface commits in the range. Most of them only build again in Avalonia what the WPF version already
had, or repair that rebuild; "Not for us" lists those by group.

### How to continue

1. `gh api repos/icsharpcode/ILSpy/compare/fd0a28d0f...<new tag>` gives the first 250 commits (use `?page=2` for more). A
   local clone with `git log <old>..<new> -- ILSpy ILSpy.ReadyToRun` is easier.
2. Look only at `ILSpy/`. Changes of `ICSharpCode.Decompiler` and `ICSharpCode.ILSpyX` arrive with the packages.
3. Ask first whether the WPF version had it already. If so, it is a rebuild and not a feature.
4. Decompiled code is shown in the IDE's own editor (`DecompiledViewContent`, `DecompiledSelectionViewContent`), not in
   ILSpy's `DecompilerTextView`. A change of upstream's text view must be made on the IDE's editor or not at all.
5. Add one line per change here, and move the boundary in the table above.

### Status words

| Status | Meaning |
|---|---|
| done | in our code; the commit is named, by its hash or its subject |
| open | proposed, not started |
| engine | came with the packages, nothing to do |
| no | decided against, with the reason |

"Checked" says how our side was checked: `run` in the IDE, `tested` by an automatic test, or `read` in the code only. Something only read must be
confirmed when it is worked on.

## Fixes that apply to our copy

| Upstream | Change | Checked | Status |
|---|---|---|---|
| `b5a605e7a`, `fd218c03e` | The decompiler settings and the C# version apply to every way of decompiling. `ILSpyDecompilerService.DecompileType` used default settings for C#. ILSpy's documents in the IDE take the switches from Tools > Options > Decompiler (`DecompilerOptions.ApplyTo`), and the C# version from ILSpy's toolbar | tested | done, "Decompile everywhere with the settings of the options page" |
| (own gap) | Views of a tree node are not shown in the IDE: metadata tables, heaps, headers, images, text resources, string tables | run | open |
| `c8661c9ad` | BAML is shown as XAML and exported as XAML, with the package `ICSharpCode.BamlDecompiler`. The node is ILSpy's last WPF version, the file handler and the export of the Projects pad follow 11.3.0.10298. ILSpy's own Save Code does not tell which files failed (upstream's `DecompilationErrors` is not taken over) | tested | done, "Show and export BAML as XAML" |
| `fa1670458`, `ed2bb5aac` | An assembly name cannot lead a solution export out of its folder (`SolutionWriter`) | tested | done, "Keep the projects of an exported solution inside its folder" |
| `dcdf95252`, `bc0bb4b9b`, `f729f62d8` | Files extracted from a package cannot act as Git or MSBuild files | tested | done, "Extract package entries under harmless names" |
| `08167f8bc`, `3be83bbad` | Open Command Line Here works outside Windows and starts no program from an untrusted path | read | open |
| `bf3beea96` | A type without fields or methods does not point to row 0 (#2879) | read | open |
| `79ad0a187` | The icon of a reference node does not load the assembly on the interface thread | read | open |
| `228041085`, `ca3e528ce` | Children of a tree node are made on the thread that owns the tree (#3290). ILSpyX has the hook `SharpTreeNode.SetOwner`; our `SharpTreeView` does not call it | read | open |
| `c40c299ff` | With nested namespaces, search scope and documentation links use the full namespace, not its last part | read | open |
| `4b2b435de` | Names of WPF resources are shown without escapes (#3526) | read | open |
| `38f113f1e` | The Analyzer does not list a symbol twice when it came from two places | read | open |
| `b2b82ce6a`, `3dfb59ac8`, `482c0bd81`, `36fa5a3f9` | Search looks into packages and can go to what it finds there | read | open |
| `e81453242`, `99cb93b98` | Search starts again when typing pauses, and once when the list has settled | read | open |
| `1c8a6bb78`, `150fa30aa` | The report of an export names what failed | read | open |
| `50f4341f1` | Go to a member that only a reference assembly has (#2093) | read | open |
| `42022a3a9`, `5dbf34d0f` | Clearing or changing the assembly list also closes its documents. The history is cleared already | read | open |
| `4d7c5f767` | XML documentation is not loaded when it is switched off (#4275) | read | open |
| `bd54e855e`, `3e4931bd4` | Links in documentation open web addresses only, after a question | tested | done, "Open only web pages from links in assemblies". Without the question: the IDE's documents show no links of the documentation |
| `aa626ad63` | A context-menu entry that cannot be created does not break all menus | read | open |
| `0cc2c3c05`, `34cc66b33` | The proposed file name for Save Code has no member type and no characters a file system refuses | read | open |
| `83879c4a0` | Windows device names are escaped in output file names (#3775). In `WholeProjectDecompiler`, which our copy calls | read | engine |
| `8c9a104b1`, `5fa44fab6`, `9fabe1e49` | PDB writer: runtime-async methods, omitted constructors, import scopes. The first two are in our `DecompiledPdbWriter`, the third is in the package | read | done |

## Features

| Upstream | Feature | What the IDE has | Status |
|---|---|---|---|
| `889e0d055` | XML documentation and PDB beside a DLL inside a package | nothing; ILSpyX has the code | open: take |
| `358ec20dd`, `f302b1fb3` | Open from NuGet feed | Package Management knows the feeds; it cannot open a package in the decompiler | open: adapt, shared with the new decompiler add-in |
| `26a905aa6`, `12adc2f25`, `a576d20cf` | Compare two assemblies | our WPF `CompareView`, the version of ILSpy 10; "Compare With..." of an open assembly asks for the other file and shows the result in a document | done; later changes of the Avalonia view: look at them with the next version |
| `933d4070a`, `59735a679` | Highlight the uses of the symbol at the caret | done for source files, not for decompiled code | open: adapt in the IDE's editor |
| `626673d67`, `749caad63`, `924f66c9d`, `06480c262`, `37b381b87` | Tooltip with signature and documentation, also for locals, `dynamic` and accessors | done for source files, not for decompiled code | open: adapt in the IDE's editor |
| `4e748aa78`..`6fec1f20d`, `d53b1645e`, `800efc6e1` | Folds in decompiled code, tooltip of a closed fold, member folds together with its documentation | the editor can fold; the decompiler's folds are thrown away | open: adapt |
| `39d9020ef` and follow-ups | Bookmarks in decompiled code | the IDE's bookmarks work there, but only by line and not after opening the document again | no second system; open: make the IDE's bookmarks survive |
| `c84a330ee`, `f6d763844` | Omnibar: breadcrumb and search above the code | the pads Assemblies and Search | no: a second navigation bar |
| `1717acddf`, `b61abaedb` | Search in the options | none for ILSpy's own dialog | no: goes with the IDE's options, see the next line |
| (own gap) | ILSpy's options (decompiler, display) can be reached in the IDE | only the standalone product shows the command | open |
| `719e86367`, `d6bf91639`, `ea8a2f492` | Open from running process | the dialog is in our copy (`OpenFromProcessDialog`), nothing opens it | open: add the command |
| `17b3539a2` | Target framework per assembly | in our copy (`SetTargetFrameworkContextMenuEntry`) | done in `f3a7a412f0` |
| `60405af40`, `0588da353`, `1cebc46c9`, `640b968b5` | One dialog for the export of projects and solutions, with progress | Save Code exports both, without choices | open: later |
| `847324e83` | Option: XML documentation starts unfolded (#3845) | needs the folds first | open: with the folds |
| `98b519075`, `5048bae56`, `70e131dcc`, `48bea149f` | Details of a metadata row, friendly kinds of custom debug information | nothing to see before node views work | open: after the node views |
| `9b993522e` | `!AvaloniaResources` as single files | none | open: after the node views |
| `93a1653cc` | Text resources with colours | none | open: with the node views |
| `28b682262`, `53121d7d1`, `80cd98a09` | Colours and lines in the Analyzer | plain text | open: later |
| `d6bbb6135` | Open a portable PDB alone | WPF had it | done, `read` only |
| `69a55ea73` | Language "IL with C#" | WPF had it | done, `read` only |
| `121bd55fb` | Add an automatically loaded assembly to the list | WPF had it | done, `read` only |
| `3a1a13398` | Notice when a search stops at 1000 results | WPF had it | done, `read` only |
| `2ce4ccda0` | Sort search results by column | WPF list | no: little use |
| `2aeae01eb` | Copy with colours as HTML | the IDE's editor decides | no: editor feature, not the decompiler's |
| `591484eaf`, `96d50e2b5`, `f44697cb3` | Long work in its own tab with progress and cancel | the IDE shows progress in its own way (`5595a0f421`) | done the IDE's way |
| `a4acfa039`, `2c5ba5764` | Links `metadata://` | in the WPF copy | done, `read` only |

## Not for us

Looked at and left, so do not look again.

| Group | Examples | Why |
|---|---|---|
| Rebuild of the WPF interface in Avalonia, April to June 2026 | `13be5398b` to `2868ae923`: tree, search, analyzer, metadata grids and filters, options, docking, menus, resources | our copy is the WPF original |
| Repairs of that rebuild | #4039, #4076, #4117 to #4139 (tree rows), #4163, #4165, #4170, #4192, #4195, #4206, #4218, #4238, #4250, #4291 | the WPF version did not have these faults. Entries that do touch us are in the table of fixes |
| Tabs and layout | preview and frozen tabs, tab rows, overflow, `d66c7d6b3`, Dock updates | the IDE has its own documents and layout |
| Themes and colours | Light/Dark brushes, `9ff236579`, `002748d5d`, `c9aee827b` | the IDE's themes |
| ILSpy's code editor | bracket highlight, zoom, scrolling (#4252), Ctrl+Click (#781, `48fb85960`), folding keys, caret marker, point sizes | the IDE's editor has its own |
| ILSpy's syntax definitions | #3652 (`be2a821b1`), `required`, `allows ref struct` | the IDE colours code with TextMate |
| Debug Steps, ILAst languages, Show CFG, Decompile All | `61f308121`, #4029, #4283 | tools for ILSpy's own developers |
| Program shell | single instance, update check and banner, About page, window menu, macOS menu, startup log and warm-up, saved layout | the IDE has its own |
| Packaging | DMG, deb, rpm, AppImage, installer, Visual Studio extension, `ilspycmd` | not our products |
| Plug-ins of ILSpy | `936fd1f53`, `fa6d46a48`, `cfbb3702d`, `6c77558aa` | we load none |
| ReadyToRun plug-in | `6dbd8429b` | WPF had it and we never took it; ask before taking it |
| Compiler and API work that touches the interface folder | #3747 (columns: see features), #4006, #4014, #4057, #4090, #4098, #4103, #4108, #3963 | engine |
| Tests, packages, CI | headless tests, NuGet updates | not our code |

The hardening of autumn 2026 (settings file and assembly list, package paths, XALZ, resolver paths, PDB sizes, cyclic
metadata, MSBuild injection, documentation redirects) is in `ICSharpCode.Decompiler` and `ICSharpCode.ILSpyX`: engine.

## After 11.3

Commits of upstream's `master` after v11.3, seen on 2026-12-24 (56 commits). Not evaluated; only these look like interface work:

| Upstream | Change |
|---|---|
| `36f6cc63f` (#4209) | Analyzer: Referenced By and Dependent Code for an assembly |
| `bdb45e5bd`, `56d173b40` (#4469) | Tabs stay on their nodes when the tree is built again |
| `9bed3976e` (#4462) | Analyzer rows show loading until every result is there |
| `0b23d8a7b` (#4457) | Plain spaces in names are not escaped |
| `26f4e563b` (#4477) | Refresh of recycled metadata cells |
| `2c52954fc` | An error is shown in the tab when an operation fails |
| `7d8c15e31` (#4479) | Contrast of a tab |
