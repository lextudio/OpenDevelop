# Integrated terminal

Status: works on macOS arm64 (all 23 journeys pass locally) and is smoke-tested in CI on Windows x64 and native Windows ARM64
on the unified RID-less payload; not yet on Linux, and the macOS journeys have not yet passed on a CI runner
(issue #20, "Terminal Toolbox"), `src/AddIns/Misc/Terminal`. See "Prototype status" and "Verification by platform" below.

Goal: parity with the VS Code integrated terminal for everyday use — several terminals, split, a
shell picker — in OpenDevelop's classic toolbar-driven pad, and nothing beyond that. Not a goal: persistent sessions across restarts,
terminal profiles marketplace, shell-integration decorations, GPU rendering, remote/SSH terminals.

## What existed before this work (the survey the design started from)

- No terminal pad. `ICSharpCode.SharpDevelop.addin` defines `OutputPad` (read-only compiler output) and the
  Debugger/PackageManagement/Scripting console pads are line-oriented REPLs on a text editor: nothing
  interactive in the sense of a PTY.
- Project Browser had "Open in Terminal" (`ICSharpCode.SharpDevelop.ProjectBrowser.addin`), which launched
  an *external* terminal app. It now opens the integrated terminal through `ITerminalHost` when this
  add-in is loaded and keeps the external app as the fallback.
- `src/Libraries/AvalonDock/source/AvalonDockCodeApp/ViewModels/TerminalViewModel.cs` is a demo that
  pipes stdin/stdout of a `Process` into a `TextBox`. No PTY, no escape sequences: unusable for
  `vim`, `less`, `dotnet watch`, colours, or line editing. Do not build on it.

## Layers

The UI is the classic OpenDevelop pad: one toolbar on top, one terminal view below. No tab strip and
no side list; the toolbar's session dropdown is the only session switcher.

```text
TerminalPad (AvalonDock tool pad, Bottom)
 ├─ Toolbar          [Session ▾] [New] [shell ▾] [Split ↔] [Split ↕] [Kill] [Clear] [Find] [Copy] [Paste] [Settings]
 └─ Group            nested left/right or above/below panes (Grid + GridSplitters); one group per New, Split adds a pane
      └─ Pane        TerminalView + TerminalSession
           TerminalView      draws an immutable TerminalSnapshot, turns keys/mouse/wheel into PTY input
           TerminalSession   one shell:
             ├─ libghostty-vt terminal   (LibGhostty.Net) VT state, scrollback, key/mouse encoders
             └─ ITerminalProcess        the program and its terminal, from an ITerminalProcessStarter; the default one is
                                        PortaPtyStarter: Porta.Pty (Unix helper; ConPTY on Windows)
```

The VT state and the PTY are separate libraries behind `TerminalSession`; nothing outside that class
touches native handles.

`ITerminalProcessStarter` and `ITerminalProcess` (`src/Main/Base/Project/Src/Gui/ITerminalProcess.cs`) exist for places where the desktop's PTY is not
available. Whoever starts the IDE there registers a starter in `SD.Services`; its `Shells` then replace the detected ones. One request can bring its own
(`TerminalLaunchRequest.Starter`), for a program that something else runs, such as a debug adapter; it need not be a process, so `ProcessId` may be null.
`TerminalSessionTests` covers this with a program that is not a process.

### On-screen keyboards

- OpenAvalon opens the keyboard of a phone or tablet for a text box, and for an element whose automation peer has a text and a value that is not
  read-only. `TerminalAutomationPeer` is that for `TerminalView`; screen readers get the text on the screen through it too.
- The keyboard types through `OnTextInput`, one UTF-16 unit at a time, so `TypeText` joins the halves of an emoji. (Android's own shell, mksh, drops
  emoji at its prompt; other programs show them.) An input method such as pinyin sends the text once it is chosen.
- `TerminalKeyBar` has the keys such a keyboard lacks. It is shown on Android and iOS only. Ctrl and Alt wait for the next key, from the row or the
  keyboard. Its keys must not take the focus: the keyboard would close. `od.terminal.key-bar` drives it on every platform.

### Build vs. reuse

Decision: do not write a VT emulator, and do not write a PTY layer.

- VT state: `LibGhostty.Net` (NuGet, third-party wrapper of Ghostty's `libghostty-vt` C ABI), low-level
  `GhosttyNativeLibrary` API (`IntPtr` handles): `TerminalNew/Write/Resize`, render state (row iterator,
  row cells, style/colour), key/mouse/paste encoders, title, alternate-screen query, write-back callback.
- PTY: `Porta.Pty` (`PtyProvider.SpawnAsync` → `ReaderStream`/`WriterStream`, `Resize`, `Kill`,
  `ProcessExited`). NOT LibGhostty.Net's own PTY half: its 1.0.2 `Resize` writes a garbage winsize on
  macOS arm64 (`stty size` after `Resize(96, 7)` printed `59120 27655`; zsh then thinks the terminal is
  tens of thousands of columns wide and its prompt-fill blanks the screen). Porta.Pty returned `7 96`.

Both are hidden behind `TerminalSession`, so either can be swapped (managed fallback: `XTerm.NET`).
Rendering is ours: `TerminalView`, a WPF `FrameworkElement` that draws the cells of a snapshot.

Rejected: embedding xterm.js (web runtime), `alacritty_terminal`/`wezterm-term` (Rust, no C ABI),
`VirtualTerminal` (WPF backend is Windows-only), godot-xterm as used by SharpIDE (Godot-only).

#### Initial spike (console app, before the add-in)

A console app (`LibGhostty.Net` 1.0.2, net10.0, `-r osx-arm64`) started `/bin/zsh -c ...` in a 60x8
PTY, fed the bytes into a Ghostty terminal and read the grid back through the render state:

- Text, SGR foreground (`\e[31m`, `\e[1;32m` resolved to palette RGB), PTY size (`stty size` = `8 60`),
  and exit code all correct. PTY and native `libghostty-vt.dylib` load fine on osx-arm64.
- `$TERM` was empty: the host must set `TERM=xterm-256color` itself (already listed under Environment).
- Not yet exercised: key/mouse encoders, `vim`/alt screen, scrollback viewport, resize while running,
  the write-back callback (`TerminalOptionWritePty`, needed for device-attribute replies), wide
  characters, rendering speed.

The IDE uses `LibGhostty.Net` 1.2.0 of the lextudio fork: the official `libghostty-vt` 1.1.0 for win-x64, win-arm64, osx-arm64,
linux-x64, linux-arm64, android-arm64 and android-x64, and a static library for iOS devices. A new version also needs its SHA-512 in `.github/ci/verify-terminal-assets.ps1`.

Known gaps in the package (1.0.2):
- The upstream 1.0.2 had no `win-arm64` native assets. Resolved: the lextudio fork of `LibGhostty.Net` 1.0.2 (GitHub
  Packages, `941c5a00e6`) carries win-x64, win-arm64 and osx-arm64 natives, so one version serves every RID and no
  managed fallback is needed. Native Windows ARM64 passed in CI with it (see "Verification by platform").
- Building without a RID on macOS fails (`MSB3030`: it copies `build/native/runtimes/x64/OpenConsole.exe`
  which is not in the package). Set a `RuntimeIdentifier`, or exclude the Windows assets, in the add-in
  project; check how our `dist.ps1` payloads handle per-RID native assets.
- Third-party, young, and tracks an upstream whose C API was "early testing quality" when announced.
  Pin the version and keep the fallback.

## Prototype status (macOS arm64, 2026-10-23)

Files: `src/AddIns/Misc/Terminal/Project/` — `Terminal.addin` (pad, toolbar, autostart), `TerminalPad`
(AddInTree shim, same shape as Debugger's `ConsolePad`), `TerminalPaneModel` (`ToolPaneModel`: toolbar +
groups of panes), `TerminalSession` (Porta.Pty + libghostty-vt: snapshots, key encoder), `TerminalView`
(drawing, key input), `TerminalKeys` (WPF `Key` → libghostty key), `TerminalSessionComboBox` and
`TerminalNewShellButton` (toolbar `Custom` items), `TerminalShells` (detection, default shell in
`SD.PropertyService` key `Terminal.DefaultShell`), `TerminalSettings` (font family, font size,
scrollback lines and visual bell) and
`TerminalOptions` (Tools > Options > Terminal page, also the toolbar's settings button), `TerminalCommands`, `TerminalDevFlowActions`. Icons `Console`, `Add`, `Delete`,
`SplitWindowHorizontal` and `SplitScreenVertically` were copied into
`ICSharpCode.Core.Presentation/Resources/VS2026/`.

Model: a *pane* is one shell + one `TerminalView`; a *group* is a nested split tree. New terminal =
a group of one; either Split adds another pane beside or below the active pane (same shell); Kill
removes the active pane and collapses its now-unneeded split. The session combo lists every pane,
`(split)` marks panes that share a group.

Toolbar today: session combo, New, shell drop-down (installed shells; "Default Shell" submenu), horizontal
and vertical Split,
Kill, Clear, Find, Copy, Paste, Settings (opens the Options dialog; the Terminal page is under the
IDE options). View menu: Terminal (Ctrl+`), New Terminal (Ctrl+Shift+`), Next/Previous Terminal and Rename Terminal....
Project Browser "Open in Terminal" opens the integrated terminal in that folder through
`ITerminalHost` (Base interface, registered by the add-in; external terminal app if the add-in is not
loaded). DevFlow: `od.terminal.new|split|
activate|send|key|mouse|wheel|click|scroll|select|copy|paste|shells|settings|text|list|kill`; host side
`od.project-browser.open-terminal`. Integration test: `TerminalPadTests` (23 tests, macOS; run with the xUnit v3 runner from `tests/OpenDevelop.IntegrationTests/TESTING.md`).

Verified live (the journey above, plus the UI tree):
- zsh/sh login shells start at the laid-out size; text, SGR colours, `$TERM`, `stty size`
  (`7 96` after the view resized the PTY), window title (OSC 0/2) and `ls` output are correct.
- Keys go through `TerminalView.HandleKey` and libghostty's encoder (what `OnKeyDown` calls): Up, F5,
  Shift+Tab, Alt+X (ESC prefix added by us, libghostty leaves Option composing on macOS), Up under
  DECCKM (`ESC O A`), Ctrl+C interrupting `sleep` (exit 130); plain text keys are left to text input.
- `vim -u NONE`: alternate screen shown and restored on `:q`.
- Wide characters: `AB你好C` stays `AB你好C` (the right half of a wide character is a spacer cell with no
  text; the view draws a wide character on its own so its two cells stay aligned).
- Scrollback: `seq 1 200` is kept (`scrollback.total > rows`), scrolling back moves the viewport, any key
  returns to the bottom. Selection (by cell range) returns the text without trailing blanks; Copy puts
  exactly the selection on the clipboard (nothing is copied without one).
- Paste: plain text is sent with CR newlines; after the program enables DECSET 2004 (tracked by watching
  the output, libghostty has no mode query) it is wrapped in `ESC[200~ ... ESC[201~`.
- Menu and shell list: View > New Terminal adds a terminal; `/etc/shells` and `$SHELL` are offered, the
  stored default decides what a plain New Terminal starts; Project Browser "Open in Terminal" on a project
  node opens the integrated terminal in the project folder (`echo $PWD` shows it).
- Mouse reporting: after a program enables it (DECSET 1000 + SGR 1006) press/release/wheel arrive as
  `ESC[<0;6;3M`, `...m`, `ESC[<64;6;3M` for the cell (1-based); before that the event goes nowhere. While a
  program tracks the mouse the view neither selects nor scrolls (hold Shift to select, as in xterm). The middle and
  the right button are reported the same way (`ESC[<1;...` and `ESC[<2;...`), so the right-click menu needs Shift then.
- Scrollback paging: Shift+PageUp/PageDown scroll by a screen less one row, Shift+Home/End jump to the top/bottom of the scrollback (not on the alternate screen, where the program gets the key).
- Alternate screen: the wheel sends arrow keys (xterm "alternate scroll"; `less` moves 3 lines per
  notch). Double click selects a word, triple click the line.
- Copy: a long line the terminal wrapped is copied as one line (libghostty marks continuation rows), with
  no newline and no trimming at the wrap.
- Settings: a bigger font means fewer columns in the same pad and the shell is told (`stty size`);
  scrollback 0 keeps no history, 2000 keeps it. libghostty limits scrollback in *bytes* (rounded up to
  pages), so the line count is converted at about 16 bytes per cell and is approximate.
- Split: panes can be arranged left/right or above/below, including nested combinations. Each pane has
  its share of the available width or height and an independent shell; the combo lists them and
  activating one routes input; killing one leaves its sibling.

Not verified / not done: actual pixels (no screenshot taken); the other journeys drive the view's handlers through DevFlow (`HandleKey`, `HandleLeftDown/Up`,
`HandleWheel`, `ReportMouse`, `SelectRange`, `Paste`) while one journey each uses real left-button, right-button, wheel and keyboard input (see Testing); the options page UI and the entries inside the combo's drop-down
(only their data is tested; the arrow, a shell menu entry and the combo are clicked for real), the draggable splitter between split panes (a `GridSplitter`, never
dragged), the View menu shortcuts (commands are invoked through `od.menu.invoke`), Linux. Windows and win-arm64 are covered only by the
small cross-platform journey, not by the macOS journeys above (see "Verification by platform").

Pitfalls found (keep):
- Start the PTY near its final size. The view has no size before its first layout; the fit maths gave
  2x1 and a shell started that small was mangled by the later resize reflow. `TerminalView.IsLaidOut`
  guards it and a new pane starts from the active pane's size.
- "Open in Terminal" on a *project* node did nothing before: the node's path is the .csproj file, so
  `Directory.Exists` failed and the command returned silently (file and folder nodes were fine). It now
  uses the project's directory (`ProjectBrowserControllerBase.OpenTerminal`).
- libghostty's `MaxScrollback` is bytes, not lines. Passing a line count made every terminal keep the same
  few hundred lines whatever the setting was (found when a 40-line setting still kept 503).
- A big `dotnet run` of the integration project can look hung: the first test that opens a solution runs
  msbuild for a while, and a fixture start can stall once ("DevFlow agent did not respond within 2
  minutes"); one retry passed. Run it in the background and wait for the summary.
- libghostty renumbers and reshapes its options between versions, and an old number or value type is not refused: it does something
  else or crashes. Take the numbers from the binding (`G.TerminalOptionBell`, `G.TerminalOptionColorPalette`), never literals. The
  palette option takes 256 RGB triples. In 1.1.0 the code points of a cell come through `RowCellsGetGraphemes`; the raw-pointer
  call of 1.0.3 crashes.
- Porta.Pty loads `libporta_pty` from the add-in DLL's directory only, but NuGet leaves it under
  `runtimes/<rid>/native/`; `PortaPtyStarter` installs a `NativeLibrary.SetDllImportResolver` on
  Unix only. On Windows Porta.Pty owns that resolver for `conpty.dll`; a second registration makes
  `PseudoConsole`'s static constructor fail.
- Porta.Pty's transitive staging target cannot distinguish LibGhostty.Net's `conpty.dll` from the
  official ConPTY package and derives a nonexistent `OpenConsole.exe` path. Terminal disables that
  target and stages LibGhostty's matching host in `x64/` or `arm64/`, beside the deployed add-in assets (win-arm64
  assets now exist in the fork). A RID build puts `conpty.dll` in the add-in root and the host in `x64/` or `arm64/`. The
  unified Windows payload is built without a RID, where the natives keep `runtimes/win-<rid>/native/` and Porta.Pty looks
  for the host in a per-architecture folder beside each `conpty.dll`; without it Porta.Pty silently falls back to the
  in-box conhost. `Terminal.csproj` now stages `runtimes/win-x64/native/x64/OpenConsole.exe` and
  `runtimes/win-arm64/native/arm64/OpenConsole.exe` for a RID-less build. The CI journey starts a shell from that layout
  on x64 and ARM64 and asserts that a staged `OpenConsole.exe` is the running host, so the fallback would now fail the
  journey instead of going unnoticed; see "Verification by platform".
- The host shell must be rebuilt (`ICSharpCode.Core.Presentation` embeds the icons) before new icons
  resolve; the add-in alone is not enough. Use one SDK (Homebrew) for both builds.
- xUnit's `Assert.DoesNotContain(string, string)` compares by culture: with ICU an ESC character is
  "empty", so every string contains it. Pass `StringComparison.Ordinal` when asserting on terminal text.
- A custom toolbar item (`type="Custom"`) is constructed while the toolbar is built, i.e. inside the
  model's constructor: the model must publish `Instance` first. LibreWPF does not walk `BaseType` for
  implicit styles, so a `ComboBox` subclass pins the themed style on `Loaded`.

## Behaviour as built

Everything below is reachable from the toolbar, the View menu or keys; the same commands back the
DevFlow actions. Icons are `Icons.16x16.<Icon>` from the VS 2026 image library
(`Resources/VS2026/<Icon>/<Icon>_16x.xaml`; the library has no terminal glyph, `Console` is the closest
and is also the pad icon).

| Toolbar item | Behaviour | Icon |
|---|---|---|
| Session dropdown | lists every terminal ("1: <OSC title or shell>", `(split)` for panes sharing a group); selecting one activates its pane | (combo) |
| New | new terminal with the default shell in the solution folder (else home) | `Add` |
| Shell arrow beside New | menu of installed shells (macOS/Linux: `$SHELL` and `/etc/shells`; Windows: pwsh, powershell, `ComSpec`, Git bash, wsl) that starts one, and a checkable "Default Shell" submenu | (text) |
| Split left/right | another shell (same shell as the active one) beside the active pane, in the same group, starting in the directory the active shell is in now, with a draggable divider | `SplitWindowHorizontal` |
| Split above/below | another shell (same shell as the active one) below the active pane, in the same group, starting in the directory the active shell is in now, with a draggable divider | `SplitScreenVertically` |
| Kill | kills the active pane's shell and removes the pane (a new terminal starts if none is left) | `Delete` |
| Clear | clears screen and scrollback and redraws the prompt | `ClearWindowContent` |
| Copy / Paste | selection to clipboard / paste (bracketed when the program asked for it) | `Copy`, `Paste` |
| Settings | opens the Options dialog (Terminal page: default shell, font size, scrollback lines) | `Settings` |

View menu: Terminal (Ctrl+`), New Terminal (Ctrl+Shift+`), Next Terminal and Previous Terminal (they wrap
around the session list) and Rename Terminal... (an input box; an empty name restores the shell's own
title). A pane whose shell ended shows "[Process exited with code N]" and any key other than a bare
modifier closes it. Cmd/Ctrl+Shift+C and V copy and paste in the terminal. Scrollback defaults to 10 000 lines (approximate, see pitfalls) and the PTY follows the
view's size.

Colours follow the IDE theme: the default background and foreground are the theme's
`ToolWindowBackground` and `Foreground` brushes, and the 16 ANSI colours are VS Code's dark or light set
(dark when the background's luminance is below one half); the rest of the 256-colour palette is the
standard xterm cube and grey ramp. A new terminal starts with the current colours, and a theme change is
noticed by each view within about a second (a timer compares the colours, the add-in cannot subscribe to
the host's theme event) and recolours open terminals, text already on screen included.

The shell's current directory is asked of the operating system (macOS `proc_pidinfo`, Linux
`/proc/<pid>/cwd`), so it is right after a plain `cd` whatever the shell is and needs no shell integration;
on Windows, and for an ended shell, the start folder is used instead. Split and link resolution use it.

Dropping files on the terminal pastes their paths, quoted for the shell (single quotes for sh/bash/zsh with
an embedded `'` written `'\''`, doubled single quotes for PowerShell, double quotes for cmd) and separated by
spaces with a trailing space; dropped text is pasted as it is (bracketed when the program asked for it).
Zoom: Ctrl+wheel and Cmd/Ctrl+Shift with `=`, `-`, `0` change the font size by a point or reset it to 13;
the size is the same setting the Options page edits, so it persists and applies to every terminal.

Bell: a BEL from a program (`printf '\a'`, a build script's last line) makes the terminal flash for 180 ms,
unless "Flash the terminal when a program rings the bell" is off in the Options page; it is still counted.
The BEL that ends an OSC sequence (a title change) is not a bell: libghostty's bell callback does not
report it. There is no sound.

Font: the Options page has a font family (a WPF family list, comma separated, the first installed one wins;
blank means the default `Menlo, Consolas, DejaVu Sans Mono, Courier New`) next to the size; both apply to open
terminals at once. A proportional family works but looks wrong (every cell is as wide as an "M").

Cursor: a focused terminal draws the shape the program asked for (DECSCUSR): a solid block with the
character under it in the background colour, a 2 px bar, or a 2 px underline; an unfocused terminal draws a
hollow box whatever was asked, and DECTCEM (hide/show cursor) is honoured. Blinking is not drawn: the
request is read but the cursor stays steady.

macOS editing keys (VS Code's terminal has the same defaults): Option+Left/Right move by word (ESC b / ESC f),
Option+Backspace/Delete delete a word (ESC DEL / ESC d), Cmd+Left/Right go to the start/end of the line
(Ctrl+A / Ctrl+E), Cmd+Backspace/Delete delete to the start/end of the line (Ctrl+U / Ctrl+K), Cmd+A selects the whole screen like the menu's Select All, and Cmd+K clears the screen and scrollback like the Clear menu entry. libghostty
would send xterm's modified-arrow sequences for the Option+arrows, which readline in zsh/bash does not bind
by default. Only with exactly that one modifier, and only on macOS.

Send to Terminal (Edit menu and the editor's right-click menu, enabled while an editor is active): the
editor's selection, or the line the caret is on when nothing is selected, is pasted into the active
terminal (as Paste does: bracketed when the program asked for it, newlines as Enter) and Enter is pressed;
the pad is shown, and a terminal is started if there is none. The keyboard stays in the editor. Blank
text is not sent.

Right-click menu: Copy (disabled without a selection), Paste, Select All (the visible screen), Clear, Find...,
and Open Link / Open File when the click is on a link. It is not shown while a program tracks the mouse
unless Shift is held (then the program does not get the click, as for selection). On a touch screen a long press opens
it, also while a program tracks the mouse; that program has seen a left click by then.

Links: holding Ctrl (Cmd on macOS) over a URL or a file reference underlines it and shows a hand;
Ctrl/Cmd+click follows it. Recognised: `https://...` (trailing punctuation and unbalanced `)` dropped),
`path:line[:col]`, `path(line[,col])` (MSBuild style), absolute/`~/`/relative paths containing a
separator, Windows drive paths, and a bare `name.ext` only with a line number. A reference is a link only
if the file exists: relative paths are tried against the shell's current directory, the solution
folder and every project folder. A file opens
in the editor at the line and column (`SD.FileService.JumpToFilePosition`), a URL in the system browser
(http/https only). Links are searched per screen row, so a reference wrapped over two rows is not found.
While a program tracks the mouse, links are off (like selection). Resolving a reference stats the file under
every base folder, so results (hits and misses) are remembered for two seconds.

Find: the toolbar's Find button, Cmd+F and Ctrl+Shift+F (while the terminal has the keyboard) open a find
bar under the toolbar: typing searches, Enter/Shift+Enter go to the next/previous match (wrapping, the
match is scrolled to the middle of the viewport and shown in orange, the others in yellow), `Aa` matches
case, Esc closes it and clears the highlights. Typing waits 250 ms for a pause before searching (a search
pages through the whole scrollback: about 0.2 s for 12 000 lines on a 7-row pad), Enter searches at once. The search covers the screen and the whole scrollback: the
session pages the viewport through it under its lock and puts the viewport back, so a search alone never
moves the view. A match lies within one row (it cannot span a wrapped line), and the results are those of
the last search: output that arrives later is not marked until the query changes or Enter is pressed.

Design intent that is **not built yet**: shell-integration cwd tracking.

Shutdown needs no sweep: with `sleep 4322 &` running in a terminal, killing the pane, and also
terminating (SIGTERM) or killing (SIGKILL) the whole IDE, left no child behind on macOS, because the
kernel hangs up the PTY. A program that deliberately ignores SIGHUP (`nohup`) would survive; that is
not handled. Not checked on Windows.

## Integration points

- Add-in: `src/AddIns/Misc/Terminal/` with its own `.addin` registering the pad
  (`<Pad id="TerminalPad" defaultPosition="Bottom, Hidden" .../>`), the toolbar, the View menu items and
  the Options page. It stays out of `Base`; the shell reaches it through `ITerminalHost`.
- Preferences: `Terminal` options page (default shell, font size, scrollback lines).
- Environment: the IDE's environment, plus `TERM=xterm-256color`, `COLORTERM=truecolor`,
  `TERM_PROGRAM=OpenDevelop`, and `LANG=en_US.UTF-8` if unset on non-Windows.

## Testing

Integration only (`tests/OpenDevelop.IntegrationTests/TerminalPadTests.cs`, 23 tests, DevFlow
actions, plus one journey with real OS input): shells, size and alternate screen, keys, horizontal and vertical/nested split; wide text, scrollback,
selection, wrapped copy, bracketed paste; View menu, Project Browser "Open in Terminal", shell list;
mouse reporting, alternate-screen wheel, word and line selection; settings; cycling, renaming and the
end of a shell; IDE theme colours; links; find; the shell's current directory; the right-click menu; dropped files; zoom; Send to Terminal; the macOS editing keys; the cursor; the font family; the bell; real input (`od.terminal.screen-point` gives a cell's screen position): click focus, drag, double and triple click selection, and Ctrl+click on a link with a real held Ctrl key (each gesture waits out the double-click interval, or the OS merges it into the previous click count). Toolbar: `TerminalPad_ToolbarWorksWithRealClicks` clicks the shell arrow, a shell in its menu and the terminal combo for real (`od.terminal.toolbar` gives their screen centres, including the menu entries'). A popup entry must be hovered before it is clicked: a click straight at an entry's `PointToScreen` centre landed on the main window beneath, because the popup is its own native window (measured with `CGWindowListCopyWindowInfo`: at the reported position) that only takes the click once the pointer has moved onto it. The arrow's first click now and then never reaches the button (no mouse-down is recorded), so the journey clicks it up to three times. A real right-button press and release (DevFlow `press`/`release` with `button: right`) opens the context menu, observed through `od.terminal.menu-state` because a popup is not in the UI tree (`TerminalPad_OpensItsMenuOnARealRightClick`). DevFlow has no wheel, so `TerminalPad_ScrollsOnARealWheelEvent` moves the pointer over a cell with DevFlow `move` and posts a real scroll-wheel event through Quartz Event Services (`MacWheel`). Real typing (`TerminalPad_TakesRealKeyboardInput`) first selects the ABC layout through the Text Input Sources API (`MacInputSource`), because an active Pinyin input method composes letters before the app sees them (`echo ` arrived as two Chinese characters); it restores the previous source afterwards, so it briefly changes the machine's input source, and a machine with neither ABC nor U.S. enabled fails it. The latest recorded macOS arm64 run passed; rerun the suite before treating a different worktree or payload as verified. There are no unit tests of
the engine on its own.

## Verification by platform

| Platform | What ran | Result |
|---|---|---|
| Windows x64 | `TerminalCrossPlatformTests` (about 40 s): show the pad, detect shells, new terminal, `echo` rendered on screen, left/right split, vertical split nested to three panes, kill | passed in the Terminal-only workflow from 2026-10-23 through `72419767b`, and again in `ci.yml` on the unified RID-less payload unpacked from the build archive (runs `40273919025` and `40328842641`) |
| Windows ARM64 (native `windows-11-arm`, RID `win-arm64`, process Arm64) | same journey | passed in the Terminal-only workflow from `ea4a61318b`, and in `ci.yml` on the payload built on x64 (same runs) |
| macOS arm64, local | all 23 `TerminalPadTests`, including real clicks, wheel and keyboard | pass with the fixed `ProGPU.Backend` and `PresentationCore` (see "macOS crashes" below), from the CI-published preview.69 packages; the real-input tests need an unlocked screen |
| macOS arm64, CI | `terminal-macos-integration` (`TerminalPadTests` with `cliclick`) | **has never run a test.** The 2026-10-26 attempt died unpacking the workspace archive (`truncated gzip input` on `libprogpu_native_dawn.dylib`), and both reruns were cancelled after 15 minutes without a runner (`The job was not acquired by Runner of type hosted`; GitHub warns about macOS arm64 capacity). Earlier runs were red before the fixes: 23 of 23 failed on 2026-10-26, 11 of 23 on 2026-10-24 |
| Linux | none | paused in `a00a31a90e`, never verified |

What this establishes: ConPTY start-up, Windows shell detection, the win-arm64 native chain and nested splits work on real
runners, and the Windows payload that serves both architectures starts the shell. Since `c6bd809b08` the journey also
asserts which console host is running: a Terminal whose `OpenConsole.exe` is missing still renders, because Porta.Pty falls
back to the in-box conhost, so the journey lists the `OpenConsole` and `conhost` processes and requires one whose path is
under `AddIns/Misc/Terminal`. It passed that way on both Windows lanes (run `40328842641`). What this does not establish:
the rest of the macOS journeys (selection, mouse reporting, find, links, drop, zoom, real input) have never run on Windows
or Linux, POSIX programs (`vim`, `less`) cannot be used there, and the Windows lanes never exercise the macOS-only paths.

The real-input journeys (`ScrollsOnARealWheelEvent`, `TakesRealKeyboardInput`, `TakesRealPointerInput_ForSelectionAndLinks`,
`ToolbarWorksWithRealClicks`, `OpensItsMenuOnARealRightClick`) post OS events, so a locked screen makes all of them fail
with "input did not arrive" and no exception; check `CGSSessionScreenIsLocked` before reading anything into a red run.
`TakesRealPointerInput_ForSelectionAndLinks` also depends on the OS counting a triple click and failed twice inside a full
run while passing alone three times.

### macOS crashes found on 2026-10-26 (both outside this add-in)

Both ended the IDE process on macOS, and the add-in's own code was not at fault:

- **Opening any `Popup` or `ContextMenu`** threw `The owned Cocoa popup identity changed` from
  `ProGPU.Backend`'s `CocoaOwnedPopupSurface.Enter()`. After the owned panel is shown AppKit reports its `styleMask` as 0,
  and `OwnedOperations.IsCurrent` required the creation-time `0x80`. Fixed in `lextudio/ProGPU` PR 1 (`dbba4a631`);
  reported upstream as `wieslawsoltes/ProGPU#401`, where the same check is still present.
- **Measuring a glyph the typeface lacks** (the `▾` on the shell arrow, the find bar's `▲ ▼ ✕`; Arial has no U+25BE) threw
  `Portable text that requires native shaping needs a registered text formatting provider`: in Display mode the registered
  provider is not a Display provider, so the line goes to `SimpleTextLine`, which declined the run with nothing to fall back
  to. Fixed in `lextudio/LibreWPF` PR 1 (`184caccee`) by falling back to another system typeface for the missing characters.
  Windows never hits it because Line Services does the composite-font fallback.

Both fixes were verified together with the add-in unchanged. Characters as toolbar and find-bar button content therefore
work, but they are the only text-shaped icons in the add-in; an icon from the VS 2026 library would not depend on font
fallback at all.

## Phasing

1. Spike: PTY + VT round trip. Done.
2. Pad with toolbar, sessions, split, selection, mouse, settings, Project Browser switch-over, DevFlow
   actions and journeys. Done on macOS arm64.
3. Windows x64 and native Windows ARM64: smoke journey passed in CI on the unified payload; macOS: all 23 journeys pass
   locally (see "Verification by platform"). Still open: the not-built list above, the macOS journeys on a CI runner,
   asserting that the out-of-band ConPTY is the one in use, and Linux.

## Open questions

- Windows RID-less layout: the unified payload is built without a RuntimeIdentifier and both `OpenConsole.exe` hosts are
  staged beside their `conpty.dll`. The smoke journey starts a shell from that layout on x64 and ARM64, finds
  `ghostty-vt.dll` under `runtimes/win-<rid>/native/`, and (`c6bd809b08`) asserts that a staged `OpenConsole.exe` is the
  running console host rather than the in-box conhost. It judges by process path, not by parent process, so it does not
  depend on how ConPTY parents its host.
- Frame rate of a full-screen redraw (`vim`, `top`): it has not been measured.
