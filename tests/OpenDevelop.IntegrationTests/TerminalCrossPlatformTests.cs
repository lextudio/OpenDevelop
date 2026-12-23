using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// A deliberately small, shell-agnostic Terminal journey for the Windows CI lane.
/// The richer <see cref="TerminalPadTests"/> suite uses POSIX programs and remains macOS coverage.
/// </summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class TerminalCrossPlatformTests(OpenDevelopAppFixture app)
{
	[Fact]
	public async Task TerminalPad_StartsTheDetectedShell_RendersOutput_AndSplitsBothWays()
	{
		var shown = await app.InvokeAsync("od.show-pad", "TerminalPad");
		Assert.True(shown.GetProperty("found").GetBoolean(), shown.ToString());

		var shellInfo = await app.InvokeAsync("od.terminal.shells");
		Assert.True(shellInfo.GetProperty("success").GetBoolean(), shellInfo.ToString());
		var shells = shellInfo.GetProperty("shells").EnumerateArray().Select(s => s.GetString()).ToList();
		Assert.NotEmpty(shells);
		Assert.Contains(shellInfo.GetProperty("default").GetString(), shells);

		var first = await app.InvokeAsync("od.terminal.new");
		Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
		try {
			await app.InvokeAsync("od.terminal.send", OperatingSystem.IsWindows() ? "echo terminal-cross-platform\r" : "printf 'terminal-cross-platform\\n'\r");
			var screen = await WaitForTextAsync("terminal-cross-platform");
			Assert.True(screen.GetProperty("columns").GetInt32() > 20, screen.ToString());
			Assert.True(screen.GetProperty("rows").GetInt32() > 0, screen.ToString());

			if (OperatingSystem.IsWindows())
				await AssertOutOfBandConPtyAsync();

			var split = await app.InvokeAsync("od.terminal.split");
			Assert.True(split.GetProperty("success").GetBoolean(), split.ToString());
			Assert.Equal(first.GetProperty("group").GetInt32(), split.GetProperty("group").GetInt32());
			var sessions = await WaitForGroupSizeAsync(first.GetProperty("group").GetInt32(), 2);
			Assert.All(sessions, pane => Assert.True(pane.GetProperty("columns").GetInt32() > 0, pane.ToString()));

			// Exercise the public vertical split action on both CI platforms. It must add a
			// third leaf to the same nested group instead of flattening the horizontal split.
			var vertical = await app.InvokeAsync("od.terminal.split-vertical");
			Assert.True(vertical.GetProperty("success").GetBoolean(), vertical.ToString());
			Assert.Equal(first.GetProperty("group").GetInt32(), vertical.GetProperty("group").GetInt32());
			sessions = await WaitForGroupSizeAsync(first.GetProperty("group").GetInt32(), 3);
			Assert.All(sessions, pane => Assert.True(pane.GetProperty("rows").GetInt32() > 0, pane.ToString()));
		}
		finally {
			await app.InvokeAsync("od.terminal.kill");
			await app.InvokeAsync("od.terminal.kill");
		}
	}

	/// <summary>
	/// The pad starts a terminal when it shows, which ended in the exception dialog in Restricted Mode; and the debugger itself
	/// started the program when its caller had not asked for trust.
	/// </summary>
	[Fact]
	public async Task RestrictedMode_StartsNoProgramAndNoTerminal_AndShowsNoExceptionDialog()
	{
		using var work = new IsolatedWorkspace("restricted-terminal");
		string marker = Path.Combine(work.Root, "ran.txt");
		string project = work.Write("solution/App/App.csproj",
			"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
		work.Write("solution/App/Program.cs", $"System.IO.File.WriteAllText({JsonSerializer.Serialize(marker)}, \"\");\n");
		string solution = work.Write("solution/App.slnx", "<Solution><Project Path=\"App/App.csproj\" /></Solution>\n");
		// Built outside the IDE: there is a program to run, though the IDE may not build it.
		using (var build = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(OpenDevelopAppFixture.ResolveDotNetHost()) {
			ArgumentList = { "build", project, "-nologo", "-v:q" }, WorkingDirectory = work.Root })!) {
			await build.WaitForExitAsync(TestContext.Current.CancellationToken);
			Assert.Equal(0, build.ExitCode);
		}

		using var ide = await work.StartIdeAsync();
		async Task<string> DialogsAsync() => (await ide.InvokeAsync("od.test.suppressed-dialogs", true)).GetProperty("dialogs").ToString();
		async Task<string?> StatusAsync() => (await ide.InvokeAsync("od.status-bar.message")).GetProperty("message").GetString();
		Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
		Assert.Contains("Restricted Mode", await DialogsAsync()); // the trust prompt; nobody answers it

		var run = await ide.InvokeAsync("od.debug.run-without-debugging");
		Assert.False(run.GetProperty("success").GetBoolean(), run.ToString());
		Assert.StartsWith("Running, debugging and testing is disabled", await StatusAsync());
		string warning = await DialogsAsync();
		Assert.StartsWith("[\"Running, debugging and testing is disabled", warning); // a warning, not "exception: ..."

		Assert.True((await ide.InvokeAsync("od.show-pad", "TerminalPad")).GetProperty("found").GetBoolean());
		await AssertRefusedAsync("showing the pad");
		foreach (string command in new[] { "NewTerminalCommand", "SplitTerminalCommand", "SplitTerminalVerticalCommand" }) {
			await InvokeAsync("/SharpDevelop/Pads/TerminalPad/ToolBar", command);
			await AssertRefusedAsync(command);
		}
		foreach (string command in new[] { "ShowTerminalCommand", "NewTerminalFromMenuCommand" }) {
			await InvokeAsync("/SharpDevelop/Workbench/MainMenu/View", command);
			await AssertRefusedAsync(command);
		}
		Assert.False(File.Exists(marker), "The program of a restricted workspace ran.");

		// Without the restricted workspace, View > Terminal fills the pad that stayed empty.
		await ide.InvokeAsync("od.close-solution");
		await InvokeAsync("/SharpDevelop/Workbench/MainMenu/View", "ShowTerminalCommand");
		var list = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.terminal.list"), l => l.GetProperty("sessions").GetArrayLength() > 0, 20);
		Assert.Equal(1, list.GetProperty("sessions").GetArrayLength());

		async Task InvokeAsync(string menu, string command)
		{
			var result = await ide.InvokeAsync("od.menu.invoke-path", menu, "OpenDevelop.Terminal." + command);
			Assert.True(result.GetProperty("success").GetBoolean() && result.GetProperty("ran").GetBoolean(), command + ": " + result);
		}
		async Task AssertRefusedAsync(string what)
		{
			await Task.Delay(1000, TestContext.Current.CancellationToken); // the start and its failure are not awaited by the command
			Assert.Equal("[]", await DialogsAsync());
			Assert.True((await StatusAsync())?.StartsWith("Starting a terminal is disabled"), what);
			Assert.Equal(0, (await ide.InvokeAsync("od.terminal.list")).GetProperty("sessions").GetArrayLength());
		}
	}

	/// <summary>
	/// The terminal can run on the ConPTY host staged beside the add-in (OpenConsole.exe next to conpty.dll) or, when that is
	/// missing, silently on the in-box conhost. Both render text, so the journey above cannot tell them apart; the running
	/// host's own path can.
	/// </summary>
	static async Task AssertOutOfBandConPtyAsync()
	{
		const string script = "$o = Get-Process -Name OpenConsole,conhost -ErrorAction SilentlyContinue | ForEach-Object { \"$($_.ProcessName)=$($_.Path)\" }; $o -join '|'";
		var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script])
		{
			RedirectStandardOutput = true,
			UseShellExecute = false,
			CreateNoWindow = true,
		};
		using var process = System.Diagnostics.Process.Start(psi)!;
		var output = (await process.StandardOutput.ReadToEndAsync()).Trim();
		await process.WaitForExitAsync();

		var stagedHosts = output.Split('|', StringSplitOptions.RemoveEmptyEntries)
			.Where(h => h.StartsWith("OpenConsole=", StringComparison.OrdinalIgnoreCase) &&
				h.Contains(Path.Combine("AddIns", "Misc", "Terminal") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
			.ToList();
		Assert.True(stagedHosts.Count > 0,
			"No OpenConsole.exe from the add-in's own folder is running, so the terminal is not on the out-of-band ConPTY " +
			$"(or its host is not visible to this user). Console hosts seen: [{output}]");
	}

	async Task<JsonElement> WaitForTextAsync(string expected)
	{
		JsonElement last = default;
		for (var attempt = 0; attempt < 50; attempt++) {
			last = await app.InvokeAsync("od.terminal.text");
			if (last.GetProperty("text").GetString()!.Contains(expected, StringComparison.Ordinal))
				return last;
			await Task.Delay(100);
		}
		Assert.Fail($"Terminal never rendered {expected}.\n{last}");
		return default;
	}

	async Task<List<JsonElement>> WaitForGroupSizeAsync(int groupId, int expected)
	{
		List<JsonElement> group = [];
		for (var attempt = 0; attempt < 50; attempt++) {
			var list = await app.InvokeAsync("od.terminal.list");
			group = list.GetProperty("sessions").EnumerateArray().Where(p => p.GetProperty("group").GetInt32() == groupId).ToList();
			if (group.Count == expected)
				return group;
			await Task.Delay(100);
		}
		Assert.Fail($"Terminal group {groupId} never contained {expected} panes.");
		return group;
	}
}
