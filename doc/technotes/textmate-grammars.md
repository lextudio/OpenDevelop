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
