using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Which files a worker gets and may change. Code of the user, or of a project of somebody else, runs there: it must not reach the other
/// projects and folders that the page keeps, nor the IDE.</summary>
static class WorkFolders
{
	/// <summary>The packages, and NuGet's settings.</summary>
	const string Packages = Dotnet.Home + "/.nuget";
	const string Samples = "/ide/samples";
	/// <summary>Folders with things of several projects, or of the IDE.</summary>
	static readonly HashSet<string> shared = ["/", Dotnet.Home, "/ide", Samples, "/folders", "/config", "/tmp", "/usr"];
	/// <summary>What MSBuild and NuGet read from the folders above a project.</summary>
	static readonly string[] filesAbove = ["Directory.*.props", "Directory.*.targets", "Directory.*.rsp", "global.json", "nuget.config", "NuGet.config", "NuGet.Config", ".editorconfig"];

	/// <summary>A program gets the open solution if it is one of its programs, and otherwise its own project.</summary>
	public static string[] OfProgram(DotnetRun run)
	{
		string file = run.ProgramFile!;
		string[] solution = [.. OfSolution()];
		// The debugger is the IDE's own, and runs a program of the solution.
		return file.StartsWith("/ide/AddIns/", StringComparison.Ordinal) || solution.Any(folder => IsInside(file, folder))
			? solution
			: [.. Usable(ProjectFolder(Path.GetDirectoryName(file)!))];
	}

	/// <summary>A build gets the projects that it names or that are open, whatever else is in the same folder of the computer, and the packages.</summary>
	public static string[] OfBuild(DotnetRun run)
	{
		string[] named = [.. run.Arguments.Skip(1).Where(argument => argument is [not '-', ..])
			.Select(argument => Path.GetFullPath(Path.Combine(run.Folder, argument))).Where(path => File.Exists(path) || Directory.Exists(path))];
		string[] folders = [.. (named.Length > 0 ? named.Select(path => File.Exists(path) ? Path.GetDirectoryName(path)! : path) : [run.Folder])];
		string[] solution = [.. OfSolution()];
		if (folders.Any(folder => solution.Any(open => IsInside(folder, open) || IsInside(open, folder))))
			folders = [.. folders, .. solution];
		return [.. folders.Select(WholeFolder).SelectMany(Usable).Concat(folders.SelectMany(FilesAbove)).Append(Packages).Distinct()];
	}

	public static string[] OfDesigner() => [.. OfSolution(), Packages];

	/// <summary>The folder of the open solution, and those of its projects that are elsewhere.</summary>
	static IEnumerable<string> OfSolution()
		=> SD.ProjectService.CurrentSolution is { } solution
			? solution.Projects.Select(project => (string)project.Directory).Prepend(solution.Directory).Distinct().SelectMany(Usable)
			: [];

	/// <summary>A folder of the computer, a sample or a repository as a whole, as its projects may use each other.</summary>
	static string WholeFolder(string folder)
	{
		foreach (string top in (string[])["/folders/", Samples + "/"]) {
			if (folder.StartsWith(top, StringComparison.Ordinal))
				return top + folder[top.Length..].Split('/')[0];
		}
		// The outermost repository: a project may use one of a submodule.
		string whole = folder;
		for (string? at = folder; at != null; at = Path.GetDirectoryName(at)) {
			if (!shared.Contains(at) && Path.Exists(Path.Combine(at, ".git")))
				whole = at;
		}
		return whole;
	}

	/// <summary>The nearest folder with a project, or the folder itself.</summary>
	static string ProjectFolder(string folder)
	{
		for (string? at = folder; at != null && !shared.Contains(at); at = Path.GetDirectoryName(at)) {
			if (Directory.EnumerateFiles(at, "*.*proj").Any())
				return at;
		}
		return folder;
	}

	static IEnumerable<string> FilesAbove(string folder)
	{
		for (string? at = Path.GetDirectoryName(folder); at != null; at = Path.GetDirectoryName(at)) {
			foreach (string pattern in filesAbove) {
				foreach (string file in Directory.EnumerateFiles(at, pattern))
					yield return file;
			}
		}
	}

	static IEnumerable<string> Usable(string folder)
	{
		folder = Path.TrimEndingDirectorySeparator(folder);
		bool isOfIde = IsInside(folder, "/ide") && !IsInside(folder, Samples) || IsInside(folder, "/config") || IsInside(folder, "/usr");
		return shared.Contains(folder) || isOfIde ? [] : [folder];
	}

	static bool IsInside(string path, string folder) => path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal);
}
