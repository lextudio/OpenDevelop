# XSG (XAML Source Generator) support: gap analysis

Status: research, 2026-11-25. Read-only audit of what OpenDevelop supports for projects compiled with LibreWPF's
`LibreWPF.Xaml.SourceGenerator` (`UseLibreWpfXamlSourceGenerator=true`), compared with the BAML path. Sources: the
technotes (`xsg-hot-reload.md`, `sharpdbg-enc.md`, `xaml-language-servers.md`), `git log`, the tests named below, and
`openavalon/LibreWPF/Documentation/XamlSourceGeneratorUsage.md`. Nothing here was run for this note, so "unknown"
means "no code or test found", not "broken".

## What is covered

| Area | State | Evidence |
|---|---|---|
| Hot Reload: text push, code delta (`{cs:}`, events, new `x:Name`), rude edit to restart, compile error to build failure | done, agent and SharpDbg | `XsgHotReloadEndToEndTests`, `WpfHotReloadJourneyTests.XsgProject_CsExpressionEdit_AppliesAsACodeDelta` |
| Debugger: breakpoint rebind after a delta, active-frame remap at unchanged statements | done (not on XSG `#line` code) | `sharpdbg-enc.md` E3b |
| Designer opens Simpler XAML (no `xmlns`) | done | `ImplicitXamlNamespacesTests`, designer journeys |
| Designer ignores compiled-binding directives (`x:DataType`, `x:CompileBindings`) | done | commit `bc9fee46c3` |
| LSP: implicit namespaces opt-in per document; `{cs:}` and binding directives raise no false diagnostic | done | winappvsce `ImplicitNamespacePolicyTests`, `CSharpExpressionValueTests` |

## Status update 2026-11-25 (committed locally as 81613d72ca, not pushed)

The editing-experience gaps are closed for the LibreWPF profile, in the syntax of .NET MAUI (the private `{cs:}` form is gone):

