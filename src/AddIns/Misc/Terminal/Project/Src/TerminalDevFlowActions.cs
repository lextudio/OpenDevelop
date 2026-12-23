using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.SharpDevelop;
using LeXtudio.DevFlow.Agent.Core;
using G = LibGhostty.GhosttyNativeLibrary;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace OpenDevelop.Terminal
{
	[DevFlowUIThread]
	public static class TerminalDevFlowActions
	{
		[DevFlowAction("od.terminal.font-runs", Description = "Report the active terminal's text font sources")]
		public static string FontRuns()
		{
			var view = Pad()?.View;
			if (view == null) return JsonSerializer.Serialize(new { success = false, error = "No terminal view" });
			var visual = new DrawingVisual();
			var face = view.TextTypeface;
			using (var dc = visual.RenderOpen())
				TerminalTextRenderer.Draw(dc, "A中B", new Point(), CellFlags.None, face, face, face, face, TerminalSettings.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(view).PixelsPerDip);
			var runs = new List<string>();
			void Walk(Drawing drawing) {
				if (drawing is GlyphRunDrawing run) runs.Add(run.GlyphRun.GlyphTypeface.FontUri.LocalPath);
				if (drawing is DrawingGroup group) foreach (var child in group.Children) Walk(child);
			}
			Walk(visual.Drawing);
			return JsonSerializer.Serialize(new { success = true, selected = TerminalSettings.FontFamily, rendered = face.FontFamily.Source, runs });
		}
		[DevFlowAction("od.terminal.dpi-probe", Description = "Measure a detached terminal view before and after a simulated DPI change")]
		public static string DpiProbe()
		{
			var view = new TerminalView();
			try {
				VisualTreeHelper.SetRootDpi(view, new DpiScale(1, 1));
				int before = view.CellMeasureCount;
				double width = view.CellWidth, height = view.CellHeight;
				VisualTreeHelper.SetRootDpi(view, new DpiScale(2, 2));
				return JsonSerializer.Serialize(new {
					success = true, before, after = view.CellMeasureCount,
					beforeWidth = width, beforeHeight = height, width = view.CellWidth, height = view.CellHeight,
					dpi = VisualTreeHelper.GetDpi(view).PixelsPerDip
				});
			} finally {
				view.Dispose();
			}
		}

		[DevFlowAction("od.terminal.pixel-resize-probe", Description = "Check pixel-only resize and restore the active session's original cell size")]
		public static string PixelResizeProbe()
		{
			var session = Pad()?.Active;
			if (session == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			var original = session.CellPixelState;
			if (original.width < 1 || original.height < 1)
				return JsonSerializer.Serialize(new { success = false, error = "Terminal has not been fitted" });
			int columns = session.Columns, rows = session.Rows;
			try {
				session.Resize(columns, rows, original.width, original.height);
				var unchanged = session.CellPixelState;
				session.Resize(columns, rows, original.width + 1, original.height);
				var changed = session.CellPixelState;
				session.Resize(columns, rows, original.width + 1, original.height);
				var repeated = session.CellPixelState;
				return JsonSerializer.Serialize(new { success = true, columns, rows, finalColumns = session.Columns, finalRows = session.Rows,
					originalWidth = original.width, changedWidth = changed.width,
					before = original.revision, unchanged = unchanged.revision, changed = changed.revision, repeated = repeated.revision });
			} finally {
				session.Resize(columns, rows, original.width, original.height);
			}
		}

		static TerminalPaneModel Pad()
		{
			if (TerminalPaneModel.Current == null) {
				TerminalWorkspace.ShowAsync().FireAndForget();
				TerminalPaneModel.Instance.EnsureSession();
			}
			return TerminalPaneModel.Instance;
		}

		[DevFlowAction("od.terminal.new", Description = "Open the Terminal pad and start a new shell (optional absolute shell path); returns the session index")]
		public static async Task<string> New(string shell = "")
		{
			var pad = Pad();
			if (pad == null)
				return JsonSerializer.Serialize(new { success = false, error = "Terminal pad is not available" });
			if (!string.IsNullOrEmpty(shell) && !TerminalShells.Exists(shell))
				return JsonSerializer.Serialize(new { success = false, error = "No such shell: " + shell });
			try {
				return Describe(pad, await pad.NewSessionAsync(string.IsNullOrEmpty(shell) ? null : shell));
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = "Could not start the shell: " + ex.Message });
			}
		}

		[DevFlowAction("od.terminal.launch", Description = "Start a terminal through ITerminalHost with an executable, JSON argument array, one environment key/value and a custom title; returns the active session")]
		public static async Task<string> Launch(string executable, string argumentsJson = "[]", string environmentKey = "", string environmentValue = "", string title = "", string workingDirectory = "", string sessionKey = "")
		{
			var host = SD.Services.GetService(typeof(ICSharpCode.SharpDevelop.Gui.ITerminalHost)) as ICSharpCode.SharpDevelop.Gui.ITerminalHost;
			if (host == null)
				return JsonSerializer.Serialize(new { success = false, error = "Terminal host is unavailable" });
			try {
				var arguments = JsonSerializer.Deserialize<string[]>(argumentsJson) ?? Array.Empty<string>();
				var environment = string.IsNullOrEmpty(environmentKey) ? new Dictionary<string, string>() : new Dictionary<string, string> { [environmentKey] = environmentValue };
				await host.OpenTerminalAsync(new ICSharpCode.SharpDevelop.Gui.TerminalLaunchRequest { Executable = executable, Arguments = arguments, Environment = environment, Title = title, WorkingDirectory = workingDirectory, SessionKey = sessionKey });
				var pad = Pad();
				return pad?.ActivePane == null ? JsonSerializer.Serialize(new { success = false, error = "Terminal pad did not expose the launched session" }) : Describe(pad, pad.ActivePane);
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = "Could not launch terminal: " + ex.Message });
			}
		}

		[DevFlowAction("od.terminal.shells", Description = "The shells the New Terminal drop-down offers (full paths) and the default one; a non-empty makeDefault (a path from that list) first stores it as the default shell")]
		public static string Shells(string makeDefault = "")
		{
			var shells = TerminalShells.Detect();
			if (!string.IsNullOrEmpty(makeDefault)) {
				if (!shells.Contains(makeDefault, StringComparer.OrdinalIgnoreCase))
					return JsonSerializer.Serialize(new { success = false, error = "Not a detected shell: " + makeDefault });
				TerminalShells.Default = makeDefault;
			}
			return JsonSerializer.Serialize(new { success = true, shells, @default = TerminalShells.Default });
		}

		[DevFlowAction("od.terminal.split", Description = "Split the active terminal: a new shell (same shell as the active one) beside it in the same group; returns the new pane")]
		public static async Task<string> Split()
		{
			var pad = Pad();
			if (pad == null)
				return JsonSerializer.Serialize(new { success = false, error = "Terminal pad is not available" });
			try {
				return Describe(pad, await pad.SplitActiveAsync());
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = "Could not start the shell: " + ex.Message });
			}
		}

		[DevFlowAction("od.terminal.split-vertical", Description = "Split the active terminal above and below: a new shell (same shell as the active one) starts beneath it in the same group; returns the new pane")]
		public static async Task<string> SplitVertical()
		{
			var pad = Pad();
			if (pad == null)
				return JsonSerializer.Serialize(new { success = false, error = "Terminal pad is not available" });
			try {
				return Describe(pad, await pad.SplitActiveAsync(TerminalSplitOrientation.Vertical));
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = "Could not start the shell: " + ex.Message });
			}
		}

		[DevFlowAction("od.terminal.rename", Description = "Name the active terminal (empty restores the shell's own title), as the Rename Terminal command does after its input box; returns the new list labels")]
		public static string Rename(string name)
		{
			var pad = Pad();
			if (pad?.ActivePane == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			pad.RenameActive(name);
			return JsonSerializer.Serialize(new { success = true, labels = pad.Labels() });
		}

		[DevFlowAction("od.terminal.activate", Description = "Make the terminal at the given index (as listed by od.terminal.list) the active one")]
		public static string Activate(int index)
		{
			var pad = Pad();
			if (pad == null || index < 0 || index >= pad.Panes.Count())
				return JsonSerializer.Serialize(new { success = false, error = "No such terminal" });
			pad.ActivateIndex(index);
			return JsonSerializer.Serialize(new { success = true, active = pad.ActiveIndex });
		}

		static string Describe(TerminalPaneModel pad, TerminalPane pane)
			=> JsonSerializer.Serialize(new { success = true, index = pad.Panes.ToList().IndexOf(pane), group = pad.GroupIndexOf(pane), pid = pane.Session.Pid, shell = pane.Session.ShellName, columns = pane.Session.Columns, rows = pane.Session.Rows });

		[DevFlowAction("od.terminal.send", Description = "Write raw text to the active terminal's PTY (use \\r for Enter)")]
		public static string Send(string text)
		{
			var session = Pad()?.Active;
			if (session == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			session.Send(text ?? "");
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.terminal.key", Description = "Press a key in the active terminal exactly as the view's key handler does: a WPF Key name (Up, F5, A, Enter...) plus optional comma-separated modifiers (ctrl, alt, shift); returns whether the terminal took the key")]
		public static string PressKey(string key, string modifiers = "")
		{
			var pad = Pad();
			if (pad?.Active == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			if (!Enum.TryParse<System.Windows.Input.Key>(key, true, out var parsed))
				return JsonSerializer.Serialize(new { success = false, error = "Unknown key " + key });
			if (!TryParseModifiers(modifiers, out var mods, out var modifierError))
				return JsonSerializer.Serialize(new { success = false, error = modifierError });
			return JsonSerializer.Serialize(new { success = true, handled = pad.View?.HandleKey(parsed, mods) ?? false });
		}

		[DevFlowAction("od.terminal.key-bar", Description = "The row of keys for on-screen keyboards (shown on phones and tablets only, usable here everywhere): taps the key with that WPF Key name (Escape, LeftCtrl, Left...; empty taps none), then types text as the keyboard would; returns whether the row is shown and which modifiers wait for the next key")]
		public static string PressKeyBar(string key = "", string text = "")
		{
			var pad = Pad();
			if (pad?.View == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			if (!string.IsNullOrEmpty(key) && !(Enum.TryParse<System.Windows.Input.Key>(key, true, out var parsed) && pad.KeyBar.Press(parsed)))
				return JsonSerializer.Serialize(new { success = false, error = "Not in the row: " + key });
			foreach (char c in text) // one event for each UTF-16 unit, as OpenAvalon sends an on-screen keyboard's text
				pad.View.TypeText(c.ToString());
			return JsonSerializer.Serialize(new { success = true, visible = pad.KeyBar.IsVisible, latched = pad.KeyBar.Latched.ToString() });
		}

		[DevFlowAction("od.terminal.scroll", Description = "Scroll the active terminal's viewport by lines (negative = back into the scrollback, positive = towards the prompt); scrolling to the bottom happens on any key")]
		public static string Scroll(int lines)
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			view.Scroll(lines);
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.terminal.select", Description = "Select the visible cells from (startColumn,startRow) to (endColumn,endRow), inclusive, as a mouse drag would; returns the selected text")]
		public static string Select(int startColumn, int startRow, int endColumn, int endRow)
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			view.SelectRange(startColumn, startRow, endColumn, endRow);
			return JsonSerializer.Serialize(new { success = true, text = view.SelectedText });
		}

		[DevFlowAction("od.terminal.copy", Description = "Copy the selection to the clipboard (the Copy button); returns the copied text, empty when nothing is selected")]
		public static string Copy()
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			return JsonSerializer.Serialize(new { success = true, text = view.CopySelection() });
		}

		[DevFlowAction("od.terminal.paste", Description = "Paste the given text into the active terminal the way Paste does (bracketed when the program asked for it), without touching the clipboard")]
		public static string Paste(string text)
		{
			var session = Pad()?.Active;
			if (session == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			session.Paste(text ?? "");
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.terminal.settings", Description = "Read the terminal settings, optionally storing a new font size (points), scrollback line count and font family list ('default' restores the default list) and the visual bell ('on'/'off') first, as saving the Terminal options page does; open terminals re-measure, scrollback applies to terminals started afterwards")]
		public static string Settings(double fontSize = 0, int scrollbackLines = -1, string fontFamily = "", string visualBell = "")
		{
			if (fontSize > 0)
				TerminalSettings.FontSize = fontSize;
			if (scrollbackLines >= 0)
				TerminalSettings.ScrollbackLines = scrollbackLines;
			if (!string.IsNullOrEmpty(fontFamily))
				TerminalSettings.FontFamily = fontFamily == "default" ? "" : fontFamily;
			if (visualBell == "on" || visualBell == "off")
				TerminalSettings.VisualBell = visualBell == "on";
			if (fontSize > 0 || scrollbackLines >= 0 || !string.IsNullOrEmpty(fontFamily) || visualBell.Length > 0)
				TerminalSettings.RaiseChanged();
			return JsonSerializer.Serialize(new {
				success = true, fontSize = TerminalSettings.FontSize, scrollbackLines = TerminalSettings.ScrollbackLines, fontFamily = TerminalSettings.FontFamily, visualBell = TerminalSettings.VisualBell,
				// The stored IDE theme name ("Light"/"Dark"/"Blue"), so a test that switches the theme can put it back.
				ideTheme = SD.PropertyService.Get("SharpDevelop.IdeTheme", "Light"),
			});
		}

		[DevFlowAction("od.terminal.mouse", Description = "Send a mouse event to the active terminal at a cell, through the same path real mouse input takes: action press|release|motion, button left|right|middle|none; the program only receives it if it enabled mouse reporting")]
		public static string Mouse(string action, string button, int column, int row, string modifiers = "")
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			int ghosttyAction = action.ToLowerInvariant() switch { "press" => G.MouseEventActionPress, "release" => G.MouseEventActionRelease, "motion" => G.MouseEventActionMotion, _ => -1 };
			int ghosttyButton = button.ToLowerInvariant() switch { "left" => G.MouseButtonLeft, "right" => G.MouseButtonRight, "middle" => G.MouseButtonMiddle, "none" => G.MouseButtonNone, _ => -1 };
			if (ghosttyAction < 0 || ghosttyButton < 0)
				return JsonSerializer.Serialize(new { success = false, error = "Unknown action or button" });
			if (!TryParseModifiers(modifiers, out var mods, out var modifierError))
				return JsonSerializer.Serialize(new { success = false, error = modifierError });
			var position = view.CellCenter(column, row);
			bool sent = ghosttyAction == G.MouseEventActionPress ? view.PressButton(ghosttyButton, position, mods)
				: ghosttyAction == G.MouseEventActionRelease ? view.ReleaseButton(ghosttyButton, position, mods)
				: view.ReportMouse(ghosttyAction, ghosttyButton, position, mods);
			return JsonSerializer.Serialize(new { success = true, sent });
		}

		[DevFlowAction("od.terminal.wheel", Description = "Turn the mouse wheel over a cell of the active terminal (positive delta = up, 120 per notch; optional modifiers such as ctrl, which zooms the font): reported to a mouse-aware program, arrow keys on the alternate screen, else scrollback")]
		public static string Wheel(int delta, int column = 0, int row = 0, string modifiers = "")
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			if (!TryParseModifiers(modifiers, out var mods, out var modifierError))
				return JsonSerializer.Serialize(new { success = false, error = modifierError });
			return JsonSerializer.Serialize(new { success = view.HandleWheel(delta, view.CellCenter(column, row), mods) });
		}

		[DevFlowAction("od.terminal.click", Description = "Left-click a cell of the active terminal clickCount times (2 = word, 3 = line selection) and release; returns the selected text")]
		public static string Click(int column, int row, int clickCount = 1)
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			var at = view.CellCenter(column, row);
			view.HandleLeftDown(at, clickCount, System.Windows.Input.ModifierKeys.None);
			view.HandleLeftUp(at, System.Windows.Input.ModifierKeys.None);
			return JsonSerializer.Serialize(new { success = true, text = view.SelectedText });
		}

		/// <summary>Comma-separated ctrl/alt/shift (WPF ModifierKeys names, "ctrl" as an alias for Control); an unknown name is an error, not ignored.</summary>
		static bool TryParseModifiers(string modifiers, out System.Windows.Input.ModifierKeys mods, out string error)
		{
			mods = System.Windows.Input.ModifierKeys.None;
			error = null;
			foreach (var m in (modifiers ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
				if (!Enum.TryParse<System.Windows.Input.ModifierKeys>(m.Equals("ctrl", StringComparison.OrdinalIgnoreCase) ? "Control" : m, true, out var one)) {
					error = "Unknown modifier " + m;
					return false;
				}
				mods |= one;
			}
			return true;
		}

		[DevFlowAction("od.terminal.links", Description = "The links on the visible screen of the active terminal - URLs and files that exist, with optional line and column - with the cells they cover and the full path (or URL) they open")]
		public static string Links()
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			return JsonSerializer.Serialize(new {
				success = true,
				links = view.FindLinks().Select(l => new {
					kind = l.Candidate.Kind.ToString().ToLowerInvariant(), text = l.Candidate.Path, target = l.Target,
					line = l.Candidate.Line, column = l.Candidate.Column, row = l.Row, startColumn = l.StartColumn, endColumn = l.EndColumn,
				}).ToArray(),
			});
		}

		[DevFlowAction("od.terminal.open-link", Description = "Follow the link under a cell of the active terminal as Ctrl/Cmd+click does: a file opens in the editor at its line and column; a URL is only reported, never launched, here")]
		public static async Task<string> OpenLink(int column, int row)
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			var hit = view.OpenLinkAt(column, row, launchUrls: false);
			if (hit?.Candidate.Kind == TerminalLinkKind.File)
				await TerminalLinkOpener.LastOpen;
			return hit == null
				? JsonSerializer.Serialize(new { success = true, opened = false })
				: JsonSerializer.Serialize(new { success = true, opened = true, kind = hit.Candidate.Kind.ToString().ToLowerInvariant(), target = hit.Target, line = hit.Candidate.Line, column = hit.Candidate.Column });
		}

		[DevFlowAction("od.terminal.find", Description = "Search the active terminal's screen and scrollback (a non-empty query runs a new search, an empty one reuses the last results) and move to a match: step first|next|previous (wraps, scrolls the match to the middle of the viewport), none (search only: the viewport is left where it was) or clear (drop the highlights); returns the match count, the current index and the current match")]
		public static string Find(string query = "", bool matchCase = false, string step = "first")
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			if (step == "clear") {
				view.ClearFind();
				return JsonSerializer.Serialize(new { success = true, count = 0 });
			}
			int? delta = step switch { "first" => 0, "next" => 1, "previous" => -1, "none" => null, _ => -2 };
			if (delta == -2)
				return JsonSerializer.Serialize(new { success = false, error = "Unknown step " + step });
			if (!string.IsNullOrEmpty(query))
				view.RunFind(query, matchCase);
			var match = delta.HasValue ? view.MoveToMatch(delta.Value) : view.CurrentMatch;
			return JsonSerializer.Serialize(new {
				success = true, count = view.MatchCount, current = view.CurrentMatchIndex,
				match = match == null ? null : new { absoluteRow = match.Value.AbsoluteRow, startColumn = match.Value.StartColumn, endColumn = match.Value.EndColumn, text = match.Value.Text },
			});
		}

		[DevFlowAction("od.terminal.find-bar", Description = "Drive the find bar: a non-empty query opens it with that text and searches at once, typed (with the bar open) is typed character by character like the keyboard (the search follows after a 250 ms pause, once), hide=true closes it; returns whether it is open, the status it shows and how many searches the bar has run (\"1 of 2\", \"No results\")")]
		public static string FindBar(string query = "", bool hide = false, string typed = "")
		{
			var pad = Pad();
			if (pad?.ActivePane == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			if (hide)
				pad.HideFind();
			else if (!string.IsNullOrEmpty(query))
				pad.ShowFind(query);
			if (!string.IsNullOrEmpty(typed))
				pad.TypeInFindBar(typed);
			return JsonSerializer.Serialize(new { success = true, open = pad.FindBarOpen, status = pad.FindBarStatus, searches = pad.FindBarSearchCount });
		}

		[DevFlowAction("od.terminal.cwd", Description = "Where the active terminal's shell is now (read from the operating system) and where it was started")]
		public static string WorkingDirectory()
		{
			var session = Pad()?.Active;
			if (session == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			return JsonSerializer.Serialize(new { success = true, current = session.CurrentDirectory, initial = session.InitialDirectory });
		}

		[DevFlowAction("od.terminal.context-menu", Description = "The right-click menu of the active terminal for a click at a cell: its entries (header, enabled); a non-empty invoke runs the entry with that header, as clicking it would; returns the entries and the selected text afterwards")]
		public static string ContextMenu(int column = 0, int row = 0, string invoke = "")
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			var at = view.CellCenter(column, row);
			bool? invoked = string.IsNullOrEmpty(invoke) ? null : view.InvokeContextMenuItem(at, invoke);
			return JsonSerializer.Serialize(new {
				success = true, invoked,
				items = view.ContextMenuItems(at).Select(i => new { header = i.Header, enabled = i.Enabled }).ToArray(),
				selection = view.SelectedText,
			});
		}

		[DevFlowAction("od.terminal.drop", Description = "Drop files (paths separated by '|') or text on the active terminal as a drag and drop would: files paste their quoted paths and a trailing space, text pastes as it is; returns whether anything was pasted")]
		public static string Drop(string paths = "", string text = "")
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			var data = !string.IsNullOrEmpty(paths)
				? new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, paths.Split('|', StringSplitOptions.RemoveEmptyEntries))
				: new System.Windows.DataObject(System.Windows.DataFormats.UnicodeText, text);
			return JsonSerializer.Serialize(new { success = true, pasted = view.HandleDrop(data) });
		}

		[DevFlowAction("od.terminal.screen-point", Description = "The screen coordinates (PointToScreen) of the centre of a cell of the active terminal, and whether the view has keyboard focus: what a real pointer injection needs to hit that cell")]
		public static string ScreenPoint(int column = 0, int row = 0)
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			var screen = view.PointToScreen(view.CellCenter(column, row));
			return JsonSerializer.Serialize(new { success = true, x = screen.X, y = screen.Y, focused = view.IsKeyboardFocused, visible = view.IsVisible });
		}

		[DevFlowAction("od.terminal.menu-state", Description = "The right-click menu of the active terminal as a real pointer left it: whether it is open and its entries. Pass close=true to close it")]
		public static string MenuState(bool close = false)
		{
			var view = Pad()?.View;
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			var headers = view.OpenContextMenuHeaders();
			if (close)
				view.CloseContextMenu();
			return JsonSerializer.Serialize(new { success = true, open = headers.Count > 0, headers });
		}

		[DevFlowAction("od.terminal.toolbar", Description = "Screen centres (PointToScreen) of the Terminal toolbar's shell arrow and terminal combo, whether the combo's drop-down is open, and the open shell menu's entries (header and PointToScreen centre; move the pointer onto an entry before clicking it, or the click lands on the window beneath)")]
		public static string Toolbar()
		{
			var button = TerminalNewShellButton.Visible;
			var combo = TerminalSessionComboBox.Visible;
			static object Centre(System.Windows.FrameworkElement e)
			{
				if (e == null || !e.IsVisible)
					return null;
				var p = e.PointToScreen(new System.Windows.Point(e.ActualWidth / 2, e.ActualHeight / 2));
				return new { x = p.X, y = p.Y };
			}
			return JsonSerializer.Serialize(new {
				success = true,
				shellArrow = Centre(button),
				combo = Centre(combo),
				comboOpen = combo?.IsDropDownOpen ?? false,
				shellMenu = (button?.OpenMenuEntries() ?? new List<(string Header, System.Windows.Point Screen)>()).Select(e => new { header = e.Header, x = e.Screen.X, y = e.Screen.Y }).ToArray(),
			});
		}

		[DevFlowAction("od.terminal.close-toolbar-popups", Description = "Close the shell menu and the terminal combo's drop-down if open")]
		public static string CloseToolbarPopups()
		{
			TerminalNewShellButton.Visible?.CloseMenu();
			if (TerminalSessionComboBox.Visible is { } combo)
				combo.IsDropDownOpen = false;
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.terminal.cell", Description = "One visible cell of the active terminal: its text and the colours it is drawn with (#rrggbb, the default colours when the cell has none)")]
		public static string Cell(int column, int row)
		{
			var snap = Pad()?.Active?.GetSnapshot();
			if (snap == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			if (column < 0 || column >= snap.Columns || row < 0 || row >= snap.Rows)
				return JsonSerializer.Serialize(new { success = false, error = "Cell is outside the screen" });
			var cell = snap[column, row];
			return JsonSerializer.Serialize(new {
				success = true, text = cell.Text,
				foreground = Hex(cell.Foreground != 0 ? cell.Foreground : snap.DefaultForeground),
				background = Hex(cell.Background != 0 ? cell.Background : snap.DefaultBackground),
				bold = (cell.Flags & CellFlags.Bold) != 0, italic = (cell.Flags & CellFlags.Italic) != 0,
				faint = (cell.Flags & CellFlags.Faint) != 0, inverse = (cell.Flags & CellFlags.Inverse) != 0,
			});
		}

		static string Hex(uint color) => "#" + (color & 0xffffff).ToString("x6");

		[DevFlowAction("od.terminal.text", Description = "Visible screen text of the active terminal, plus size, cursor and title")]
		public static string Text()
		{
			var pad = Pad();
			var session = pad?.Active;
			var snap = session?.GetSnapshot();
			if (snap == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active terminal" });
			return JsonSerializer.Serialize(new {
				success = true, columns = snap.Columns, rows = snap.Rows, title = session.Title,
				background = Hex(snap.DefaultBackground), foreground = Hex(snap.DefaultForeground), cellWidth = Pad()?.View?.CellWidth ?? 0, bell = new { count = session.BellCount, flashes = Pad()?.View?.FlashCount ?? 0 },
				cursor = new { column = snap.CursorColumn, row = snap.CursorRow, style = snap.CursorStyle.ToString().ToLowerInvariant(), visible = snap.CursorVisible },
				exited = session.HasExited, exitCode = session.ExitCode,
				start = new { hasOutput = session.HasOutput, showsStartingNotice = Pad()?.View?.ShowsStartingNotice ?? false, noticePainted = Pad()?.View?.StartingNoticePainted ?? false, spawnMs = session.SpawnTime.TotalMilliseconds, firstOutputMs = session.FirstOutputAfter?.TotalMilliseconds },
				scrollback = new { total = snap.ScrollbackTotal, offset = snap.ScrollbackOffset, length = snap.ScrollbackLength },
				bracketedPaste = session.BracketedPaste,
				mouseTracking = session.MouseTrackingEnabled,
				alternateScreen = session.IsAlternateScreen,
				text = snap.GetText(),
			});
		}

		[DevFlowAction("od.terminal.list", Description = "List terminal sessions (index, group, pid, shell, name, title, columns, rows, exited, active)")]
		public static string List()
		{
			var pad = Pad();
			if (pad == null)
				return JsonSerializer.Serialize(new { success = false, error = "Terminal pad is not available" });
			return JsonSerializer.Serialize(new {
				success = true,
				sessions = pad.Panes.Select((p, i) => new { index = i, group = pad.GroupIndexOf(p), pid = p.Session.Pid, shell = p.Session.ShellName, name = TerminalPaneModel.Name(p), title = p.Session.Title, columns = p.Session.Columns, rows = p.Session.Rows, exited = p.Session.HasExited, active = p == pad.ActivePane }).ToArray(),
				labels = pad.Labels(),
			});
		}

		[DevFlowAction("od.terminal.kill", Description = "Kill the active terminal (a new one is started if it was the last)")]
		public static string Kill()
		{
			var pad = Pad();
			pad?.KillActive();
			return JsonSerializer.Serialize(new { success = pad != null });
		}
	}
}
