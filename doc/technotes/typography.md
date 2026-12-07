# Typography: one font service for the IDE

Status: Phases 1-3 implemented and verified on macOS (Phase 2 end-to-end with a pinned-commit
overlay; Phase 3 ligature/CJK probes), with a safe fallback on the current package. Phases 4-6 are
not implemented yet.

This note defines how OpenDevelop ships and selects its typefaces. The immediate trigger is
OpenMono (v1.001), but the rules outlive that font: new AddIns must not hardcode `Consolas`,
`Menlo` or `OpenMono`; they ask the font service.

## Goal and scope

- Ship OpenMono and OpenMono Nerd as product resources, so no OS font installation is required.
- One stable setting per role (editor, terminal, decompiler, output), with a code editor default
  that other code surfaces can follow.
- Keep user choices: an existing profile that selected another font keeps it.
- Do not change the fonts of the user's own applications in the WPF/WinForms/WinUI designers.

Out of scope for now: a UI-chrome font role (the workbench has no font setting today), and
WinForms `System.Drawing` surfaces, which cannot consume a WPF `FontFamily` (see "WinForms").

## Current state (verified)

| Surface | Today | File |
|---|---|---|
| AvalonEdit | `FontService.DefaultCodeEditorFamily` (OpenMono when registered, else Consolas/Menlo) | `src/AddIns/DisplayBindings/AvalonEdit.AddIn/Src/Options/CodeEditorOptions.cs` |
| Output window | same as the code editor | `src/Main/Base/Project/Src/Gui/Dialogs/OptionPanels/OutputWindowOptionsPanel.xaml.cs` |
| Terminal | `OpenMono Nerd, Menlo, Consolas, DejaVu Sans Mono, Courier New` | `src/AddIns/Misc/Terminal/Project/Src/TerminalSettings.cs` |
| ILSpy | follows `SD.EditorControlService.GlobalOptions`; no font setting of its own | `src/AddIns/DisplayBindings/ILSpyAddIn/ILSpy/TextView/DecompilerTextView.cs` |
| Font selector | `Fonts.SystemFontFamilies` only | `src/Main/Base/Project/Src/Gui/Components/FontSelector.xaml.cs:51` |
| Workbench UI | system/theme font | `src/Main/SharpDevelop/Workbench/WpfWorkbench.xaml` |

Two code facts drive the design:

1. `CodeEditorOptions.FontFamily` is a `string` and is bound directly to
   `TextEditor.FontFamilyProperty` (`CodeEditorOptions.cs:134`, `:305`); `ITextEditorOptions` is
   string-typed too (`src/Main/Base/Project/Editor/ITextEditor.cs:176`).
2. Persisted options are XAML-serialized whole objects. An existing profile already contains
   `CodeEditorOptions FontFamily="Menlo"` (verified in this machine's
   `OpenDevelopProperties.xml`), so changing a compiled-in default does not reach existing users.

## Phase 1 probe results

Two probes were run; neither changes product defaults.

- The in-process probe (`TypographyProbeTests`) and the app-level `od.font-probe` action were
  temporary diagnostics. Both were removed after the 87.1 package was pinned; the evidence they
  produced is recorded in this section and in the Phase 2/3 status below.

Environment: macOS arm64 27.2.1, .NET 11.0.0, then-pinned LibreWPF `0.1.0-preview.69.73.1`
(source inspection against `../openavalon` HEAD `d1c70e5`). Fonts unpacked under
`artifacts/font-probe/fonts` (gitignored).

