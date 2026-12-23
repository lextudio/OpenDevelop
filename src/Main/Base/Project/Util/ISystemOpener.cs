#nullable enable
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// Hands a link, a file or a folder to the operating system, which opens it outside the IDE. Where the system does that in another
/// way than through a process, register one with <c>SD.Services.AddService(typeof(ISystemOpener), ...)</c>; without one, the
/// shell of the desktop opens them (<see cref="ShellOpener"/>).
/// </summary>
/// <remarks>
/// The members may be called from any thread and do not wait for the program that opens. When nothing opens, they throw an
/// <see cref="System.InvalidOperationException"/> or a <see cref="System.ComponentModel.Win32Exception"/> whose message can be shown to the user.
/// </remarks>
public interface ISystemOpener
{
	/// <summary>Opens a web address in the browser. It can also be the file: address of a page that the IDE wrote.</summary>
	void OpenLink(string address);

	/// <summary>Opens a file in the program that the system has for it.</summary>
	void OpenFile(string path);

	/// <summary>Shows a folder in the file manager.</summary>
	void OpenFolder(string path);

	/// <summary>Shows a file in its folder, selected where the file manager can do that. By default opens the folder.</summary>
	void ShowInFolder(string path) => OpenFolder(Path.GetDirectoryName(Path.GetFullPath(path))!);
}

/// <summary>Lets the shell of the desktop open everything: ShellExecute on Windows, open on macOS, xdg-open on Linux.</summary>
public sealed class ShellOpener : ISystemOpener
{
	public static ShellOpener Instance { get; } = new ShellOpener();

	ShellOpener() { }

	/// <summary>What opens links, files and folders: the registered service, or <see cref="Instance"/>.</summary>
	public static ISystemOpener Current => Registered ?? Instance;

	/// <summary>The registered service, or null on a desktop. For a caller whose desktop way is not the shell's.</summary>
	public static ISystemOpener? Registered => SD.GetService<ISystemOpener>();

	public void OpenLink(string address) => Open(address);

	public void OpenFile(string path) => Open(path);

	public void OpenFolder(string path) => Open(path);

	public void ShowInFolder(string path) => Process.Start(ShowCommand(Path.GetFullPath(path), OperatingSystem.IsWindows(), OperatingSystem.IsMacOS()))?.Dispose();

	/// <summary>Explorer and Finder select the file. The file managers of Linux have no common way to, so its folder is opened.</summary>
	static ProcessStartInfo ShowCommand(string path, bool windows, bool macOS)
	{
		// Explorer parses its command line itself: the switch and the quoted path are one argument, which ArgumentList would quote as a whole.
		if (windows)
			return new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"");
		if (macOS)
			return new ProcessStartInfo("open") { ArgumentList = { "-R", path } };
		return new ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true };
	}

	/// <summary>Opens something for a command of the user, who is told when it does not open.</summary>
	internal static void OpenOrTell(Action<ISystemOpener> open)
	{
		try {
			open(Current);
		} catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) {
			SD.MessageService.ShowError(ex.Message);
		}
	}

	static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
}
