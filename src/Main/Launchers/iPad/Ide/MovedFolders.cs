using System.IO;
using System.Security;
using System.Text.Json;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>
/// An update of the application gives its folder another path, and a folder of the Files app can get one too. The IDE's settings contain
/// paths, and those of a solution or a project are found by its path: both are changed before the IDE reads them.
/// </summary>
static class MovedFolders
{
	/// <param name="config">The folder of the settings.</param>
	/// <param name="data">The application's folder.</param>
	/// <param name="picked">The old and the new paths of folders of the Files app.</param>
	public static void Update(string config, string data, (string Old, string New)[] picked)
	{
		string lastFolder = Path.Combine(config, "folder");
		try {
			Directory.CreateDirectory(config);
			var moved = picked.ToList();
			if (File.Exists(lastFolder) && File.ReadAllText(lastFolder) is var before && before != data)
				moved.Add((before, data));
			foreach (var (old, now) in moved) {
				ChangeTexts(config, old, now);
				string folder = now == data ? Path.Combine(data, "Documents") : now;
				RenameSettings(Path.Combine(config, "preferences"), old, now, folder);
				DeleteBuilt(folder);
			}
			File.WriteAllText(lastFolder, data);
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
			IdeStart.Log("The paths in the settings were not changed: " + e.Message);
		}
	}

	static void ChangeTexts(string config, string old, string now)
	{
		var forms = Forms(old).Zip(Forms(now)).Distinct().ToArray();
		foreach (string file in Directory.EnumerateFiles(config, "*", SearchOption.AllDirectories).Where(file => Path.GetExtension(file) is ".xml" or ".json").ToArray()) {
			string text = File.ReadAllText(file), changed = text;
			foreach (var (from, to) in forms)
				foreach (string end in (string[])["/", "<", "\""])
					changed = changed.Replace(from + end, to + end, StringComparison.Ordinal);
			if (changed != text)
				File.WriteAllText(file, changed);
		}
	}

	/// <summary>A path as it is, in XML and in JSON.</summary>
	static string[] Forms(string path) => [path, SecurityElement.Escape(path), JsonEncodedText.Encode(path).ToString()];

	/// <summary>The files for solutions and projects have names made of the paths, see Solution.GetPreferencesKey and AbstractProject.GetPreferenceFileName.</summary>
	static void RenameSettings(string preferences, string old, string now, string folder)
	{
		if (!Directory.Exists(preferences) || !Directory.Exists(folder))
			return;
		foreach (string file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })) {
			string extension = Path.GetExtension(file);
			Func<string, string>? nameOf = extension is ".sln" or ".slnx" ? path => Hash("solution:" + path.ToUpperInvariant()).ToString("x8") + ".xml"
				: extension.EndsWith("proj", StringComparison.Ordinal) ? path => Path.GetFileName(path) + "." + Hash(path.ToUpperInvariant()).ToString("x") + ".xml"
				: null;
			if (nameOf == null)
				continue;
			string settings = Path.Combine(preferences, nameOf(old + file[now.Length..]));
			if (File.Exists(settings))
				File.Move(settings, Path.Combine(preferences, nameOf(file)), overwrite: true);
		}
	}

	/// <summary>
	/// What a build keeps for the next one is full of paths, and it does not see that they are wrong: a web server would not find the files of its
	/// pages, nor the debugger the source. Without the IDE's own note of the last build, the project is built before it runs.
	/// </summary>
	static void DeleteBuilt(string folder)
	{
		if (!Directory.Exists(folder))
			return;
		var everywhere = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
		foreach (string built in Directory.GetDirectories(folder, "obj", everywhere).Where(built => File.Exists(Path.Combine(built, "project.assets.json")))
			.Concat(Directory.GetDirectories(folder, "build-up-to-date", everywhere).Where(notes => Path.GetFileName(Path.GetDirectoryName(notes)) == ".od")).ToArray())
			Directory.Delete(built, recursive: true);
	}

	static int Hash(string text) => SharpDevelopExtensions.GetStableHashCode(text);
}
