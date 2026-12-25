#nullable enable
using System;
using System.ComponentModel;
using System.Diagnostics;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>Opens a terminal for the user in a folder, for the commands of the Project Browser and the file tabs.</summary>
public static class TerminalOpener
{
	/// <summary>
	/// Opens the integrated Terminal pad when the Terminal add-in is loaded, else the terminal application of the system. Does nothing
	/// but say so in the status bar when the workspace may not start a terminal; a terminal that does not start is reported to the user.
	/// </summary>
	public static void OpenIn(string directory)
	{
		if (!WorkspaceTrust.Demand(TrustCapability.LaunchTerminal))
			return;
		if (SD.GetService<ITerminalHost>() is { } integrated) {
			integrated.OpenTerminalAsync(directory).FireAndForget();
			return;
		}
		try {
			var terminals = SystemTerminals(directory, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());
			for (int i = 0; ; i++) {
				try {
					Process.Start(terminals[i])?.Dispose();
					return;
				} catch (Win32Exception) when (i < terminals.Length - 1) {
					// Not installed (the App Execution Alias of Windows Terminal throws too): the next one.
				}
			}
		} catch (Exception ex) {
			SD.MessageService.ShowException(ex, "Failed to open a terminal.");
		}
	}

	/// <summary>The terminal applications to try, in this order. Each argument is its own, so that a folder's name may have spaces and quotes.</summary>
	static ProcessStartInfo[] SystemTerminals(string directory, bool windows, bool macOS)
	{
		if (windows)
			return [
				new ProcessStartInfo("wt.exe", "-d \"" + directory + "\"") { UseShellExecute = true },
				new ProcessStartInfo("cmd.exe") { WorkingDirectory = directory, UseShellExecute = true }
			];
		if (macOS)
			return [new ProcessStartInfo("open") { ArgumentList = { "-a", "Terminal", directory } }];
		// The first is the user's own choice on Debian and Ubuntu; other distributions do not have it. GNOME's and Xfce's terminals hand
		// the request to a program that runs already, so they are told the folder.
		return [
			new ProcessStartInfo("x-terminal-emulator") { WorkingDirectory = directory },
			new ProcessStartInfo("gnome-terminal") { WorkingDirectory = directory, ArgumentList = { "--working-directory=" + directory } },
			new ProcessStartInfo("konsole") { WorkingDirectory = directory, ArgumentList = { "--workdir", directory } },
			new ProcessStartInfo("xfce4-terminal") { WorkingDirectory = directory, ArgumentList = { "--working-directory=" + directory } },
			new ProcessStartInfo("xterm") { WorkingDirectory = directory }
		];
	}
}
