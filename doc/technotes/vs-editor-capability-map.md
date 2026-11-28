# VS editor capability map: what OpenDevelop has, what it lacks, what to refactor toward the VS shape

**Status:** option registry done; the OpenDevelop-side integration is out of scope (see the scope decision); the rest is a plan for the contract package and the compatibility layer
**Related:** `vs-editor-api.md` (the compatibility layer), `vs-editor-api-gap.md` (the contract gap and its method)

The gap work made the editor contract complete enough to ask a different question: for each thing the contract
describes, does OpenDevelop already do it, and in what shape? Where it does in another shape, the VS shape is the one
that extensions written against the contract expect.

## Scope decision (2026-11-28)

The OpenDevelop side is dropped: it is little used, so nothing here integrates the IDE's own editor with the VS shape.
That means no option bridge (section 2) and no adapters over `SearchManager`, `DefaultChangeWatcher`, `IProgressMonitor` or
the status bar (section 3). `ITextEditorOptions` and `ICodeEditorOptions` stay as they are and keep governing the IDE's editor.

The work continues only where it does not depend on them: the contract package (`lextudio/vs-editor-api`) and the
compatibility layer (`VSEditorCompat`). The compatibility layer uses the editor's own defaults (spaces, width 4) and does not
read the IDE's settings; that is a choice, not an omission. Sections 2 and 3 are kept as a record of what was found.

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

## 2. Next: bridge OpenDevelop's settings to VS options

OpenDevelop keeps its settings in `ICodeEditorOptions` / `ITextEditorOptions`. The VS options now exist and have defaults,
but nothing copies the user's settings into them, so `AvalonEditorOperations` still uses the VS defaults rather than what the
user configured. Every row below has a counterpart in the package.

| OpenDevelop setting | VS option id | Note |
|---|---|---|
| `ITextEditorOptions.ConvertTabsToSpaces` | `DefaultOptions.ConvertTabsToSpacesOptionId` | |
| `ITextEditorOptions.IndentationSize` | `IndentSizeOptionId` and `TabSizeOptionId` | one value drives both |
| `ICodeEditorOptions.UseSmartIndentation` | `IndentStyleId` | `Smart` or `Block` |
| `ITextEditorOptions.UnderlineErrors` | `ShowErrorSquigglesId` | |
| `ICodeEditorOptions.AllowScrollBelowDocument` | `AllowBottomSpaceOptionId` | |
| `ICodeEditorOptions.ShowLineNumbers` | `DefaultTextViewHostOptions.LineNumberMarginId` | |
| `ICodeEditorOptions.WordWrap` | `WordWrapStyleId` | `WordWrapStyles` flags |
| `ICodeEditorOptions.MouseWheelZoom` | `EnableMouseWheelZoomId` | |
| `ICodeEditorOptions.CtrlClickGoToDefinition` | `ClickGoToDefEnabledId` | |
| `ICodeEditorOptions.EnableFolding` | `OutliningMarginId` | |
| `ICodeEditorOptions.EnableChangeMarkerMargin` | `ChangeTrackingId` | |
| `ICodeEditorOptions.EnableQuickClassBrowser` | `ShowNavigationBarOptionId` | |
| `ITextEditorOptions.VerticalRulerColumn` | `VerticalRulersId` | one column to a list; 0 means none |
| `AutoInsertBlockEnd` | `BraceCompletionEnabledOptionId` | narrower: block end on Enter only, see brace completion below |
| `HighlightBrackets`, `HighlightSymbol`, `EnableAnimations`, `ShowHiddenDefinitions` | none | IDE features, not editor-core options |
| `FontFamily`, `FontSize` | none | fonts are not editor options in VS (they live in the format map) |

The visible-whitespace settings (`ShowSpaces`, `ShowTabs`, `ShowEndOfLine`, in
`AvalonEdit.AddIn/Src/Options/TextViewOptions.xaml`) map to `UseVisibleWhitespaceId` plus `WhitespaceType`, with
`ShowEndOfLine` as `WhitespaceType.LineEndings`.

The bridge is two-way: a change in the Options dialog must reach every open view, and an extension that sets a VS option
should be visible to the settings. The registry's change events are the hook for the second direction.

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