| Check | Result |
|---|---|
| `Fonts.GetFontFamilies(folderUri)` | 1 family `OpenMono`, `BaseUri` set, 4 typefaces |
| `new FontFamily(baseUri, "./#OpenMono")` | 4 typefaces; `"./OpenMono-Regular.ttf#OpenMono"` gives 1 |
| Style selection | Normal/Bold/Italic/BoldItalic select the matching file |
| Glyph source | `GlyphTypeface.FontUri` points at the probed TTF, not a fallback |
| Metrics | advance M = 0.6 em, baseline 0.965, height 1.185, 3,527 glyphs |
| OpenMono Nerd | family name is **`OpenMono Nerd`** (space), 14,429 glyphs, U+E700 advance = 0.6 em |
| Ligatures | `=>`, `->`, `===`, `!==`, `<=>`, `||`, `:::`, `/*`, `*/` all keep their character-cell count |
| CJK | OpenMono has no U+4E2D; `FormattedText("中")` equals PingFang SC's width (13 DIP at 13 DIP size), `中文` = 26. The advance matches a CJK fallback, but width alone does not prove the shape: a tofu box has the same 1 em advance, so Phase 3 must compare the rendered glyph, not only the metric |
| DPI | `FormattedText` widths are identical at pixelsPerDip 1.0 and 2.0 |
| App editor | `od.font-probe`: 2 visual lines, lengths `[25,11]`, caret at x = 5 cells -> line 1 column 6, 1,008 ink pixels vs 973 for Menlo |
| App text mode | provider registered, does **not** implement `IPortableDisplayTextFormatting`; effective mode is `Ideal`; explicit `Display` `TextBlock` also measured without an exception |

### Why the fix is registration, not a per-consumer object

`new FontFamily("OpenMono")` currently returns **8 typefaces but no glyph typeface** because the
family is not in the default lookup. A naive `GetTypefaces().Count() > 0` check reports success
while nothing renders; the same is true for `"OpenMono Nerd"`. That is precisely the state the
public attachment API must remove: once the application font directory joins the default lookup,
the family behaves like an installed font and every existing name-based path works.

The probe's `TryGetGlyphTypeface` check remains useful as a startup diagnostic, not as the
resolution mechanism.

At the time of that probe `src/Main/SharpDevelop/Startup/PortableTextCompatibility.cs` forced
`TextFormattingMode.Ideal` on the portable backend, because Display text fell back to a path that could not
shape CJK. LibreWPF `0.1.0-preview.69.108.1` formats Display text through the provider's complete Ideal path
(same shaping and advances; line height and baseline rounded to device pixels), so that guard is gone and the
class only registers the portable text formatter before the first window.

## Decision

**LibreWPF exposes a public method that attaches application fonts to the default system lookup.
OpenDevelop registers its `data/fonts` directory at startup and uses OpenMono only as the default
family.**

- After registration, `Fonts.SystemFontFamilies` includes `OpenMono` and `OpenMono Nerd`, so the
  Options font list shows them and the user can keep or choose any other installed font. No
  independent built-in font catalogue is needed.
- The settings model does not need `builtin:` ids or a converter: the existing string properties
  (`CodeEditorOptions.FontFamily`, `TerminalSettings.FontFamily`) keep storing family names,
  exactly as they do for system fonts. ILSpy keeps no font value: its decompiler binds to the shared
  editor options.
- OpenMono is not special-cased outside the defaults: the editor default becomes `OpenMono`, the
  terminal default becomes `OpenMono Nerd`. Everything else is an ordinary font choice.
- A startup sanity check still uses `TryGetGlyphTypeface` for the default family and falls back
  with a log if registration failed; that is a safety net, not a lookup mechanism.

### Public API

Add to the LibreWPF font layer (on `Fonts`, or a small sibling registry if `Fonts` should stay a
pure facade):

```csharp
public static class Fonts
{
    // Append every supported font file under a directory to the default lookup.
    public static int AddFontDirectory(string path);
    public static int AddFontFile(string path);
    public static IReadOnlyList<string> ApplicationFontDirectories { get; }
}
```

Semantics:

- The directory is scanned recursively for supported font files, so
  `data/fonts/OpenMono/*.ttf` and `data/fonts/OpenMonoNerd/*.ttf` are both picked up.
