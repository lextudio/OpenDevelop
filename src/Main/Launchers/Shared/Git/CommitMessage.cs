using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers;

/// <summary>For the Commit command of the Projects pad, which runs `git commit`: git opens an editor then, which a tablet and a browser do not have.</summary>
static class CommitMessage
{
	public const string Missing = "Aborting commit due to empty commit message.\n";

	public static bool IsMissing(string[] arguments) => arguments is [.., "commit"];

	/// <summary>Asks the user; on the main thread.</summary>
	/// <returns>The complete arguments, or null when there is no message.</returns>
	public static string[]? Ask(string[] arguments)
	{
		string? message = SD.MessageService.ShowInputBox("git commit --all", "The message for a commit of all changes in this repository:", "");
		return string.IsNullOrWhiteSpace(message) ? null : [.. arguments, "--all", "-m", message];
	}
}