| Gap | State | Evidence |
|---|---|---|
| G1 editor semantics (colour, completion, hover, definition, errors with the build's ids) | closed | winappvsce unit tests; journeys `XsgProject_CsExpressionValue_HasColourCompletionAndDefinitionInTheEditor` |
| G2 generator diagnostics while typing | closed for LWXSG0011 and LWXSG0012 and the expression errors (LWXSG0013 is reported by the build only) | winappvsce validator tests |
| G3 compiled bindings (`x:DataType`, path completion) | closed | same journey, `{Nick|}` completes `Nickname` |
| G4 designer with expressions | closed (shown as written, editable in the Properties pad, undo/redo exact) | `..._IsShownAsWrittenInTheDesigner`, `..._CanBeEditedInTheDesignerAndIsSavedAsTyped` |
| Hot Reload of expression, event and name edits | closed, also under SharpDbg | `XsgHotReloadEndToEndTests` 9/9, `XsgProject_CsExpressionEdit_AppliesAsACodeDelta` |
| global-using types | closed in generator, language server and designer | `..._GlobalUsingType_LoadsInTheDesignerWithoutAnXmlns` |

G7 is mostly done: the read-only DevFlow action `od.wpf-designer.xsg-status` reports XSG or BAML, Simpler XAML, C# expressions and the global-using namespaces of
the active designer's project (asserted in `XsgProject_GlobalUsingType_LoadsInTheDesignerWithoutAnXmlns`); the **status bar** now says so (`XsgStatusBarIndicator`, an Autostart command: when the active document is a `.xaml` file of an XSG project the left-most pane reads "XAML compiled by the LibreWPF source generator (Simpler XAML, C# expressions)" with a **View Generated Code** button; BAML projects get nothing; asserted in `XsgProject_GlobalUsingType_LoadsInTheDesignerWithoutAnXmlns` through the new `od.status-bar.message` action; the message is replaced by whatever sets the pane next, it is not a permanent item). A project template is **blocked, not forgotten**: `LibreWPF.Sdk` and the generator are published only to lextudio GitHub Packages (see `AGENTS.md`), so a template
would produce a project that does not restore for anyone without that feed; revisit when the packages are on a public feed.

G8 is half done: a generator error now reaches the Error List on the XAML file and line (`XsgProject_GeneratorError_ReachesTheErrorListOnTheXamlLine`). It did not before:
the generator's diagnostic on an additional file is printed as `CSC : error LWXSG0011: <xaml>(line,col): ...`, which `MinimalMSBuildEngine` did not parse, so only the follow-on CS0103
errors showed. A second regex (`GeneratorDiagnosticLine`) reads that shape. Still open, with what was found when starting them (2026-11-25):
- "View generated `.g.cs`": **done.** The build does not write the generator's output to `obj/` by default (the `obj/**/generated/...` files in the fixture are from a manual
  build with `EmitCompilerGeneratedFiles`), so the source is the Roslyn host, which already runs the generator over the XAML AdditionalDocuments. New protocol method
  `roslyn/generatedSources` (`IRoslynLanguageProtocol.RoslynGeneratedSourcesAsync`, dispatcher, `RemoteRoslynLanguageProtocol`, `InProcessRoslynLanguageProtocol`,
  `Roslyn.Host/Program.cs`, `CSharpVBLanguageService.GetGeneratedSourcesAsync`) returns the generated documents whose `#line` directives name a XAML file, from the compilation, so with
  unsaved text too. `GeneratedSourceService` (Base) wraps it; the designer's context menu has **View Generated Code** (`ViewGeneratedCode`), which writes the text read-only under the user's
  temp folder and opens it. `od.xsg.generated-sources` and `od.wpf-designer.view-generated-code` expose the two levels. Tests:
  `XsgHotReloadEndToEndTests.GeneratedSources_OfAXamlFile_AreReadOverTheProtocol` (this file's document only, per-TFM slice, nothing for a `.cs` file) and the assertions in
  `XsgProject_GlobalUsingType_LoadsInTheDesignerWithoutAnXmlns` (through the real IDE, including the command). The text editor's context menu carries the same item for `.xaml` files (`ActiveContentExtension` condition in `WpfDesign.addin`); only its registration is checked (`AddInManifestTests`), no journey opens that menu.
- Breakpoints in an expression: **verified.** `XsgHotReloadEndToEndTests.BreakpointOnAnExpressionLine_HitsInTheXamlFile` sets a breakpoint on the XAML line of
  `Text="{= 'Hot reload ready'}"` through `DapSession`, the application stops there and the top frame is `MainWindow.xaml` at that line (the generator's `#line` makes the XAML the
  document of the generated code). The refusal near `HotReloadDeltaProducer.cs:253` concerns only the Hot Reload active-frame line map, not breakpoints. A step over from that stop
  stops again with reason `step` in `MainWindow.xaml` (the same test), then up to five more steps over, each stopping with reason `step` (and on a XAML line while still inside the window's generated code). Breakpoints on an event lambda and on an interpolation do **not** hit (G14). Step into: `StepInto_FromAnExpressionBreakpoint_StaysInTheXamlFile` runs four step-intos from the breakpoint on line 8, each stopping with reason `step` in `MainWindow.xaml` inside `InitializeComponent` (why a step into does not go deeper was not measured: the calls on the way and whether the stepper skips non-user code were not inspected); the lines of those stops were 8, 9, 7, 8, 8 (not monotonic, the G14 numbering) and are not asserted. Not run: an edit while stopped inside an expression.

G5 now has a plan entry, **never run on a hosted runner**: `xsg-end-to-end` in `.github/ci/test-plan.json` (lane `unit`, batch 5, `observe`, **Linux x64 only**) runs six of the `XsgHotReloadEndToEndTests` cases (the
expression, event-handler and name-removal edits reaching the live window, the expression over the DataContext, and the generated-source read over the Roslyn host protocol) and builds `XsgLocalFeedFixture` as an additional project. Its
exact command line gave 6 passed, 0 skipped, 33 s on macOS arm64; `plan-matrix.ps1`, `.github/ci/tests/build-selection.ps1`, `verify-skip-platforms.ps1` and `verify-no-device-journeys.ps1` accept the plan, and `build-binaries.ps1 -List` lists
the fixture build for linux-x64 and not for macos-arm64 or windows-x64. Two facts shaped it (found in review): (1) `build-binaries.ps1` used to fail the whole platform build job when any additional project failed to build, so an
observe entry whose fixture does not build (a Linux runner with `net10.0-windows` and the lextudio feed is unproven) would have taken every lane and the release-grade evidence of that platform down with it; an additional project can
now say `"optional": true`, which turns its failed build into a warning (`.github/ci/tests/verify-optional-additional-project.ps1` builds one good and one broken project and checks optional, required and mixed; it is **not** wired into `ci.yml`,
because the Plan job has not been shown to have an SDK and a restore for it, so it is run by hand); (2) an additional project is built on every platform that names it, and on Windows and macOS that would make `XsgProject_CsExpressionEdit_AppliesAsACodeDelta`
run inside the required `wpf-hot-reload-journeys` lane, hence Linux only; building the fixture there also makes `base-tests` (observe on linux-x64) run its unselected `UnderSharpDbg`, breakpoint and step cases, which need the deployed
SharpDbg and may fail. A push is the run and the entry is promoted after two green runs.

Still open and deliberately not part of this stage: G5 (the entry above has to be pushed and seen to run), G6, G7 (project template blocked on a public feed), G8 (edit-while-stopped unchecked), G14 (breakpoints on lambda and interpolation expressions: fixed in `sharpdbg` locally, waits for a SharpDbg publish and the pin), G9, G10, G11, G12, G13. Nothing in them blocks authoring; they are guards, measurements and documentation.
See `xsg-maui-alignment-plan.md` for the verified/unverified list per stage. The text below is the original audit.

## XAML rewrite boundary (2026-12-02)

Treat an `LWXSG0008` as a request to extend LibreWPF only when the XAML construct has a
semantics-preserving representation in XSG's runtime backend; add a focused generator test and
then validate the consuming project. Do **not** add a generator-only workaround when the backend
cannot represent the WPF behavior. In particular, XSG templates use a
`FrameworkElementFactory` graph, which can register routed events but cannot subscribe to an
ordinary CLR event on a template node.

Rewrite such XAML around a normal control API instead: use a small control subclass, attached
property, or lifecycle callback; replace the template element; and remove the unsupported event
attribute. `ILSpy/Metadata/MetadataTableViews.xaml` is the reference: its two `DataGrid`
column-generation CLR events became `local:DetailsDataGrid` overrides that call the same helper
methods. Validate both XSG and BAML builds, and exercise the original behavior. Also prefer a
normal instance binding path when the source is already an instance: `ZoomScrollViewer.xaml`
replaced `(util:SettingsService.DisplaySettings).EnableSmoothScrolling` with
`DisplaySettings.EnableSmoothScrolling`. This avoids an unnecessary attached-property-style
path and is more AOT-friendly. See `native-aot-investigation.md` for the full decision record.

## Gaps

Ordered by user-visible impact. "Where" names the repository that has to change.

### G1. `{cs:}` has no editor semantics (confirmed)

The language server only stays out of the way (`CSharpExpressionValueTests`: no diagnostic, and a real error beside it
is still reported). It does not parse the expression. There is no completion, hover, go-to-definition, rename or
type check inside `{cs: ...}`, and `CompletionProvider` handles ordinary markup extensions only. A wrong expression
surfaces only at build time as a generator diagnostic. Where: winappvsce (`WinUiXaml.LanguageServer`), plus the
Roslyn host if the expression is bound to the x:Class code-behind symbols.

### G2. Generator diagnostics are not shown while typing

The generator reports `LWXSG0003` to `LWXSG0010` and `LWXSG5001` only through the build. The IDE host already runs the
generator (it keeps XAML as AdditionalDocuments), but nothing found publishes those diagnostics as editor squiggles,
and no test pins that they reach the Error List with the XAML file and line. `LWXSG0004` (`{cs:}` while the feature
is off) and `LWXSG0006` (compiled-binding path names a missing property) are the ones an author hits first. Where:
OpenDevelop language-service layer, winappvsce.

### G3. Compiled bindings are invisible to the editor

`x:DataType` and binding paths are checked by the generator (`LWXSG0005`/`0006`/`0007`). The LSP accepts the
directives but does not resolve the type or complete binding paths from it. Same shape as G1. Where: winappvsce.

### G4. Designer behaviour for `{cs:}` is unknown

No code or test in `src/AddIns/DisplayBindings/WpfDesign` or `externals/WpfDesigner` mentions `{cs:}`. The designer
reads XAML with `XamlDom`, which skips most namespace-qualified attributes, so a `{cs:}` value may render as a literal
string, be dropped, or fail. Needs an experiment on `tests/fixtures/XsgLocalFeedFixture` (open `MainWindow.xaml`, which
carries `{cs: "Hot reload ready"}`, and read what the design surface shows and whether saving round-trips the text
byte for byte). The round-trip baseline already records the fixture's XAML files. Where: WpfDesigner, then a journey.

Measured 2026-11-25 on the MAUI-syntax fixture (`Text="{= 'Hot reload ready'}"`): `XsgProject_OldAndNewStyleXaml_BothLoadInTheDesigner`,
`XsgProject_CompiledBindingDirectives_DoNotStopTheDesigner` and `XsgProject_WithSimplerXamlOff_...` pass, so the document loads
(`designerLoaded`) and loading leaves the file byte-identical. **Fixed 2026-11-25 (local, uncommitted).** Before: the designer's XamlDom parsed `{= 'x'}` as a markup extension, failed, and
dropped the property, so `Text` read as an empty string (measured with the read-only DevFlow action
`od.wpf-designer.properties-pad.get <property>`) and an edit in the Properties pad would have overwritten the expression. Now
`XamlExpressionSyntax.IsExpression` (WpfDesign.XamlDom, a third copy of the generator's rule) routes such a value to a
`XamlTextValue` that keeps the attribute text and is not applied to the design instance (`XamlProperty.UpdateValueOnInstance`);
the host reports the property as `Kind = Reference`, read-only, with the authored text, so the pad shows `{= 'Hot reload ready'}`
and cannot replace it. The design surface itself still shows the property's default (an empty label): nothing evaluates the
expression. `XsgProject_CsExpressionValue_IsShownReadOnlyInTheDesigner` pins it (with a literal as the control); the three XSG
designer journeys and `LibreWpf_PropertiesPadEditAndSave_ChangesOnlyTheEditedAttribute` still pass. Remaining: an expression
on a non-string property (`Width="{Size * 2}"`) and an event lambda are covered by the same path but not tested.

### G5. XSG tests do not run in CI

`XsgLocalFeedFixture` is not built in CI, so every XSG test skips there (`xsg-hot-reload.md`, "Route D end to end").
The reason is real: adding it to a plan entry's `additionalProjects` ships it in every lane's archive and starts
`XsgProject_CsExpressionEdit_AppliesAsACodeDelta` (a `required` lane on Windows x64 and macOS ARM64) plus SharpDbg
variants that `Assert.True` on the debugger add-in. Needed: a separate observed entry, journey held back, promoted
after two green runs (the rule in `AGENTS.md`). Without it nothing guards Hot Reload, the designer or the LSP for XSG.
Where: `.github/ci/test-plan.json`.

### G6. Evidence is macOS arm64 only

Every XSG run recorded is on macOS arm64. Windows (x64/ARM64) and Linux are untested for Route D, SharpDbg `ApplyChanges`
under the XSG fixture, and the Simpler XAML designer path. Follows from G5.

### G7. No discoverability: template, switch or status

No project template or wizard sets `UseLibreWpfXamlSourceGenerator` (searched `data/templates` and the `.xpt`/`.xft`
files). The only IDE-side reader is `XsgProjectFeatures` (Simpler XAML) and `HotReloadWorkflow`. There is no project
property page entry, no status-bar or Output indication that a project is on XSG, and no action reporting it, which
makes support questions ("is this project BAML or XSG?") answerable only from the csproj. Where: OpenDevelop
templates and project options; a read-only `od.*` DevFlow status action would also help tests.

### G8. Generated-code navigation and `#line`

The generator emits `#line`, so build errors should point at the XAML line. Not found: a test that a generator error
reaches the Error List on the XAML file, nor a test that stepping or a breakpoint in a `{cs:}` expression lands on the
XAML. SharpDbg deliberately refuses the active-frame remap for `#line` code (`HotReloadDeltaProducer.cs`, comment near
line 253), so an edit while stopped inside XSG-generated code finishes the old code. There is also no "view generated
`.g.cs`" action. Where: OpenDevelop, SharpDbg.

### G9. Stepping state during a delta

Open since E3b: a step in progress when a delta lands. Tracked in `sharpdbg-enc.md`; it is the one open item of
question 1 in `xsg-hot-reload.md`.

### G10. IDE cost of whole-compilation regeneration

Upstream notes that generation is not incremental across the compilation, so any C# edit regenerates all XAML, "costly
for the IDE with many XAML files". The host runs the generator lazily when a compilation is first needed, and the
solution-open measurement in `xsg-hot-reload.md` covers loading, not generation. No measurement of typing latency or
Hot Reload delta time in a project with many XAML files was found. Where: measure first (OpenDevelop), then LibreWPF.

### G11. Generator limitations that surface in the IDE

From the LibreWPF usage document, still open as of this audit:

- `x:Uid` localization is unsupported.
- Partial support for merged dictionaries, template inner graphs and complex markup extensions; unsupported constructs
  are warned (`LWXSG0008`) and left out, which means the running app can differ from the designer's picture.
- NativeAOT: `PublishAot` makes `LWXSG0007`/`0008` errors; framework assemblies are not yet AOT-tested.
- Mixed XSG and BAML assemblies are supported but `HotReloadWorkflow` decides per project; a solution with both has no
  test.

### G12. Other designers and runtimes

Only the WPF designer was audited. The MAUI and WinUI designers and the Microsoft WPF runtime have their own XAML
language-server keys; how they treat a `cs:` prefix is not established. `ImplicitNamespacePolicy` is a WPF-profile
concern; nothing says it is rejected cleanly elsewhere.

### G13. Stale upstream documentation

`XamlSourceGeneratorUsage.md` still says Hot Reload is "not yet supported on the source-gen path", that the designer
"expects BAML", and that `#line` is "planned". All three are out of date against this repository. Where: openavalon
(`LibreWPF/Documentation`), through its own publish workflow.

### G14. Breakpoints on lambda and interpolation expressions did not hit in the attempts made (found 2026-11-25; fixed in sharpdbg, local commit, not yet in the pinned package)

The generator writes one `#line N "file.xaml"` per element and per generated method, and the C# compiler numbers every following generated line N+1, N+2, ...
until the next directive. Only the first statement of a block therefore sits on its XAML line; the rest report lines further down, past the end of the file
for the last elements (a step in `MainWindow.xaml`'s `{Age + 1}` block stopped on "line 20" of a 19-line file). Measured with `BreakpointOnAnExpressionLine_HitsInTheXamlFile`:
a breakpoint on a constant expression and on `{Age + 1}` hits on its line (the committed test covers only those). The same test extended locally to an event lambda
(`Loaded="{(s, e) => ...}"`) and to an interpolation (`{$'{Label}: {Age}'}`) saw no stop within 90 s; those two cases are deliberately not committed because they fail. A likely
contributor is the numbering above: the lambda body is the fourth statement after `#line 14`, and the evaluation method's `return` is the fifth line after the signature, so neither sits
on the XAML line. That is a hypothesis, and the next paragraph tests it.

Tried the same day, not committed (the patch is `tmp/xsg-g14-generator.patch`, 119 lines, generator and its unit tests; reverted from both working trees): `#line hidden` for the expression method's
scaffolding, a `#line` right before its `return`, and a `#line` for the attribute right before an event lambda's statement. The generated text came out as intended (the generator's 213
unit tests pass, including two new ones on the placement). Built into the fixture through a locally packed generator, the journey showed: breakpoints on the lambda and the interpolation
did not hit (the debugger had reported them "not processed" at set time, as it does for the lines that do hit, so the reason is not known), and the first step over `{Age + 1}` now stopped in
generated code (`..._MainWindow.g.cs`, a virtual path) instead of a XAML line; why was not measured (stepping out of the last mapped statement into unmapped converter code is one possibility).

Sequence points of the built fixture (the pinned, unpatched generator), read from its portable PDB with a throw-away test (not committed): the document `MainWindow.xaml` carries 59 hidden points
and non-hidden points on lines 1 to 32 of a 19-line file (79 of them past line 19), so the drift is real in the PDB, not only in the generated text. Per XAML line, the methods that have a point
there are: line 8 and line 15, `InitializeComponent` only; line 14, `InitializeComponent` and two compiled-binding closures (`<InitializeComponent>b__13_5`, `b__13_6`); line 16, `InitializeComponent`, two
closures (`b__13_7`, `b__13_8`) and `__XsgExpression_0` (the method of the `{Age + 1}` expression, whose own element is line 15). The lines that hit (8, 15) are the ones with a single candidate method; the lines
that did not (14, 16) have several. That correlation now has an explanation from SharpDbg's source (read, not run under a tracer): `ModuleMetadataReader.ResolveBreakpoint`
(`sharpdbg/src/SharpDbg.Infrastructure/Debugger/ModuleMetadataReader_ResolveBreakpoint.cs`) collects every method with a sequence point on the requested line of the document and then
returns **one** of them: with several covering methods it keeps those whose covering point starts latest and applies a netcoredbg containment rule meant for a lambda on the same line as
its enclosing call (prefer the inner lambda), and `TryBindBreakpoint` creates a single runtime breakpoint for it. For XSG that is the wrong one whenever a XAML line is mapped in more than one
method (the compiled-binding closures, `__XsgExpression_N`), and the breakpoint is then bound ("verified: true", checked with the module already loaded: lines 8 and 15 hit, 14 and 16 are verified
yet never hit) on a method that, as far as the journey shows, does not run when the author expects (which method was chosen was not logged: the choice is inferred from the source and the pattern of hits). The journey also showed that setting the breakpoint after the module has loaded changes nothing, so load order is not the cause.

So the generator change is **necessary at best, not sufficient**, and the line-drift hypothesis above does not by itself explain which lines hit. What would move this: SharpDbg binding a source breakpoint to **every** method that has a point on the line (as Visual Studio does for a line that several compiled bodies share), which is a change in
`ManagedDebugger.TryBindBreakpoint` and `BreakpointBinding.SourceBound` (one `CorBreakpoint` today) in the sibling `sharpdbg` repository and a package publish; for stepping, whether
`DebuggerNonUserCode`/`DebuggerHidden` on the converter and scaffolding is honoured. The generator patch is a separate, smaller improvement (the lines would at least sit on their XAML line) and is
not worth a LibreWPF publish (1.5 h, then the pins move) before the debugger side is settled.

**Fixed in sharpdbg (commit `5404477` in the sibling repository, local, not pushed or published).** For a document that is not a compiled-language source (`.cs .vb .fs .fsi .fsx` are
excluded, so the same-line-lambda rule is unchanged for them), `ModuleMetadataReader.ResolveAdditionalBreakpoints` returns every other method with a covering point, `ManagedDebugger.TryBindBreakpoint` binds
a runtime breakpoint for each (`BreakpointBinding.SourceBound.AlsoBound`), and Hot Reload rebinding and runtime-breakpoint sharing handle the extra locations. Verified: with the reflection probe on the fixture's PDB (line 14 resolves to
`b__13_6` plus `InitializeComponent` and `b__13_5`, line 16 to `b__13_8` plus `InitializeComponent`, `__XsgExpression_0` and `b__13_7`; lines 8 and 15 unchanged), and with
`BreakpointOnAnExpressionLine_HitsInTheXamlFile` run against a SharpDbg overlaid with the new build and the two extra cases (the event lambda and the interpolation): **4/4 hit in `MainWindow.xaml` on their line**, where
before the change those two timed out. `SharpDbg.Cli.Tests` `BreakpointResolveTests`, `LambdaStepTests` and `EditAndContinueTests` still pass (6/6). Not yet in OpenDevelop: the two extra cases are not committed to the test
(they fail against the pinned SharpDbg package) and the stepping stop in generated converter code is unchanged. To finish: publish SharpDbg (`publish-opendevelop-packages.yml`), move `SharpDbgCliVersion` and
`SharpDbgAndroidAgentVersion` together, run the feed sync, then add the two cases to the test.

## Alignment with .NET MAUI (web check, 2026-11-25)

Authoritative source: the dotnet/maui repository itself (`main`), read via the GitHub API:
`docs/specs/XamlCSharpExpressions.md` (the spec), `src/Controls/src/SourceGen/CSharpExpressionHelpers.cs` and
`ExpressionAnalyzer.cs`, `src/Controls/src/Xaml/MarkupExpressionParser.cs`, and
`src/Controls/src/Core/AllowImplicitXmlnsDeclarationAttribute.cs`. An earlier pass over blog posts is superseded.

**C# expressions.** MAUI's form is a bare brace value with no prefix: `{Items.Count}`, `{$'{First} {Last}'}`,
`{Price * GetTaxRate()}`, event lambda `{(s, e) => Count++}`. Rules from the spec:

- Resolution order for a simple `{Foo}`: markup extension, then a `Binding` against `x:DataType`, then a member of the
  page, then a static member (global usings respected).
- Disambiguation: `{= Foo}` forces an expression, `{this.Foo}` is the page, `{.Foo}` is the BindingContext,
  `{prefix:Name}` is always a markup extension.
- Strings use single quotes (`'it\'s'`); word operators `AND OR LT GT LTE GTE` avoid XML escaping; CDATA in element
  syntax is the alternative; `prefix:Type.Member` expands an xmlns prefix inside an expression.
- Diagnostics: `MAUIX2007` (identifier matches both a markup extension and a property, extension wins), `MAUIX2008`
  (member on both page and BindingContext), `MAUIX2009` (not found), `MAUIX2010` (two-way becomes one-way),
  `MAUIX2013` (async lambda).
- A simple path (`{Name}`, `{User.Name}`) is a two-way binding; compound expressions are one-way.

So `{cs:}` is **not** MAUI syntax, and the semantics differ: MAUI expressions are mostly bindings with compile-time
checking, while LibreWPF embeds `{cs: expr}` verbatim as C# evaluated once (`xsg-hot-reload.md`, `{cs:}` edits are code
deltas). A MAUI `{Name}` has no `cs:` equivalent, and `{cs: ...}` would be read by MAUI's parser as a markup extension
named `cs:`.

**Implicit namespaces.** The same idea, with one MAUI addition. In MAUI an omitted `xmlns` means the global
namespace `http://schemas.microsoft.com/dotnet/maui/global`, which also exposes types of the current assembly named by
`global using` directives (MSBuild- and SDK-generated ones included; aliases, `global using static` and referenced
assemblies excluded). Implicit xmlns declarations are always enabled; the `AllowImplicitXmlnsDeclaration` attribute is
`[Obsolete]`, its `allow: false` opt-out "is no longer honored", and it goes in .NET 12.

| | MAUI (source) | LibreWPF XSG | Aligned |
|---|---|---|---|
| Omitted `xmlns` | default maui namespace and `x` | presentation and `x` | yes |
| Global usings expose types | yes, via the `.../maui/global` namespace | not checked in the generator or LSP | **unknown, likely gap** |
| Default | always on | opt-in, `LibreWpfSimplerXaml` follows `UseLibreWpfXamlSourceGenerator` | no |
| C# expression syntax | bare `{expr}`, `{= expr}`, `{this.x}`, `{.x}`, lambdas | `{cs: expr}` | **no** |
| Diagnostics | `MAUIX2007`..`2013` | `LWXSG0003`..`0010`, `5001` | n/a |

Decision for LibreWPF, which is the owner's call: keep `cs:` (explicit, no collision with markup extensions, and its
meaning is plain C#), or adopt MAUI's binding-first form. If MAUI's form is adopted, the winappvsce validator and a
shared MAUI/WPF language service must apply MAUI's resolution order, which needs the `x:DataType` type and the page
type; today the validator only tolerates `{cs:}` (G1, G3). Follow-up: the global-using exposure is worth checking
against the generator, since it decides whether Simpler XAML can name project controls without an `xmlns:`.

## Suggested order

1. G5 (CI entry), because G6 and any later fix are unguarded without it.
2. G4 (one experiment), it decides whether the designer needs work or only a test.
3. G2 and G8 together: surface generator diagnostics with correct XAML positions, then pin it with one journey.
4. G1 and G3: the larger language-server feature, using the compilation the host already owns.
5. G7 and G13: small, and they make the rest findable.
6. G10 and G12: measure before committing to work.
