# Keyboard shortcut overrides (design)

Status (2026-11-12): **design; phase 1 is implemented**, phases 2 to 4 are not. Implemented: the command key (`CommandKey`), `KeyBindings.xml` (`KeyBindingsFile`), the resolution, `KeyBindingService`,
the four installers moved onto it, and the DevFlow actions `od.keybindings.bindings|invoke|overrides|set|reset`. `CommandCatalog` (the codons of the loaded, not suspended AddIns grouped by command) and the command-wide default (an item without a `shortcut` takes the one another item of its command carries), plus `od.keybindings.catalog`.
Phase 2 is implemented: the working copy behind the page (`KeyboardShortcutsModel`: rows, validation, conflicts per scope, reassign, reset, commit through `KeyBindingService.ReplaceOverrides`) and the page itself (`KeyboardShortcutsOptions`, registered as `Keyboard` under the IDE node; the dialog's default size is now 760 x 540 and its minimum height 440, so the page always fits and only its list scrolls; `FormLocationHelper` already remembers a size the user chose, so someone who resized the dialog before keeps that size). The page also has the shortcut search (a check box makes the search box take a key chord and list the commands that use exactly it; Backspace/Delete clear it, Tab and a bare Esc are left to the dialog) and names the main-menu groups by the menus' labels (`CommandCatalog.MainMenuLabels`, so they follow the UI language; the groups are sorted by name, not in menu order). Overrides in `KeyBindings.xml` for commands that are not loaded (an AddIn disabled or gone) are listed in a collapsed section under the list, each with a Remove button; they are kept unless removed, and Reset all removes them too (`KeyboardShortcutsModel.UnknownOverrides` / `RemoveUnknown`). Import and Export sit beside Reset all: Export writes the working copy's overrides in the `KeyBindings.xml` format (`KeyboardShortcutsModel.Export`); Import reads such a file, shows how many shortcuts it would change, what it skipped (commands this installation does not have, built-in ones, gestures that are not shortcuts; so an export that holds overrides of unloaded commands loses them on import, they are not copied as unknown overrides) and how many commands would then share a shortcut, and after a yes MERGES it into the working copy (commands the file does not mention keep theirs; OK writes, Cancel drops). The model parts are unit-tested; the file dialogs and the message boxes were not driven (modal and OS dialogs). Commands that are not AddIn items can join the page through `ExternalCommands.Register` (an `ExternalCommand` has a key such as `editor:EditingCommands.Backspace`, a name, a heading, a scope and a default gesture; `CommandCatalog.Build(addIns, external)` adds them, an AddIn item with the same key wins); the owner applies the override itself. The text editor uses it (phase 4, first part): the AvalonEdit add-in registers the editing and caret commands of a fresh editor as `editor:EditingCommands.<Name>` / `editor:<Owner>.<Name>` commands in the scope and group `Text editor` (36 of them, e.g. Delete Next Word, Box Select Down By Line; names are the command names split into words; the four that put text in or move between fields, Enter, Shift+Enter, Tab and Shift+Tab, are left out: without their keys the editor could not type a line break or indent), and `EditorKeyBindings` applies the overrides to every open editor and to each one created later: AvalonEdit's own bindings are frozen and shared, but each editor's `DefaultInputHandler.Editing/CaretNavigation.InputBindings` lists are its own, so the originals are kept per editor and the managed ones are rebuilt on every change (`ManagedBindings.Rebuild`, pure and unit-tested: one binding per command, however many it had). A binding whose command is not a framework routed command, like the Tab binding `CodeEditorView` replaces for snippets, is not managed. Verified live: set, remove (none) and reset change the active editor's bindings at once (`od.editor.key-bindings`), a restart and a newly opened editor start with the override, the Keyboard page lists the editor commands and reports a conflict inside the scope. The conflict message names up to three holders of a gesture. `EditorKeyBindings` lives in the Base project (namespace `ICSharpCode.SharpDevelop.Editor`) so that every AvalonEdit editor can use it: besides `CodeEditorView` (the code editor, the XML editor and the decompiled documents, which are `CodeEditorView`s) it is attached to editors made by `AvalonEditTextEditorAdapter.CreateAvalonEditInstance` (the code coverage and definition views) and to ILSpy's `DecompilerTextEditor`; `Attach` is idempotent and must run after the owner's own binding changes. Not attached: the package manager console's editor and the hidden-definition popup. The terminal and the shared design surface do the same through `ShortcutMatcher` (a pure matcher: a command with an override is matched by that gesture only, an empty override means none, a text that is not a gesture matches nothing, the others by their defaults; overrides win over defaults): the terminal's 12 commands (`terminal:Copy`, `Paste`, `Find`, `ZoomIn`, `ZoomOut`, `ZoomReset`, `ScrollPageUp/Down`, `ScrollToTop/Bottom`, and `SelectAll`, `Clear` on macOS only; scope and group `Terminal`; the old defaults are kept as they were, Cmd or Ctrl+Shift for the clipboard, zoom and find commands) and the design surface's 4 (`designer:Undo`, `Redo`, `Delete`, `Rename`; scope and group `Designer`; arrow-key nudging, Tab navigation, Escape and Space panning are not commands). Verified live for the terminal (`od.terminal.key`): the default zooms, after an override the old chord is left to the shell and the new one zooms, a reset restores the default; the designer commands were seen in the catalog, a key press on a design surface was not driven. **Key sequences** (VS-style chords of two strokes, `Ctrl+K, Ctrl+C`) work for the commands of the main window (menus, toolbars, pads): `ShortcutGesture` is one stroke or two (parsed from `Ctrl+K, Ctrl+C`, stored that way in `KeyBindings.xml`; three strokes or an empty one are not a shortcut), the service keeps a `ChordRouter` per owner (a state machine: the first stroke is taken, the second within 2 s runs the command, any other key cancels and is not taken, a lone modifier changes nothing, two items with the same chord run the first that can execute) and an owner with chords gets one `PreviewKeyDown` handler, so the first stroke is taken before a control inside the window sees it. The page's capture box adds a second stroke to the first (a third starts over, Backspace clears), refuses a sequence for a command that is not of the main window, treats a single stroke that begins a sequence (or two sequences with the same two strokes) as a conflict, and refuses a reserved stroke inside a sequence. The editor, terminal and design surface match single strokes only, so for them a hand-edited sequence counts as no shortcut. Verified live through `od.keybindings.chord` (the router, not real key events): a sequence on New Terminal started, completed and ran the command (a second terminal appeared), a wrong second stroke started but ran nothing, a first stroke of no sequence was not taken, and a reset removed it. Not verified: real key events reaching the window's `PreviewKeyDown`, the capture box with two real key presses, the menu text of a sequence on screen. **Not yet:** the designers' arrow-key nudging and the Ctrl+D duplicate of the WPF designer, an automated UI journey (the page was driven live through DevFlow). The sections below say what each part does or will do.

Several shortcuts per command (2026-12-06, as Visual Studio has): a shortcut text is a list separated by ';'
(`Ctrl+Y; Ctrl+Shift+Z`, `ShortcutGesture.TryParseList`, each kept once), in a manifest's `shortcut` attribute, in
`KeyBindings.xml` and on the page. The service binds every entry and a menu item shows the first; the editor, terminal
and designer take every single stroke of the list. The page's Add button adds the captured shortcut to those the
command has (Assign still replaces them). Two shortcuts of one command where one's stroke starts the other's chord are
refused, and a reassign takes from the other commands only the shortcuts that overlap. Unit-tested (`KeyChordTests`,
`KeyboardShortcutsModelTests`, `ShortcutMatcherTests`, `ManagedBindingsTests`) and live through an extension command
with two shortcuts (`ExtensibilitySampleTests.ExtensionCommand_RunsFromEachOfItsKeyboardShortcuts`); the Add button itself was
not driven.

## Key schemes (2026-12-31)

The page offers whole sets of shortcuts: Visual Studio (the default, also for a user who never chose one), SharpDevelop, Rider, and schemes of the user.

- **Layers.** The user's change, else the key of the scheme, else the manifest. The manifests are the scheme "SharpDevelop"; the tables of the other two
  (`KeyBindingSchemes`) name only the commands whose keys differ. A command that has no key in the other program keeps its own one, unless that key means
  something else there. `KeyBindingSchemesTests.ASchemeFitsTheCommandsOfTheIde` checks the tables against the add-ins of the build: every command exists, every key can be
  assigned, and no two commands clash that did not before. A new default key in a manifest can make it fail: give the command another key in that scheme.
- **`KeyBindingService.Overrides`** is the scheme with the user's changes on top, so the editor, the terminal and the designers need to know nothing of schemes.
  `UserOverrides` are the changes alone.
- **The changes belong to a scheme.** In `KeyBindings.xml` the root's `scheme` names the one in use, the `<Command>` elements directly below the root are ITS changes (an older version
  reads just these), and `<Scheme id="..." basedOn="...">` holds the changes of the others. A scheme of the user is a named set of changes on one of the IDE.
