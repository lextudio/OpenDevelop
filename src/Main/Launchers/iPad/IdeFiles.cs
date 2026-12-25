using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace OpenDevelop.Launchers.iPad;

/// <summary>
/// The IDE's files in the application's bundle, which is read-only, and the folder for its data. The launcher's other half, Ide/, is a file
/// in the bundle too: it is compiled against the IDE's assemblies, which the application's project does not refer to.
/// </summary>
static class IdeFiles
{
	public static string Bundle { get; } = Foundation.NSBundle.MainBundle.BundlePath;

	/// <summary>The folder with Documents and Library.</summary>
	public static string Data { get; } = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments))!;

	static readonly Lazy<Assembly> launcher = new(() => AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(Bundle, "OpenDevelop.iPad.Ide.dll")));

	/// <summary>A public static method of the launcher's other half; the type by its name below OpenDevelop.Launchers.</summary>
	public static T Method<T>(string type, string method) where T : Delegate
		=> launcher.Value.GetType("OpenDevelop.Launchers." + type, throwOnError: true)!.GetMethod(method)!.CreateDelegate<T>();

	/// <summary>Makes the runtime look for assemblies in the folders of the IDE and of the SDK, which the IDE's process uses too. build.ps1 leaves
	/// each library in one of them.</summary>
	public static void ResolveFromIde()
	{
		string ide = Path.Combine(Bundle, "ide"), sdks = Path.Combine(Bundle, "dotnet", "sdk");
		string[] folders = [ide, .. Directory.Exists(sdks) ? Directory.GetDirectories(sdks) : []];
		AssemblyLoadContext.Default.Resolving += (context, name) => {
			string? file = folders.Select(folder => Path.Combine(folder, name.CultureName ?? "", name.Name + ".dll")).FirstOrDefault(File.Exists);
			return file != null ? context.LoadFromAssemblyPath(file) : null;
		};
	}
}
