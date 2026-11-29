# `.editorconfig` support design

## Status

Proposed design for [issue #44](https://github.com/lextudio/OpenDevelop/issues/44). This document defines the intended behaviour and boundaries before implementation; it does not add `.editorconfig` support.

## Goal

Make OpenDevelop honour the portable, per-file EditorConfig settings that its text editor can faithfully implement. A repository rule must affect the document it matches without changing the user's global editor defaults or another open document.

The first deliverable is indentation support, because it fixes the reported workflow. The architecture deliberately leaves room for the other standard whitespace and save properties without treating `.editorconfig` as a replacement for a language formatter or Roslyn analyzer.

## Background and Visual Studio comparison

EditorConfig is a codebase configuration format. It searches from the opened file's directory upwards, stops at the filesystem root or `root = true`, and applies matching entries in discovery order; later entries win. Within a file, later matching sections win. Patterns are path globs relative to the `.editorconfig` that contains them. The formal rules are in the [EditorConfig specification](https://spec.editorconfig.org/).

Visual Studio follows that model. Its project/codebase `.editorconfig` settings override per-user Text Editor options. Changes affect new editing; existing text is changed only by explicit formatting or cleanup, rather than silently rewriting an opened document. See Microsoft's [portable editor options](https://learn.microsoft.com/en-us/visualstudio/ide/create-portable-custom-editor-options?view=vs-2022) and [code style and cleanup](https://learn.microsoft.com/en-us/visualstudio/ide/code-styles-and-code-cleanup?view=vs-2022) documentation.

OpenDevelop should match those user-visible principles:

1. `.editorconfig` has higher precedence than Tools > Options for a matching file, **property by property**: a property the effective configuration defines wins; a property it does not define (or `unset`) falls back to Tools > Options. Tools > Options is never disabled or rewritten; it is the baseline for everything `.editorconfig` leaves open.
2. The effective configuration is per document, never a mutation of global defaults.
3. Opening or reloading a file must not rewrite its text.
4. Explicit editor actions and saves perform only the transformations their setting authorizes.
5. Language-specific code-style rules remain the responsibility of the language service/formatter that understands them.

## Scope

### Supported properties

The resolver will parse all valid keys and preserve their effective raw values for diagnostics, but OpenDevelop will apply only the following standard properties initially.

| Property | Supported values | Editor behaviour |
| --- | --- | --- |
| `indent_style` | `tab`, `space` | Determines whether Tab/new indentation emits hard tabs or spaces. |
| `indent_size` | positive integer, `tab` | Sets one indent level. `tab` resolves to the effective `tab_width`; invalid or absent values leave the IDE default in force. |
| `tab_width` | positive integer | Visual tab-stop width and the fallback for `indent_size = tab`. See "AvalonEdit's single indentation size" below for how it maps. |
| `end_of_line` | `lf`, `crlf`, `cr` | Never converts existing line endings in the first release; normal save preserves them. It is consulted in exactly one place: as the terminator `insert_final_newline = true` appends when the text has no terminator to copy. Converting a document's line endings stays an explicit newline-normalization/format operation, not a background rewrite. |
| `charset` | standard EditorConfig charset values | Validated on load and used as the preferred encoding for an explicit save-as/normalizing save only. It must not silently replace a successfully detected source encoding. |
| `insert_final_newline` | `true`, `false` | Applied to the text written at normal save. `true` ends a non-empty text with a line terminator (the file's own first terminator, else `end_of_line`, else the platform's); `false` removes every trailing terminator. An empty file stays empty. |
| `trim_trailing_whitespace` | `true`, `false` | Applied to the text written at normal save when true: spaces and tabs at the end of every line are removed (other characters, such as a no-break space, are kept) and no line terminator changes. |

`unset` removes the inherited value of any supported property and restores the lower-precedence IDE default. Keys that OpenDevelop does not implement, including `dotnet_*`, `csharp_*`, naming rules, `ij_*`, and vendor keys, must be ignored for editor behaviour but retained in the diagnostic result.

### Explicit non-goals

- No attempt to implement language style rules, analyzer severities, naming rules, or code fixes in the AvalonEdit add-in.
- No implicit `dotnet format`, solution-wide cleanup, or modification of files that are not being saved or explicitly formatted.
- No project-system requirement: loose files and files outside a loaded solution resolve exactly like project files.
- No global cache keyed only by extension, and no global replacement of `CodeEditorOptions.Instance`.
- No bespoke, partial glob language presented as EditorConfig compatibility.

## Existing OpenDevelop integration points

The natural owner is `AvalonEdit.AddIn`, not the Base editor abstractions. `.editorconfig` describes concrete editing and saving policy, and the add-in is where AvalonEdit's `TextArea.Options`, encoding, and save stream are available.

Today `AvalonEditViewContent.Load` calls `CodeEditor.Load`, then assigns `CodeEditor.FileName`. That assignment calls `CodeEditorAdapter.FileNameChanged`, which selects the language binding and creates its indentation strategy. `CodeEditorOptions.Instance` exposes global defaults; its indentation properties are backed by the VS-editor global option registry. Consequently an implementation that writes resolved values to `CodeEditorOptions.Instance` would leak the settings for `src/A.cs` into `src/B.cs` and into existing views. It is prohibited.

The implementation will instead introduce a per-document overlay, applied after the filename is known and before the view is made interactive. The ordering is:

```text
OpenedFile path
  -> EditorConfigResolver.Resolve(path)
  -> EffectiveEditorConfiguration (IDE-default baseline + matching rules)
  -> CodeEditor.ApplyDocumentConfiguration(configuration)
       -> per-view AvalonEdit options / indentation strategy
       -> document save policy
  -> CodeEditorAdapter.FileNameChanged()
       -> language formatting strategy, reading the same effective indentation policy
  -> editing, explicit format, and save
```

For a split view, all `CodeEditorView` instances share one document configuration. A newly created split receives the existing immutable configuration; it does not re-resolve or create a competing policy.

## Architecture

### 1. Resolver: pure, filesystem-aware boundary

Add an internal `IEditorConfigResolver` with a production `EditorConfigResolver` and a fake for tests.

```csharp
EffectiveEditorConfiguration Resolve(string documentPath);
```

Its result contains nullable typed values, raw effective key/value pairs, and provenance (the `.editorconfig` file that last set each applied property). It has no WPF, AvalonEdit, project, or UI dependencies. It returns the IDE baseline when the path is untitled, relative, inaccessible, or no configuration file is found; errors are non-fatal and logged once per configuration file revision.

The implementation is a thin layer over the EditorConfig team's managed core, the MIT-licensed `editorconfig` NuGet package (`editorconfig/editorconfig-core-net`; it brings `System.IO.Abstractions`, which the tests use to fake the file system). It restores from nuget.org like any other package; it is not part of the lextudio feed sync. The layer lives in `src/Libraries/EditorConfigResolver` (project `OpenDevelop.EditorConfigResolver`) (no WPF/AvalonEdit dependency) and adds only what the package does not: typed values with the "invalid value is ignored, valid ones are kept" rule, `indent_size = tab` resolution, diagnostics, and provenance at **file** granularity (which `.editorconfig` supplied the winning value; the section is not exposed by the package). A parser is created per `Resolve` call so a newly created `.editorconfig` is seen on reload, while parsed file contents stay cached by path, modification time and size. Do not depend on Roslyn internal APIs or on the installed .NET SDK's implementation.

The resolver walks parents only up to the first `root = true` file or filesystem root, canonicalizes paths without resolving symlinks outside the normal filesystem APIs, and reads files as UTF-8 as required by the specification. It must tolerate a file disappearing, malformed lines, access errors, and an unreadable parent without preventing the user from editing.

### 2. Immutable effective configuration

`EffectiveEditorConfiguration` is an immutable value created for one canonical document path. It separates resolution from application:

```text
Editor defaults
        + matching EditorConfig raw pairs, in precedence order
        = typed document overlay
        + provenance / diagnostics
```

Parsing performs only syntactic normalization. Applying performs value validation: zero/negative sizes, unknown booleans/encodings, and unsupported values leave the corresponding baseline value unchanged and produce a trace-level diagnostic. A bad property must not discard unrelated properties from the same section. The resolver sets no upper bound on sizes (the specification has none); a limit of the editor control (AvalonEdit rejects an `IndentationSize` above 1000) is applied, with a diagnostic, by the adapter that hands the value to AvalonEdit. Values the package derives (`tab_width` from `indent_size`, `indent_size` from `indent_style = tab`) are resolved like declared ones but have no source in the effective-settings report, which labels them `implied`.

`indent_size = tab` is resolved after all precedence is applied: use the effective `tab_width`; if it is absent, use the baseline indentation width. `tab_width` alone changes display/tab-stop width but does not force tabs or spaces. This avoids the common error of treating it as an indentation preference.

### 3. AvalonEdit adapter

`SharpDevelopTextEditor` does `options = CodeEditorOptions.Instance; options.BindToTextEditor(this)`, so every editor's `TextEditor.Options` starts as the same process-wide object, and `CodeEditorOptions.IndentationSize`/`ConvertTabsToSpaces` are facades over the VS-editor *global* option registry. Writing resolved values to either would leak across documents.

The overlay (`EditorConfigIndentationOptions`) replaces the shared object on a per-editor basis. It owns a private `TextEditorOptions` copy of the options it wraps, forwards every other property (and its change notifications) to them, and overrides only `ConvertTabsToSpaces` and `IndentationSize`, only for what the document's configuration defines. It also implements `ITextEditorOptions`, the per-view service language bindings read (`IndentationString` for formatting strategies), and the mapping from configuration to values is `EditorConfigIndentation` in the resolver library, which has no WPF dependency and is unit-tested.

It is applied in `CodeEditorAdapter.FileNameChanged`, **after** the language extensions attach. An `ITextEditorExtension` may install its own `ITextEditorOptions` service and replace `textEditor.Options` when it attaches (`CSharpTextEditorExtension` and its `CodeEditorFormattingOptionsAdapter`, a C# project formatting policy, do exactly that, but that file is NRefactory-based and excluded from the build, so no layer is installed today). `.editorconfig` must win over any such layer, so this layer wraps whatever is current and treats a later change of it as a baseline change. A document whose configuration defines none of `indent_style`, `indent_size` or `tab_width` gets no layer and keeps the shared options object, so existing files behave exactly as before; a document that defines any of them gets one even when it has no effect yet (`tab_width` only matters on tabs), because Tools > Options can change later. The layer is dropped and rebuilt on every file-name change and disposed with the editor. The configuration is resolved once, when `CodeEditor.FileName` is set (`CodeEditor.EditorConfiguration`); `CodeEditor` has a single text view today, and a future split view must take the same immutable configuration instead of resolving again.

The values are also set as local values on the view-scoped VS editor options (`AvalonTextView.Options`, whose parent is the global registry), so extensions written against the VS editor API see the document's policy for the properties it fixes and the global value for the rest; those local values are re-synchronised whenever the baseline changes what the configuration fixes. The status-bar caret column reads the editor's own `TextArea.Options`, not the global object. The designer generators and settings code that read `EditorControlService.GlobalOptions.IndentationString` are not per-document and keep the global value.

**AvalonEdit's single indentation size.** `TextEditorOptions.IndentationSize` is one value that is both the indent step and the visual tab-stop width (`TextView` sizes tabs as `IndentationSize` spaces), so EditorConfig's `indent_size` and `tab_width` cannot both be honoured independently without changing AvalonEdit. The effective style is the configuration's `indent_style`, or Tools > Options when it defines none, and then:

| Effective style | `IndentationSize` becomes | Note |
| --- | --- | --- |
| space | `indent_size`, if defined | `tab_width` has no editor effect. |
| tab | `tab_width`, else `indent_size`, if either is defined | One tab is one indent level; `indent_size` is only the fallback. |
| either, nothing defined | Tools > Options | |

Combinations this cannot express (space with `indent_size = 2` and `tab_width = 8`) apply the row above and are flagged in **Show Effective Settings**; they are not an error. A size above AvalonEdit's limit of 1000 is reduced to it. Splitting the two values needs an AvalonEdit change and is out of scope.

### 4. Save policy and encoding

`CodeEditor.Save(stream)` serializes the document into the stream the save pipeline supplies. When the document's configuration defines `trim_trailing_whitespace` or `insert_final_newline`, it writes `EditorConfigSaveTransform.Apply(document text, ...)` instead of the raw text, in this order: trim first, then the final newline, so a last line that is only whitespace does not leave an extra blank line. Without such a rule the original write path runs unchanged. The text is encoded with the document's current encoding; the transform never adds a character the encoding cannot represent.

**Decision: the transform is applied to the written text only.** The open document, its undo stack and its dirty state are not touched: there is no extra edit to undo, a clean file stays clean after the save, and nothing runs when a file is opened, focused, reloaded or when its configuration is reloaded. The cost is that the buffer can differ from the file on disk after a save (trailing whitespace is still visible in the editor until the line is edited; the next save writes the trimmed form again), which is the same trade-off a formatter-on-write makes. Rewriting the buffer instead would add an undoable edit to every save and could move the caret and the dirty flag; if that is wanted later it is a separate, opt-in behaviour. One path still edits the buffer: when the user chooses to continue saving with data loss, `AvalonEditViewContent.Save` reads the saved text back into the document so the loss can be seen (and undone), and that text now includes these rules.

The rules come from the configuration resolved when the file name was set, so a changed `.editorconfig` applies after a reload (stage 5), and the configuration is re-resolved whenever the `OpenedFile` raises `FileNameChanged` (`AvalonEditViewContent.OnFileNameChanged` sets `CodeEditor.FileName`). `OpenedFile.SaveToDisk(newFileName)`, the call Save As makes, sets the new name *before* it writes, so a Save As to another directory writes the **destination's** rules, not the source's (an integration fact covers it, with a source that trims and a destination that only adds a final newline).

`charset` is intentionally conservative. A repository declaration is useful for newly created files and a command such as **Save with EditorConfig Encoding**, but silently converting an existing file risks data loss, changes a source-controlled file unexpectedly, and conflicts with the current encoding detection and Save With Encoding UI. The initial release displays the resolved value in diagnostics, applies it to newly created files, and offers opt-in conversion only after the usual representability check.

Likewise `end_of_line` needs a deliberate normalization operation because the existing document may contain mixed endings. The initial release exposes it to explicit Format Document/newline normalization; normal save preserves existing line endings. A later release may add a clearly labelled opt-in “normalize line endings on save” setting, disabled by default.

### 5. Change detection and observability

A configuration is resolved when a file is opened or its name changes, and again on the explicit **EditorConfig: Reload** command (Edit > Format; DevFlow `od.editorconfig.reload`). Reload re-reads the active document's `.editorconfig` files and applies the result: the indentation layer is rebuilt (the same sequence as a file-name change, extensions included) and the save rules take effect at the next save. It never rewrites text, saves, or changes the dirty state, and a rule that disappeared puts the document back on the shared options object. Nothing watches the files, so an edited `.editorconfig` does not reach an open document until Reload (or reopening the file); this is deliberate for the first release. A watcher, or an infobar that offers Reload when a configuration file changed, must invalidate by configuration directory and is only worth adding after measuring a real workflow.

**EditorConfig: Show Effective Settings** (Edit > Format; DevFlow `od.editorconfig.effective-settings`) is read-only and resolves the active document's configuration from disk again. It lists the resolved values with the `.editorconfig` that supplied each (`implied` for values the package derives), the other keys the editor does not interpret, and the notes (ignored values, unsupported indent combinations, a clamped size). It is essential for debugging precedence across nested repositories.

## Precedence and examples

The baseline is the user's existing Tools > Options value. `.editorconfig` values overwrite it only for the matching document. Later matching sections overwrite earlier matching sections; configurations closer to the document overwrite configurations higher in the directory tree. `unset` removes the inherited EditorConfig contribution, exposing the baseline again.

```ini
# /repo/.editorconfig
root = true

[*]
indent_style = space
indent_size = 4
tab_width = 4
insert_final_newline = true

[src/**.cs]
indent_size = 2

# /repo/src/legacy/.editorconfig
[*.cs]
indent_style = tab
indent_size = tab
tab_width = 8
trim_trailing_whitespace = true
```

For `/repo/src/legacy/Widget.cs`, the effective policy is tabs, width 8, one indent level 8, final newline true, and trim-on-save true. For `/repo/src/Modern.cs`, it is spaces, width 4, indent size 2, final newline true, and no trim rule. Neither policy alters the global options or the other file.

Per property: with only `indent_style = space` defined, that document uses spaces while its indent size still follows Tools > Options. Changing a Tools > Options value for a property a document's `.editorconfig` defines has no effect on that document.

## Formatting and language services

OpenDevelop currently has two formatting paths: the editor's `IFormattingStrategy` for indentation and the language-service protocol path used by Format Document/Selection. The `.editorconfig` overlay is authoritative for AvalonEdit's interactive indentation. A language service may independently read the same on-disk `.editorconfig` for language-aware formatting; OpenDevelop must not translate every `csharp_*` or `dotnet_*` key into ad-hoc RPC options.

When the language service returns formatting edits, apply them as it does today. The normal save policy then handles only the standard save transforms listed above. This preserves the boundary between generic EditorConfig whitespace preferences and language semantics.

## UI

No new global preference is needed for the first release. Because a Tools > Options edit can silently have no effect on a matching document, the Behaviour page's tabs group carries one line of text saying that a matching `.editorconfig` overrides the indent size and the tabs setting for that file and pointing at Show Effective Settings. The line is a literal string, not a localized resource. A status indicator showing that a rule applies to the active document is not built yet. The `.editorconfig` file itself opens as normal text until a dedicated visual editor is justified.

## Test plan

Unit tests belong in a maintained unit suite and exercise the resolver without WPF:

- discovery from nested directories; `root = true`; absent, inaccessible, malformed, and deleted configuration files;
- precedence across files, sections, repeated keys, mixed-case keys, and `unset`;
- glob matching for basename versus path patterns, `*`, `**`, `?`, classes, braces, ranges, and escaped special characters;
- typed conversion, `indent_size = tab`, invalid values, unknown keys, and provenance;
- a matrix proving the overlay falls back to global defaults and cannot mutate them.

Focused integration tests open two files under conflicting configurations in the running IDE and verify their live AvalonEdit/VS-editor options, Tab insertion, smart indentation, and split views. Save tests verify trimming/final-newline behaviour, preserve unrelated content and undo/dirty semantics, and prove that open/reload alone does not alter bytes. A formatter-path test verifies that a language-service format command and the document overlay coexist without a duplicate or global setting.

The implementation handoff must record the exact maintained test command and a non-zero passing test total. Add a small checked-in fixture tree rather than assembling temporary `.editorconfig` strings in every test.

## Delivery plan

1. **Resolver and diagnostics.** Add the isolated resolver, fixture tests, effective-settings command, and no editor mutation.
2. **Indentation MVP.** Introduce the per-document option overlay and cover Tab, automatic indentation, paste/wrapping, two simultaneous files, and split views.
3. **Save policy.** Add final newline and trailing-whitespace behaviour with clear dirty/undo semantics.
4. **Opt-in normalization.** Add explicit EOL/encoding conversion commands and tests; keep normal save conservative.
5. **Reload/watch decision.** Start with explicit reload and only add invalidation/watchers after measuring a real workflow.

Each stage is independently useful and reversible. Stages 3 and 4 must not ship bundled with the indentation MVP: the risk profile of changing bytes on save is materially higher.

## Acceptance criteria for the indentation MVP

- Opening a matching file makes Tab and automatic indentation follow its effective `indent_style`, `indent_size`, and `tab_width`.
- Two simultaneous documents with conflicting rules retain independent behaviour; the global Tools > Options defaults are unchanged.
- Nested files, `root = true`, later sections, and `unset` have EditorConfig-spec precedence.
- Invalid or unsupported rules never stop an editor from opening and do not invalidate valid rules.
- Loading, selecting, splitting, reloading configuration, and formatting do not silently rewrite existing text.
- The effective-settings command explains which rule won and where it came from.
