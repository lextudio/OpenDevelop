using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The Terminal pad end to end through its DevFlow actions: a real login shell in a real PTY, fed
/// through libghostty-vt and read back from the render state. The PTY size must follow the view
/// (<c>stty size</c> is the shell's own view of it), and a full-screen program must use and release
/// the alternate screen.
/// </summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class TerminalPadTests
{
	readonly OpenDevelopAppFixture app;

	public TerminalPadTests(OpenDevelopAppFixture app) => this.app = app;

	[Fact]
	public async Task TerminalHost_LaunchesExplicitArgumentsEnvironmentAndTitle()
	{
		var launch = await app.InvokeAsync("od.terminal.launch", "/bin/sh", "[\"-c\",\"printf '%s ' \\\"$OPENDEVELOP_PACKAGE_PROJECT\\\"; pwd; exec sleep 2\"]", "OPENDEVELOP_PACKAGE_PROJECT", "package-project-marker", "Package Manager Console", "/tmp");
		Assert.True(launch.GetProperty("success").GetBoolean(), launch.ToString());
		Assert.Equal("sh", launch.GetProperty("shell").GetString());
		var text = await WaitForAsync("package-project-marker");
		// The tab label is numbered ("1: Package Manager Console"); the session title is the name
		// the launcher set.
		Assert.Contains("Package Manager Console", (await app.InvokeAsync("od.terminal.list")).GetProperty("sessions").EnumerateArray().Select(s => s.GetProperty("name").GetString()), StringComparer.Ordinal);
		Assert.Contains("/tmp", text.GetProperty("text").GetString(), StringComparison.Ordinal);

		var sameKey = await app.InvokeAsync("od.terminal.launch", "/bin/sh", "[\"-c\",\"exec sleep 60\"]", "", "", "keyed", "/tmp", "package-project:/tmp/a.csproj");
		var reused = await app.InvokeAsync("od.terminal.launch", "/bin/sh", "[\"-c\",\"exec sleep 60\"]", "", "", "keyed", "/tmp", "package-project:/tmp/a.csproj");
		var distinct = await app.InvokeAsync("od.terminal.launch", "/bin/sh", "[\"-c\",\"exec sleep 60\"]", "", "", "keyed", "/tmp", "package-project:/tmp/b.csproj");
		Assert.Equal(sameKey.GetProperty("pid").GetInt32(), reused.GetProperty("pid").GetInt32());
		Assert.NotEqual(sameKey.GetProperty("pid").GetInt32(), distinct.GetProperty("pid").GetInt32());
	}

	[Fact]
	public async Task PackageManagerConsole_LaunchesPwshAndLoadsPackageCommands()
	{
		var opened = await app.InvokeAsync("od.nuget.open-package-manager-console");
		Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());

		var text = await WaitForAsync("OpenDevelop Package Manager Console (pwsh)");
		Assert.Contains((await app.InvokeAsync("od.terminal.list")).GetProperty("sessions").EnumerateArray().Select(s => s.GetProperty("name").GetString()), name => name!.StartsWith("Package Manager Console", StringComparison.Ordinal));

		await SendAsync("(Get-Command Install-Package).ScriptBlock.File\r");
		// The path wraps at the terminal width; match it with the screen's line breaks removed.
		var commands = await WaitForJoinedTextAsync("OpenDevelop.PackageManagement.ps1");
		Assert.Contains("OpenDevelop.PackageManagement.ps1", string.Concat(Lines(commands)), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TerminalPad_RunsShells_TracksSize_AndHandlesFullScreenPrograms()
	{
		await ShowPadAsync();

		// A fresh terminal using /bin/sh keeps the journey independent of the user's shell rc files.
		var before = (await app.InvokeAsync("od.terminal.list")).GetProperty("sessions").GetArrayLength();
		var created = await app.InvokeAsync("od.terminal.new", "/bin/sh");
		Assert.True(created.GetProperty("success").GetBoolean(), created.ToString());
		var list = await app.InvokeAsync("od.terminal.list");
		Assert.Equal(before + 1, list.GetProperty("sessions").GetArrayLength());
		Assert.True(list.GetProperty("sessions").EnumerateArray().Last().GetProperty("active").GetBoolean());

		// Text, colours (SGR must not leak into the text), and the environment the host promises.
		await SendAsync("printf '\\033[31mred\\033[0m-%s\\n' \"$TERM\"\r");
		var screen = await WaitForAsync("red-xterm-256color");
		Assert.DoesNotContain("\u001b", screen.GetProperty("text").GetString(), StringComparison.Ordinal);

		// The shell's idea of the window size is the size of the visible grid.
		var columns = screen.GetProperty("columns").GetInt32();
		var rows = screen.GetProperty("rows").GetInt32();
		Assert.True(columns > 20 && rows >= 1, screen.ToString());
		await SendAsync("echo size=$(stty size)\r");
		await WaitForAsync($"size={rows} {columns}");

		// Keys go through the view's key handler and libghostty's encoder; `cat -v` shows the bytes that arrive.
		await SendAsync("cat -v\r");
		await KeyAsync("Up");
		await KeyAsync("F5");
		await KeyAsync("Tab", "shift");
		await KeyAsync("X", "alt");
		await SendAsync("\r"); // cat only echoes a complete line
		var keys = await WaitForAsync("^[[A^[[15~^[[Z^[x");
		// Application cursor keys (DECCKM) change what the same key sends; the encoder follows the terminal's mode.
		await SendAsync("\u0004"); // EOF ends cat
		await SendAsync("printf '\\033[?1h'; cat -v\r");
		await KeyAsync("Up");
		await SendAsync("\r");
		await WaitForAsync("^[OA");
		Assert.False((await app.InvokeAsync("od.terminal.key", "Oem3")).GetProperty("handled").GetBoolean(),
			"A plain text key must be left to text input.");
		// Ctrl+C reaches the shell as ETX and interrupts a running program.
		// The program says that it runs and becomes the sleep then: pressed earlier, Ctrl+C would be lost.
		await SendAsync("\u0004sh -c 'echo started-$((1+1)); exec sleep 60'; echo interrupted-$?\r");
		await WaitForAsync("started-2");
		await KeyAsync("C", "ctrl");
		await WaitForAsync("interrupted-130");

		// Full-screen program: its screen replaces the shell's and the shell's comes back on exit. The marker is
		// concatenated by vim so the echoed command line cannot satisfy the wait.
		await SendAsync("echo before-vim; vim -u NONE -c 'call setline(1, \"inside-\" . \"vim\")'\r");
		await WaitForAsync("inside-vim");
		await SendAsync("\u001b:q!\r");
		var back = await WaitForAsync("before-vim");
		Assert.DoesNotContain("inside-vim", back.GetProperty("text").GetString(), StringComparison.Ordinal);

		// Split: a second shell beside the first in the same group, each with its own share of the width.
		var firstIndex = created.GetProperty("index").GetInt32();
		var widthBefore = (await app.InvokeAsync("od.terminal.text")).GetProperty("columns").GetInt32();
		// A selection reaching the right edge must not survive the pane getting narrower (it would point outside the new grid).
		var preSplit = await app.InvokeAsync("od.terminal.select", 0, 0, widthBefore - 1, 1);
		Assert.True(preSplit.GetProperty("success").GetBoolean() && preSplit.GetProperty("text").GetString()!.Length > 0, "There was nothing selected to lose.\n" + preSplit);
		var split = await app.InvokeAsync("od.terminal.split");
		Assert.True(split.GetProperty("success").GetBoolean(), split.ToString());
		Assert.Equal(created.GetProperty("group").GetInt32(), split.GetProperty("group").GetInt32());
		await SendAsync("echo pane-two\r");
		await WaitForAsync("pane-two");
		JsonElement panes = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			panes = await app.InvokeAsync("od.terminal.list");
			var group = panes.GetProperty("sessions").EnumerateArray().Where(p => p.GetProperty("group").GetInt32() == created.GetProperty("group").GetInt32()).ToList();
			if (group.Count == 2 && group.All(p => p.GetProperty("columns").GetInt32() < widthBefore))
				break;
			await Task.Delay(100);
		}
		var inGroup = panes.GetProperty("sessions").EnumerateArray().Where(p => p.GetProperty("group").GetInt32() == created.GetProperty("group").GetInt32()).ToList();
		Assert.True(inGroup.Count == 2 && inGroup.All(p => p.GetProperty("columns").GetInt32() < widthBefore), $"The split panes did not share the width ({widthBefore} columns before).\n{panes}");
		Assert.Equal(2, panes.GetProperty("labels").EnumerateArray().Count(l => l.GetString()!.EndsWith("(split)", StringComparison.Ordinal)));

		// The session list drives which pane receives input; the other pane never saw the text.
		var activated = await app.InvokeAsync("od.terminal.activate", firstIndex);
		Assert.True(activated.GetProperty("success").GetBoolean(), activated.ToString());
		Assert.Equal("", (await app.InvokeAsync("od.terminal.copy")).GetProperty("text").GetString());
		var first = await app.InvokeAsync("od.terminal.text");
		Assert.DoesNotContain("pane-two", first.GetProperty("text").GetString(), StringComparison.Ordinal);
		Assert.Contains("before-vim", first.GetProperty("text").GetString(), StringComparison.Ordinal);

		// Killing the active terminal removes just that pane; its split sibling keeps running.
		var kill = await app.InvokeAsync("od.terminal.kill");
		Assert.True(kill.GetProperty("success").GetBoolean(), kill.ToString());
		var after = await app.InvokeAsync("od.terminal.list");
		var remaining = after.GetProperty("sessions").EnumerateArray().Select(p => p.GetProperty("pid").GetInt32()).ToList();
		Assert.DoesNotContain(created.GetProperty("pid").GetInt32(), remaining);
		Assert.Contains(split.GetProperty("pid").GetInt32(), remaining);
	}

	[Fact]
	public async Task TerminalPad_ShowsWideText_Scrolls_Selects_AndPastesBracketed()
	{
		await ShowPadAsync();
		var created = await app.InvokeAsync("od.terminal.new", "/bin/sh");
		Assert.True(created.GetProperty("success").GetBoolean(), created.ToString());

		// A double-width character occupies two cells but is one character of text.
		await SendAsync("printf 'AB\u4f60\u597dC\\n'\r");
		var wideScreen = await WaitForLineAsync("AB\u4f60\u597dC");
		var wideRow = Lines(wideScreen).ToList().IndexOf("AB\u4f60\u597dC");
		Assert.True(wideRow >= 0);
		foreach (var (column, expectedCell) in new[] { (0, "A"), (1, "B"), (2, "你"), (4, "好"), (6, "C") }) {
			var cell = await app.InvokeAsync("od.terminal.cell", column, wideRow);
			Assert.True(cell.GetProperty("success").GetBoolean(), cell.ToString());
			Assert.Equal(expectedCell, cell.GetProperty("text").GetString());
		}
		// ANSI attributes travel from the PTY into the cells used by the renderer, including
		// combined bold/italic and the reset back to normal.
		await SendAsync("printf '\\033[3mI\\033[1mB\\033[0;2mF\\033[0mN\\n'\r");
		var styledScreen = await WaitForLineAsync("IBFN");
		var styledRow = Lines(styledScreen).ToList().IndexOf("IBFN");
		foreach (var (column, bold, italic, faint) in new[] {
			(0, false, true, false), (1, true, true, false),
			(2, false, false, true), (3, false, false, false)
		}) {
			var cell = await app.InvokeAsync("od.terminal.cell", column, styledRow);
			Assert.True(cell.GetProperty("success").GetBoolean(), cell.ToString());
			Assert.Equal(bold, cell.GetProperty("bold").GetBoolean());
			Assert.Equal(italic, cell.GetProperty("italic").GetBoolean());
			Assert.Equal(faint, cell.GetProperty("faint").GetBoolean());
		}

		// Scrollback: output longer than the screen is kept; scrolling back moves the viewport, typing returns to the bottom.
		await SendAsync("seq 1 200\r");
		var bottom = await WaitForLineAsync("200");
		var scrollback = bottom.GetProperty("scrollback");
		var rows = bottom.GetProperty("rows").GetInt32();
		Assert.True(scrollback.GetProperty("total").GetUInt64() > (ulong)rows, bottom.ToString());
		Assert.Equal(scrollback.GetProperty("total").GetUInt64(), scrollback.GetProperty("offset").GetUInt64() + scrollback.GetProperty("length").GetUInt64());
		await app.InvokeAsync("od.terminal.scroll", -30);
		var back = await app.InvokeAsync("od.terminal.text");
		Assert.True(back.GetProperty("scrollback").GetProperty("offset").GetUInt64() < scrollback.GetProperty("offset").GetUInt64(), back.ToString());
		Assert.DoesNotContain("200", Lines(back), StringComparer.Ordinal);
		await KeyAsync("Enter"); // any key goes to the shell and shows its end again
		var again = await WaitForLineAsync("200");
		Assert.Equal(again.GetProperty("scrollback").GetProperty("total").GetUInt64(), again.GetProperty("scrollback").GetProperty("offset").GetUInt64() + again.GetProperty("scrollback").GetProperty("length").GetUInt64());

		// Wheel over scrollback: one notch (120) is three lines; small precision-device deltas add up instead of vanishing.
		async Task<ulong> OffsetAsync() => (await app.InvokeAsync("od.terminal.text")).GetProperty("scrollback").GetProperty("offset").GetUInt64();
		var atBottom = await OffsetAsync();
		await app.InvokeAsync("od.terminal.wheel", 120);
		Assert.Equal(atBottom - 3, await OffsetAsync());
		await app.InvokeAsync("od.terminal.wheel", 20);
		Assert.Equal(atBottom - 3, await OffsetAsync());
		await app.InvokeAsync("od.terminal.wheel", 20);
		Assert.Equal(atBottom - 4, await OffsetAsync());
		await KeyAsync("Enter");
		await WaitForLineAsync("200");

		// Shift+PageUp/PageDown page through the scrollback by a screen less one row; a plain PageUp is the program's key.
		var page = (ulong)(rows - 1);
		var bottomOffset = await OffsetAsync();
		await KeyAsync("PageUp", "shift");
		Assert.Equal(bottomOffset - page, await OffsetAsync());
		await KeyAsync("PageDown", "shift");
		Assert.Equal(bottomOffset, await OffsetAsync());
		await KeyAsync("Home", "shift");
		Assert.Equal(0UL, await OffsetAsync()); // the very top of the scrollback
		await KeyAsync("End", "shift");
		Assert.Equal(bottomOffset, await OffsetAsync());
		await KeyAsync("PageUp", "shift");
		await KeyAsync("Enter"); // a key returns to the bottom
		await SendAsync("echo page-ack-u21\r"); // and the shell still gets keys
		await WaitForLineAsync("page-ack-u21");

		// On the alternate screen the keys belong to the program: plain and Shift+PageUp arrive as ESC [ 5 ~ and ESC [ 5 ; 2 ~.
		await SendAsync("printf '\\033[?1049h'; stty -icanon -echo min 1 time 0; head -c 10 | od -An -tx1 > /tmp/od-pgup-u21.txt; stty sane; printf '\\033[?1049l'; echo pgup-done\r");
		await Task.Delay(500);
		await KeyAsync("PageUp");
		await KeyAsync("PageUp", "shift");
		await WaitForLineAsync("pgup-done");
		var received = string.Join(" ", (await File.ReadAllTextAsync("/tmp/od-pgup-u21.txt")).Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries));
		File.Delete("/tmp/od-pgup-u21.txt");
		Assert.Equal("1b 5b 35 7e 1b 5b 35 3b 32 7e", received);
		await KeyAsync("Enter");

		// Selection and Copy: the selected cells come back as text without the blanks after them.
		await SendAsync("echo select-me-please\r");
		await WaitForLineAsync("select-me-please");
		await Task.Delay(500); // let the next prompt arrive: on a full screen it scrolls everything up by one row
		var screen = await app.InvokeAsync("od.terminal.text");
		var row = Lines(screen).ToList().IndexOf("select-me-please");
		Assert.True(row >= 0, "The line to select is not on the screen any more:\n" + screen.GetProperty("text").GetString());
		var selected = await app.InvokeAsync("od.terminal.select", 0, row, 40, row);
		Assert.Equal("select-me-please", selected.GetProperty("text").GetString());
		var copied = await app.InvokeAsync("od.terminal.copy");
		Assert.Equal("select-me-please", copied.GetProperty("text").GetString());

		// A long line the terminal wrapped is one line when copied: no newline at the wrap, nothing trimmed there.
		var columns = (await app.InvokeAsync("od.terminal.text")).GetProperty("columns").GetInt32();
		var zeros = columns + columns / 2; // wrap-<zeros>-end is longer than a row and shorter than two, whatever the pad width
		await SendAsync($"printf 'wrap-%0{zeros}d-end\\n' 0\r");
		var wrapScreen = await WaitForAsync("-end");
		await Task.Delay(500);
		var wrapLines = Lines(await app.InvokeAsync("od.terminal.text")).ToList();
		var first = wrapLines.FindIndex(l => l.StartsWith("wrap-0", StringComparison.Ordinal) && !l.Contains("printf", StringComparison.Ordinal));
		Assert.True(first >= 0 && first + 1 < wrapLines.Count && wrapLines[first + 1].EndsWith("-end", StringComparison.Ordinal),
			"The long line did not wrap over two rows as expected:\n" + string.Join("\n", wrapLines));
		var wrapped = await app.InvokeAsync("od.terminal.select", 0, first, wrapScreen.GetProperty("columns").GetInt32() - 1, first + 1);
		var expected = "wrap-" + new string('0', zeros) + "-end";
		Assert.Equal(expected, wrapped.GetProperty("text").GetString());

		// Bracketed paste is used only once the program asked for it, and newlines are sent as CR.
		await SendAsync("cat -v\r");
		await app.InvokeAsync("od.terminal.paste", "plain\nraw");
		await SendAsync("\r");
		var plainPaste = await WaitForAsync("plain");
		Assert.False(plainPaste.GetProperty("bracketedPaste").GetBoolean());
		Assert.DoesNotContain("^[[200~", plainPaste.GetProperty("text").GetString(), StringComparison.Ordinal); // no framing before the program asked for it
		await SendAsync("\u0004printf '\\033[?2004h'; cat -v\r");
		await WaitForBracketedAsync(true);
		await app.InvokeAsync("od.terminal.paste", "one\ntwo");
		await SendAsync("\r");
		await WaitForAsync("^[[200~one");
		await WaitForAsync("two^[[201~");
		await SendAsync("\u0004printf '\\033[?2004l'\r");
		await WaitForBracketedAsync(false);

		await app.InvokeAsync("od.terminal.kill");
	}

	[Fact]
	public async Task TerminalPad_SplitsVertically_AndKeepsBothShellsRunning()
	{
		await ShowPadAsync();
		var first = await app.InvokeAsync("od.terminal.new", "/bin/sh");
		Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
		var widthBefore = (await app.InvokeAsync("od.terminal.text")).GetProperty("columns").GetInt32();
		var heightBefore = (await app.InvokeAsync("od.terminal.text")).GetProperty("rows").GetInt32();

		var split = await app.InvokeAsync("od.terminal.split-vertical");
		Assert.True(split.GetProperty("success").GetBoolean(), split.ToString());
		Assert.Equal(first.GetProperty("group").GetInt32(), split.GetProperty("group").GetInt32());
		await SendAsync("echo lower-pane\r");
		await WaitForAsync("lower-pane");

		JsonElement sessions = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			sessions = await app.InvokeAsync("od.terminal.list");
			var group = sessions.GetProperty("sessions").EnumerateArray().Where(p => p.GetProperty("group").GetInt32() == first.GetProperty("group").GetInt32()).ToList();
			if (group.Count == 2 && group.All(p => p.GetProperty("rows").GetInt32() < heightBefore))
				break;
			await Task.Delay(100);
		}
		var panes = sessions.GetProperty("sessions").EnumerateArray().Where(p => p.GetProperty("group").GetInt32() == first.GetProperty("group").GetInt32()).ToList();
		Assert.True(panes.Count == 2 && panes.All(p => p.GetProperty("rows").GetInt32() < heightBefore), $"The vertical split panes did not share the height ({heightBefore} rows before).\n{sessions}");

		Assert.True((await app.InvokeAsync("od.terminal.activate", first.GetProperty("index").GetInt32())).GetProperty("success").GetBoolean());
		Assert.DoesNotContain("lower-pane", (await app.InvokeAsync("od.terminal.text")).GetProperty("text").GetString(), StringComparison.Ordinal);

		// A second split targets the active leaf, rather than flattening the group back to one direction.
		var nested = await app.InvokeAsync("od.terminal.split");
		Assert.True(nested.GetProperty("success").GetBoolean(), nested.ToString());
		Assert.Equal(first.GetProperty("group").GetInt32(), nested.GetProperty("group").GetInt32());
		JsonElement nestedSessions = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			nestedSessions = await app.InvokeAsync("od.terminal.list");
			var group = nestedSessions.GetProperty("sessions").EnumerateArray().Where(p => p.GetProperty("group").GetInt32() == first.GetProperty("group").GetInt32()).ToList();
			var nestedPane = group.SingleOrDefault(p => p.GetProperty("pid").GetInt32() == nested.GetProperty("pid").GetInt32());
			if (group.Count == 3 && nestedPane.ValueKind != JsonValueKind.Undefined && nestedPane.GetProperty("columns").GetInt32() < widthBefore && nestedPane.GetProperty("rows").GetInt32() < heightBefore)
				break;
			await Task.Delay(100);
		}
		var nestedGroup = nestedSessions.GetProperty("sessions").EnumerateArray().Where(p => p.GetProperty("group").GetInt32() == first.GetProperty("group").GetInt32()).ToList();
		var nestedLayoutPane = nestedGroup.SingleOrDefault(p => p.GetProperty("pid").GetInt32() == nested.GetProperty("pid").GetInt32());
		Assert.True(nestedGroup.Count == 3 && nestedLayoutPane.ValueKind != JsonValueKind.Undefined && nestedLayoutPane.GetProperty("columns").GetInt32() < widthBefore && nestedLayoutPane.GetProperty("rows").GetInt32() < heightBefore,
			$"The nested horizontal split did not stay inside the upper vertical pane.\n{nestedSessions}");

		// Killing the nested leaf restores the two-pane vertical layout instead of destroying its sibling.
		Assert.True((await app.InvokeAsync("od.terminal.kill")).GetProperty("success").GetBoolean());
		var collapsed = await app.InvokeAsync("od.terminal.list");
		var collapsedGroup = collapsed.GetProperty("sessions").EnumerateArray().Where(p => p.GetProperty("group").GetInt32() == first.GetProperty("group").GetInt32()).ToList();
		Assert.True(collapsedGroup.Count == 2 && collapsedGroup.All(p => p.GetProperty("rows").GetInt32() < heightBefore), $"Removing the nested pane did not restore the vertical split.\n{collapsed}");
		Assert.True((await app.InvokeAsync("od.terminal.kill")).GetProperty("success").GetBoolean());
		Assert.True((await app.InvokeAsync("od.terminal.kill")).GetProperty("success").GetBoolean());
	}

	[Fact]
	public async Task TerminalPad_IsReachableFromTheMenu_TheProjectBrowser_AndTheShellList()
	{
		await ShowPadAsync();

		// Shells: the login shell is offered, and the stored default is what a plain New Terminal starts.
		var shells = await app.InvokeAsync("od.terminal.shells");
		var paths = shells.GetProperty("shells").EnumerateArray().Select(p => p.GetString()!).ToList();
		var original = shells.GetProperty("default").GetString()!;
		Assert.Contains("/bin/sh", paths);
		try
		{
			Assert.Equal("/bin/sh", (await app.InvokeAsync("od.terminal.shells", "/bin/sh")).GetProperty("default").GetString());
			var plain = await app.InvokeAsync("od.terminal.new");
			Assert.Equal("sh", plain.GetProperty("shell").GetString());
			await app.InvokeAsync("od.terminal.kill");
		}
		finally
		{
			await app.InvokeAsync("od.terminal.shells", original);
		}

		// A shell that does not exist is reported, not thrown.
		var bad = await app.InvokeAsync("od.terminal.new", "/nonexistent/shell");
		Assert.False(bad.GetProperty("success").GetBoolean(), bad.ToString());

		// View > New Terminal.
		var before = (await app.InvokeAsync("od.terminal.list")).GetProperty("sessions").GetArrayLength();
		var viaMenu = await app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/View", "OpenDevelop.Terminal.NewTerminalFromMenuCommand");
		Assert.True(viaMenu.GetProperty("success").GetBoolean(), viaMenu.ToString());
		await WaitForSessionCountAsync(before + 1);
		await app.InvokeAsync("od.terminal.kill");

		// Project Browser > Open in Terminal on a project node: the integrated terminal opens in that project's folder.
		await app.EnsureSolutionOpenAsync(app.SolutionExplorerFixturePath);
		Assert.True((await app.InvokeAsync("od.show-pad", "ProjectBrowserPad")).GetProperty("found").GetBoolean());
		var count = (await app.InvokeAsync("od.terminal.list")).GetProperty("sessions").GetArrayLength();
		var invoked = await app.InvokeAsync("od.project-browser.open-terminal", "Project", "SampleApp");
		Assert.True(invoked.GetProperty("success").GetBoolean(), invoked.ToString());
		await WaitForSessionCountAsync(count + 1);
		await SendAsync("echo in-$(basename \"$PWD\")\r");
		await WaitForAsync("in-SampleApp");
		await app.InvokeAsync("od.terminal.kill");
	}

	[Fact]
	public async Task TerminalPad_ReportsMouseToPrograms_ScrollsAlternateScreens_AndSelectsWordsAndLines()
	{
		await ShowPadAsync();
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());

		// Double click selects a word, triple click the line.
		await SendAsync("echo one two three\r");
		await WaitForLineAsync("one two three");
		await Task.Delay(500);
		var row = Lines(await app.InvokeAsync("od.terminal.text")).ToList().IndexOf("one two three");
		Assert.Equal("two", (await app.InvokeAsync("od.terminal.click", 5, row, 2)).GetProperty("text").GetString());
		Assert.Equal("one two three", (await app.InvokeAsync("od.terminal.click", 5, row, 3)).GetProperty("text").GetString());

		// Without mouse reporting a mouse event goes nowhere; once the program enables it (SGR, button tracking),
		// the encoder produces the report for the cell: column and row are 1-based.
		await SendAsync("cat -v\r");
		var badModifier = await app.InvokeAsync("od.terminal.mouse", "press", "left", 5, 2, "bogus");
		Assert.False(badModifier.GetProperty("success").GetBoolean(), badModifier.ToString());
		var ignored = await app.InvokeAsync("od.terminal.mouse", "press", "left", 5, 2);
		Assert.False(ignored.GetProperty("sent").GetBoolean(), ignored.ToString());
		await SendAsync("\u0004printf '\\033[?1000h\\033[?1006h'; cat -v\r");
		await WaitForMouseTrackingAsync(true);
		Assert.True((await app.InvokeAsync("od.terminal.mouse", "press", "left", 5, 2)).GetProperty("sent").GetBoolean());
		Assert.True((await app.InvokeAsync("od.terminal.mouse", "release", "left", 5, 2)).GetProperty("sent").GetBoolean());
		await app.InvokeAsync("od.terminal.wheel", 120, 5, 2);
		await SendAsync("\r");
		await WaitForAsync("^[[<0;6;3M^[[<0;6;3m^[[<64;6;3M");
		// The other buttons too, also two at once; a release without a press is not reported.
		foreach (var (action, button) in new[] { ("press", "right"), ("press", "middle"), ("release", "right"), ("release", "middle") })
			Assert.True((await app.InvokeAsync("od.terminal.mouse", action, button, 5, 2)).GetProperty("sent").GetBoolean(), action + " " + button);
		Assert.False((await app.InvokeAsync("od.terminal.mouse", "release", "right", 5, 2)).GetProperty("sent").GetBoolean());
		await SendAsync("\r");
		await WaitForAsync("^[[<2;6;3M^[[<1;6;3M^[[<2;6;3m^[[<1;6;3m");
		await SendAsync("\u0004printf '\\033[?1000l\\033[?1006l'\r");
		await WaitForMouseTrackingAsync(false);

		// On the alternate screen the wheel is the arrow keys: `less` moves three lines per notch.
		await SendAsync("seq 1 100 | less\r");
		await WaitForLineAsync("1");
		var top = await app.InvokeAsync("od.terminal.text");
		Assert.True(top.GetProperty("alternateScreen").GetBoolean(), top.ToString());
		await app.InvokeAsync("od.terminal.wheel", -120);
		var scrolled = await WaitForLineAsync("4");
		Assert.Equal("4", Lines(scrolled).First());
		await SendAsync("q");

		await app.InvokeAsync("od.terminal.kill");
	}

	[Fact]
	public async Task TerminalPad_FollowsItsSettings()
	{
		await ShowPadAsync();
		var original = await app.InvokeAsync("od.terminal.settings");
		var fontSize = original.GetProperty("fontSize").GetDouble();
		var scrollback = original.GetProperty("scrollbackLines").GetInt32();
		try
		{
			Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
			var before = await WaitForColumnsAsync(c => c > 0);

			// A bigger font means fewer columns in the same pad, and the shell is told (stty size).
			await app.InvokeAsync("od.terminal.settings", 26, -1);
			var larger = await WaitForColumnsAsync(c => c < before.columns);
			await SendAsync("echo cols=$(stty size)\r");
			await WaitForAsync($"cols={larger.rows} {larger.columns}");
			await app.InvokeAsync("od.terminal.settings", fontSize, -1);
			await WaitForColumnsAsync(c => c == before.columns);
			await app.InvokeAsync("od.terminal.kill");

			// Scrollback is fixed when a terminal starts: none at 0 lines, a lot at the default.
			await app.InvokeAsync("od.terminal.settings", 0, 0);
			Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
			await SendAsync("seq 1 500\r");
			var screen = await WaitForLineAsync("500");
			Assert.Equal((ulong)screen.GetProperty("rows").GetInt32(), screen.GetProperty("scrollback").GetProperty("total").GetUInt64());
			await app.InvokeAsync("od.terminal.kill");

			await app.InvokeAsync("od.terminal.settings", 0, 2000);
			Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
			await SendAsync("seq 1 500\r");
			var kept = await WaitForLineAsync("500");
			Assert.True(kept.GetProperty("scrollback").GetProperty("total").GetUInt64() > 400, kept.ToString());
			await app.InvokeAsync("od.terminal.kill");
		}
		finally
		{
			await app.InvokeAsync("od.terminal.settings", fontSize, scrollback);
		}
	}

	async Task<(int columns, int rows)> WaitForColumnsAsync(Func<int, bool> accept)
	{
		JsonElement last = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			last = await app.InvokeAsync("od.terminal.text");
			if (last.TryGetProperty("columns", out var columns) && accept(columns.GetInt32()))
				return (columns.GetInt32(), last.GetProperty("rows").GetInt32());
			await Task.Delay(100);
		}
		Assert.Fail($"The terminal never reached the expected width.\n{last}");
		return default;
	}

	[Fact]
	public async Task TerminalPad_CyclesRenamesAndShowsTheEndOfAShell()
	{
		await ShowPadAsync();
		var before = (await app.InvokeAsync("od.terminal.list")).GetProperty("sessions").GetArrayLength();
		var first = await app.InvokeAsync("od.terminal.new", "/bin/sh");
		var second = await app.InvokeAsync("od.terminal.new", "/bin/sh");
		var firstIndex = first.GetProperty("index").GetInt32();
		var secondIndex = second.GetProperty("index").GetInt32();
		Assert.Equal(before + 1, secondIndex);

		async Task<int> ActiveIndexAsync()
			=> (await app.InvokeAsync("od.terminal.list")).GetProperty("sessions").EnumerateArray().First(p => p.GetProperty("active").GetBoolean()).GetProperty("index").GetInt32();

		// View > Next/Previous Terminal walk the session list and wrap around at both ends.
		Assert.Equal(secondIndex, await ActiveIndexAsync());
		Assert.True((await app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/View", "OpenDevelop.Terminal.NextTerminalCommand")).GetProperty("success").GetBoolean());
		Assert.Equal(0, await ActiveIndexAsync());
		Assert.True((await app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/View", "OpenDevelop.Terminal.PreviousTerminalCommand")).GetProperty("success").GetBoolean());
		Assert.Equal(secondIndex, await ActiveIndexAsync());

		// A name replaces the shell's title in the list; an empty name restores it.
		var named = await app.InvokeAsync("od.terminal.rename", "build");
		Assert.Equal($"{secondIndex + 1}: build", named.GetProperty("labels")[secondIndex].GetString());
		var restored = await app.InvokeAsync("od.terminal.rename", "");
		Assert.DoesNotContain("build", restored.GetProperty("labels")[secondIndex].GetString(), StringComparison.Ordinal);

		// When the shell ends the pane stays, says so, and any key dismisses it; the other terminal is untouched.
		await SendAsync("exit 7\r");
		var ended = await WaitForAsync("[Process exited with code 7]");
		Assert.True(ended.GetProperty("exited").GetBoolean(), ended.ToString());
		Assert.Equal(7, ended.GetProperty("exitCode").GetInt32());
		await KeyAsync("Enter");
		await WaitForSessionCountAsync(before + 1);
		Assert.Equal(firstIndex, await ActiveIndexAsync());
		Assert.DoesNotContain(second.GetProperty("pid").GetInt32(), (await app.InvokeAsync("od.terminal.list")).GetProperty("sessions").EnumerateArray().Select(p => p.GetProperty("pid").GetInt32()));
		await app.InvokeAsync("od.terminal.kill");
		await WaitForSessionCountAsync(before);
	}

	[Fact]
	public async Task TerminalPad_FollowsTheIdeTheme()
	{
		await ShowPadAsync();
		var originalTheme = (await app.InvokeAsync("od.terminal.settings")).GetProperty("ideTheme").GetString()!;
		try
		{
			// A terminal started under the Dark theme uses the Dark colours (the theme's tool window background and
			// foreground, and the dark set of ANSI colours: SGR 32 is #0dbc79).
			await app.InvokeAsync("od.workbench.set-theme", "Dark");
			Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
			await SendAsync("printf '\\033[32mGREENXYZ\\033[0m\\n'\r");
			await WaitForLineAsync("GREENXYZ");
			await Task.Delay(500); // the next prompt may scroll a full screen
			var dark = await app.InvokeAsync("od.terminal.text");
			Assert.Equal("#252526", dark.GetProperty("background").GetString());
			Assert.Equal("#f1f1f1", dark.GetProperty("foreground").GetString());
			var row = Lines(dark).ToList().IndexOf("GREENXYZ");
			Assert.True(row >= 0, "The coloured line is not on the screen:\n" + dark.GetProperty("text").GetString());
			Assert.Equal("#0dbc79", (await app.InvokeAsync("od.terminal.cell", 0, row)).GetProperty("foreground").GetString());

			// Switching the IDE theme recolours the terminal that is already open, text on screen included.
			await app.InvokeAsync("od.workbench.set-theme", "Light");
			JsonElement light = default;
			for (var attempt = 0; attempt < 100; attempt++)
			{
				light = await app.InvokeAsync("od.terminal.text");
				if (light.GetProperty("background").GetString() == "#f5f5f5")
					break;
				await Task.Delay(100);
			}
			Assert.Equal("#f5f5f5", light.GetProperty("background").GetString());
			Assert.Equal("#000000", light.GetProperty("foreground").GetString());
			var greenOnLight = await app.InvokeAsync("od.terminal.cell", 0, row);
			Assert.Equal("G", greenOnLight.GetProperty("text").GetString());
			Assert.Equal("#00bc00", greenOnLight.GetProperty("foreground").GetString());
			await app.InvokeAsync("od.terminal.kill");
		}
		finally
		{
			await app.InvokeAsync("od.workbench.set-theme", originalTheme);
		}
	}

	[Fact]
	public async Task TerminalPad_FindsLinksInTheOutput_AndOpensFilesInTheEditor()
	{
		await app.EnsureSolutionOpenAsync(app.SolutionExplorerFixturePath);
		await ShowPadAsync();
		var program = Path.Combine(Path.GetDirectoryName(app.SolutionExplorerFixturePath)!, "SampleApp", "Program.cs");
		Assert.True(File.Exists(program), program);
		var scratch = $"/tmp/od-link-test-{Guid.NewGuid():N}.cs".Substring(0, 24) + ".cs"; // short: it must fit a row next to its prefix
		File.WriteAllLines(scratch, Enumerable.Range(1, 8).Select(i => $"// line {i}"));
		try
		{
			// The terminal starts in the solution folder, so a relative path resolves against it. One link per line, each with a
			// prefix that the typed command line does not start with, so the output rows can be told from the echoed input.
			Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
			await SendAsync($"P='{scratch}'; printf 'abs %s:3:5\\n' \"$P\"; printf 'rel SampleApp/Program.cs(2,1)\\n'; printf 'none nothere/x.cs:9\\n'; printf 'big %s:99999999999999999999:5\\n' \"$P\"; printf 'wide %s:\uff11\uff12\\n' \"$P\"; printf 'web https://example.com/a.b-c, done\\n'\r");
			await WaitForLineAsync("web https://example.com/a.b-c, done");
			await Task.Delay(500);
			var screen = await app.InvokeAsync("od.terminal.text");
			var lines = Lines(screen).ToList();
			int RowOf(string prefix) => lines.FindIndex(l => l.StartsWith(prefix, StringComparison.Ordinal));
			var all = (await app.InvokeAsync("od.terminal.links")).GetProperty("links").EnumerateArray().ToList();
			List<JsonElement> OnRow(string prefix) => all.Where(l => l.GetProperty("row").GetInt32() == RowOf(prefix)).ToList();
			Assert.True(RowOf("abs ") >= 0 && RowOf("rel ") >= 0 && RowOf("none ") >= 0 && RowOf("big ") >= 0 && RowOf("wide ") >= 0 && RowOf("web ") >= 0, string.Join("\n", lines));

			var abs = Assert.Single(OnRow("abs "));
			Assert.Equal("file", abs.GetProperty("kind").GetString());
			Assert.Equal(scratch, abs.GetProperty("target").GetString());
			Assert.Equal((3, 5), (abs.GetProperty("line").GetInt32(), abs.GetProperty("column").GetInt32()));
			Assert.Equal(4, abs.GetProperty("startColumn").GetInt32()); // right after "abs "

			var rel = Assert.Single(OnRow("rel "));
			Assert.Equal(Path.GetFullPath(program), rel.GetProperty("target").GetString());
			Assert.Equal((2, 1), (rel.GetProperty("line").GetInt32(), rel.GetProperty("column").GetInt32()));

			Assert.Empty(OnRow("none ")); // a path that does not exist is not a link

			// A line number that cannot be one (20 digits; full-width digits) is not a suffix: the path alone is the link, and nothing throws.
			foreach (var prefix in new[] { "big ", "wide " })
			{
				var odd = Assert.Single(OnRow(prefix));
				Assert.Equal(scratch, odd.GetProperty("target").GetString());
				Assert.Equal((0, 0), (odd.GetProperty("line").GetInt32(), odd.GetProperty("column").GetInt32()));
			}

			var web = Assert.Single(OnRow("web "));
			Assert.Equal("url", web.GetProperty("kind").GetString());
			Assert.Equal("https://example.com/a.b-c", web.GetProperty("target").GetString()); // the trailing comma is not part of it

			// Following a file link (what Ctrl/Cmd+click does) opens it in the editor at its line and column; a cell with no link does nothing.
			var nothing = await app.InvokeAsync("od.terminal.open-link", 0, RowOf("abs "));
			Assert.False(nothing.GetProperty("opened").GetBoolean(), nothing.ToString());
			var opened = await app.InvokeAsync("od.terminal.open-link", abs.GetProperty("startColumn").GetInt32() + 2, RowOf("abs "));
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
			var view = await app.InvokeAsync("od.active-view");
			Assert.EndsWith(Path.GetFileName(scratch), view.GetProperty("fileName").GetString());
			Assert.Equal((3, 5), (view.GetProperty("caretLine").GetInt32(), view.GetProperty("caretColumn").GetInt32()));

			var url = await app.InvokeAsync("od.terminal.open-link", web.GetProperty("startColumn").GetInt32(), RowOf("web "));
			Assert.Equal("url", url.GetProperty("kind").GetString());
			await app.InvokeAsync("od.terminal.kill");
		}
		finally
		{
			await app.InvokeAsync("od.close-all-document-views");
			File.Delete(scratch);
		}
	}

	[Fact]
	public async Task TerminalPad_TakesTheKeyRowOfPhonesAndTablets()
	{
		await ShowPadAsync();
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		var bar = await app.InvokeAsync("od.terminal.key-bar");
		Assert.False(bar.GetProperty("visible").GetBoolean()); // not on a desktop
		Assert.Equal("None", bar.GetProperty("latched").GetString());

		// An emoji comes as two events; the shell must get one character.
		await app.InvokeAsync("od.terminal.key-bar", "", "echo got-\ud83d\udc4d");
		Assert.True((await app.InvokeAsync("od.terminal.key", "Enter")).GetProperty("handled").GetBoolean());
		await WaitForLineAsync("got-\ud83d\udc4d");

		// Ctrl waits for the next character of the keyboard, once.
		await app.InvokeAsync("od.terminal.key-bar", "", "sleep 100");
		await app.InvokeAsync("od.terminal.key", "Enter");
		await Task.Delay(500);
		Assert.Equal("Control", (await app.InvokeAsync("od.terminal.key-bar", "LeftCtrl")).GetProperty("latched").GetString());
		Assert.Equal("None", (await app.InvokeAsync("od.terminal.key-bar", "", "c")).GetProperty("latched").GetString());
		await app.InvokeAsync("od.terminal.key-bar", "", "echo code $?");
		await app.InvokeAsync("od.terminal.key", "Enter");
		await WaitForLineAsync("code 130");

		// A second tap takes Ctrl back; the arrows go to the program.
		await app.InvokeAsync("od.terminal.key-bar", "LeftCtrl");
		Assert.Equal("None", (await app.InvokeAsync("od.terminal.key-bar", "LeftCtrl")).GetProperty("latched").GetString());
		await app.InvokeAsync("od.terminal.key-bar", "", "cat -v");
		await app.InvokeAsync("od.terminal.key", "Enter");
		await Task.Delay(500);
		foreach (var key in new[] { "Up", "Escape", "Left" })
			await app.InvokeAsync("od.terminal.key-bar", key);
		await app.InvokeAsync("od.terminal.key", "Enter");
		await WaitForAsync("^[[A^[^[[D");
		await app.InvokeAsync("od.terminal.key-bar", "LeftCtrl");
		await app.InvokeAsync("od.terminal.key-bar", "", "c");
		Assert.False((await app.InvokeAsync("od.terminal.key-bar", "F5")).GetProperty("success").GetBoolean());
	}

	[Fact]
	public async Task TerminalPad_FindsTextInTheScrollback()
	{
		await ShowPadAsync();
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		// 200 rows, "needle" on rows 20 and 150 only (built with two string parts so the typed command line does not contain it).
		await SendAsync("awk 'BEGIN { for (i = 1; i <= 200; i++) if (i == 20 || i == 150) print \"need\" \"le \" i; else print \"line \" i }'\r");
		await WaitForLineAsync("line 200");
		await Task.Delay(500);
		async Task<ulong> OffsetAsync() => (await app.InvokeAsync("od.terminal.text")).GetProperty("scrollback").GetProperty("offset").GetUInt64();
		async Task<bool> ShowsAsync(string text) => Lines(await app.InvokeAsync("od.terminal.text")).Any(l => l.Contains(text, StringComparison.Ordinal));
		var bottom = await OffsetAsync();

		// Searching alone finds both and leaves the viewport where it was (it has to page through the scrollback to look).
		var searched = await app.InvokeAsync("od.terminal.find", "needle", false, "none");
		Assert.Equal(2, searched.GetProperty("count").GetInt32());
		Assert.Equal(bottom, await OffsetAsync());

		// First / next / previous scroll the match into view and wrap around.
		var first = await app.InvokeAsync("od.terminal.find", "", false, "first");
		Assert.Equal("needle", first.GetProperty("match").GetProperty("text").GetString());
		Assert.True(await ShowsAsync("needle 20"), "first match is row 20");
		Assert.Equal(0, first.GetProperty("current").GetInt32());
		Assert.True((await app.InvokeAsync("od.terminal.find", "", false, "next")).GetProperty("current").GetInt32() == 1 && await ShowsAsync("needle 150"));
		Assert.True((await app.InvokeAsync("od.terminal.find", "", false, "next")).GetProperty("current").GetInt32() == 0 && await ShowsAsync("needle 20"));
		Assert.True((await app.InvokeAsync("od.terminal.find", "", false, "previous")).GetProperty("current").GetInt32() == 1 && await ShowsAsync("needle 150"));

		// Case: insensitive by default, exact on request.
		Assert.Equal(2, (await app.InvokeAsync("od.terminal.find", "NEEDLE", false, "none")).GetProperty("count").GetInt32());
		var exact = await app.InvokeAsync("od.terminal.find", "NEEDLE", true, "first");
		Assert.Equal(0, exact.GetProperty("count").GetInt32());
		Assert.Equal(JsonValueKind.Null, exact.GetProperty("match").ValueKind);

		// The find bar: the shortcut opens it, typing a query searches and goes to the first match, closing hides it again.
		await app.InvokeAsync("od.terminal.find", "", false, "clear");
		var keyed = await app.InvokeAsync("od.terminal.key", "F", "ctrl,shift");
		Assert.True(keyed.GetProperty("handled").GetBoolean(), keyed.ToString());
		Assert.True((await app.InvokeAsync("od.terminal.find-bar")).GetProperty("open").GetBoolean());
		var typed = await app.InvokeAsync("od.terminal.find-bar", "needle");
		Assert.Equal("1 of 2", typed.GetProperty("status").GetString());
		Assert.True(await ShowsAsync("needle 20"));
		// Typing is debounced: six keystrokes in one go cost one search, which runs after a short pause.
		var searchesBefore = (await app.InvokeAsync("od.terminal.find-bar", "x")).GetProperty("searches").GetInt32(); // "x" opens it and searches once
		var typedNow = await app.InvokeAsync("od.terminal.find-bar", "", false, "needle");
		Assert.Equal(searchesBefore, typedNow.GetProperty("searches").GetInt32()); // nothing searched yet
		JsonElement settled = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			settled = await app.InvokeAsync("od.terminal.find-bar");
			if (settled.GetProperty("searches").GetInt32() > searchesBefore) // the status may be the same for "x": a prompt can have one in the user's name
				break;
			await Task.Delay(100);
		}
		Assert.Equal("1 of 2", settled.GetProperty("status").GetString());
		Assert.Equal(searchesBefore + 1, settled.GetProperty("searches").GetInt32());
		var none = await app.InvokeAsync("od.terminal.find-bar", "no-such-text-anywhere");
		Assert.Equal("No results", none.GetProperty("status").GetString());
		var closed = await app.InvokeAsync("od.terminal.find-bar", "", true);
		Assert.False(closed.GetProperty("open").GetBoolean());

		await app.InvokeAsync("od.terminal.kill");
	}

	[Fact]
	public async Task TerminalPad_KnowsWhereTheShellIs_ForLinksAndSplits()
	{
		await ShowPadAsync();
		var folder = $"/tmp/od-cwd-{Guid.NewGuid():N}".Substring(0, 20);
		Directory.CreateDirectory(folder);
		File.WriteAllLines(Path.Combine(folder, "cwdfile.cs"), new[] { "// one", "// two", "// three" });
		try
		{
			Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
			var started = (await app.InvokeAsync("od.terminal.cwd")).GetProperty("initial").GetString();
			Assert.NotEqual(folder, started);

			// The directory comes from the operating system, so a plain cd is enough (no shell integration needed).
			await SendAsync($"cd {folder}\r");
			string current = "";
			for (var attempt = 0; attempt < 50; attempt++)
			{
				current = (await app.InvokeAsync("od.terminal.cwd")).GetProperty("current").GetString()!;
				if (current.EndsWith(Path.GetFileName(folder), StringComparison.Ordinal))
					break;
				await Task.Delay(100);
			}
			Assert.EndsWith(Path.GetFileName(folder), current); // /tmp is /private/tmp on macOS, so only the end is compared
			Assert.True(File.Exists(Path.Combine(current, "cwdfile.cs")));

			// A relative file reference resolves against that directory, not the one the shell started in.
			await SendAsync("printf 'lnk %s:2\\n' cwdfile.cs\r");
			await WaitForLineAsync("lnk cwdfile.cs:2");
			await Task.Delay(500);
			var lines = Lines(await app.InvokeAsync("od.terminal.text")).ToList();
			var row = lines.FindIndex(l => l.StartsWith("lnk ", StringComparison.Ordinal));
			Assert.True(row >= 0, string.Join("\n", lines));
			var link = (await app.InvokeAsync("od.terminal.links")).GetProperty("links").EnumerateArray().Single(l => l.GetProperty("row").GetInt32() == row);
			Assert.Equal(Path.Combine(current, "cwdfile.cs"), link.GetProperty("target").GetString());
			Assert.Equal(2, link.GetProperty("line").GetInt32());

			// A split starts in the directory the terminal beside it is in now.
			var split = await app.InvokeAsync("od.terminal.split");
			Assert.True(split.GetProperty("success").GetBoolean(), split.ToString());
			Assert.Equal(current, (await app.InvokeAsync("od.terminal.cwd")).GetProperty("current").GetString());
			await SendAsync("echo here-$(basename \"$PWD\")\r");
			await WaitForAsync("here-" + Path.GetFileName(folder));
			await app.InvokeAsync("od.terminal.kill");
			await app.InvokeAsync("od.terminal.kill");
		}
		finally
		{
			Directory.Delete(folder, true);
		}
	}

	[Fact]
	public async Task TerminalPad_HasARightClickMenu()
	{
		await ShowPadAsync();
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		await SendAsync("printf 'menu-marker\\n'; printf 'web https://example.com/x\\n'\r");
		await WaitForLineAsync("web https://example.com/x");
		await Task.Delay(500);
		var lines = Lines(await app.InvokeAsync("od.terminal.text")).ToList();
		var markerRow = lines.IndexOf("menu-marker");
		var webRow = lines.FindIndex(l => l.StartsWith("web ", StringComparison.Ordinal));
		Assert.True(markerRow >= 0 && webRow >= 0, string.Join("\n", lines));
		static string[] Headers(JsonElement menu) => menu.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("header").GetString()!).ToArray();
		static bool Enabled(JsonElement menu, string header) => menu.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("header").GetString() == header).GetProperty("enabled").GetBoolean();

		// Nothing selected: Copy is there but disabled and does nothing; the other entries are always available.
		var menu = await app.InvokeAsync("od.terminal.context-menu", 0, markerRow);
		Assert.Equal(new[] { "Copy", "Paste", "Select All", "Clear", "Find..." }, Headers(menu));
		Assert.False(Enabled(menu, "Copy"));
		Assert.False((await app.InvokeAsync("od.terminal.context-menu", 0, markerRow, "Copy")).GetProperty("invoked").GetBoolean());

		// Select All selects the whole screen, which enables Copy.
		var all = await app.InvokeAsync("od.terminal.context-menu", 0, markerRow, "Select All");
		Assert.True(all.GetProperty("invoked").GetBoolean());
		Assert.Contains("menu-marker", all.GetProperty("selection").GetString(), StringComparison.Ordinal);
		var afterAll = await app.InvokeAsync("od.terminal.context-menu", 0, markerRow);
		Assert.True(Enabled(afterAll, "Copy"));
		Assert.True((await app.InvokeAsync("od.terminal.context-menu", 0, markerRow, "Copy")).GetProperty("invoked").GetBoolean());

		// On a link the menu also offers to open it (not invoked here: it would start the browser).
		var onLink = await app.InvokeAsync("od.terminal.context-menu", 6, webRow);
		Assert.Equal(new[] { "Copy", "Paste", "Select All", "Clear", "Find...", "Open Link" }, Headers(onLink));

		// Find... opens the find bar; Clear empties the screen of the marker.
		Assert.True((await app.InvokeAsync("od.terminal.context-menu", 0, markerRow, "Find...")).GetProperty("invoked").GetBoolean());
		Assert.True((await app.InvokeAsync("od.terminal.find-bar")).GetProperty("open").GetBoolean());
		await app.InvokeAsync("od.terminal.find-bar", "", true);
		Assert.True((await app.InvokeAsync("od.terminal.context-menu", 0, markerRow, "Clear")).GetProperty("invoked").GetBoolean());
		JsonElement cleared = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			cleared = await app.InvokeAsync("od.terminal.text");
			if (!cleared.GetProperty("text").GetString()!.Contains("menu-marker", StringComparison.Ordinal))
				break;
			await Task.Delay(100);
		}
		Assert.DoesNotContain("menu-marker", cleared.GetProperty("text").GetString(), StringComparison.Ordinal);
		await app.InvokeAsync("od.terminal.kill");
	}

	[Fact]
	public async Task TerminalPad_TakesDroppedFiles_AndZoomsItsFont()
	{
		await ShowPadAsync();
		var originalFont = (await app.InvokeAsync("od.terminal.settings")).GetProperty("fontSize").GetDouble();
		var folder = $"/tmp/od drop {Guid.NewGuid():N}".Substring(0, 19);
		Directory.CreateDirectory(folder);
		var file = Path.Combine(folder, "it's.txt"); // a space and a quote: both must survive the shell
		File.WriteAllText(file, "x");
		try
		{
			Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());

			// A dropped file pastes its quoted path, so the shell reads it back as the one argument it was.
			await SendAsync("printf '[%s]\\n' ");
			var dropped = await app.InvokeAsync("od.terminal.drop", file);
			Assert.True(dropped.GetProperty("pasted").GetBoolean(), dropped.ToString());
			await SendAsync("\r");
			await WaitForLineAsync($"[{file}]");
			// Dropped text is pasted as it is.
			await SendAsync("echo ");
			Assert.True((await app.InvokeAsync("od.terminal.drop", "", "dropped-text")).GetProperty("pasted").GetBoolean());
			await SendAsync("\r");
			await WaitForLineAsync("dropped-text");

			// Zoom: Ctrl+Shift+= / Ctrl+Shift+- / Ctrl+Shift+0 and Ctrl+wheel change the font size by one point (0 = the default 13) and the pad re-fits.
			await app.InvokeAsync("od.terminal.settings", 20.0, -1);
			var columns = (await app.InvokeAsync("od.terminal.text")).GetProperty("columns").GetInt32();
			async Task<double> FontAsync() => (await app.InvokeAsync("od.terminal.settings")).GetProperty("fontSize").GetDouble();
			Assert.True((await app.InvokeAsync("od.terminal.key", "OemPlus", "ctrl,shift")).GetProperty("handled").GetBoolean());
			Assert.Equal(21.0, await FontAsync());
			await app.InvokeAsync("od.terminal.wheel", 120, 0, 0, "ctrl");
			Assert.Equal(22.0, await FontAsync());
			await app.InvokeAsync("od.terminal.wheel", -120, 0, 0, "ctrl");
			await app.InvokeAsync("od.terminal.key", "OemMinus", "ctrl,shift");
			Assert.Equal(20.0, await FontAsync());
			await WaitForColumnsAsync(c => c == columns);
			await app.InvokeAsync("od.terminal.key", "D0", "ctrl,shift");
			Assert.Equal(13.0, await FontAsync());
			await WaitForColumnsAsync(c => c > columns);
			await app.InvokeAsync("od.terminal.kill");
		}
		finally
		{
			await app.InvokeAsync("od.terminal.settings", originalFont, -1);
			Directory.Delete(folder, true);
		}
	}

	[Fact]
	public async Task TerminalPad_RunsTheEditorsTextInTheTerminal()
	{
		await ShowPadAsync();
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		var script = $"/tmp/od-send-{Guid.NewGuid():N}".Substring(0, 18) + ".sh";
		File.WriteAllText(script, "echo from-editor-one\necho from-editor-two\necho multi-a\necho multi-b\n");
		try
		{
			Assert.True((await app.InvokeAsync("od.open-file", script)).GetProperty("opened").GetBoolean());

			// Nothing selected: the caret's line runs (line 2 starts at offset 21).
			Assert.True((await app.InvokeAsync("od.file.set-caret-offset", script, 24)).GetProperty("success").GetBoolean());
			var line = await SendToTerminalAsync();
			Assert.True(line.GetProperty("ran").GetBoolean(), line.ToString());
			await WaitForLineAsync("from-editor-two"); // the output line; the echoed command line is "echo from-editor-two"
			Assert.DoesNotContain("from-editor-one", Lines(await app.InvokeAsync("od.terminal.text")));

			// A selection of two lines runs both, one after the other.
			var selected = await app.InvokeAsync("od.editor.select", 42, "echo multi-a\necho multi-b".Length);
			Assert.Equal("echo multi-a\necho multi-b", selected.GetProperty("selectedText").GetString());
			var selection = await SendToTerminalAsync();
			Assert.True(selection.GetProperty("ran").GetBoolean(), selection.ToString());
			await WaitForLineAsync("multi-a");
			// The shell gets both lines at once. One without a line editor (dash) prints its prompt after the first and shows the output of
			// the second behind it.
			await WaitForLineAsync("multi-b", "$ multi-b");

			// No editor: the command is disabled.
			await app.InvokeAsync("od.close-all-document-views");
			var none = await SendToTerminalAsync();
			Assert.False(none.GetProperty("ran").GetBoolean(), none.ToString());
			await app.InvokeAsync("od.terminal.kill");
		}
		finally
		{
			await app.InvokeAsync("od.close-all-document-views");
			File.Delete(script);
		}

		// Edit > Send to Terminal, as the menu runs it.
		Task<JsonElement> SendToTerminalAsync() => app.InvokeAsync("od.menu.invoke-path",
			"/SharpDevelop/Workbench/MainMenu/Edit", "OpenDevelop.Terminal.SendToTerminalCommand");
	}

	[Fact]
	public async Task TerminalPad_MapsTheMacEditingKeys()
	{
		if (!OperatingSystem.IsMacOS())
			return; // the mapping exists only on macOS
		await ShowPadAsync();
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		// Read 12 raw bytes (no line editing, so Ctrl+U and friends reach us) and print them in hex.
		await SendAsync("stty -icanon -echo min 1 time 0; head -c 12 | od -An -tx1; stty sane\r");
		await Task.Delay(500);
		foreach (var (key, modifiers) in new[] { ("Left", "alt"), ("Right", "alt"), ("Back", "alt"), ("Left", "windows"), ("Right", "windows"), ("Back", "windows"), ("Delete", "windows"), ("Delete", "alt") })
		{
			var result = await app.InvokeAsync("od.terminal.key", key, modifiers);
			Assert.True(result.GetProperty("handled").GetBoolean(), $"{modifiers}+{key}: {result}");
		}
		// Option+Left/Right/Backspace = ESC b / ESC f / ESC DEL; Cmd+Left/Right/Backspace/Delete = Ctrl+A / Ctrl+E / Ctrl+U / Ctrl+K; Option+Delete = ESC d.
		// (BSD od pads its columns, so compare with the runs of spaces collapsed.)
		const string expected = "1b 62 1b 66 1b 7f 01 05 15 0b 1b 64";
		JsonElement screen = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			screen = await app.InvokeAsync("od.terminal.text");
			if (Lines(screen).Any(l => string.Join(" ", l.Split(' ', StringSplitOptions.RemoveEmptyEntries)) == expected))
				break;
			await Task.Delay(100);
		}
		Assert.True(Lines(screen).Any(l => string.Join(" ", l.Split(' ', StringSplitOptions.RemoveEmptyEntries)) == expected), $"The shell never read {expected}.\n{screen}");
		// Cmd+K clears the screen and scrollback, as in VS Code on macOS.
		await SendAsync("printf 'clear-marker\\n'\r");
		await WaitForLineAsync("clear-marker");
		// Cmd+A selects the whole screen, which then holds the marker.
		Assert.True((await app.InvokeAsync("od.terminal.key", "A", "windows")).GetProperty("handled").GetBoolean());
		Assert.Contains("clear-marker", (await app.InvokeAsync("od.terminal.context-menu", 0, 0)).GetProperty("selection").GetString(), StringComparison.Ordinal);
		Assert.True((await app.InvokeAsync("od.terminal.key", "K", "windows")).GetProperty("handled").GetBoolean());
		await Task.Delay(300);
		Assert.DoesNotContain("clear-marker", (await app.InvokeAsync("od.terminal.text")).GetProperty("text").GetString()!, StringComparison.Ordinal);
		await app.InvokeAsync("od.terminal.kill");
	}

	[Fact]
	public async Task TerminalPad_FollowsTheCursorTheProgramAsksFor()
	{
		await ShowPadAsync();
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		async Task ExpectCursorAsync(string sequence, string style, bool visible)
		{
			await SendAsync($"printf '{sequence}'\r");
			JsonElement cursor = default;
			for (var attempt = 0; attempt < 50; attempt++)
			{
				cursor = (await app.InvokeAsync("od.terminal.text")).GetProperty("cursor");
				if (cursor.GetProperty("style").GetString() == style && cursor.GetProperty("visible").GetBoolean() == visible)
					return;
				await Task.Delay(100);
			}
			Assert.Fail($"After {sequence} the cursor never became {style}, visible={visible}: {cursor}");
		}

		// DECSCUSR (CSI Ps SP q): 6 = bar, 4 = underline, 2 = block; DECTCEM (CSI ? 25 l/h) hides and shows it.
		Assert.Equal("block", (await app.InvokeAsync("od.terminal.text")).GetProperty("cursor").GetProperty("style").GetString());
		await ExpectCursorAsync("\\033[6 q", "bar", true);
		await ExpectCursorAsync("\\033[4 q", "underline", true);
		await ExpectCursorAsync("\\033[2 q", "block", true);
		await ExpectCursorAsync("\\033[?25l", "block", false);
		await ExpectCursorAsync("\\033[?25h", "block", true);
		await app.InvokeAsync("od.terminal.kill");
	}

	[Fact]
	public async Task TerminalPad_UsesTheConfiguredFontFamily()
	{
		await ShowPadAsync();
		var dpi = await app.InvokeAsync("od.terminal.dpi-probe");
		Assert.True(dpi.GetProperty("success").GetBoolean(), dpi.ToString());
		Assert.Equal(2, dpi.GetProperty("dpi").GetDouble());
		Assert.True(dpi.GetProperty("after").GetInt32() > dpi.GetProperty("before").GetInt32(), dpi.ToString());
		Assert.True(dpi.GetProperty("beforeWidth").GetDouble() > 0 && dpi.GetProperty("beforeHeight").GetDouble() > 0, dpi.ToString());
		Assert.True(dpi.GetProperty("width").GetDouble() > 0 && dpi.GetProperty("height").GetDouble() > 0, dpi.ToString());
		var original = (await app.InvokeAsync("od.terminal.settings")).GetProperty("fontFamily").GetString()!;
		try
		{
			Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
			await app.InvokeAsync("od.terminal.settings", 0, -1, "default");
			async Task<double> CellWidthAsync() => (await app.InvokeAsync("od.terminal.text")).GetProperty("cellWidth").GetDouble();
			async Task<double> WaitForCellWidthAsync(Func<double, bool> accept)
			{
				double width = 0;
				for (var attempt = 0; attempt < 50; attempt++)
				{
					width = await CellWidthAsync();
					if (accept(width))
						return width;
					await Task.Delay(100);
				}
				Assert.Fail($"The cell width never matched (last {width}).");
				return width;
			}
			var monospace = await WaitForCellWidthAsync(w => w > 0);
			await SendAsync("printf 'A中B\\n'\r");
			await WaitForLineAsync("A中B");
			var fontRuns = await app.InvokeAsync("od.terminal.font-runs");
			Assert.True(fontRuns.GetProperty("success").GetBoolean(), fontRuns.ToString());
			Assert.StartsWith("OpenMono Nerd, Maple Mono CN", fontRuns.GetProperty("rendered").GetString());
			var fontFiles = fontRuns.GetProperty("runs").EnumerateArray().Select(r => Path.GetFileName(r.GetString()!)).ToArray();
			Assert.Contains(fontFiles, name => name.StartsWith("OpenMonoNerd-", StringComparison.OrdinalIgnoreCase));
			Assert.Contains(fontFiles, name => name.StartsWith("MapleMono-CN-", StringComparison.OrdinalIgnoreCase));
			var pixelResize = await app.InvokeAsync("od.terminal.pixel-resize-probe");
			Assert.True(pixelResize.GetProperty("success").GetBoolean(), pixelResize.ToString());
			Assert.Equal(pixelResize.GetProperty("before").GetInt32(), pixelResize.GetProperty("unchanged").GetInt32());
			Assert.Equal(pixelResize.GetProperty("before").GetInt32() + 1, pixelResize.GetProperty("changed").GetInt32());
			Assert.Equal(pixelResize.GetProperty("changed").GetInt32(), pixelResize.GetProperty("repeated").GetInt32());
			Assert.Equal(pixelResize.GetProperty("originalWidth").GetInt32() + 1, pixelResize.GetProperty("changedWidth").GetInt32());
			Assert.Equal(pixelResize.GetProperty("columns").GetInt32(), pixelResize.GetProperty("finalColumns").GetInt32());
			Assert.Equal(pixelResize.GetProperty("rows").GetInt32(), pixelResize.GetProperty("finalRows").GetInt32());
			await SendAsync("printf 'dpi-resize-ok\\n'\r");
			await WaitForLineAsync("dpi-resize-ok");
			Assert.Contains("Menlo", (await app.InvokeAsync("od.terminal.settings")).GetProperty("fontFamily").GetString(), StringComparison.Ordinal);

			// A different family changes the measured cell (Times New Roman's "M" is far wider than a monospace font's), and the grid re-fits.
			var columns = (await app.InvokeAsync("od.terminal.text")).GetProperty("columns").GetInt32();
			await app.InvokeAsync("od.terminal.settings", 0, -1, "Times New Roman");
			var wide = await WaitForCellWidthAsync(w => w > monospace * 1.15);
			var customFont = await app.InvokeAsync("od.terminal.font-runs");
			Assert.Equal("Times New Roman", customFont.GetProperty("selected").GetString());
			Assert.Equal("Times New Roman", customFont.GetProperty("rendered").GetString());
			await WaitForColumnsAsync(c => c < columns);
			// "default" puts the default list back, which measures as before.
			await app.InvokeAsync("od.terminal.settings", 0, -1, "default");
			Assert.Equal(monospace, await WaitForCellWidthAsync(w => Math.Abs(w - monospace) < 0.01));
			Assert.True(wide > monospace);
			await app.InvokeAsync("od.terminal.kill");
		}
		finally
		{
			await app.InvokeAsync("od.terminal.settings", 0, -1, original.StartsWith("Menlo,", StringComparison.Ordinal) ? "default" : original);
		}
	}

	[Fact]
	public async Task TerminalPad_FlashesWhenAProgramRingsTheBell()
	{
		await ShowPadAsync();
		var originalBell = (await app.InvokeAsync("od.terminal.settings")).GetProperty("visualBell").GetBoolean();
		try
		{
			Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
			await app.InvokeAsync("od.terminal.settings", 0, -1, "", "on");
			async Task<(int count, int flashes)> BellAsync()
			{
				var bell = (await app.InvokeAsync("od.terminal.text")).GetProperty("bell");
				return (bell.GetProperty("count").GetInt32(), bell.GetProperty("flashes").GetInt32());
			}
			async Task<(int count, int flashes)> WaitForBellAsync(Func<(int count, int flashes), bool> accept)
			{
				(int count, int flashes) last = default;
				for (var attempt = 0; attempt < 50; attempt++)
				{
					last = await BellAsync();
					if (accept(last))
						return last;
					await Task.Delay(100);
				}
				Assert.Fail($"The bell state never matched (last count={last.count}, flashes={last.flashes}).");
				return last;
			}
			var start = await BellAsync();

			// One BEL rings once and flashes once.
			await SendAsync("printf '\\a'\r");
			var one = await WaitForBellAsync(b => b.count == start.count + 1 && b.flashes == start.flashes + 1);

			// More BELs ring more; the flash may merge bells that arrive within one tick, but it does happen again.
			await SendAsync("printf '\\a\\a'\r");
			var three = await WaitForBellAsync(b => b.count == start.count + 3 && b.flashes > one.flashes);

			// A BEL that only ends a title sequence (OSC 0 ; text BEL) is not a bell.
			await SendAsync("printf '\\033]0;quiet\\007'\r");
			await Task.Delay(700);
			Assert.Equal(three.count, (await BellAsync()).count);

			// With the visual bell off the bell is still counted but nothing flashes.
			await app.InvokeAsync("od.terminal.settings", 0, -1, "", "off");
			var before = await BellAsync();
			await SendAsync("printf '\\a'\r");
			var off = await WaitForBellAsync(b => b.count == before.count + 1);
			await Task.Delay(300);
			Assert.Equal(before.flashes, (await BellAsync()).flashes);
			Assert.Equal(before.flashes, off.flashes);
			await app.InvokeAsync("od.terminal.kill");
		}
		finally
		{
			await app.InvokeAsync("od.terminal.settings", 0, -1, "", originalBell ? "on" : "off");
		}
	}

	/// <summary>
	/// The same selection and link gestures as above, but delivered as real OS pointer and key events at screen coordinates, so the
	/// whole path from the window system to <c>TerminalView</c> is exercised rather than its handler methods.
	/// </summary>
	[Fact]
	public async Task TerminalPad_TakesRealPointerInput_ForSelectionAndLinks()
	{
		await ShowPadAsync();
		// Real pointer coordinates are window-relative; the OS must route them to this app, and the
		// shared fixture leaves other tests' focus behind. Activate before the pointer journey.
		await app.InvokeAsync("od.activate");
		await Task.Delay(300);
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		var scratch = $"/tmp/od-real-{Guid.NewGuid():N}.cs".Substring(0, 22) + ".cs";
		File.WriteAllLines(scratch, new[] { "// a", "// b", "// c" });
		try
		{
			await SendAsync($"printf 'real one two three\\n'; printf 'see %s:2:1\\n' '{scratch}'\r");
			await WaitForLineAsync("real one two three");
			await Task.Delay(500);
			var lines = Lines(await app.InvokeAsync("od.terminal.text")).ToList();
			var wordRow = lines.IndexOf("real one two three");
			var linkRow = lines.FindIndex(l => l.StartsWith("see ", StringComparison.Ordinal));
			Assert.True(wordRow >= 0 && linkRow >= 0, string.Join("\n", lines));

			async Task<(double x, double y)> PointAsync(int column, int row)
			{
				var point = await app.InvokeAsync("od.terminal.screen-point", column, row);
				Assert.True(point.GetProperty("success").GetBoolean(), point.ToString());
				return (point.GetProperty("x").GetDouble(), point.GetProperty("y").GetDouble());
			}
			async Task<string> SelectionAsync() =>
				(await app.InvokeAsync("od.terminal.context-menu", 0, wordRow)).GetProperty("selection").GetString() ?? "";

			// A real click focuses the view (and the pointer event is recorded as delivered to it).
			await app.InvokeAsync("od.pointer-events", true);
			var word = await PointAsync(6, wordRow); // inside "one"
			await app.ClickPointerAsync(word.x, word.y);
			Assert.True((await app.InvokeAsync("od.terminal.screen-point", 0, 0)).GetProperty("focused").GetBoolean());
			Assert.Contains("TerminalView", (await app.InvokeAsync("od.pointer-events", false)).ToString(), StringComparison.Ordinal);

			// Real double click selects the word, a real triple click the line. Each gesture waits out the double-click interval,
			// or the OS counts it as a continuation of the previous click.
			await Task.Delay(900);
			await app.ClickPointerAsync(word.x, word.y, 2);
			Assert.Equal("one", await SelectionAsync());
			await Task.Delay(900);
			await app.ClickPointerAsync(word.x, word.y, 3);
			Assert.Equal("real one two three", await SelectionAsync());

			// A real press, move and release drags a selection.
			await Task.Delay(900);
			var from = await PointAsync(5, wordRow);
			var to = await PointAsync(12, wordRow);
			await app.DragPointerAsync(from.x - 3, from.y, to.x - 3, to.y);
			Assert.Equal("one two", await SelectionAsync());

			// A plain real click on a link does not open it; one with a real Ctrl key held does.
			await app.InvokeAsync("od.close-all-document-views");
			var link = await PointAsync(8, linkRow);
			await Task.Delay(900);
			await app.ClickPointerAsync(link.x, link.y);
			Assert.False((await app.InvokeAsync("od.active-view")).GetProperty("active").GetBoolean());
			await app.KeyDownAsync("ctrl");
			try { await app.ClickPointerAsync(link.x, link.y); }
			finally { await app.KeyUpAsync("ctrl"); }
			JsonElement view = default;
			await OpenDevelopAppFixture.PollUntilAsync(async () =>
			{
				view = await app.InvokeAsync("od.active-view");
				return view.TryGetProperty("fileName", out var f) && f.GetString() == scratch;
			}, TimeSpan.FromSeconds(10));
			Assert.Equal(scratch, view.GetProperty("fileName").GetString());
			Assert.Equal(2, view.GetProperty("caretLine").GetInt32());
		}
		finally
		{
			File.Delete(scratch);
		}
	}

	/// <summary>Real clicks on the toolbar: the shell arrow opens its menu and a shell in it starts a terminal; the combo opens its drop-down.</summary>
	[Fact]
	public async Task TerminalPad_ToolbarWorksWithRealClicks()
	{
		await ShowPadAsync();
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		async Task<JsonElement> ToolbarAsync() => await app.InvokeAsync("od.terminal.toolbar");
		async Task<int> SessionCountAsync() => (await app.InvokeAsync("od.terminal.list")).GetProperty("sessions").GetArrayLength();
		var toolbar = await ToolbarAsync();
		Assert.Equal(JsonValueKind.Object, toolbar.GetProperty("shellArrow").ValueKind);
		Assert.Equal(0, toolbar.GetProperty("shellMenu").GetArrayLength());
		var before = await SessionCountAsync();

		var arrow = toolbar.GetProperty("shellArrow");
		// Now and then a real click does not reach its target: no mouse-down is recorded and no handler runs (the arrow's first click
		// failed in about half of the runs on one machine, a popup entry's in about one in four; the cause is not established).
		// Each step is therefore retried a few times instead of failing on that delivery gap; a menu or entry that never works
		// still fails the journey.
		async Task<JsonElement> OpenShellMenuAsync()
		{
			JsonElement shown = default;
			for (var attempt = 0; attempt < 3; attempt++)
			{
				await app.ClickPointerAsync(arrow.GetProperty("x").GetDouble(), arrow.GetProperty("y").GetDouble());
				await OpenDevelopAppFixture.PollUntilAsync(async () =>
				{
					shown = (await ToolbarAsync()).GetProperty("shellMenu");
					return shown.GetArrayLength() > 0;
				}, TimeSpan.FromSeconds(2));
				if (shown.GetArrayLength() > 0)
					break;
			}
			return shown;
		}

		// The arrow opens a menu of the installed shells and the default-shell submenu.
		var entries = await OpenShellMenuAsync();
		Assert.True(entries.GetArrayLength() > 1, "The shell menu did not open: " + entries);
		Assert.Equal("Default Shell", entries.EnumerateArray().Last().GetProperty("header").GetString());

		// A real click on an entry only reaches the popup once the pointer has been moved onto it first and the app is not activated
		// again: otherwise the click was seen landing on the main window beneath (the menu closed without running the entry).
		// Choosing the first shell starts a terminal. A click that missed closes the menu, so the next attempt opens it again.
		for (var attempt = 0; attempt < 3 && await SessionCountAsync() == before; attempt++)
		{
			if (attempt > 0)
			{
				entries = await OpenShellMenuAsync();
				Assert.True(entries.GetArrayLength() > 1, "The shell menu did not reopen after a missed entry click: " + entries);
			}
			var first = entries[0];
			var (entryX, entryY) = (first.GetProperty("x").GetDouble(), first.GetProperty("y").GetDouble());
			await app.MovePointerAsync(entryX, entryY);
			await Task.Delay(300);
			await app.ClickPointerAsync(entryX, entryY, ensureForeground: false); // activating the app again would dismiss the popup
			await OpenDevelopAppFixture.PollUntilAsync(async () => await SessionCountAsync() > before, TimeSpan.FromSeconds(2));
		}
		// The entry click skips the app activation (it would dismiss the popup), so a stolen OS focus is indistinguishable from a
		// delivery gap here; the message names both.
		Assert.True(await SessionCountAsync() > before, "Three real clicks on a shell entry started no terminal (delivery gap, or the app lost the OS focus).");
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await ToolbarAsync()).GetProperty("shellMenu").GetArrayLength() == 0, TimeSpan.FromSeconds(3)),
			"The shell menu stayed open after a shell was chosen.");

		// The combo opens its drop-down.
		var combo = (await ToolbarAsync()).GetProperty("combo");
		await app.ClickPointerAsync(combo.GetProperty("x").GetDouble(), combo.GetProperty("y").GetDouble());
		await OpenDevelopAppFixture.PollUntilAsync(async () => (await ToolbarAsync()).GetProperty("comboOpen").GetBoolean(), TimeSpan.FromSeconds(5));
		Assert.True((await ToolbarAsync()).GetProperty("comboOpen").GetBoolean(), "The terminal combo did not open on a real click.");
		await app.InvokeAsync("od.terminal.close-toolbar-popups");
	}

	/// <summary>A real scroll-wheel event over the terminal pages through its scrollback (three lines per notch).</summary>
	[Fact]
	public async Task TerminalPad_ScrollsOnARealWheelEvent()
	{
		if (!OperatingSystem.IsMacOS())
			return; // the wheel is posted through Quartz Event Services
		await ShowPadAsync();
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		await SendAsync("seq 1 200\r");
		await WaitForLineAsync("200");
		async Task<ulong> OffsetAsync() => (await app.InvokeAsync("od.terminal.text")).GetProperty("scrollback").GetProperty("offset").GetUInt64();
		var bottom = await OffsetAsync();
		var point = await app.InvokeAsync("od.terminal.screen-point", 4, 2);
		await app.InvokeAsync("od.activate");
		await app.MovePointerAsync(point.GetProperty("x").GetDouble(), point.GetProperty("y").GetDouble());
		Assert.True(MacWheel.Post(5), "Could not post a wheel event.");
		ulong scrolled = bottom;
		await OpenDevelopAppFixture.PollUntilAsync(async () => (scrolled = await OffsetAsync()) < bottom, TimeSpan.FromSeconds(5));
		Assert.True(scrolled < bottom, $"The real wheel event did not scroll the terminal (offset {bottom} -> {scrolled}).");
		Assert.True(MacWheel.Post(-30));
		await OpenDevelopAppFixture.PollUntilAsync(async () => await OffsetAsync() == bottom, TimeSpan.FromSeconds(5));
		Assert.Equal(bottom, await OffsetAsync());
	}

	/// <summary>A real right click that must have reached the terminal. On a busy Mac a press can get lost before it reaches the window
	/// (none is recorded then), so it is sent again; a press that was recorded is never repeated.</summary>
	async Task RightClickAsync(double x, double y)
	{
		JsonElement seen = default;
		await app.InvokeAsync("od.pointer-events", true);
		for (int attempt = 0; attempt < 3 && (attempt == 0 || seen.GetProperty("count").GetInt32() == 0); attempt++) {
			await app.PressPointerAsync(x, y, button: "right");
			await app.ReleasePointerAsync(x, y, button: "right");
			await OpenDevelopAppFixture.PollUntilAsync(async () =>
			{
				seen = await app.InvokeAsync("od.pointer-events", false);
				return seen.GetProperty("count").GetInt32() > 0;
			}, TimeSpan.FromSeconds(3));
		}
		Assert.True(seen.ToString().Contains("TerminalView", StringComparison.Ordinal),
			$"The right press at {x},{y} did not reach the terminal: {seen}; target: {await app.InvokeAsync("od.pointer-target", x, y)}");
	}

	/// <summary>A real right-button press and release over the terminal opens its context menu.</summary>
	[Fact]
	public async Task TerminalPad_OpensItsMenuOnARealRightClick()
	{
		await ShowPadAsync();
		// The right button must reach the terminal's window, not whatever the previous test left
		// in front; activate first, as the real keyboard journey does.
		await app.InvokeAsync("od.activate");
		await Task.Delay(300);
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		await SendAsync("clear\r");
		await Task.Delay(500);
		var point = await app.InvokeAsync("od.terminal.screen-point", 4, 1);
		var (x, y) = (point.GetProperty("x").GetDouble(), point.GetProperty("y").GetDouble());
		Assert.False((await app.InvokeAsync("od.terminal.menu-state")).GetProperty("open").GetBoolean());
		await RightClickAsync(x, y);
		JsonElement state = default;
		await OpenDevelopAppFixture.PollUntilAsync(async () =>
		{
			state = await app.InvokeAsync("od.terminal.menu-state");
			return state.GetProperty("open").GetBoolean();
		}, TimeSpan.FromSeconds(5));
		Assert.True(state.GetProperty("open").GetBoolean(), state.ToString());
		Assert.Equal(new[] { "Copy", "Paste", "Select All", "Clear", "Find..." }, state.GetProperty("headers").EnumerateArray().Select(h => h.GetString()).ToArray());
		Assert.NotEmpty(((await app.InvokeAsync("od.terminal.menu-state", true)).GetProperty("headers")).EnumerateArray());
		Assert.False((await app.InvokeAsync("od.terminal.menu-state")).GetProperty("open").GetBoolean());
	}

	/// <summary>A program that tracks the mouse gets a real right click, and the menu stays away.</summary>
	[Fact]
	public async Task TerminalPad_GivesARealRightClickToAProgramThatTracksTheMouse()
	{
		await ShowPadAsync();
		await app.InvokeAsync("od.activate");
		await Task.Delay(300);
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		await SendAsync("clear; printf '\\033[?1000h\\033[?1006h'; cat -v\r");
		await WaitForMouseTrackingAsync(true);
		var point = await app.InvokeAsync("od.terminal.screen-point", 4, 2);
		var (x, y) = (point.GetProperty("x").GetDouble(), point.GetProperty("y").GetDouble());
		await RightClickAsync(x, y);
		await SendAsync("\r");
		await WaitForAsync("^[[<2;5;3M^[[<2;5;3m");
		Assert.False((await app.InvokeAsync("od.terminal.menu-state")).GetProperty("open").GetBoolean());
		await SendAsync("\u0004printf '\\033[?1000l\\033[?1006l'\r");
		await WaitForMouseTrackingAsync(false);
		await app.InvokeAsync("od.terminal.kill");
	}

	/// <summary>
	/// Typing with real OS key events: the characters reach the shell through WPF's own key and text routing. An input method would
	/// compose the letters first, so the journey runs on the ABC layout and restores the previous input source afterwards.
	/// </summary>
	[Fact]
	public async Task TerminalPad_TakesRealKeyboardInput()
	{
		if (!OperatingSystem.IsMacOS())
			return; // real key injection is the macOS cliclick path
		await ShowPadAsync();
		Assert.True((await app.InvokeAsync("od.terminal.new", "/bin/sh")).GetProperty("success").GetBoolean());
		await SendAsync("clear\r");
		await Task.Delay(500);
		var point = await app.InvokeAsync("od.terminal.screen-point", 2, 3);
		await app.ClickPointerAsync(point.GetProperty("x").GetDouble(), point.GetProperty("y").GetDouble());
		Assert.True((await app.InvokeAsync("od.terminal.screen-point", 0, 0)).GetProperty("focused").GetBoolean());
		// Activate first, then select the layout, then type without activating again: macOS may restore an app's remembered input
		// source when it is activated, which would bring a Pinyin source back mid-typing. A machine with neither ABC nor U.S. enabled
		// fails here rather than skips.
		await app.InvokeAsync("od.activate");
		// Select the input source inside the IDE process: TISSelectInputSource from the test
		// process only changes the source of whichever app is frontmost at that moment, and macOS
		// restores a per-app remembered source on activation, so a Pinyin source could still
		// compose these keys into Chinese characters (echo -> 恶臭).
		await app.InvokeAsync("od.activate");
		var selected = await SelectPlainInputSourceAsync();
		// Before typing, the system must really be on the expected plain English layout: a Pinyin
		// source composes the keys before the app sees them, and the test would type Chinese.
		var system = MacInputSource.Current();
		Assert.True(system == selected, $"The system input source is '{system}', expected the plain English layout '{selected}'. Select the default English input source before running this test.");
		foreach (var key in new[] { "e", "c", "h", "o", "space", "q", "z", "return" })
		{
			Assert.True((await app.KeyDownAsync(key, ensureForeground: false)).GetProperty("ok").GetBoolean());
			await app.KeyUpAsync(key);
			// Neither the IDE's source nor the system's may change while typing.
			Assert.Equal(selected, (await app.GetInputSourceAsync()).GetProperty("current").GetString());
			Assert.Equal(selected, MacInputSource.Current());
		}
		await WaitForLineAsync("qz");
	}

	/// <summary>A plain layout for typing: the first enabled one of ABC and U.S., selected in the
	/// IDE process (DevFlow /api/v1/ui/input-source). Fails when the machine has neither (a test
	/// that types cannot run).</summary>
	async Task<string> SelectPlainInputSourceAsync()
	{
		foreach (var id in new[] { "com.apple.keylayout.ABC", "com.apple.keylayout.US" }) {
			var selected = await app.SelectInputSourceAsync(id);
			if (selected.GetProperty("ok").GetBoolean())
				return selected.GetProperty("current").GetString()!;
		}
		Assert.Fail("Neither the ABC nor the U.S. keyboard layout is enabled: " + await app.GetInputSourceAsync());
		return "";
	}

	async Task WaitForMouseTrackingAsync(bool expected)
	{
		JsonElement last = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			last = await app.InvokeAsync("od.terminal.text");
			if (last.TryGetProperty("mouseTracking", out var mode) && mode.GetBoolean() == expected)
				return;
			await Task.Delay(100);
		}
		Assert.Fail($"Mouse tracking never became {expected}.\n{last}");
	}

	async Task WaitForSessionCountAsync(int expected)
	{
		JsonElement last = default;
		for (var attempt = 0; attempt < 100; attempt++)
		{
			last = await app.InvokeAsync("od.terminal.list");
			if (last.TryGetProperty("sessions", out var sessions) && sessions.GetArrayLength() == expected)
				return;
			await Task.Delay(100);
		}
		Assert.Fail($"Expected {expected} terminals.\n{last}");
	}

	static IEnumerable<string> Lines(JsonElement screen) => (screen.GetProperty("text").GetString() ?? "").Split('\n');

	async Task<JsonElement> WaitForLineAsync(params string[] anyOf)
	{
		JsonElement last = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			last = await app.InvokeAsync("od.terminal.text");
			if (last.TryGetProperty("text", out _) && Lines(last).Any(anyOf.Contains))
				return last;
			await Task.Delay(100);
		}
		Assert.Fail($"The terminal never showed a line '{string.Join("' or '", anyOf)}'.\n{last}");
		return last;
	}

	async Task WaitForBracketedAsync(bool expected)
	{
		JsonElement last = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			last = await app.InvokeAsync("od.terminal.text");
			if (last.TryGetProperty("bracketedPaste", out var mode) && mode.GetBoolean() == expected)
				return;
			await Task.Delay(100);
		}
		Assert.Fail($"Bracketed paste never became {expected}.\n{last}");
	}

	// A login shell reads its profile and rc files before it prints a prompt (seconds with a heavy rc). The view says so while it
	// waits, and what the user types in that time is already queued in the PTY and runs once the shell is up.
	[Fact]
	public async Task TerminalPad_SaysTheShellIsStarting_AndRunsWhatWasTypedBeforeItWasReady()
	{
		await ShowPadAsync();
		// A shell that stays silent for two seconds stands in for a slow rc file, then hands over to a real one.
		var launched = await app.InvokeAsync("od.terminal.launch", "/bin/sh", "[\"-c\",\"sleep 2; echo SHELL_READY; exec /bin/sh\"]", "", "", "Slow start");
		Assert.True(launched.GetProperty("success").GetBoolean(), launched.ToString());

		var waiting = (await app.InvokeAsync("od.terminal.text")).GetProperty("start");
		Assert.False(waiting.GetProperty("hasOutput").GetBoolean(), waiting.ToString());
		Assert.True(waiting.GetProperty("showsStartingNotice").GetBoolean(), waiting.ToString());
		// The notice is really drawn (not just flagged): the view's last paint included it.
		Assert.True(await WaitForRenderAsync(drawn: true), "the starting notice was never painted");
		Assert.True(waiting.GetProperty("spawnMs").GetDouble() < 2000, "starting the PTY is not what takes the time: " + waiting);

		// Typed straight away: the shell has not even started reading, yet the command must run. Its result (42) differs from the
		// echoed command line, so seeing it proves the shell executed the queued input.
		await SendAsync("echo EARLY_$((20+22))\r");
		var ready = await WaitForAsync("SHELL_READY");
		var screen = await WaitForAsync("EARLY_42");
		Assert.True(ready.GetProperty("start").GetProperty("hasOutput").GetBoolean());
		var started = screen.GetProperty("start");
		Assert.False(started.GetProperty("showsStartingNotice").GetBoolean(), started.ToString());
		Assert.True(await WaitForRenderAsync(drawn: false), "the starting notice was still painted after the shell had written output");
		Assert.True(started.GetProperty("firstOutputMs").GetDouble() > 0, started.ToString());
	}

	/// <summary>
	/// Shows the pad and waits for the terminal it starts by itself when it is first created (that start is
	/// asynchronous): without it an absolute session count taken right away races with that shell appearing.
	/// </summary>
	async Task ShowPadAsync()
	{
		var pad = await app.InvokeAsync("od.show-pad", "TerminalPad");
		Assert.True(pad.GetProperty("found").GetBoolean(), "Terminal pad is not registered.\n" + pad);
		await WaitForAtLeastOneSessionAsync();
	}

	async Task WaitForAtLeastOneSessionAsync()
	{
		JsonElement last = default;
		for (var attempt = 0; attempt < 100; attempt++)
		{
			last = await app.InvokeAsync("od.terminal.list");
			if (last.TryGetProperty("sessions", out var sessions) && sessions.GetArrayLength() >= 1)
				return;
			await Task.Delay(100);
		}
		Assert.Fail($"The Terminal pad never started its first terminal.\n{last}");
	}

	async Task KeyAsync(string key, string modifiers = "")
	{
		var result = await app.InvokeAsync("od.terminal.key", key, modifiers);
		Assert.True(result.TryGetProperty("handled", out var handled) && handled.GetBoolean(), $"Terminal did not take {modifiers} {key}: {result}");
	}

	Task<JsonElement> SendAsync(string text) => app.InvokeAsync("od.terminal.send", text);

	// The view repaints on a timer, so the painted state follows the logical one by a frame or two.
	async Task<bool> WaitForRenderAsync(bool drawn)
	{
		for (var attempt = 0; attempt < 50; attempt++)
		{
			var start = (await app.InvokeAsync("od.terminal.text")).GetProperty("start");
			if (start.GetProperty("noticePainted").GetBoolean() == drawn)
				return true;
			await Task.Delay(100);
		}
		return false;
	}

	async Task<JsonElement> WaitForAsync(string expected)
	{
		JsonElement last = default;
		// A first pwsh on a busy machine takes several seconds before it prints anything.
		for (var attempt = 0; attempt < 200; attempt++)
		{
			last = await app.InvokeAsync("od.terminal.text");
			if (last.TryGetProperty("text", out var text) && (text.GetString() ?? "").Contains(expected))
				return last;
			await Task.Delay(100);
		}
		Assert.Fail($"The terminal never showed '{expected}'.\n{last}");
		return last;
	}

	/// <summary>Waits for text that may wrap across the terminal's lines (a long path), so the
	/// screen is joined without its line breaks before matching.</summary>
	async Task<JsonElement> WaitForJoinedTextAsync(string expected)
	{
		JsonElement last = default;
		for (var attempt = 0; attempt < 50; attempt++)
		{
			last = await app.InvokeAsync("od.terminal.text");
			if (last.TryGetProperty("text", out _) && string.Concat(Lines(last)).Contains(expected, StringComparison.Ordinal))
				return last;
			await Task.Delay(100);
		}
		Assert.Fail($"The terminal never showed '{expected}' (joined).\n{last}");
		return last;
	}
}
