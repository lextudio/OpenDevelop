#nullable enable
using System.Diagnostics;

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

	static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
}
