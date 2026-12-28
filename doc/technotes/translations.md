# Translations addin

`ICSharpCode.Translations` (`src/AddIns/Misc/Translations`) is the gettext workflow the designers share. It is
its own addin: neither the GTK designer nor the WinForms designer owns it, and a language or designer addin only
says which of its files carry translatable text.

## Pieces

| Piece | Where | Status |
|---|---|---|
| `PoCatalog` / `PoEntry`: parse, write and `msgmerge`-style merge of `.pot`/`.po` (context, comments, references, flags, plurals, obsolete entries) | `Project/Src/PoCatalog.cs` | implemented |
| `ITranslatableStringSource` + `TranslatableStringSources`: what an addin contributes (`Handles(path)`, `Extract(text, referencePath)`), registered once by an autostart command | `Project/Src/TranslatableStringSource.cs` | implemented |
| `TranslationProject`: build `po/<project>.pot` from a project's files, merge every `po/*.po`, add a language | `Project/Src/TranslationProject.cs` | implemented |
| Tools > Update Translations, `od.translations.update` (DevFlow) | `Project/Src/TranslationsService.cs`, `TranslationsDevFlowActions.cs` | implemented |
| `TranslatorModel` / `TranslatorRow`: the rows, filters, search and progress of one `.po` text; edits mark it dirty, untouched text is written back verbatim | `Project/Src/TranslatorModel.cs` | implemented |
| Translator view: the Design view of a `.po` or a culture `.resx` (state, name/context, source, translation, fuzzy, comment, notes columns; All / Needs work / Untranslated / Fuzzy / Translated / Obsolete filters; search; progress line) | `Project/Src/TranslatorView.cs`, `TranslatorViewContent.cs` | implemented |
| `PoAnalyzer`: the problems, hover, completion, `#:` references and outline of a `.po` text, as pure functions | `Project/Src/PoAnalyzer.cs` | implemented |
| `PoLanguageService` (`ILanguageService` for ".po") with its registration, completion binding and syntax highlighting | `Project/Src/PoLanguageService.cs`, `PoLanguageServiceRegistration.cs`, `Resources/Po.xshd` | implemented |
| `ITranslationFormat`: how a file maps to entries and back (`PoFormat`, `ResxFormat`, `JsonStringsFormat`) | `Project/Src/TranslationFormats.cs` | implemented |
| `.resx` adapter: `X.resx` is the source, `X.<culture>.resx` the translations, keyed by resource name rather than by msgid | `Project/Src/TranslationFormats.cs` (`ResxFormat`) | implemented for editing a culture file; Update Translations does not generate culture files |
| Compiling `.po` to `.mo` (`msgfmt`) | - | not planned: it is a build step of the project that ships the catalogues, not editor behaviour |

## Rules

- A source returns entries; it never touches `po/`. `TranslationProject` is the only writer.
- A string is identified by (context, msgid). The same string in several files is one entry with several
  `#:` references and merged `#.` comments.
- A translation whose string left the template is kept as obsolete (`#~`) and revived if the string returns, so
  editing a UI never loses a translator's work. An untranslated entry that disappears is dropped.
- Nothing is rewritten when its content would not change (the `.pot` keeps its creation date), so running the
  update on every build leaves source control quiet.
- Only the project's own `po/` folder is written, and `AddLanguage` accepts plain locale codes only.

## Translator view

A `.po` file opens with its source and a **Translator** tab (a secondary display binding, like the designers' Design
tab). The grid lists one row per entry: State, Source (with the context, if any, in the row's data), an editable
Translation, a Fuzzy check box, the translator's own Comment (the `#` lines) and read-only Notes (the source's `#.`
comment and `#:` references). Rules:

- Typing a translation into a fuzzy entry confirms it (the flag goes), as other PO editors do; ticking Fuzzy marks it again.
- Plural and obsolete entries are listed but not edited here (their forms and their fate are the source view's); the
  Obsolete filter lists the kept translations of strings that left the template.
- The filter box and search narrow the list (search matches source, translation, comments, context and references);
  the progress line counts translated, fuzzy and untranslated entries.
- Saving writes the file back verbatim until a row is edited; after that the catalogue is rewritten in gettext's layout.
  Editing the source view and switching back reloads the rows from the file.

## Source-view language service

A `.po` file's text editor gets an in-process language service (the same registry the `.ui` and C# services use), with
Po syntax highlighting. `PoAnalyzer` answers; `PoLanguageService` converts to the editor's contracts.

| Id | Severity | Meaning |
|---|---|---|
| PO1001 | error | msgstr placeholders (`%s`, `%d`, `%1$s`...) do not match the source's. A translation may reorder placeholders only by numbering them; a plural form may leave one out but not add or change one. Checked when the source has placeholders, or when the entry is flagged `c-format`; skipped for `no-c-format`. |
| PO1002 | warning | the markup tags (`<b>`...) differ from the source's |
| PO1003 | warning | msgid and msgstr do not both begin, or both end, with a line break (what `msgfmt -c` rejects) |
| PO1004 | info | the entry is fuzzy, so it is not used until confirmed; its text is not checked until then |
| PO1005 | error | a plural entry has a different number of `msgstr[n]` forms than the header's `nplurals` |
| PO1006 | warning | a translated plural entry but no `Plural-Forms` in the header |
| PO1007 | error | duplicate message definition (same context and msgid) |
| PO1008 | warning | no header entry, no `Content-Type` charset, or a charset other than UTF-8 (the translator view saves UTF-8) |

Obsolete (`#~`) entries and untranslated ones are not reported: the Translator view lists what is still to do. Problems
are reported on the offending line (the msgstr, the flag line for fuzzy, the msgid for duplicates).

Hover on a message shows its source (and plural), context, translation with its state, the extracted note, the `#:` sources
and its placeholders. Completion offers the flags after `#,` (`fuzzy`, `c-format`, `no-c-format`, ...), the source text
inside an open `msgstr "`, and the keywords that may start the line (after `msgctxt` only `msgid`; after `msgid`,
`msgid_plural` or `msgstr`; after `msgid_plural`, `msgstr[0]`/`msgstr[1]`; at a new entry, `msgid` or `msgctxt`). Go to
definition on a `#:` reference opens `file:line`, looked up in the project folder (the parent of the `po` folder) and then
beside the `.po`. The outline lists the header and one node per live message, kind-tagged translated, fuzzy or
untranslated.

The completion binding is a copy of the GTK addin's for `.ui`; if more addins need one, that is the code to move to Base.

### Culture `.resx` files

`Form1.fr.resx` opens with the same Translator tab when `Form1.resx` is next to it (the file name's culture must be a
real culture such as `fr`, `zh-Hans` or `pt-BR`; `Form1.Designer.resx` is not one). The neutral file is the source and is
read again on every load, so a change there shows up. `ResxFormat` maps the two files to the translator's entries:

- Only string resources take part. An entry with a `type` or `mimetype` (a Point, an image, a boolean) and the
  designer's `>>name.Type` bookkeeping are not text a translator touches, and are left exactly as they are.
- An entry is keyed by its resource name (the **Name** column), shows the neutral value as its source and the neutral
  `<comment>` as its note, and is untranslated until the culture file has a value for the name.
- A resource file has no fuzzy state, so the Fuzzy column is hidden and ticking it does nothing.
- A name the culture file has but the neutral file lost is listed as obsolete and never written away.
- Saving writes the file back verbatim until a row is edited. After that a translated name gets or updates its
  `<data>` (with the translator's comment), an emptied one loses it, and the culture file's own headers, typed
  resources and layout stay. An empty or unreadable culture file is started from the standard resource headers.
- Creating a culture file is still done by adding `Form1.fr.resx` to the project; the view then lists every neutral
  string as untranslated.

### Culture `string-resources.json` files

The texts an add-in brings itself: `.vsextension/fr/string-resources.json` opens with the Translator tab and is translated
against `.vsextension/string-resources.json`. `JsonStringsFormat` treats keys as the `.resx` adapter treats names, except:

- Saving changes only the texts that were edited; every other byte of the file stays (order, layout, escapes, comments). A new
  key goes after the one that precedes it in the neutral file. An emptied one leaves the file, so the IDE shows the neutral text.
- The file has no place for the translator's comments, so that column is hidden.
- A file that is not valid JSON has no entries and shows the reason, so that nothing can be edited and lost.
- A key that is there twice counts as the IDE reads it: the last one.

Model and view are separate on purpose: the model is pure (unit-tested, no WPF), so the `.resx` adapter feeds the
same view with rows keyed by resource name.

## Translation projects (`.transproj`)

A translation project puts all files that belong together into one work area: this repository's own is
`translations/OpenDevelop.transproj`, with the IDE's `StringResources.resx` and every add-in's `string-resources.json`.

- It is an MSBuild project of `LeXtudio.Translation.Sdk` (`TranslationProjects.Language`), whose build writes the culture files; see
  "The translation SDK". One without an SDK works too: its targets do nothing. `TranslationSource` items
  name the neutral files, usually by patterns, so a new add-in is in it without a change. `Languages` lists the languages (empty:
  those the files have), `SourceLanguage` is `en` by default, `Termbase` names the TBX file. The view takes what MSBuild
  evaluated; `TranslationWorkspace` turns it into names, culture files and progress, without WPF or MSBuild.
- `Translate` in the project's menu opens the overview: progress by language and by file. A language opens in
  `TranslationProjectView`: the translator with the entries of all its files, a file column and filter, and the terms.
- `TranslatorModel` holds a list of `TranslationFile`s. A single file is a list of one, so checks, filters, replacing and
  "Translate with AI" are the same code. The checks compare the entries of all files with each other. An entry is identified by
  its file and name, because the same resource name is in several files.
- Every culture file and the termbase is an `OpenedFile` of the view: only changed files are saved, each with its own format
  and encoding, and a change on disk is loaded without losing the edits of the other files. A missing culture file is created
  with its first translation.

### The translation files (XLIFF 2.1)

The files the program reads have no place for who made a translation or who checked it. A project whose `XliffFolder` names a
folder therefore keeps one `<language>.xlf` there with the texts of all its files; this repository's are in
`translations/xliff`. Translators work on them, and the `.resx` and `string-resources.json` files are written from them. The program
never reads an `.xlf`. Without `XliffFolder` a project has none, and nothing else changes.

There is one `<file>` for each neutral file (`original` is its path, relative to the `.xlf`), and in it one `<unit>` with one
`<segment>` for each text (`name` is the resource key):

| Fact | In the unit |
|---|---|
| not translated | `state="initial"`, no `<target>` |
| translated, checked by nobody | `state="translated"` |
| to be checked again | `state="initial"` with a `<target>`; `subState` is `lx:unconfirmed` (a proposal, or changed on both sides) or `lx:source-changed` |
| a person checked a part of the change it came with | `state="translated"`, `subState="lx:partly-reviewed"` |
| checked by a person | `state="reviewed"`, `its:revPerson` |
| who translated | `its:person` or `its:tool` (an AI model by its name); neither when it is not known. Never guess it |
| a term, or code that stays as it is | `<mrk type="term" ref="...tbx#<concept>">`, `<mrk translate="no">` |
| the text both files had when they were last the same | `lx:written`, a hash. Do not edit it |
| the text that origin and review are about, while the program file still waits to be saved | `lx:current`, a hash; missing when it is the one of `lx:written` |

`XliffFile` reads and writes them, without WPF or files. What other tools wrote into a file stays.

`Merge` compares each translation with `lx:written`, so it knows which side was edited. A text in the `.xlf` that neither hash
knows came from another tool:

- Only the `.xlf`: the program file gets the text. Its origin is then unknown and it is not reviewed, whatever the `.xlf` says:
  that was about the old text.
- Only the program file: the `.xlf` gets the text, as not reviewed and of unknown origin, unless the caller names one.
- Both: the program file's text stays, the unit is to be checked, and the other text goes into a note (`lx:conflict`).
- A changed source text: the translation is to be checked, unless it was changed in the program file at the same time.
- New texts are added in the order of the neutral file, and removed ones leave.

All this is for a project without the SDK, where both sides are committed. With the SDK the `.xlf` is the only side
(`TranslationWorkspace.BuildsCultureFiles`): a culture file beside its neutral file is neither read nor written, new, changed and
removed source texts are treated as above, and a text that another tool changed loses its origin and review.

Opening a language does this in memory, and saving writes both sides. For all languages at once the project's menu has **Update
Translation Files**, which writes only the `.xlf` files, and **Write Program Files**, which writes the program's files too (with the SDK the build does, and it only updates the `.xlf`).
`od.translation-project.synchronize` (DevFlow) does the same.

What to edit and commit in this repository:

- **Translators** edit in the Translator, or the `.xlf` with another tool, and commit the `.xlf`. A build of the IDE shows the result.
- **Developers** who add or change a text edit the neutral file, choose **Update Translation Files** and commit the `.xlf` files with it.
  Translations go into the `.xlf` files, not into culture files.
- An `.xlf` has one unit for each text, so changes of different texts merge like code.

### The translation SDK

https://github.com/lextudio/translation-sdk has the library that reads and writes all these files (`LeXtudio.Translation`, used by this
add-in) and the MSBuild SDK whose build writes the culture files with it (`LeXtudio.Translation.Sdk`). Changes and tests of the library
belong there. Its CI publishes both packages to lextudio's GitHub Packages when it is started by hand with `publish`. To take a new
version, move `LeXtudio.Translation.Sdk` in `global.json` and `TranslationSdkVersion` in `Directory.Packages.props` together, then run
`sync-openavalon-feed.ps1`. The add-in ships the SDK in `Sdks/LeXtudio.Translation.Sdk`, so the IDE opens a translation project without
a download.

`translations/OpenDevelop.CultureFiles.targets` starts that build for the projects that need the files: `SharpDevelop.csproj` embeds
`translations/obj/culture/data/resources/StringResources.<culture>.resx`, and `OpenDevelop.Extensibility.Build.targets` copies an add-in's
`string-resources.json` files from the same folder. The files are written only where they differ, and once in a build of the solution.
The generator is in the package of the SDK. Without `.xlf` files the culture files beside the neutral
ones are used, as in an extension outside of this repository.

### The termbase

`Termbase` reads and writes TBX (ISO 30042, TBX-Basic in its DCA style); the older `martif` layout can be imported. The model
is concept, term, entry:

- A concept has words per language. A word is preferred, admitted, a form (`termType` `variant`: a plural, or a stem that all
  its inflected forms begin with) or deprecated. A check accepts the first three, proposes only the first two and reports the
  last. A concept without words in a language checks nothing there, but is still linked to its entries.
- An entry is linked to the terms its source text has (`TranslatorRow.Terms`), found as whole words, the longest first. The view
  shows the terms of the selected entry, or the entries of the selected term, with how many do not follow it.
- Changing the preferred translation lists the entries with the old one and previews the replacement; nothing changes without
  the user's selection.
- Importing takes only the concepts whose source word the entries use, and only for languages the concept has no words in yet.
- What the file says besides (notes, parts of speech) stays. A culture file's own `.glossary` goes before the termbase.

- Code is no term: an address, a quoted word, an option, `Console.WriteLine` or a line of code in the source is left out of the
  check when the translation has the same. Both sides are needed, so a word that somebody forgot to translate is still found.

### How `OpenDevelop.tbx` was measured

A term is worth checking when a warning is mostly right. The entries of this repository alone cannot say that, as their
mistakes would become the rule, so the terms were compared with a second set: the 23,000 texts that the assemblies of the .NET SDK
and of Roslyn have in Microsoft's translation (13 languages, MIT license). Only the counts were used; no text of theirs is here,
and none of Visual Studio.

- A word has a term in a language when at least 85 % of our entries and 87 % of Microsoft's follow it; or when Microsoft's
  follow it nearly always (95 %) and ours at 60 % or more, because then the warnings are what a translator should see. Languages
  that Microsoft does not translate these texts to are measured by our entries.
- A stem was taken as a word form only where it covers more entries without being common in others. Stems and second
  translations were chosen with one half of Microsoft's texts and measured with the other.
- Verbs and words with two meanings in English ("view", "test", "window", which "Windows" matches too) have no term.

The result on 2026-12-28, compared with the first version of the file (28 words):

| | First | Now |
|---|---|---|
| Words with a term in a language | 464 | 1367 |
| Checks in our entries | 21,028 | 39,013 |
| Warnings in our entries | 519 (2.5 %) | 893 (2.3 %) |
| Warnings in Microsoft's texts, the false alarms | 4.9 % | 2.5 % |

## Sources

- GtkBuilder (`ICSharpCode.GtkDesigner`): every element with `translatable="yes"` (`<property>`, menu
  `<attribute>`, string-list `<item>`), its `context` as `msgctxt`, its `comments` as a `#.` comment.
  `GtkTranslatableSource` is registered by `RegisterGtkTranslationSourceCommand`.

## Tests

The library's tests are in the translation SDK's repository. Here are `src/AddIns/Misc/Translations/Test` (pure: project update, registry,
language server, machine translation) and
`GtkDesigner.Tests.GtkTranslationsTests` (the `.ui` extraction). The integration test
`GtkDesigner_UpdateTranslations_WritesThePotFromUiFilesAndMergesPoFiles` runs `od.translations.update` against the
real host, so the addin discovery, the source registration and the merge are exercised together;
`GtkDesigner_TranslatorView_EditsAPoFileAndSavesIt` opens a `.po`, reads the grid's rows and columns
(`od.translator.status`), filters, edits through the DevFlow actions and checks the saved file;
`GtkDesigner_PoFilesGetALanguageService` drives the generic language-service actions (`od.diagnostics`, `od.quick-info`,
`od.completions`, `od.document-outline`, `od.go-to-definition`) against a `.po`, the path the editor itself uses; and
`GtkDesigner_TranslatorView_TranslatesACultureResxAgainstItsNeutralFile` does the same for `Form1.fr.resx` against `Form1.resx`. (Both live in the GTK
designer's journey class because it owns the fixture project; they exercise this addin. That class and
`GtkDesigner.Tests` moved to the opendevelop-addins repository with the GTK designer.)
