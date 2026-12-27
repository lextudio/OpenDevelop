using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace OpenDevelop.Launchers.Android;

/// <summary>
/// The IDE's files on the device, see <see cref="PackedFiles"/>. The launcher's other half, Ide/, is a file there too: it is compiled
/// against the IDE's assemblies, which the package has only in its archive.
/// </summary>
static class IdeFiles
{
	/// <summary>The application's folder on the device, with the settings and the files of the user.</summary>
	public static string Data { get; } = FindData();

	/// <summary>The unpacked files.</summary>
	public static string Folder { get; } = Path.Combine(Data, "app");

	/// <summary>Android names the folder /data/user/0/..., but the working folder of a process there is /data/data/.... MSBuild compares the two: with
	/// the first name Pages/Index.cshtml becomes Index.cshtml, which is no page.</summary>
	static string FindData()
	{
		string before = Directory.GetCurrentDirectory();
		Directory.SetCurrentDirectory(global::Android.App.Application.Context.FilesDir!.AbsolutePath);
		string data = Directory.GetCurrentDirectory();
		Directory.SetCurrentDirectory(before);
		return data;
	}

	/// <summary>Whether the packed .NET SDK is there; without it the IDE runs, but does not build.</summary>
	public static bool HasSdk => Directory.Exists(Path.Combine(Folder, "dotnet"));

	static readonly Lazy<Assembly> launcher = new(() => AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(Folder, "OpenDevelop.Android.Ide.dll")));

	/// <summary>A public static method of the launcher's other half; the type by its name below OpenDevelop.Launchers.</summary>
	public static T Method<T>(string type, string method) where T : Delegate
		=> launcher.Value.GetType("OpenDevelop.Launchers." + type, throwOnError: true)!.GetMethod(method)!.CreateDelegate<T>();

	/// <summary>Puts a link where the IDE looks for a program or native library. Android starts programs only from the package's own folder.</summary>
	public static void LinkToPackage(string path, string library)
	{
		string link = Path.Combine(Folder, path);
		Directory.CreateDirectory(Path.GetDirectoryName(link)!);
		// Every installation has another folder for them.
		File.Delete(link);
		File.CreateSymbolicLink(link, Path.Combine(global::Android.App.Application.Context.ApplicationInfo!.NativeLibraryDir!, library));
	}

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