- Duplicate full paths are ignored; a repeated call is a no-op.
- Thread-safe. It is intended for startup, before the first font enumeration. Once the default
  collection has been built, a later call must throw `InvalidOperationException` (or rebuild the
  collection explicitly); a silent no-op would hide a startup-order bug.
- A missing directory or file throws, so a broken payload fails in the probe/test instead of
  producing blank editors. OpenDevelop checks that the payload directory exists and logs a
  fallback before calling it.
- Returns the number of font files added, so a test can assert the payload contents.
- `ApplicationFontDirectories` lets tests assert what was attached without guessing from
  `SystemFontFamilies`.

`GetSystemFontUris()` then yields the fixed system directories, the bundled
`LibreWPF/Fonts/LibreWPF.FluentSymbols.ttf`, and every file under the registered directories.
`Fonts.SystemFontFamilies` is the projection of that collection, which is why the existing
`FontSelector` and any third-party AddIn see the fonts with no further change.

Startup order in OpenDevelop: after `FindApplicationRootPath`
(`Startup/SharpDevelopMain.cs:171`) and before `RunWithSplash` (`:251`), call
`Fonts.AddFontDirectory(Path.Combine(ApplicationRootPath, "data", "fonts"))`. The splash warms the
font collection on a helper thread (`Startup/SplashScreenForm.xaml.cs:41`), so registration must be
complete before that.

Windows is the one open item: the Windows SDK bootstrap keeps native WPF, so verify that the
implementation (or the Windows counterpart of this API) also feeds the native lookup. Do not
assume the portable registration is consulted on Windows; test it on the Windows lanes.

### Implementation status

The LibreWPF side is implemented in `../openavalon` (uncommitted when this note was written):

- `System/Windows/Media/ApplicationFonts.cs` adds `AddDirectory`, `AddFile` and `Directories`.
  Directories are scanned recursively, files are deduplicated by full path, and the registry
  seals when the system collection is first built; a later add throws.
- `PortableTextInterface.GetSystemFontUris()` yields the registered files before the OS
  directories, so a payload's family wins over an installed copy and appears in
  `Fonts.SystemFontFamilies`.
- `PresentationCore.csproj` compiles the file and `ref/PresentationCore.cs` exposes the API in the
  reference assembly.
- `PresentationCore.Tests/System/Windows/Media/ApplicationFontsTests.cs` covers add/dedupe/recursive
  scan, sealing, and invalid paths/files. Both facts passed with
  `dotnet test --project ... -p:RunAnalyzers=false` and `DOTNET_ROLL_FORWARD=LatestMajor` (the
  checkout's test runtime asks for 10.0.5 while the machine SDK is 11.0.100; analyzers are off
  because an unrelated test file, `PortableGlyphOutlineFallbackTests.cs:4`, fails IDE0005 in this
  checkout).

End-to-end was verified on macOS arm64 at the pinned commit `ab36091` in a LibreWPF worktree:
the patched `PresentationCore` was built Release, the package's DLL in OpenDevelop's Debug bin was
replaced with it, and `od.font-probe` ran with `OD_FONT_PROBE_REGISTER=1`. Results:

- registration added 8 font files;
- `Fonts.SystemFontFamilies` contains `OpenMono` and `OpenMono Nerd`;
- `new FontFamily("OpenMono")` and `new FontFamily("OpenMono Nerd")` each resolve four glyph
  sources pointing at the bundled TTFs (the name-only trap is gone once registered);
- the editor still renders two visual lines, the caret at five cells maps to line 1 column 6, and
  the mixed Latin/CJK line produces ink.

For the record: overlaying the newer `../openavalon` HEAD (`b7cfa3cef`) `PresentationCore.dll`
onto an app restored from `0.1.0-preview.69.73.1` crashes at window creation with
`NSInternalInconsistencyException: NSWindow should only be instantiated on the main thread`, even
without registration. That is closure-version skew; overlay only a build from the commit the
package was built from.

### Phase 2 status (OpenDevelop)

