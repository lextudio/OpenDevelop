# OpenDevelop Native AOT investigation

## Baseline: 2026-12-02

This is an exploratory macOS arm64 build, not a supported publishing configuration. It uses
the repository's .NET 11 SDK and LibreWPF.Sdk `0.1.0-preview.69.73.1`. The build stops before
the Native AOT compiler, so neither a runnable IDE nor a complete warning inventory exists yet.
Outputs and logs were kept outside the checkout.

```sh
env -u DOTNET_ROOT -u DOTNET_HOST_PATH -u MSBuildSDKsPath \
  /usr/local/share/dotnet/dotnet publish src/Main/SharpDevelop/SharpDevelop.csproj \
  -c Release -r osx-arm64 --artifacts-path /tmp/opendevelop-aot-probe \
  -p:PublishAot=true -p:UseLibreWpfXamlSourceGenerator=true -p:UseAppHost=true
```

Result: `NETSDK1175`, because `UseWindowsForms` and trimming are enabled. The SDK guard
does not prove that LibreWinForms is incompatible, but disabling it does not prove support.
The diagnostic-only repeat added `-p:_SuppressWinFormsTrimError=true` and failed in C# source
generation, before reaching ILC. Do not ship that suppression as a compatibility fix.

The second build reported 22 distinct generator errors in the projects reached:

* 19 `LWXSG0008` diagnostics for positional `ComponentResourceKey` markup in
  `ICSharpCode.Core.Presentation` themes. These include both definitions and nested
  `DynamicResource` references; the generated keys must preserve type and resource ID equality.
* One `LWXSG0008` for the custom `toms:BooleanToVisibilityConverter` markup extension in
  `SharpTreeView.xaml`.
* Two `LWXSG0007` diagnostics for `GridViewColumnHeader.Column.SortDirection` bindings:
  `SortDirection` belongs to the runtime column subtype, not the declared `GridViewColumn` type.

These counts are a lower bound: failing referenced projects prevent later projects from being
compiled. Compiler diagnostics also included trim/AOT warnings for designer RPC reflection and
serialization, dynamic type discovery, project-system composition, and `Assembly.Location`.
Warnings identify risks, not proven runtime failures; ILC and the application have not run.
Full diagnostic output from this run is `/tmp/opendevelop-aot-probe-suppressed.log`.

## Architectural boundary

The add-in tree reads descriptors and resolves types and runtime assemblies dynamically:
`ICSharpCode.Core`'s `AddIn.FindType`/`CreateObject` and `Runtime.LoadAssemblyFrom` are central
examples. Native AOT cannot load arbitrary managed IL plugins into its process. Static generation
and rooting can cover a closed set of bundled extensions, but cannot retain the current arbitrary
in-process plugin contract. A compatible design needs either an explicit reduced AOT profile or
a managed out-of-process host with a defined protocol for extensions. Similar scrutiny applies
to dynamic scripts, in-process MSBuild/project services, and designer assembly loading. Moving
one service out of process does not automatically make arbitrary UI-contributing add-ins remote.

## Suggested next experiments

1. Add focused generator tests for positional resource keys, including nested dynamic-resource
   references, and the custom converter markup extension. Fix the generator in OpenAvalon, then
   test the actual OpenDevelop projects with a published, pinned closure; preserve BAML behavior.
2. Determine a semantics-preserving typed accessor or other trim-safe treatment for the two
   polymorphic column bindings. Exercise the sorted-column header in both JIT and AOT; suppressing
   `LWXSG0007` leaves a reflection path and is not evidence of correctness.
3. Re-run the strict publish after each layer and classify newly exposed diagnostics. Audit
   LibreWinForms separately before changing the SDK's WinForms guard. Reach ILC, address its
   warnings, then launch a small IDE shell and verify real UI journeys and resources.
4. Inventory bundled and external add-ins, scripts, project services and designer hosts; define
   a testable extension boundary before choosing a closed-world registry or a process protocol.
   Keep the managed distribution until its supported capabilities have equivalent coverage.

The sibling OpenAvalon `LibreWPF/Documentation/NativeAotPlan.md` and `samples/XsgNativeAot`
describe the framework work and prototype; their sample results do not qualify this IDE.

## JIT XSG baseline: 2026-12-02

