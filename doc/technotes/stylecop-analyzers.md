# StyleCop Analyzers in OpenDevelop

## Decision

OpenDevelop does not ship a StyleCop feature. The old `src/AddIns/Analysis/SourceAnalysis` add-in wrapped StyleCop 4.x
(`StyleCop.dll`, a .NET Framework 4.5 project, in no solution and never deployed); that tool is unmaintained and is not
pursued. [StyleCop.Analyzers](https://github.com/DotNetAnalyzers/StyleCopAnalyzers) (Roslyn analyzers, MIT) is the maintained
successor: stable 1.3.180 on 2026-11-10, betas into late November 2026, commits from the maintainers the same week. A project that
references the package is what the IDE has to support, through the Roslyn language service it already has.

## What was verified (isolated IDE, `StyleCopAnalyzersIntegrationTests`)

A throwaway `net10.0` library with `<PackageReference Include="StyleCop.Analyzers" Version="1.3.180" PrivateAssets="all" />`:

| Question | Result |
| --- | --- |
| Do the analyzers load and report for an open file? | Yes. After the IDE's build restores the package, `od.diagnostics` for the file lists SA1200, SA1300, SA1502, SA1600, SA1633 and SA1649, all at the packages' default severity (Warning). Nothing OpenDevelop-specific was needed. |
| Does `stylecop.json` (an `AdditionalFiles` item) reach them? | Yes. `usingDirectivesPlacement: outsideNamespace` removes SA1200 while the other rules keep reporting. |
| What does workspace trust do? | A restricted workspace (`OD_WORKSPACE_TRUST=1`, nothing trusted yet) has **no language service at all**: `TrustCapability.SemanticAnalysis` (completion, diagnostics, navigation, semantic colouring) is denied, so `od.diagnostics` answers "no language service for file" and no diagnostic of any kind appears, the compiler's included (the same restored project reports the 7 StyleCop diagnostics plus CS0169 when trusted). `LoadAnalyzers` is a second gate behind that one and opens and closes with the same trust state, so StyleCop is never withheld on its own. Trust is off by default in the test IDE and on in the product. An earlier reading of this result ("analyzers are withheld") was wrong: the restricted IDE was not analysing anything. |

## Known gap, not fixed here: `.editorconfig` severities do not reach the editor

StyleCop.Analyzers is tuned mainly through `.editorconfig` (`dotnet_diagnostic.SA1633.severity = none`) and `stylecop.json`. The editor
ignores the first: a project with `[*.cs] dotnet_diagnostic.SA1300.severity = none`, `SA1633 = error` and `SA1600 = suggestion` still shows all
three as Warning. The reason is in the workspace setup: `CSharpVBLanguageService` creates each Roslyn project with only
`OutputKind.DynamicallyLinkedLibrary` and the nullable context as compilation options, and passes no analyzer config documents
(no `.editorconfig`, no `.globalconfig`) and no `SpecificDiagnosticOptions` (`NoWarn`, `WarningsAsErrors`, `TreatWarningsAsErrors`). A build
through MSBuild does honour them, because the compiler reads them itself, so the editor and the Error List can disagree.

There is deliberately no failing test for it. The fix is a language-service change: add each project's `.editorconfig` chain and
`.globalconfig` files as `AnalyzerConfigDocuments`, and map the project's `NoWarn` / warning-as-error properties to
`SpecificDiagnosticOptions`. The EditorConfig resolver of `doc/technotes/editorconfig.md` already finds the chain for a path, but its
typed properties are whitespace settings; Roslyn needs the files themselves.