- Bundled fonts: `data/fonts/OpenMono`, `data/fonts/OpenMonoNerd` and `data/fonts/MapleMonoCN`
  (four faces each), with their licence texts and the 16 Nerd icon licences. They come from the
  `LeXtudio.Fonts.*` packages (lextudio/fonts) and are written there by the host build;
  `data/fonts/README.md` records the rules.
- `IFontService`/`FontService` (`src/Main/Base/Project/Services`) supply the role defaults,
  validate `TryGetGlyphTypeface`, and treat a stored `Consolas`/`Menlo` as unset. The service is
  registered in `CallHelper` before add-ins load.
- `SharpDevelopMain` calls `FontService.RegisterApplicationFonts` right after
  `FindApplicationRootPath`, before the splash warms the collection.
- Defaults changed in `CodeEditorOptions`, `IEditorControlService`, `AvalonEditTextEditorAdapter`,
  `OutputWindowOptionsPanel` and `TerminalSettings`. `CodeEditorOptions.Load` migrates the stored
  platform default and writes the result back.
- Packaging: `dist.ps1` copies the OFL texts and the Nerd licences into `SOURCE-LICENSES` and the
  archive checks require them; `THIRD-PARTY-NOTICES.md` has a Typography section.

Verified end-to-end with a pinned-commit overlay that carries the API:

- `[fonts] registered 8 file(s) from .../data/fonts`
- `FontService default editor: OpenMono`
- `CodeEditorOptions.FontFamily: OpenMono` (migrated from the stored `Menlo`)
- `Fonts.SystemFontFamilies` contains OpenMono and OpenMono Nerd; the editor renders with ink.

Without the API (the pin in use at the time, `0.1.0-preview.69.73.1`; the working tree was later
bumped to `0.1.0-preview.69.85.1`, which still lacks it), registration logs that the API is absent
and the default stays `Menlo`; the app starts and renders normally. That is the intended fallback
until a package carrying the API is published.

### Phase 3 status (AvalonEdit)

- The editor renders with OpenMono, the caret maps five cells to column 6, and the registered
  families are in `Fonts.SystemFontFamilies` (probe: 1,008 ink pixels at 640x200).
- The ligature option is implemented (see "AvalonEdit"). Rendering `=> !== ::` with it off and on
  gives 496 vs 739 ink pixels and different bitmaps, so the setting reaches the text formatter.
- CJK is a real glyph, not `.notdef`: at 64 DIP `中` has 943 ink pixels and 150 in the center
  fifth (the vertical stroke), while U+10FFFF (`.notdef`) has 645 and 35, with different pixels.
  The fallback face does not match Menlo, PingFang SC, Hiragino Sans GB, Songti SC, STHeiti or
  Arial Unicode MS by pixel, so the composite map picks an unnamed face; that is acceptable as
  long as it is a real glyph.
- Still to do: the same render on Windows; a caret/selection case with ligatures on (the off case
  is covered); name the CJK face if the composite map ever needs to be pinned.

## Font service

With registration in place, `IFontService` is a small defaults/validation layer, not a per-family
resolver:

```csharp
public interface IFontService
{
    string GetDefaultFontFamily(FontRole role);
    FontFamily ResolveFamily(string familyName);
    bool IsAvailable(string familyName);
}

public enum FontRole
{
    CodeEditor,
    Terminal,
    Output,
    Decompiler,
}
```

- `GetDefaultFontFamily(CodeEditor)` returns `OpenMono`; `Terminal` returns `OpenMono Nerd`;
  `Output` and `Decompiler` follow the editor.
- `ResolveFamily` is normally `new FontFamily(familyName)`; it exists to validate
  `TryGetGlyphTypeface`, fall back when a user-removed font is stored, and log once.
- `FontRole.UserInterface` is intentionally absent: there is no consumer today. Add it only with
  a real UI-font implementation.

### AvalonEdit

