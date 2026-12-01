# AddIn TextMate grammars

The AvalonEdit AddIn supplies bundled TextMate grammars through
`TextMateSharp.Grammars`. An AddIn can register a VS Code-style grammar package
for an additional language, or intentionally override a bundled grammar for a
particular extension.

The package directory must contain its `package.json` and every grammar file it
references. Register it in the AddIn file:

```xml
<Path name="/SharpDevelop/ViewContent/AvalonEdit/TextMateGrammars">
  <TextMateGrammar id="ExampleLanguage"
                   path="TextMate/ExampleLanguage"
                   language="example-language"
                   extensions=".example;.ex" />
</Path>
```

`path` is relative to the declaring `.addin` file. `language` must exactly match
the language id in the package's `contributes.languages` entry. `extensions` is
the deliberate set of file types claimed by this registration; it is not inferred
from the package. That rule keeps an installed grammar package from unexpectedly
replacing highlighting for unrelated files.

For a registered extension, its AddIn package takes precedence over existing
AvalonEdit/XSHD highlighting. If the package cannot load, OpenDevelop logs a warning
and falls back to that existing highlighting. TextMateSharp's bundled grammars are
dependencies of a registered package, not automatic editor registrations. The current TextMateSharp engine supports JSON grammar files;
cross-grammar injections are not supported, so package authors should avoid
depending on VS Code injection grammars for correctness.

## Where the highlighter lives

The colorizer itself, `ICSharpCode.AvalonEdit.TextMate.TextMateHighlightingColorizer`, is not part of
this repository. It ships in the AvalonEdit fork (`lextudio/AvalonEdit`) as the separate package
`ICSharpCode.AvalonEdit.TextMate.LibreWPF`, versioned in lockstep with `ICSharpCode.AvalonEdit.LibreWPF`
(both pinned in `Directory.Packages.props`; `sync-openavalon-feed.ps1` downloads both). It knows nothing
about AddIns: it takes a grammar and a theme, retains the rule stack per line, bounds tokenization time,
and on failure disables itself and raises `Failed`.

`TextMateGrammarService` (in `AvalonEdit.AddIn`) owns the OpenDevelop side: reading the AddIn
registrations, loading the package, picking the theme and creating the colorizer. It logs the `Failed`
event, and `CodeEditor` uses the same event to restore the XSHD highlighting. To change the colorizer,
change the fork, publish it (a `v*` tag), then move both pins together.
