using System.Runtime.InteropServices.JavaScript;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Opens the repository that the page's address names, once the page has copied it (Page/wwwroot/clone.js).</summary>
static partial class OpenRepository
{
	/// <summary>What there is to open, the best first: the first that has a file, and of those the one nearest to the top.</summary>
	static readonly string[] kinds = ["*.slnx", "*.sln", "*.csproj", "*.vbproj", "*.fsproj", "README.md"];
	const int MostLevels = 6;

	/// <returns>The folder, or an empty text.</returns>
	[JSImport("globalThis.shell.clone.folder")]
	private static partial Task<string> Folder();

	public static async Task Start()
	{
		string folder = await Folder();
		if (folder == "" || SD.ProjectService.CurrentSolution?.Directory.ToString().StartsWith(folder, StringComparison.Ordinal) == true)
			return; // The last session has brought it back.
		if (Find(folder) is not { } file)
			return;
		if (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
			SD.FileService.OpenFile(FileName.Create(file));
		else
			await SD.ProjectService.OpenSolutionOrProjectAsync(FileName.Create(file));
	}

	static string? Find(string folder)
	{
		var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = MostLevels, MatchCasing = MatchCasing.CaseInsensitive };
		return kinds.Select(kind => Directory.EnumerateFiles(folder, kind, options)
			.OrderBy(file => file.Count(letter => letter == '/')).ThenBy(file => file, StringComparer.Ordinal).FirstOrDefault()).FirstOrDefault(file => file != null);
	}
}
