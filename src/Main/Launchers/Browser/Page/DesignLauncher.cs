using System.IO;
using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Loader;
using LibreWPF.Hosting;

namespace OpenDevelop.Launchers.Browser;

/// <summary>What runs in place of the IDE in the worker of a designer (wwwroot/design-worker.js), which uses the page's runtime a second
/// time: the design host, whose assemblies are files as well.</summary>
static partial class DesignLauncher
{
	/// <summary>The fonts of the page, which are in its folder fonts/.</summary>
	[JSExport]
	internal static string[] Fonts() => LibreWpfEntry.Fonts.Distinct(StringComparer.Ordinal).ToArray();

	/// <summary>Ends when the IDE does no longer need the host.</summary>
	/// <param name="folders">have the host's assemblies</param>
	/// <param name="host">the assembly that starts it, with a class Host</param>
	[JSExport]
	internal static Task Run(string[] folders, string host, string token, string[] fonts)
	{
		AssemblyLoadContext.Default.Resolving += (context, name)
			=> folders.Select(folder => Path.Combine(folder, name.Name + ".dll")).FirstOrDefault(File.Exists) is { } file ? context.LoadFromAssemblyPath(file) : null;
		// Without an entry assembly a designed program takes itself for the one that was started, and opens its window.
		Assembly.SetEntryAssembly(typeof(DesignLauncher).Assembly);
		return Assembly.Load(host)
			.GetType(host + ".Host", throwOnError: true)!
			.GetMethod("Run")!
			.CreateDelegate<Func<string, string[], Task>>()(token, fonts);
	}
}
