using System.Runtime.InteropServices.JavaScript;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Opens the repository that the page's address names, once the page has copied it (Page/wwwroot/clone.js).</summary>
static partial class OpenRepository
{
	/// <returns>The folder, or an empty text.</returns>
	[JSImport("globalThis.shell.clone.folder")]
	private static partial Task<string> Folder();

	public static async Task Start()
	{
		string folder = await Folder();
		if (folder == "" || SD.ProjectService.CurrentSolution?.Directory.ToString().StartsWith(folder, StringComparison.Ordinal) == true)
			return; // The last session has brought it back.
		await RepositoryFolder.OpenAsync(folder);
	}
}