With `UseLibreWpfXamlSourceGenerator=true`, the `SharpDevelop.csproj` Debug build succeeded,
but generated 22 distinct `LWXSG0008` diagnostics and four `LWXSG0007` diagnostics. A
temporary-output shell launch, supplied the checkout's data and existing AddIns directories,
reached `startup/main-window-rendered`; DevFlow saw the workbench and menus. This mixed build
did not rebuild all runtime-discovered add-ins, and is not evidence of functional equivalence.

The same property on `OpenDevelop.Mvp.slnx` produced seven errors: two data add-in `Content`
name conflicts and five test-fixture errors (three missing entry points and two missing Uno
generated members). Globally passing this WPF-specific property also affects non-WPF fixture
projects, so their errors must be investigated with project-specific settings. The build emitted
39 distinct `LWXSG0008` and 29 `LWXSG0007` diagnostics, plus other compiler warnings; some
projects stopped early. `LWXSG0008` reports constructs omitted from generated output and must
not be treated as harmless. Examples include `x:Static` dictionary entries, event setters, custom
markup extensions and non-routed events inside templates. The complete baseline is
`/tmp/opendevelop-xsg-solution.log`.

The data add-in's read-only `Content` members have since been renamed `RootPanel`, avoiding
the collision with the inherited settable WPF property. Its project builds in both modes, but
its XSG dependencies still report omitted resource entries and need runtime verification.
The presentation themes now use named `ComponentResourceKey` arguments; a regenerated XSG
build emitted matching typed keys in both dictionary entries and dynamic references, and the
project also builds with BAML. Actual theme lookup and interaction remain to be tested.

The solution build deploys some add-in outputs into the checkout's ignored `AddIns` folders
even when `--artifacts-path` is specified. A normal distribution rebuild is needed before
assuming those locally deployed binaries form a consistent managed build.

## Generator fixes tried locally: 2026-12-02

The XSG gaps that are language features rather than OpenDevelop-specific work belong in
LibreWPF. Three such changes were made in the sibling checkout and patched only into the pinned
local feed for this investigation:

* Positional `{ComponentResourceKey {x:Type T}, key}` arguments now preserve both the type and
  key. OpenDevelop's unmodified themes compile with no resource-key omission diagnostics.
* Routed `EventSetter` entries in a style now produce an `EventSetter` with the code-behind
  delegate. The Start Page's two context-menu handlers compile without omission diagnostics.
* A binding's `ConverterCulture={x:Static ...}` now emits the static culture object. The
  WpfDesigner `NumberEditor.xaml` project builds with no XSG diagnostics.
* A resource dictionary's `<x:Static x:Key="..." Member="..." />` now yields the static
  member through the generator's lazy resource entry. Data UI's `ImageDictionary.xaml` no
  longer emits its ten omitted-entry diagnostics.
* A binding property can now consume a custom `MarkupExtension` by using its
  `ProvideValue` result. SharpTreeView's third-party `toms:BooleanToVisibilityConverter`
  no longer gets omitted from the generated binding.

The two `DataGrid` CLR events in ILSpy's metadata data template could not be made a
general XSG feature because its template backend, like `FrameworkElementFactory`, only
accepts routed events. The template now uses a small `DetailsDataGrid` subclass that
overrides the two virtual column-generation callbacks; this preserves the BAML behavior
and also generates on the XSG path.

The final product `LWXSG0008` was an ILSpy binding whose source is already an imported
`SettingsService` instance. Its path now uses the equivalent instance form
`DisplaySettings.EnableSmoothScrolling`, avoiding a redundant attached-property-like
path that XSG cannot resolve. The focused ILSpyAddIn XSG build then emitted no
`LWXSG0008`; the remaining generator diagnostics are `LWXSG0007` reflection bindings,
which run under JIT XSG but are not NativeAOT-safe.

## When XAML must be rewritten instead of extending XSG

`LWXSG0008` is not automatically a request for another generator feature. First identify
whether the missing construct has an equivalent in the generator's runtime model. A language
feature with a well-defined generated representation belongs in LibreWPF and needs a focused
source-generator test. Examples from this investigation are positional
`ComponentResourceKey`, `EventSetter`, `x:Static` resources, and a markup extension used as a
binding converter.

