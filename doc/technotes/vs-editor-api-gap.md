# VS Editor API gap: how it is measured

**Status:** measurement in place, report generated on demand
**Target:** `Microsoft.VisualStudio.Text.*` 17.14.249 (contract) vs the MIT-licensed rebuild
17.3.198.1 that OpenDevelop ships
**Related:** `vs-editor-api.md` (the compatibility layer this bounds), Appendix F of that document
("what's left") is the prose version of the same list; this note adds the numbers and the method.

---

## 1. Why a tool instead of a checklist

Appendix F of `vs-editor-api.md` is accurate but hand-maintained. It answers "what did we decide to
build next", not "what does the contract we claim to support actually require". Those drift apart in
both directions: the Microsoft contract gains members every release, and the MIT source snapshot is
a **subset** of what Microsoft ships, so some missing APIs were never published as source at all.

The distinction matters for planning:

- a gap that exists because Microsoft moved since the snapshot is a **port**;
- a gap that exists because the type never appeared in the MIT source is a **reimplementation from
  the public contract** (or a decision to skip it).

The gap tool reports both, with the second one visible as its own bucket.

## 2. The tool

`vseditor-apigap` lives in its own repository (sibling checkout `../vseditor-apigap`), because the
question is not specific to this IDE: any MIT compatibility layer facing a closed contract can use
it. It reads **metadata only**: `System.Reflection.Metadata` over the two sets of assemblies, no
load, no execution, no decompilation.

```bash
# from the OpenDevelop repository root
dotnet /path/to/vseditor-apigap/bin/Release/net11.0/vseditor-apigap.dll \
  --config build/apigap/opendevelop-vseditor.json \
  --out ../vseditor-apigap/out
```

`build/apigap/opendevelop-vseditor.json` names the four packages, both versions and the framework
per side; `build/apigap/suppressions.json` is the explicit "we are not doing this" list. Both are
repository configuration, so the target version is a reviewed change, not a local experiment.

Both sides resolve from `artifacts/nuget-packages` (the local feed populated by
`sync-openavalon-feed.ps1`). Nothing is fetched at run time, and no Microsoft package is referenced
by any project: they are **analysis input only**.

## 3. Snapshot (2026-11-28, 17.14.249 vs 17.3.198.1)

| Assembly | Findings |
|---|---|
| `Microsoft.VisualStudio.Text.UI` | 183 |
| `Microsoft.VisualStudio.Text.Logic` | 64 |
| `Microsoft.VisualStudio.CoreUtility` | 35 |
| `Microsoft.VisualStudio.Text.Data` | 14 |
| **Total** | **296** |

| Triage bucket | Findings | Meaning |
|---|---|---|
| Mechanical | 151 | derivable from the declaration: command args, enums, delegates, attributes, consts |
| Semantics | 141 | needs docs, MIT source history or a contract test |
| Identity | 4 | assembly version, one per assembly |

Concentration: `Text.Editor` 109, `Editor.Commanding.Commands` 43 (40 of them mechanical),
`Utilities` 29, `Text` 15, `Adornments` and `Tagging` 12 each.

### Port or reimplement

133 of the findings are whole missing types. Checking each against the MIT source tree
(`../vs-editor-api/src`, commit `2927889`, 1638 indexed type declarations):

| State | Types | Meaning |
|---|---|---|
| present in MIT source | 6 | a port: the existing source is the reference |
| absent from MIT source | 126 | declare and implement from the public contract |
| nested, not indexed | 1 | inspect by hand |

This is the finding that changes the plan. The gap is **not** version drift that a newer snapshot
would close: 126 of 133 missing types appear nowhere in Microsoft's public reference source, at any
version. `ITextBufferFactoryService2`, `IMapEditToData`, `IRtfBuilderService(2)`, `TagAggregatorOptions2`
and `IBraceCompletionManager` are the exceptions — they exist in the tree (`IBraceCompletionManager`
under `Def/Internal/TextUI`, tagged "internal APIs subject to change") and were simply not published
in the assembly. Five of the six are internal-by-declaration, which is a decision to revisit, not a
port.

