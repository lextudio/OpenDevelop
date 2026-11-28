# VS Editor API gap: how it is measured, and where it stands

**Status:** the gap against 17.14 is closed except one class, `MinimumErrorSeverity`, whose default no public source states
**Target:** `Microsoft.VisualStudio.Text.*` 17.14.249 (the contract) against the MIT-licensed rebuild
17.3.198.3 that OpenDevelop ships
**Related:** `vs-editor-api.md` (the compatibility layer this bounds; its Appendix F is the prose version of
"what is left"), `licensing-audit.md`, the fork's `lextudio/README.md`.

---

## 1. Why a tool instead of a checklist

Appendix F of `vs-editor-api.md` is accurate but hand-maintained: it records what was decided next, not what the
contract we claim to support requires. The two drift apart, and the MIT source snapshot is a **subset** of what
Microsoft ships, so some missing APIs were never published as source at all.

## 2. The tool

`vseditor-apigap` lives in its own repository (sibling checkout `../vseditor-apigap`), because the question is not
specific to this IDE. It reads **metadata only** (`System.Reflection.Metadata`): no assembly is loaded, executed or
decompiled, and it has no mode that emits code.

```bash
dotnet /path/to/vseditor-apigap/bin/Release/net11.0/vseditor-apigap.dll \
  --config build/apigap/opendevelop-vseditor.json --out ../vseditor-apigap/out
# the contract's own surface for a type, to write a declaration once and correctly:
dotnet .../vseditor-apigap.dll --config build/apigap/opendevelop-vseditor.json --dump-type IFinder
```

`build/apigap/opendevelop-vseditor.json` names the four packages, both versions and the framework per side, and the
MIT source tree used to label a missing type as a port or as written from the contract.
`build/apigap/suppressions.json` is the explicit "we are not doing this" list, each entry with a reason. Both sides
resolve from `artifacts/nuget-packages`; no project references a Microsoft package, they are analysis input only.

## 3. Result

| | Before | After |
|---|---|---|
| Findings (17.14.249 against our package) | 282 | **1** |
| Suppressed, with a reason | 0 | 18 |
| `Text.UI` / `Text.Logic` / `CoreUtility` / `Text.Data` | 182 / 62 / 27 / 11 | 1 / 0 / 0 / 0 |
| Assembly version (ours / contract) | 16.0.0.0 / 17.0.0.0 | 17.0.0.0 / 17.0.0.0 |

"Before" is the 17.3.198.1 package measured with the corrected tool. An earlier run of this note said 296: that number
contained 13 nested types that a consumer cannot reach and one false accessor difference, both tool errors (section 6).

The work, in the fork `lextudio/vs-editor-api`, released as the tags `v17.3.198.2` and `v17.3.198.3`:

- 96 option names, option keys, `const` values and enum members (values read from the contract's `Constant` table, and
  verified by the tool, which compares `const` values too).
- 40 command argument types, 16 attribute, tag and event types, and ~30 interfaces, enums and small types.
- 17 option definition classes, with the name, base class and default value the public API documentation states.
- Behaviour taken from the public documentation: `PropertyCollection.Exchange` and `CompareExchange`, the struct enumerator of
  `NormalizedSpanCollection`, `TextViewExtensions.IsReadOnlyTextView`.
- Corrections to existing declarations: `ReplacesAttribute` moved to `Text.Logic` with a type forward; `IncludeWhitespaces`
  replaced by `WhitespaceType` (identical values); the vertical rulers key is `IReadOnlyList<int>`; the wrong `out` type of
  `TryGetTextViewLineContainingBufferPosition`; setters, constructors and properties the contract has.
- Six members that 17.14 no longer has were **removed** from `ITextView` and `ITextViewLine`.
- Assembly version 17.0.0.0, package 17.3.198.3.

Verified: the tool against the published package (282 to 1, 0 new findings at every step), the 209 `VSEditorCompat` tests
against the package CI published, the fork's `validate` job on Windows and macOS, and the `.3` publication itself.

### Inferred values, for a reviewer to challenge

