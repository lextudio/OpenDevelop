using System.Reflection;
using System.Runtime.Loader;

namespace OpenDevelop.Launchers.Browser.Build;

/// <summary>The .NET SDK that the page unpacks for its workers, one version (pack-sdk.ps1).</summary>
static class SdkFolder
{
	/// <summary>The folder of `dotnet`, as in Page/wwwroot/filesystem.js.</summary>
	public const string Dotnet = "/usr/local/share/dotnet";

	static readonly Lazy<string> path = new(() => Directory.GetDirectories(Dotnet + "/sdk").Single());

	public static string Path => path.Value;
	public static string Version => System.IO.Path.GetFileName(Path);

	/// <summary>MSBuild's own references, which no deps.json resolves here.</summary>
	public static void LoadAssembliesFromIt() => AssemblyLoadContext.Default.Resolving += (context, name) => {
		string file = System.IO.Path.Combine(Path, name.Name + ".dll");
		return File.Exists(file) ? Load(context, file) : null;
	};

	static Assembly Load(AssemblyLoadContext context, string file)
	{
		try {
			return context.LoadFromAssemblyPath(file);
		} catch (FileLoadException) {
			return Assembly.LoadFile(file); // Another version of it is loaded.
		}
	}
}
