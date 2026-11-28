# VS editor capability map: what OpenDevelop has, what it lacks, what to refactor toward the VS shape

**Status:** option registry done; indentation group moved onto it as a facade; the rest of the settings follow the same pattern
**Related:** `vs-editor-api.md` (the compatibility layer), `vs-editor-api-gap.md` (the contract gap and its method)

The gap work made the editor contract complete enough to ask a different question: for each thing the contract
describes, does OpenDevelop already do it, and in what shape? Where it does in another shape, the VS shape is the one
that extensions written against the contract expect.

## Scope decision (2026-11-28)

One store, not two. The editor option registry is the only place an editor option's value lives. The IDE's own option
classes (`CodeEditorOptions`, which implements `ITextEditorOptions` and `ICodeEditorOptions`) keep their public surface, their
serialized form and their change notification for the editor control, but their properties read and write the registry
instead of private fields. About 20 files use those classes and none of them changes. The alternative, a bridge that copies
values between two stores, was rejected: it keeps two truths and needs a rule for which wins.

Not done, on purpose: replacing `ITextEditor`, which 153 files use, with the VS text view model. That is a migration of the
whole IDE, not an option cleanup, and it is not part of this work. The adapters over `SearchManager`, `DefaultChangeWatcher`,
`IProgressMonitor` and the status bar (section 3) are also not built, because the IDE's own editor is little used.

## How this was established

- OpenDevelop's own option lists are the authority for "what is configurable": `ICodeEditorOptions` and
  `ITextEditorOptions` (`src/Main/Base/Project/Editor`).
- "Present" means an exact search found the symbol (the file is named). "Absent" means exact searches over `src/**/*.cs`,
  `*.xaml`, `*.addin` found nothing; it is only as strong as those patterns. An earlier, looser search was wrong in both
  directions (it found "brace completion" in the form designers, and missed visible whitespace because it only searched `.cs`),
  so every row below was rechecked with an exact pattern.
- Behaviour is taken from the MIT-licensed reference implementation (`microsoft/vs-editor-api`, `src/Editor/Text/Impl`)
  or from the public API documentation, never from the closed binaries' method bodies.

## 1. Done: the option registry

`AvalonEditorOptions` was a name-keyed dictionary. It now follows the reference implementation: definitions with defaults,
a parent chain, validation, scopes and change propagation (commit `5f026c0e0a`). Three defects of the old shape came out of it:

| Defect | Effect |
|---|---|
| `view.Options.GetOptionValue(ShowErrorSquigglesId)` was `false` | the editor says `true`; no definition's default applied anywhere |
| `AvalonEditorOperations` read `"Tabs/Size"` | there is no such option (`"Tabs/TabSize"`); the user's tab size never applied and the code fell back to 4 |
| `ConvertTabsToSpaces` always read `false` | indent operations inserted tabs; the editor's default is spaces |
| `CodeEditorOptions` replaced the stored settings with defaults before loading them | the stored editor options never loaded (see section 2); present before the registry work, found while checking it in the IDE |

## 2. The option facade

`IndentationOptionsFacade` (in `VSEditorCompat`) gives the old names to registry values; `CodeEditorOptions` delegates to it.
The first slice is the indentation group, the one where the old shape was visibly wrong:

| OpenDevelop setting | Registry option | Note |
|---|---|---|
| `ConvertTabsToSpaces` | `ConvertTabsToSpacesOptionId` | the IDE defaults to tabs, the editor to spaces: the IDE seeds its own default |
| `IndentationSize` | `IndentSizeOptionId` and `TabSizeOptionId` | one value drives both; the registry has two, the old classes one |
| `UseSmartIndentation` | `IndentStyleId` | `Smart` is true; `Block` and `None` are false; a false does not turn `None` into `Block` |