- **A key of the user wins** over the same key of the scheme: it runs first, a chord of the scheme does not take its first stroke, and a control that sees keys before the window
  (the editor, the light bulb) leaves it alone.
- **Terminal.** Chords do not start in it (`KeyBindingService.KeepChordsFrom`): Ctrl+K, Ctrl+R and Ctrl+E belong to the shell.
- **AltGr** arrives as Ctrl+Alt on Windows. A menu command on Ctrl+Alt+letter therefore does not match while the right Alt key is down.
- **The light bulb** is the command `editor:QuickActions`: Ctrl+T, in Visual Studio's scheme also Ctrl+., in Rider's Alt+Enter.
- **Texts** that tell the reader a key write it as `` (`ShortcutTagProvider` has the names), so that they follow the scheme.
- Not taken over: keys whose second stroke is a bare letter (`Ctrl+\, E`), which a gesture cannot express, and Rider's Ctrl+Y for Delete Line (Redo is built in).
- **The editor's own commands** run before the window sees the key. Delete Line and Indent carry their key in AvalonEdit's static `RoutedCommand`; `EditorKeyBindings` replaces it, so that
  Ctrl+D deletes no line where people expect a duplicate.
- **No key without an effect.** A command that is only in a context menu or in a pad's toolbar has its key only after that was built, so the tables leave it out (a test checks it).
  Exceptions, which the main window registers without the menu: the editor's context menu, and the Add menu of the Projects pad (Add New Item, Ctrl+Shift+A). View Code (F7)
  is matched by the Forms designer itself.