## 4. What the numbers say

1. **`Text.Editor` is the whole problem.** 109 of 296 findings, and 31 of the 141 semantic ones.
   This is the space-reservation/adornment/peek layer the design already calls the largest gap, now
   with a number attached. It cannot be closed in the compatibility layer alone.
2. **Most of it is not a port.** 126 of the 133 missing types have no source in the MIT tree, so the
   work is writing a contract from public documentation and then a behaviour from scratch — the
   expensive kind. Only 7 are a straight port. A plan built on "update the snapshot" would stall at
   the first missing type.
3. **`Editor.Commanding.Commands` is bait.** 40 command-argument DTOs look like easy progress. They
   are, but they are also useless without the commanding infrastructure that invokes them; doing them
   first buys a large number and no capability.
4. **The assembly version differs from the contract.** Every shipped assembly is `16.0.0.0`;
   Microsoft's release is `17.0.0.0`. On the .NET 11 host this does not fail a load by itself — the
   default `AssemblyLoadContext` resolves by simple name, not by version — so it is not the runtime
   bug it looks like. What it does break is dependency resolution: an extension package that declares
   `Microsoft.VisualStudio.Text.Logic >= 17.0.0` cannot be satisfied by a `16.0.0.0` assembly, so
   restore reaches for Microsoft's package, which this product may not ship. The fix is one line in
   the fork (`build/Project.props`, `AssemblyVersion`, an upstream file the fork already patches
   elsewhere), at the cost of republishing all four packages and moving the pin. A hand-maintained
   checklist never surfaces this at all.
5. **We expose six interface members Microsoft deleted.** `ITextViewLine.SetTop/SetDeltaY/SetChange/
   SetSnapshot/SetLineTransform` and `ITextView.GetSpaceReservationManager` exist in our 17.3 surface
   and not in 17.14. Extra members on an interface we ship break third-party implementers, so this is
   a compatibility liability in the other direction.
6. **Accessor drift is cheap but easy to miss.** `BracePairAttribute.OpeningBraces/ClosingBraces` lost
   their setters relative to the contract; `ChangeTag.ChangeTypes` gained one.
7. **Some types were re-typed, not extended.** The `UseVisibleWhitespaceEnabledTypes` family changed
   from `WhitespaceType` to a nested `IncludeWhitespaces` enum. Porting the member names would be
   wrong; this needs a decision.
8. **One type moved between assemblies.** 17.14 keeps `ReplacesAttribute` in `Text.Logic`; we ship it
   in `Text.UI`. A consumer that references both is unaffected, one that references only `Text.UI`
   loses it. The report calls this a move rather than a removal, because a per-assembly diff would
   otherwise report a type that exists and its disappearance would look like work.

## 5. Rules for using the report

- **A signature is not a specification.** The report says a member exists in the contract; it never
  says what the member does. Every semantic item needs a contract test before it counts as done.
- **Do not generate implementations from the contract.** No mode of the tool emits code, and none
  should be added: declarations can be derived from metadata, behaviour cannot, and a decompiled body
  is copied expression, not an interface.
- **Do not chase zero.** `Text.UI.Wpf`, the VS Shell and COM editor APIs are out of scope by design
  (`vs-editor-api.md` §36). When a finding is permanently out of scope, suppress it with a reason so
  the number stays meaningful.
- **Move the baseline deliberately.** Bump the contract version in the configuration as a reviewed
  change, look at what it adds, and keep the MIT snapshot pin moving separately. The report is only
  comparable across runs when both sides are named.

## 6. Known blind spots

Attributes (`[Obsolete]`, `[Experimental]`, nullability), default parameter values, generic
constraints and behaviour are not compared. Nested type removals are reported individually, which
makes the totals slightly higher than `Microsoft.DotNet.ApiCompat`'s for the same pair; that tool
remains the right choice for a pass/fail CI gate, this one for planning.