- The default family comes from `FontService`; `FontSelector` already enumerates
  `Fonts.SystemFontFamilies`, so the registered families appear automatically. A cosmetic
  "bundled" marker may be added, but the stored value stays the family name.
- Its monospaced detection (`FormattedText("i.")` vs `"mw"`) classifies OpenMono correctly (probe:
  both two cells).
- `CodeEditorOptions.EnableFontLigatures` (default false) drives `FontLigatureTransformer`, which
  sets `StandardLigatures`, `ContextualLigatures` and `ContextualAlternates` on every visual line.
  AvalonEdit only fills missing typography properties when another element already set them, so
  the line transformer is the seam; the option panel exposes the checkbox and a change redraws the
  editor. The probe renders `=> !== ::` with the option off and on: 496 vs 739 ink pixels and
  different bitmaps, so the value reaches WPF's TextFormatter and OpenMono's `calt` changes the
  glyphs.

### Settings migration

Because stored options contain the old default explicitly:

- On load, if `FontFamily` is exactly the platform default (`Consolas` on Windows, `Menlo`
  elsewhere), treat it as "no explicit choice" and write `OpenMono`.
- Any other stored name is a user choice; keep it unchanged.
- If a stored name no longer resolves (the user removed a font), fall back to the role default and
  log; do not silently rewrite the stored value.
- ILSpy no longer stores a font: its old `Font`/`FontSize`/`FollowEditor` XML attributes are
  ignored, and the decompiler binds to the shared editor options. Existing explicit ILSpy font
  choices are intentionally discarded by the unification.

### Terminal

Terminal rendering is OpenDevelop's own WPF code (`TerminalView.cs`), not Ghostty's; LibGhostty
only owns the session. Before switching to OpenMono Nerd:

- `TerminalView` constructs `new FontFamily(TerminalSettings.FontFamily)`. That starts working
  once `OpenMono Nerd` is in the default lookup; verify it on Windows, where the registration may
  need the native-font counterpart. Only fall back to passing a resolved `FontFamily` object if
  the Windows registration cannot be implemented.
- `MeasureCell()` measures with `pixelsPerDip: 1.0` while drawing uses the view's DPI, and there is
  no re-measure on a DPI change. Use the actual DPI and re-measure on
  `OnDpiChanged`/`VisualTreeHelper.GetDpi` changes.
- There is no italic/faint typeface: SGR italic currently draws upright. Audit and add the faces
  while touching the renderer.
- `FormattedText` has no typography API, so an "enable ligatures" option cannot apply to the
  terminal. The probe shows OpenMono's `calt` sequences keep their cell count, so the default is
  safe; if a no-ligature mode is required, it needs a separate font build or a glyph-run path.
- Nerd icons are one cell (U+E700 advance 0.6 em); wide CJK is two cells (13 DIP at 13 DIP size).
  Keep both assertions in the terminal tests.

### Other consumers

| Consumer | Change |
|---|---|
| Output window | follows the code-editor family, or keeps its own setting |
| Debugger tooltips / breakpoint editor | use the resolved editor family |
| ILSpy | follows the editor directly; its own font picker and XML font fields were removed |
| `AboutDialog`, `ExceptionBoxWindow`, `RegExpTk`, `EditStandardHeaderPanel` | use the service default instead of `Consolas`/`Menlo`/`Courier New` |
| Designer surfaces | leave the designed application's fonts alone |

### WinForms

`IWinFormsService.LoadFont`/`WinFormsResourceService` create `System.Drawing.Font` by name; a WPF
`FontFamily` cannot be used there, and a private TTF needs `PrivateFontCollection` (support in
LibreWinForms unverified). Keep WinForms surfaces on their current fonts and document the
exception; do not pretend they are unified.

## Packaging and licences

- Put the fonts under `data/fonts/OpenMono` and `data/fonts/OpenMonoNerd`. `data/` is mirrored by
  all three payload builders: `dist.ps1:1556`, `build/macos/build-application-bundle.sh:66`,
  `build/linux/build-application-payload.sh:20`. No dist logic change is needed.