- **AltGr.** Windows reports it as Ctrl+Alt, so Polish AltGr+L would be Ctrl+Alt+L. `KeyBindingService.IsTypedWithAltGr` decides it for the menus, the editor, chords, the designers and the
  terminal: a letter, digit or punctuation key with the right Alt key is text. Left Ctrl+left Alt runs the command. On Linux OpenAvalon reports AltGr as no modifier.
- **macOS.** Option with a letter, digit or punctuation key types a character, so no scheme uses it. Ctrl is the Command key, and the Control key works too. `KeysOf(id, onMac)` gives other keys where Cmd would hide or minimize the IDE or start VoiceOver. The scheme SharpDevelop has
  the keys of 6.0.0 there as well.

Facts below were read from the code and from the `.addin` manifests on that date.
The counts come from a script over the **57 product `.addin` files**: the 79 tracked ones minus the 15 under `samples/` and the 7 test fixtures
(`*.Tests/TestResources`, `tests/`). The samples are left out on purpose: they carry their own menus (for example `Control|Z` on `Undo` in `SdaBase.addin`)
that the product does not. Anything marked *proposal* or *open* is not verified. Tracks
[issue #26](https://github.com/lextudio/OpenDevelop/issues/26) "User be able to define shortcuts for tasks" (build, rebuild, clean, debug, ...).

Related notes: [`main-menu.md`](main-menu.md) (how menus are built, lazily), [`debugging.md`](debugging.md) (the commands the issue names).

## Goal

A user can, from the Settings dialog, give a command a keyboard shortcut, change the one it has, remove it, and restore the default; and the
result applies at once and is still there after a restart. The issue's own example, "Clean", has **no** default shortcut today, so assigning one
to a command that has none is the first-class case, not an afterthought.

Not goals of the first version: two-step chords (`Ctrl+K, Ctrl+C`), several gestures for one command, keymap presets (VS, Eclipse, ...; both came later),
per-project or per-solution shortcuts, shortcuts for the editor's built-in editing actions (see "Phases").

## What exists today (verified)

- A shortcut is the `shortcut` attribute of an `.addin` item, for example `shortcut = "Control|F7"`. It is parsed by
  `MenuService.ParseShortcut` (`ICSharpCode.Core.Presentation/Menu/MenuService.cs:284`; `|` becomes `+`, then WPF's `KeyGestureConverter`).
- It is installed in exactly **four** places, each of which reads the attribute itself and adds an `InputBinding` to a UIElement it was given:
  `MenuCommand.cs:41`, `MenuCheckBox.cs:49`, `ToolBarButton.cs:54`, and the pad builder `Commands/MenuItemBuilders.cs:466` (a pad's `Shortcut`,
  bound on `SD.Workbench.MainWindow`). Two items with the same gesture on one owner are merged by an `AmbiguousCommandWrapper`; nothing tells the user.
- The owner is the main window for the main menu (`WpfWorkbench.cs:196`, built with `immediatelyExpandMenuBuildersForShortcuts: true`, because sub-menus are
  otherwise expanded lazily when opened and their shortcuts would not exist yet), or the control that opens a context menu.
- The editor's context menu exists only while it is open, so its commands that are in no other menu (Run to Cursor, `Ctrl+F10`) are bound on the main window too, once, when
  the first editor gets the focus (`MenuService.RegisterContextMenuShortcuts`). They run only while an editor has the focus.
- There is **no** user override and **no** keyboard settings page. Shortcuts for the defaults that exist work (verified 2026-11-12 with a real key press: F8 builds).
- The Settings dialog is `Tools > Options` (`OptionsCommand`, `Gui/Dialogs/TreeViewOptionsDialog.xaml`): a tree on the left (200 px), the selected
  `OptionPanel` on the right, **OK and Cancel only (no Apply)**, default size 552 x 414, minimum 480 x 260. A panel is registered in
  `ICSharpCode.SharpDevelop.addin` as `<OptionPanel id label class>` and derives from `OptionPanel` (`LoadOptions`/`LoadOptionsAsync`/`SaveOptions`),
  for example `IdeThemeOptions` under the `UIOptions` node.
- SharpDevelop had no configuration UI for this either: its Options tree has no keyboard page and its history has no such feature (checked in this repository and in the project's wiki), so the shortcuts were changed by editing `.addin` files.

### The data that decides the design

A *commandable item* is a `MenuItem` or `ToolbarItem` element that has a `class` or a `command` attribute and whose `type` is not `Menu`, `Separator` or `Builder` (a Builder produces a
dynamic list and has no identity; counting the builders too gives 570 items, 403 distinct commands and 90 shared ones). A *shortcut item* is any `MenuItem`, `ToolbarItem` or `Pad` with a `shortcut`. Everything is counted on the **parsed XML**, so an element inside an XML comment does not count: `WpfDesign.addin` has an
`OutlineViewPad` with `Control|Alt|I` in a commented-out block, which a text search finds and the product does not have. The one pad with a shortcut is `PropertyPad` (`F4`, `ICSharpCode.SharpDevelop.addin`).

| | count |
|---|---|
| menu / toolbar / context-menu items that run a command (a `class` or a `command`) | 551 |
| distinct commands among them | **385** |
| commands that appear in more than one item (main menu, toolbar button, context menu, ...) | 89 |
| distinct commands that have a default shortcut | 63 |
| commands whose items disagree about the default shortcut | **0** |
| commands with a shortcut on some of their items but not on others (a toolbar button without it) | 22 |
| items with a `shortcut` | 76 (75 menu items, 1 pad) |
| commandable items by kind and site: context-menu 256, main-menu 167, toolbar 100, other menu paths 28 (the Tools list, pad menus) | |

So the user thinks in **commands** ("Save", "Rename"), and the manifests already agree with that: one command, one gesture. `Rename` is a
context-menu item in ten project-browser context-menu paths, eight of which carry the same `F2`; `Save` is in the main menu, the editor's context menu and a
toolbar. Overriding per menu *item* would make the user repeat the change in each of the ten items (the eight that carry `F2`, and still the other two) and leave the toolbar button out of date.

## Decisions (proposal)

### 1. A shortcut belongs to a command, identified by a command key

| command is... | key | examples |
|---|---|---|
| a command class | `class:<full class name>` | `class:ICSharpCode.SharpDevelop.Project.Commands.Build` |
| a WPF routed command named in `command=` | `routed:<name>` | `routed:Undo` |
| a pad | `pad:<pad id>` | the `shortcut` of a `<Pad id=...>` codon under `/SharpDevelop/Workbench/Pads` (one in the product today) |
| an item with neither (a `link=` item that opens a URL) | `item:<AddIn identity>/<id>` | Help > Topics, `Alt+F1`, the only such item with a shortcut. The tree path of an item is not known where its shortcut is installed, so the AddIn and the id stand in for it |

The class name is stable, human-readable, and the same for every item that runs the command, which is what the data above requires. An item
that is a `Builder` (a dynamic list) has no identity and cannot have a shortcut, as today. A key that no longer exists after an upgrade
(a renamed class) is kept in the file and shown in the page as "unknown command" with a Remove button, never silently dropped.

**The effective gesture applies to every site of the command**: the override if there is one (an explicit "none" removes the default),
otherwise the default from the manifest. Where a command's items differ today (22 commands have the attribute on only some items), the
service uses the one gesture it finds, so the toolbar button's tooltip and the binding agree. This changes nothing for the defaults. *(Phase 1 implements both: an override reaches every site of the command, and an item without a `shortcut` takes the default of its command from the `CommandCatalog`; `KeyBindingService.CommandDefaultProvider`, filled lazily from the AddIn tree for the default service.)*

Routed commands are different in kind. In the product they are `Undo`, `Redo`, `Cut`, `Copy`, `Paste`, `SelectAll` (main-menu and toolbar items with `command=` and **no**
`shortcut` attribute: their keys are WPF's built-in `InputGestures` on the command, `Ctrl+Z` in any text box) and `Print` and `Help` (which do carry a `shortcut`). An `InputBinding`
on the window can add a gesture to such a command but cannot remove the built-in one. **First version: shown with the gesture they have, read-only, with the reason in the row**,
because an override that leaves the old key working would be a lie.

### 2. Where overrides are stored

A dedicated file in the configuration directory, `KeyBindings.xml`, not a bag of properties, so it can be read, hand-edited, exported, and
carried to another machine as one file. Only the **differences** from the manifests are stored, so a new default in a later version reaches
everyone who did not change that command.

```xml
<KeyBindings version="1">
  <Command key="class:ICSharpCode.SharpDevelop.Project.Commands.Clean" gesture="Ctrl+Shift+F8" />
  <Command key="class:ICSharpCode.SharpDevelop.Project.Commands.Build" gesture="Ctrl+B" />
  <Command key="class:ICSharpCode.SharpDevelop.Commands.SaveFile" gesture="" />   <!-- removed: no shortcut -->
</KeyBindings>
```

An empty `gesture` is the explicit "no shortcut". `KeyGestureConverter` cannot parse an empty string, so the loader tests for it first and never hands it to the converter; a
`gesture` that does not parse is reported and the entry ignored, not fatal. The file lives in the user configuration directory (`PropertyService.ConfigDirectory`, which is what
`-configdir:` sets; on macOS `~/Library/Application Support/ICSharpCode/SharpDevelop5`).

Gestures are stored in WPF's invariant `KeyGesture` text (`Ctrl+Shift+F8`), which is culture-independent; the page shows the culture's display string
(`MenuService.GetDisplayStringForShortcut`). `version` lets a later format be read.

### 3. How an override reaches the running application

The four installers above each read the attribute and add an `InputBinding`. That cannot be changed live, because nothing remembers what it added.
*Proposal*: one **`KeyBindingService`** (next to `MenuService` in `ICSharpCode.Core.Presentation`):

- `Register(owner, commandKey, command, defaultGesture, displayTargets)`: the four installers call this instead of `InputBindings.Add`. The service
  adds the binding, remembers `(owner, binding, the menu item or toolbar button that shows the gesture)` with weak references, and returns the
  effective gesture text for the item.
- `Changed`: raised when overrides change. The service removes the bindings it added, adds the new ones, and updates `InputGestureText` and tooltips of the
  items it still holds. No restart; the Settings dialog's OK calls it.
- A gesture used twice on one owner is **refused by the page** (below) instead of being merged by `AmbiguousCommandWrapper`; the wrapper stays for
  manifests that already collide, as today.
- Nothing else about building menus changes, including the lazy sub-menu expansion: sites are registered when the item is built, and the main menu
  is already built eagerly for shortcuts.

The page cannot depend on what has been built (sub-menus and context menus are created when opened), so it lists commands from a **`CommandCatalog`**
that walks the AddIn tree's *codons* (path, id, label, `class`/`command`/`link`, `shortcut`, `type`, and the `<Pad>` codons under `/SharpDevelop/Workbench/Pads`) without instantiating anything. The breadcrumb
("File > New > File...") is the chain of labels down the path. Labels are `${res:...}` strings, run through the `StringParser`, mnemonic underscore removed.

### 4. Scope and conflicts

A binding lives on an owner, and WPF gives the focused control's bindings first. So "the same gesture twice" is only a conflict inside one **scope**:

| scope | where | examples |
|---|---|---|
| Workbench | main menu, toolbars, pad shortcuts (main window) | Build `F8`, Start `F5` |
| a control scope | a context menu's owner | Text editor, Project browser, XML tree, Resource editor |

Rules for the page:

1. A gesture already used by **another command in the same scope** is a conflict. A gesture used by a Workbench command and by a control-scope command
   is shown as *shadowing* (the control wins while it has focus), allowed with a visible note. The same command in several scopes is not a conflict with itself
   (`F2` Rename in eight context-menu paths).
2. A conflict is never saved silently. The assign action shows who owns the gesture and offers **Reassign** (removes it from the other command,
   recorded as an explicit "none" override if that one had a default) or **Cancel**.
3. Refuse gestures that cannot work: a bare letter, digit or `Shift`+letter (they type text) outside a text-free scope, a lone modifier, and the platform's reserved keys
   (macOS `Cmd+Q`, `Cmd+H`, `Cmd+Tab`, Windows `Alt+F4`, ...). The list is data, not code.

*Open*: on macOS the manifests say `Control`. Whether `Ctrl` in a manifest should mean `Cmd` there, and how `Ctrl` and `Cmd` are told apart in the capture box,
needs a look at how LibreWPF reports `ModifierKeys.Windows` before the page is built.

## The Settings page (proposal)

**Where**: a new page `Keyboard` under the first node of the tree (`UIOptions`, next to *IDE Theme*, *Load/Save*, *Updates*), registered in
`ICSharpCode.SharpDevelop.addin` as `<OptionPanel id="Keyboard" label="Keyboard" class="ICSharpCode.SharpDevelop.OptionPanels.KeyboardShortcutsOptions"/>`,
implemented like `IdeThemeOptions` (a XAML `OptionPanel`). It is where people expect it: Visual Studio has Options > Environment > Keyboard, Rider has Settings > Keymap, and VS Code has its Keyboard Shortcuts editor.

**Size**: the right-hand area at the default dialog size is only about 350 px wide, too narrow for a command list and an editor. Proposal: raise the
default to about 760 x 540 (minimum unchanged), remembered between sessions; the page must still be usable at the 480 px minimum
(the list drops the "Default" column and the details wrap).

```
+- Settings -----------------------------------------------------------------------------+
| SharpDevelop Options             | Keyboard                                            |
|  > IDE                           | +--------------------------------------------------+|
|     Culture                      | | [ Search commands or press a shortcut ] [Show v] ||
|     Style                        | | All | Customized | Unassigned | Conflicts        ||
|     IDE Theme                    | +--------------------------------------------------+|
|  * Keyboard   <-----             | | Command                 Shortcut        Scope    ||
|     Load/Save                    | | v Build                                          ||
|     Updates                      | |     Build Solution     F8              Workbench ||
|     ...                          | |     Rebuild Solution   Alt+F8          Workbench ||
|                                  | |  *  Clean Solution     Ctrl+Shift+F8   Workbench ||
|                                  | |     Clean Project      (none)          Workbench ||
|                                  | | v Debug                                          ||
|                                  | |     Start Debugging    F5              Workbench ||
|                                  | +--------------------------------------------------+|
|                                  | Shortcut for "Clean Solution"   Build > Clean ...   |
|                                  | [ Ctrl+Shift+F8      ]  [Assign] [Remove] [Reset]   |
|                                  | ! Ctrl+Shift+F8 is also "Foo" (Text editor).        |
|                                  |   [Reassign]  [Cancel]                              |
|                                  | [ Reset all... ] [ Import... ] [ Export... ]        |
|                                  |                                 [  OK  ] [Cancel]   |
+----------------------------------------------------------------------------------------+
```

**The list** (a grid, one row per command from the `CommandCatalog`, grouped by the top-level menu, sorted in menu order):
- *Command*: the display name, with the breadcrumb as a second, dimmer line. A command that is in several menus appears **once**, under its first main-menu location;
  its other locations are listed in the details.
- *Shortcut*: the effective gesture in the culture's display form, empty text "(none)". A dot marks a customized row (differs from the default); a warning mark
  marks a conflict. *Default* (dim) is shown when there is room. *Scope* tells Workbench from a control scope.
- A routed command is shown with a lock and the reason in its tooltip.

**Finding**: the search box filters on command name, breadcrumb and gesture text. A toggle makes it a **gesture search**: the next key chord typed into the box filters to the commands
that use it ("who owns Ctrl+B?"), which is also how a conflict is found before assigning. The filter chips cover the other questions: *Customized*, *Unassigned* (the
issue's "Clean" starts here), *Conflicts*.

**Assigning**: select a row; the details area shows the command, where it appears, and a capture box. A click (or double-click on the row) puts focus in the capture box, which (apart from Tab and a bare Esc, left to the dialog, and Backspace/Delete, which empty it) shows
"Press a shortcut..." and records the next chord, including the function keys and `Esc` with a modifier (a bare `Esc` and a bare `Tab` are left to the dialog, a bare Backspace/Delete empties the box), because capturing is a mode, not a typed string; leaving the box ends it. **Assign** is enabled when
there is a valid, changed gesture; **Remove** sets "none" (explicit, so the default does not return); **Reset** removes the override and restores the default; **Reset all...** asks
first. Invalid gestures say why in the same place the conflict message appears; the conflict message names the other command with its breadcrumb and scope.

**Applying**: the dialog has no Apply, so the page keeps a **working copy** and nothing changes until OK; Cancel discards it. OK writes `KeyBindings.xml` and calls
`KeyBindingService`, so the menus and the toolbars show the new keys immediately.

**Import / Export** read and write `KeyBindings.xml`; an import shows what it would change and the conflicts it would create before applying.

**Accessibility and text**: every control has an automation name; the whole page works from the keyboard (the capture box is the one place that swallows keys, and its state is announced);
all strings go through `${res:...}` with English, Simplified and Traditional Chinese like the rest of the UI.

## Phases

1. **Core** (implemented): the command key, `KeyBindings.xml` (read, write, round-trip, a newer `version` and unknown content kept, an unreadable file kept as `.corrupt`), the resolution
   `override ?? default`, `KeyBindingService`, and the four installers moved onto it. No UI. Observable through DevFlow and a hand-edited file. How the service works: for every owner it keeps the sites registered on it and
   DERIVES the bindings it adds from them, so a change removes what it added and adds the new ones; a site is replaced when the same item (its codon) registers again, which is what a context menu does every time it
   opens, so nothing piles up (the old code added a binding, or wrapped one, on every open); two sites on one gesture are combined as before (the first that can execute runs); bindings other code added are not touched; an
   override that does not parse is reported and ignored, so the default applies; an item without a shortcut registers too, so an override can give it one (the issue's "Clean"). The `CommandCatalog` walks the codons without
   instantiating anything and takes the kinds `MenuItem`, `ToolbarItem` and `Pad` that have a `class`, a `command` or a `link` (a pad: an id or a class), except a `type` of Builder, Menu, Separator, Custom or DropDownButton. On the
   running application it finds 359 commands (62 with a default shortcut, 20 routed, 79 in more than one item); this is fewer than the 385 above because that count also took the Custom and DropDownButton items and AddIns the
   host does not load.
2. **The page** (done, see the status line): list grouped by menu with a text search and the filters All/Customized/Unassigned/Conflicts, a details area with a capture box (a key chord replaces the text; `Tab` alone leaves the box; the text can also arrive by paste or automation and is checked the same way), Assign, Remove, Reset, Reassign (shown with the conflict message) and Reset all (asks first); OK writes the working copy, Cancel drops it; a routed command is shown as `built in` and cannot be edited. Verified live through DevFlow: select a row, enter `Ctrl+Shift+F9` for Clean, OK, `KeyBindings.xml` and the binding follow, a reopened page shows the row customized, a removal followed by Cancel changes nothing. Not verified: a real key chord in the capture box (locked screen), the menu text, the dialog's size on screen. Step 2a: `KeyboardShortcutsModel`, the working copy. A row is a command with its effective
   shortcut in the normal form (`Ctrl+Shift+F8`), its scope and group. *Scope*: Workbench when any item sits under `/SharpDevelop/Workbench/{MainMenu,ToolBar,Pads,Tools}`, else the control the context menu or pad toolbar
   belongs to (its path up to `/ContextMenu` or `/Toolbar`). *Conflict*: another command in the same scope has the gesture (needs Reassign, which gives the other command an explicit "none"); a Workbench gesture against a
   control-scope command is a *shadow*, a note only. Refused: text that is not a gesture, `Alt+F4`, routed commands, and a gesture a routed command has (it cannot give it up). `Commit` writes the whole working copy once and keeps override keys the catalog does not know, and entries of the file that are not gestures (a hand-edit), which the service ignores but does not erase or choke on. The group
   of a main-menu command is the menu's path segment (`Build`), not yet its translated label.
3. **Import / export, reset all, the unknown-command row**, and the gesture search.
4. **More scopes**: the editor's own commands (AvalonEdit's built-in editing actions and the add-in's `CustomCommands`), the terminal, designers. They bind inside
   controls, not through `.addin` items, so they need their own registration (a small `IKeyBindable` description) before they can appear in the same list.

## Tests

- **Unit** (`tests/OpenDevelop.Base.Tests`, no UI): command-key derivation for class, routed and pad items; `CommandCatalog` over an in-memory AddIn tree (the pattern of `AddInSuspensionTests`);
  resolution (`override`, explicit none, default, two sites of one command); `KeyBindings.xml` round trip including the unknown-key row and a future `version`; gesture parsing and display for
  the culture; conflict detection per scope, including `F2` Rename in eight context-menu paths being no conflict and Workbench vs control being shadowing; the rejected gestures.
- **Service**: `Register` / `Changed` against real `UIElement`s: the old gesture stops working, the new one runs the command, the `InputGestureText` changes, a collected owner does not leak.
- **Integration** (one method at a time): DevFlow actions `od.keybindings.set` / `reset` / `overrides` / `bindings` / `invoke <gesture>`, where `invoke` finds the `InputBinding` for a gesture on the owner and executes its command
  **by the path the key takes**, because a real key press needs the key window and a locked screen drops it; then the Settings page through the UI tree (select a row, set a gesture through the
  capture box's action, OK) and the effect on the menu text. A restart journey as for suspension: set, relaunch with the same configuration directory, the override is still applied.
- Not testable without a real key: the capture box's raw key handling; the manual check is one real chord on a machine with an unlocked screen.

## Risks and open questions

1. macOS: what `Control` in a manifest means, and the capture box's modifiers (above). Needs a look before Phase 2.
2. Routed commands stay read-only in the first version; making them overridable means removing the built-in gestures per control, which is a larger change.
3. A manifest that gives the same command different gestures on different items (none today) would be resolved by the service to one; the catalog should log it.
4. Commands built by a `Builder` (dynamic lists such as recent files or window lists) cannot be keyed; they stay as they are.
5. Several gestures per command and chords are the obvious next requests; the file format (a `<Command>` element) can take more attributes or child elements under a new `version`.
6. Scheme presets: decided and done, see "Key schemes".