A declaration states a shape; a few values the metadata and the documentation do not state had to be chosen. They are listed
in the commit messages of the fork (`6804238`, `99f0e5e`): `BracePairAttribute.SupportsAutoSurround/SupportsBraceCompletion`
default to `false`; `INameAndReplacesMetadata.ReplacesOnlyIfCreated` carries `[DefaultValue(null)]` like `Replaces` (the tool does
not see attributes); `ImageElement.Empty` wraps a default `ImageId`; `ClassifiedTextElement.CreatePlainText` wraps the `"text"`
classification; the new `SpaceNegotiatingAdornmentTag` ranking defaults to 0;
`TextViewLayoutChangedEventArgs.AnyEditBufferChanges/AnyVisualBufferChanges` compare the old and new view states;
`SearchFileOptions.Filters` falls back to an empty array; and the defaults of three options whose documentation says nothing:
`EditingStateMarginEnabledOption` true (the five margins it governs are true), `EnableVerticalScrollingOption` true,
`IsInHighContrastThemeOption` false. Each is the obvious reading, none is verified.

## 4. What is left (1)

`MinimumErrorSeverity`: an option for the severity used for error squiggles, a `string` whose default no public source states.
The names of the severities are in `PredefinedErrorTypeNames`, but which one is the default is not. Adding the class with a
guessed default would change a visible setting silently, so it is not added. It is the only finding.

Suppressed on purpose (18): Visual Studio's internal object pooling and leak diagnostics (`ArrayBuilder`, the `Pooled*` types,
`LivingObjectRecord`, `IMemoryLeakTrackerService`). They are public in the contract but no editor extension binds to them
through it; revisit for a named consumer.

Not on this list because the contract does not have them either: `Text.UI.Wpf`, the VS Shell and COM editor APIs are out of
scope by design (`vs-editor-api.md` section 36).

## 4a. Which Microsoft version do we claim?

The package version is a claim to NuGet, nothing more: it decides whether a dependency range declared by someone
else's package (`>= 17.8`) can be satisfied by our feed. The assembly version is separate and already equals
Microsoft's (`17.0.0.0` on every 17.x release), so it never needs to move. To see what the claim could honestly be,
the published 17.3.198.2 was measured against each Microsoft minor release (same candidate, same suppressions):

| Contract | 17.0 | 17.3 to 17.7 | 17.8 to 17.14 |
|---|---|---|---|
| Findings | 3 | 2 | 1 |

The one finding at every release is `MinimumErrorSeverity`. Up to 17.7 there is also `FindOptions.DoNotUpdateUI`, whose value
Microsoft changed in 17.8 (below), and for 17.0 an interface member (`INameAndReplacesMetadata.ReplacesOnlyIfCreated`) that
a later release added. So the package is one class away from being clean against 17.8 to 17.14; the earlier measurement of
17.3.198.2, with 16 to 25 findings per release, is superseded by the behaviour work.

Two things that make the number matter beyond the label:

- Microsoft changed a `const` between releases: `FindOptions.DoNotUpdateUI` is `352` up to 17.6 and `256` from 17.8,
  and `PreserveCase = 512` appears. A `const` is compiled into its consumers, so an extension built against 17.6 passes
  352 whatever our enum says. We carry the 17.14 values, which is coherent only if the claim is 17.8 or later.
- A claim that is too high turns a restore-time failure (loud, early) into a runtime `MissingMethodException` (late,
  specific) for an extension that uses a member the package lacks.

A rule that needs no judgment: **the version line is the highest Microsoft release the tool reports clean against**.
No release qualifies yet (`MinimumErrorSeverity`), so the line stays 17.3.x and only the last component moves per publish.
Resolving that one class, or suppressing it with a reason, would let the line move to 17.14.x in one reviewed step.

The precise question is per consumer, not per version: "does our package provide every member this extension assembly
references?". `vseditor-apigap --check-consumer <assembly or directory>` answers it, from the consumer's `TypeRef` and
`MemberRef` tables, matching name, generic arity, parameters and return type, and the assembly version the consumer was
built against. Measured against 17.3.198.2:

| Consumer | Result |
|---|---|
| Everything OpenDevelop deploys that references the packages (18 assemblies: `VSEditorCompat`, `AvalonEdit.AddIn`, the shell) | all satisfied |
| Roslyn `Microsoft.CodeAnalysis.EditorFeatures.Text` 4.14.0 (30 types, 67 members) | satisfied |
| `VSEditorCompat` against the previous 17.3.198.1 | not bindable: it was built against `17.0.0.0`, that package is `16.0.0.0` |
| Microsoft's own `Text.UI` / `Text.Logic` 17.14 as consumers | only `internal` types they reach through `InternalsVisibleTo` (`NewlineState`, `LeadingWhitespaceState`, ...) and compiler polyfills (`IsExternalInit`, `NotNullWhenAttribute`), which no third party can use. Against 17.3.198.2 the real gap, `PropertyCollection.Exchange/CompareExchange`, was reported too; 17.3.198.3 implements it |

So the version number matters far less than the list of members a consumer touches: a consumer that avoids the one
missing class runs on this package whatever Microsoft release it was built for, and one that touches it fails with a
specific name. Run the check on an extension before shipping it with OpenDevelop, instead of reasoning from versions.

## 5. Rules for using the report

- **A signature is not a specification.** The report says a member exists; it never says what it does. Every semantic
  item needs a contract test before it counts as done.
- **Do not generate implementations from the contract.** The tool prints declarations (`--dump-type`) and emits no
  code. A decompiled body is copied expression, not an interface.
- **Do not chase zero.** Suppress what is permanently out of scope, with a reason, so the number stays meaningful. The
  18 above are the example; `MinimumErrorSeverity` is not suppressed because it is work waiting for information, not a decision.
- **Move the baseline deliberately.** Bump the contract version in the configuration as a reviewed change, look at what
  it adds, and keep the package pin moving separately. The report is comparable across runs only when both sides are named.

## 6. What went wrong on the way, and what it changed

Recorded because each was a wrong statement that looked plausible.

1. **The assembly version is a load-time problem.** An earlier version of this note said a `16.0.0.0` assembly would not
   fail to load. It does: a consumer built against `17.0.0.0` gets `FileNotFoundException` when only `16.0.0.0` is present,
   even for an unsigned assembly. The reverse direction is safe (a consumer built against `16.0.0.0` binds to `17.0.0.0`),
   which is why raising the version cannot break the packages already built against the old one. Both directions were
   checked with a two-assembly experiment, not assumed.
2. **The tool reported nested types of internal types** (`LeadingWhitespaceState.State`, enumerator structs, ...). A public
   enum inside an internal class is not surface. Thirteen findings were phantoms.
3. **The tool counted a private setter as a setter.** `{ get; private set; }` looked like `{ get; set; }`, producing a
   false finding on `ChangeTag.ChangeTypes` and hiding differences in the other direction.
4. **`out` and default parameter values were lost** in the contract dump, so a declaration written from it had the wrong
   signature (`TryFind(..., out Span)`) or the wrong call-site behaviour (`throwOnInvalidCharacters = false`).
5. **A type that moved between assemblies** (`ReplacesAttribute`, `Text.UI` to `Text.Logic`) was reported as missing by this
   tool and by `Microsoft.DotNet.ApiCompat` alike, so the two agreeing was not evidence.
6. **"126 of 133 missing types have no source" was true and misleading.** It meant no declaration, not no implementation: the
   MIT repository carries 50,000 lines of implementation (`src/Editor/Text/Impl`) that the lextudio packages do not
   compile, by design (the declaration-only model; the implementation is `VSEditorCompat` over AvalonEdit).

## 7. Known blind spots

Attributes (`[Obsolete]`, nullability, `[DefaultValue]` on MEF metadata members), generic constraints and behaviour are not
compared. A member that lacks `[DefaultValue(null)]` makes exports without that metadata fail to compose, and the tool
will not say so. Use `Microsoft.DotNet.ApiCompat` for a pass/fail gate and this tool for planning; neither replaces a
contract test.
