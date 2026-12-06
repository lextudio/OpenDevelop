# AddIn TextMate grammars

The AvalonEdit AddIn supplies bundled TextMate grammars through
`TextMateSharp.Grammars`. An AddIn can register a VS Code-style grammar package
for an additional language, or intentionally override a bundled grammar for a
particular extension.

The package directory must contain its `package.json` and every grammar file it
references. The editor's own registrations are listed in
`src/AddIns/DisplayBindings/AvalonEdit.AddIn/Src/TextMateGrammarRegistrations.cs`. Another in-process extension
registers a grammar by implementing the editor's `ITextMateGrammarProvider` contract:

```csharp
sealed class ExampleGrammars : ITextMateGrammarProvider
{
    public IEnumerable<TextMateGrammarRegistration> Grammars => new[] {
        new TextMateGrammarRegistration("Example.ExampleLanguage",
            Path.Combine(Path.GetDirectoryName(typeof(ExampleGrammars).Assembly.Location)!, "TextMate", "ExampleLanguage"),
            "example-language", new[] { ".example", ".ex" }),
    };
}

[Contribution]
public static HostContribution Grammars { get; } =
    HostContribution.ContractImplementation(typeof(ITextMateGrammarProvider), typeof(ExampleGrammars));
```

The package directory is an absolute path, or null for a grammar of TextMateSharp's built-in package. The language id
must exactly match the language id in the package's `contributes.languages` entry. The extensions are
the deliberate set of file types claimed by this registration; they are not inferred
from the package. That rule keeps an installed grammar package from unexpectedly
replacing highlighting for unrelated files. The editor's own registrations come first, and the first registration to
claim an extension wins it.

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