- Vendor only the four upright/italic faces of each family (about 1.2 MB per file), not the
  90-style archive.
- Copy `OFL.txt` for each family and the 16 files under `OpenMonoNerd/licenses/`. Add them to
  `THIRD-PARTY-NOTICES.md` and to `Write-DistributionLegalFiles` (`dist.ps1:129`), which currently
  copies a fixed list.
- Do not add a second copy under `LibreWPF/Fonts`; the registration points at the existing
  `data/fonts` directory.

## Phases and acceptance

1. **LibreWPF registration** (openavalon). Implemented as `ApplicationFonts.AddDirectory`/
   `AddFile` plus the `GetSystemFontUris` scan, unit-tested and verified end-to-end on macOS at
   the pinned commit (see "Implementation status"). Still needs a package publish and
   Windows/Linux discovery. Acceptance: `Fonts.SystemFontFamilies` contains `OpenMono` when the
   directory is registered, `new FontFamily("OpenMono")` yields a glyph typeface, and an
   unregistered directory changes nothing.
2. **Font service and packaging** (OpenDevelop). Implemented: `data/fonts`, startup registration,
   `IFontService`, the role defaults and the `Consolas`/`Menlo` migration (see "Phase 2 status").
   Still gated on the published package for the real default. Acceptance: a fresh profile gets
   OpenMono; a profile with `Menlo`/`Consolas` that never chose it is migrated; a profile with
   `JetBrains Mono` keeps it; Options lists OpenMono when the payload is present.
3. **AvalonEdit**. Implemented: default/migration, the ligature option and transformer, and the
   macOS render/CJK checks (see "Phase 3 status"). Acceptance: no blank editor on
   macOS/Linux/Windows; Windows and the ligature-on caret case remain.
4. **Terminal**. Change the default to `OpenMono Nerd`, fix DPI/italic, and verify the name
   resolves. Acceptance: bold and regular advances equal, icon one cell, CJK two cells, resize
   updates PTY columns.
5. **AddIns**. ILSpy follows the editor, output/debugger follow or keep their own setting.
   Acceptance: changing the editor font updates the followers without a restart where the
   existing binding already updates.
6. **Compatibility**. Ligature toggle (editor only), CJK fallback, HiDPI, Windows, Linux, packaged
   payload checks. Acceptance: CI lanes on all three platforms; packaged app finds the fonts from
   the payload, not from the build machine.

## Verification

- Unit: `tests/OpenDevelop.Base.Tests` (font loading, glyph source, style selection, cells, CJK,
  DPI). The temporary probes were removed after the 87.1 package; `FontServiceTests` covers the legacy
  default predicate, an unavailable family, and the terminal chain (8 cases, all passed). For CJK,
  assert the rendered shape, not only the advance: render the same character with the primary
  family and with the expected fallback family and compare the pixels, so a tofu box with a 1 em
  advance cannot pass.
- App: the `od.font-probe` diagnostic verified the 87.1 package and was then removed; add an
  integration test that opens a real document and terminal for ongoing coverage.
- Payload: run the packaged-app checks on macOS, Linux and Windows; assert the font directory is
  present and no `LibreWPF/Fonts` duplicate exists.
- The probe outputs are under `artifacts/font-probe/` (gitignored); do not commit the fonts until
  Phase 2 adds them deliberately with their licences.

## Open questions

- Windows: confirm on a Windows runner whether the registration API can feed the native WPF
  lookup. If it cannot, decide on the smallest explicit fallback (a `FontFamily(Uri, ...)` path in
  the service for the few consumers that need it) rather than a per-user font install. Do not
  assume the portable registration is consulted there.
- Display-mode text: the provider still does not implement `IPortableDisplayTextFormatting`.
  Keep the `Ideal` override until it does; then re-test CJK and cell metrics.
- Should `FontRole.Output` follow the editor by default, or keep a separate setting? The table
  above assumes follow with override.

