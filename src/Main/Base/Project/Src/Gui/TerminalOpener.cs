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
			bool windows = OperatingSystem.IsWindows();
			try {
				Process.Start(SystemTerminal(directory, windows, OperatingSystem.IsMacOS()))?.Dispose();
			} catch (Win32Exception) when (windows) {
				// The App Execution Alias of Windows Terminal throws when it is not installed.
				Process.Start(new ProcessStartInfo("cmd.exe") { WorkingDirectory = directory, UseShellExecute = true })?.Dispose();
			}
		} catch (Exception ex) {
			SD.MessageService.ShowException(ex, "Failed to open a terminal.");
		}
	}

	static ProcessStartInfo SystemTerminal(string directory, bool windows, bool macOS)
	{
		if (windows)
			return new ProcessStartInfo("wt.exe", "-d \"" + directory + "\"") { UseShellExecute = true };
		if (macOS)
			return new ProcessStartInfo("open") { ArgumentList = { "-a", "Terminal", directory } };
		return new ProcessStartInfo("x-terminal-emulator") { WorkingDirectory = directory };
	}
}