Stored settings load through the setters, so the values land in the registry. That path had never worked: `CodeEditorOptions`
persists the whole object on every property change, and the default instance handed to `PropertyService.Get` is built before
`Get` reads the stored value (its constructor sets `HighlightCurrentLine`, which is a change), so the stored settings were
overwritten with defaults first. Nothing is persisted now until loading is over. A change made on the registry side (an extension, or the editor's own code) raises the old property name, so the editor
control and persistence follow it; the reverse direction comes with the design instead of being built.

The remaining settings follow the same pattern and have counterparts in the package:

| OpenDevelop setting | Registry option |
|---|---|
| `UnderlineErrors` | `ShowErrorSquigglesId` |
| `AllowScrollBelowDocument` | `AllowBottomSpaceOptionId` (the IDE fixes it to true) |
| `ShowLineNumbers` | `DefaultTextViewHostOptions.LineNumberMarginId` |
| `WordWrap` | `WordWrapStyleId` (`WordWrapStyles` flags) |
| `MouseWheelZoom` | `EnableMouseWheelZoomId` |
| `CtrlClickGoToDefinition` | `ClickGoToDefEnabledId` |
| `EnableFolding` | `OutliningMarginId` |
| `EnableChangeMarkerMargin` | `ChangeTrackingId` |
| `EnableQuickClassBrowser` | `ShowNavigationBarOptionId` |
| `VerticalRulerColumn` | `VerticalRulersId` (one column to a list; 0 means none) |
| `ShowSpaces`, `ShowTabs`, `ShowEndOfLine` | `UseVisibleWhitespaceId` plus `WhitespaceType` (`LineEndings` for the last) |
| `AutoInsertBlockEnd` | `BraceCompletionEnabledOptionId` (narrower: block end on Enter only) |

No registry counterpart, and they stay in `CodeEditorOptions` as they are: `HighlightBrackets`, `HighlightSymbol`,
`EnableAnimations`, `ShowHiddenDefinitions` (IDE features, not editor-core options) and `FontFamily`, `FontSize` (fonts are not
editor options in VS; they live in the format map).

Checked in the running IDE (DevFlow `od.vseditor.indentation-options`, with `-configdir:` pointing at a scratch directory so
no real settings were touched):

| Check | Result |
|---|---|
| Stored `ConvertTabsToSpaces=True, IndentationSize=2, UseSmartIndentation=False` | the IDE class, the registry, the active VS view and the AvalonEdit control all read `true, 2, false`; before the load fix they read the defaults |
| Stored `IndentationSize=3` only | `3`; the other two are the IDE's defaults (tab, smart), not the editor's (spaces, block) |
| Change from the IDE side (as the Options dialog does) | all four follow at once; the settings content gains the value; `IndentationString` goes from a tab to the spaces |
| Change from the registry side (as an extension would) | the IDE class, the control and the settings content follow; a value that returns to its default leaves the file |
| The control's `Options` object | is the `CodeEditorOptions` instance itself, so the control reads through the facade |

## 3. Capability by area

| VS contract area | OpenDevelop today | Verdict | Direction |
|---|---|---|---|
| Visible whitespace, line numbers, word wrap, zoom, folding, change margin, navigation bar | Options pages and `CodeEditor` (AvalonEdit settings) | equivalent, other shape | bridge (section 2) |
| Error squiggles | `ErrorPainter`, `ITextMarker`, `UnderlineErrors` | equivalent, other shape | bridge; squiggles stay as they are |
| Editing state (row, column, insert mode, selection state) | status bar (`SetCaretPosition`, `StatusBarService`) | equivalent, other shape | keep; the `*MarginEnabled` options are inert here |
| Change tracking | `DefaultChangeWatcher` in `CodeEditor` | equivalent, other shape | adapter to `IChangeSource` / `ChangeTag` |
| Sort lines, convert leading tabs | `SortSelectionCommand`, an add-in command | present as commands | expose through `SortLinesCommandArgs` handlers |
| Find and replace | `SearchManager` (SearchAndReplace add-in) | different shape | adapter to `IFindService` / `IFinder`; the reference has `ITextSearchService` (`Impl/TextSearch`, 4 files, no WPF) |
| Background work | `IProgressMonitor`, `StatusBarService` | different shape | adapter to `IBackgroundWorkIndicator` |
| Quick fixes, go to implementation | `LanguageServices` (Roslyn), `CSharpVBLanguageService` | present in the language service | command handlers for `ShowQuickFixes*`, `GoToImplementation*` |
| Indent style (none, block, smart) | `IndentationStrategyAdapter` | present | `IndentingStyle` through the bridge |
| **Brace completion and overtype** | absent; `AutoInsertBlockEnd` covers only block end on Enter | **missing** | the reference has `Impl/BraceCompletion` (20 files, 2 touch WPF); needs per-language session providers |
| **Coding conventions, `.editorconfig`** | absent in `src` | **missing** | `ICodingConventions*`; the reference has no implementation, so this is new work |
| **Subword navigation and deletion** (`MoveToNextSubWord`, `SubwordDelete*`, `SubwordTranspose`) | absent | **missing** | 10 argument types exist; `EditorOperations` has the word logic to extend |
| **Join lines, line ending conversion** (`JoinLines`, `SetNewlines*`) | absent | **missing** | small, self-contained commands |
| **Selection matches** (`ShowSelectionMatches`) | absent | **missing** | an AvalonEdit colorizer |
| **Zero-width and bidirectional control characters, line spacing** | absent | **missing** | AvalonEdit has box rendering for control characters; the options are not wired |
| **Sticky scrolling, peek definition, text differencing, word pattern broker, spell check fixer** | absent in the editor | **missing** | later; each needs UI or a service |
| `ITextView2` (`TryGetTextViewLines`, `QueuePostLayoutAction`, `InOuterLayout`, `MultiSelectionBroker`) | `AvalonTextView` implements `ITextView` only | gap in the compatibility layer | the `TextViewExtensions` fall back to `false` meanwhile |

## 4. Order (within the scope decision)

0. **The remaining settings onto the registry** (section 2), one group at a time, each checked in the running IDE: stored
   settings load, a change in Tools > Options reaches the editor, a registry-side change is persisted.
1. **`ITextView2` on `AvalonTextView`**, without `MultiSelectionBroker` at first. The `TextViewExtensions` return `false`
   until it exists.
2. **Small commands in `AvalonEditorOperations`**: join lines, line ending conversion, subword movement and deletion. Each
   is self-contained and gets a contract test.
3. **Brace completion with overtype**, ported from `src/Editor/Text/Impl/BraceCompletion` (20 files, 2 touch WPF). The
   largest item; it needs per-language session providers, which are the part that would touch the IDE.
4. `MinimumErrorSeverity`, if a public source for its default appears.

Each step follows one rule: if the reference implementation exists under `src/Editor/Text/Impl`, port its behaviour and test
it against the reference's semantics; otherwise write the behaviour from the public documentation and test the contract. A
contract test comes with every member, because a signature says a member exists and nothing more.