## OpenMono with Maple Mono CN fallback: macOS experiment

On macOS arm64, with LibreWPF `0.1.0-preview.69.87.1`, register OpenDevelop's eight bundled
OpenMono files and the four Regular/Bold/Italic/BoldItalic files from the official
`MapleMono-CN-unhinted.zip` v7.9. Its SHA-256 is
`d41cb72721e99cfe4fbd1a7b0f182a013457de46aa612018f924dd024699d3b9`, matching the upstream
`.sha256` file. The fonts were used only from a temporary directory, not added to the payload.

- Explicit `FontFamily("OpenMono, Maple Mono CN")` formats `A中B` with glyph runs from OpenMono,
  Maple Mono CN, and OpenMono respectively, in both Regular and Bold. Registering Maple alone is
  not enough: `FontFamily("OpenMono")` still chose the system CJK fallback in this test.
- At 64 DIP, OpenMono's `M` is 38.4 DIP, Maple's `中` is 76.8, and the mixed string `A中B` is
  153.6. The `OpenMono Nerd, Maple Mono CN` chain gives the same widths, and its U+E700 icon is
  38.4. These are font formatting measurements, not a terminal PTY integration test.
- An independent AvalonEdit text view explicitly given the family chain yielded the same glyph
  sources. At 24 DIP, `A中B` caret boundaries were 0, 14.4, 43.2 and 57.6; hit-testing each
  boundary returned the corresponding logical column. It was not a full IDE options journey.
- `文`, `漢`, `語`, `あ`, and `ア` resolved to Maple in the same experiment. `한` was absent from
  Maple and resolved to a macOS system font, so the CN variant is not a complete Korean fallback.
- The supplied unhinted TTFs are approximately 18.5–19.2 MB each (about 75 MB for four), before
  archive compression. Regular plus Bold would be about 37 MB; whether synthesized italic is
  acceptable needs its own visual test.

The official archive contains `LICENSE.txt` with the Maple authors' copyright and SIL OFL 1.1;
the individual TTF name tables also identify that license and copyright. Upstream identifies
Resource Han Rounded as the source of its CJK glyphs; that project's font license records Cyano Hao
and Adobe copyright and the reserved name `Source`. If this experiment becomes a distribution,
preserve the Maple archive's license and copyright and the relevant upstream font copyright and OFL
notices; do not use the reserved name as the primary name of a modified font. Verify the exact
upstream version and notice chain for the selected Maple release before shipping. This experiment
used the non-Nerd CN archive, so it did not assess Nerd Font icon licenses for Maple NF CN.

### Wiring (implemented)

`FontService.RenderingFamilyName` expands only the built-in defaults (`OpenMono`, `OpenMono Nerd`,
the terminal chain) to include `Maple Mono CN`; the stored setting is unchanged and any other
user-chosen family passes through untouched. It is applied in the editor binding
(`FontFamilyRenderingConverter`), decompiler, documentation popups, output pad and terminal.
`MapleFallbackTests` verifies glyph sources and the 1:2 Latin/CJK cell ratio on macOS; the payload
verifier and `dist.ps1` ship the four faces and their licences.

Deliberately not expanded: the options panels' `FontSelector` (`OutputWindowOptionsPanel` sets its
`SelectedFontFamily`, which is the value that gets saved, so expanding it would persist the chain,
and its preview text is Latin-only). Verified on macOS arm64 with single-method integration runs:
`EditorOptionsAtStartupIntegrationTests.OpenMonoDefault_UsesMapleForChinese_AndCustomFontRemainsSelected`
and `TerminalPadTests.TerminalPad_UsesTheConfiguredFontFamily`.

Still open: Linux and native Windows runs of the same test, a real IDE/terminal check, and a
visual check of synthesized vs. real italic. Before relying on it everywhere, test how the chain interacts with font
selection and saved settings, verify the chosen fallback in a real IDE and terminal, and run the
same glyph-source and cell tests on Linux and native Windows WPF.
