#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project;

/// <summary>Opens a repository that was just copied from a server.</summary>
public static class RepositoryFolder
{
	/// <summary>What there is to open, the best first: the first that has a file, and of those the one nearest to the top.</summary>
	static readonly string[] kinds = ["*.slnx", "*.sln", "*.csproj", "*.vbproj", "*.fsproj", "README.md"];
	const int MostLevels = 6;

	/// <summary>The solution or project of the folder, else its README.md, or null.</summary>
	public static string? FindStart(string folder)
	{
		var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = MostLevels, MatchCasing = MatchCasing.CaseInsensitive };
		return kinds.Select(kind => Directory.EnumerateFiles(folder, kind, options)
			.OrderBy(file => file.Count(letter => letter == Path.DirectorySeparatorChar)).ThenBy(file => file, StringComparer.Ordinal).FirstOrDefault()).FirstOrDefault(file => file != null);
	}

	/// <summary>On the main thread.</summary>
	/// <returns>False: there is nothing that the IDE opens by itself.</returns>
	public static async Task<bool> OpenAsync(string folder)
	{
		if (FindStart(folder) is not { } file)
			return false;
		if (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
			SD.FileService.OpenFile(FileName.Create(file));
		else
			await SD.ProjectService.OpenSolutionOrProjectAsync(FileName.Create(file));
		return true;
	}
}
