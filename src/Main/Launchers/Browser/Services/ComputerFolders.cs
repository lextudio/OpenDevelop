using System.Runtime.InteropServices.JavaScript;

namespace OpenDevelop.Launchers.Browser;

/// <summary>The folders of the computer, for the button of the IDE's file dialogs. The browser's own pickers do not reach the samples or a
/// folder that is open already, and give one file where a project needs its folder.</summary>
static partial class ComputerFolders
{
	[JSImport("globalThis.shell.folders.available")]
	private static partial bool HasFolders();

	/// <returns>The folder's path in the page, or null.</returns>
	[JSImport("globalThis.shell.folders.pick")]
	private static partial Task<string?> PickFolder();

	public static FileDialogs.Outside Button { get; } = new(
		_ => HasFolders() ? "Open a folder of this computer..." : null,
		async _ => await PickFolder() is { } folder ? [folder] : null);
}
