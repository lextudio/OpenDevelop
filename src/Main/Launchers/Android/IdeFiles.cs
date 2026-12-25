using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace OpenDevelop.Launchers.Android;

/// <summary>
/// The application's folder on the device, where run.sh puts the IDE. The launcher's other half, Ide/, is a file there too: it is compiled
/// against the IDE's assemblies, which the package does not have.
/// </summary>
static class IdeFiles
{
	public static string Folder { get; } = global::Android.App.Application.Context.FilesDir!.AbsolutePath;

	/// <summary>Whether the packed .NET SDK is there; without it the IDE runs, but does not build.</summary>
	public static bool HasSdk => Directory.Exists(Path.Combine(Folder, "dotnet"));

	static readonly Lazy<Assembly> launcher = new(() => AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(Folder, "OpenDevelop.Android.Ide.dll")));

	/// <summary>A public static method of the launcher's other half; the type by its name below OpenDevelop.Launchers.</summary>
	public static T Method<T>(string type, string method) where T : Delegate
		=> launcher.Value.GetType("OpenDevelop.Launchers." + type, throwOnError: true)!.GetMethod(method)!.CreateDelegate<T>();

	/// <summary>Makes the runtime look for assemblies in the IDE's folder after the package.</summary>
	public static void ResolveFromIde()
	{
		string ide = Path.Combine(Folder, "ide");
		AssemblyLoadContext.Default.Resolving += (context, name) => {
			string file = Path.Combine(ide, name.CultureName ?? "", name.Name + ".dll");
			return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
		};
	}
}