Do not extend XSG when the requested behavior cannot be represented by the underlying XSG
backend without changing its semantics. The current template backend constructs a
`FrameworkElementFactory` graph. It can register routed events, but it cannot attach an
ordinary CLR event to a node inside a `DataTemplate` or `ControlTemplate`. This is also a WPF
factory limitation, not merely an unimplemented emitter branch; generating an assignment or
silently dropping the event would be incorrect.

For that category, rewrite the XAML around an ordinary control API rather than adding a
generator-specific escape hatch:

1. Move the behavior to a small control subclass, attached property, or another lifecycle API
   that the generated tree can set normally.
2. Prefer an overridable control callback where one exists; keep the behavioral code in the
   ordinary C# type, not in generated code.
3. Replace the template element with the subclass and remove the unsupported CLR-event
   attributes.
4. Build the owning project both with XSG and with BAML, then exercise the behavior that the
   original event handled.

`MetadataTableViews.xaml` is the reference pattern. Its template had
`DataGrid.AutoGeneratedColumns` and `DataGrid.AutoGeneratingColumn` handlers. The replacement
is `local:DetailsDataGrid`, whose overrides call the same `Helpers.View_AutoGeneratedColumns`
and `Helpers.View_AutoGeneratingColumn` methods. The BAML and XSG builds therefore execute the
same column-generation policy without asking the template factory to subscribe to CLR events.

Also simplify a binding when its XAML syntax describes more machinery than its actual source
needs. `ZoomScrollViewer.xaml` imported a `SettingsService` instance and then used the
attached-property-like path `(util:SettingsService.DisplaySettings).EnableSmoothScrolling`.
The equivalent `DisplaySettings.EnableSmoothScrolling` is a normal instance path: it is clearer,
remains compatible with BAML, and avoids reflection/name-resolution fallback in generated code.

These rewrites are product changes and must be reviewed as behavior-preserving changes. They do
not turn an `LWXSG0007` reflection binding into AOT-safe code; those paths still require typed
binding support, a type-model redesign, or an explicit AOT exclusion.

Each generator feature has a focused LibreWPF source-generator test. The local feed patch is
reversible from the LibreWPF checkout with
`../dev-patch-feed.sh --feed /Users/lextm/wpf-tools/OpenDevelop/artifacts/openavalon-feed --restore`.
`dev-patch-feed.sh` was also extended to replace Roslyn analyzer assets
(not just `lib/net10.0` runtime assemblies) and accept `--version`, so this local validation
targets the same generator package version selected by OpenDevelop.

## XSG deployed-host proof: 2026-12-02

The remaining obstacle to a meaningful host run was deployment, rather than an XSG diagnostic.
The legacy add-in manifest target copied a descriptor to the TFM output directory but retained a
copy at the add-in's parent directory. Because `AddInTree` scans recursively, it discovered both
`AddIns/Misc/RegExpTk/RegExpTk.addin` and
`AddIns/Misc/RegExpTk/net11.0-windows/RegExpTk.addin`, rejected the duplicate identity, and stopped
while loading the add-in tree. The target now deletes **only the same named descriptor** from that
immediate legacy parent before copying it to the current TFM output. It deliberately does not use a
wildcard, so a neighbouring add-in descriptor cannot be removed.

Verification used the actual source deployment, not a unit-level substitute:

1. A serial `OpenDevelop.Mvp.slnx` XSG build deployed the product add-ins. Its only errors were the
   five known non-product fixture/host projects that cannot be treated as WPF executables; product
   deployment completed and emitted no `LWXSG0008`.
2. The manifest target was invoked for both `RegExpTk` and `TextTemplating`; each add-in now has one
   descriptor, under `net11.0-windows/`, and no legacy-parent duplicate.
3. The XSG-built `OpenDevelop` host was launched from
   `src/Main/SharpDevelop/bin/Debug/net11.0-windows`. DevFlow reported a visible `WpfWorkbench`, so
   startup passed the splash/add-in-tree stage.
4. The running host loaded its own `OpenDevelop.dll` through the deployed ILSpy add-in. ILSpy reported
   `OpenDevelop` selected, its Assemblies/Search/Analyze panes visible, and a 1,881,179-character
   decompilation result.

This proves the XSG host can start and execute an independently deployed add-in after the current
generator changes. It is not a Native AOT proof: the remaining `LWXSG0007` reflection bindings and
other runtime reflection/dynamic-loading paths still require separate AOT work.
