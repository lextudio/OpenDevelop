using System.IO;
using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Loader;
using LibreWPF.Hosting;

namespace OpenDevelop.Launchers.Browser;

/// <summary>What runs in place of the IDE in the worker of the WPF designer (wwwroot/design-worker.js), which uses the page's runtime a second
/// time: the WPF design host, whose assemblies are files as well.</summary>
static partial class DesignLauncher
{
	/// <summary>The fonts of the page, which are in its folder fonts/.</summary>
	[JSExport]
	internal static string[] Fonts() => LibreWpfEntry.Fonts.Distinct(StringComparer.Ordinal).ToArray();

	/// <summary>Ends when the IDE does no longer need the host.</summary>
	[JSExport]
	internal static Task Run(string folder, string token, string[] fonts)
	{
		AssemblyLoadContext.Default.Resolving += (context, name) => {
			string file = Path.Combine(folder, name.Name + ".dll");
			return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
		};
		// Without an entry assembly a designed program takes itself for the one that was started, and opens its window.
		Assembly.SetEntryAssembly(typeof(DesignLauncher).Assembly);
		return Assembly.Load("OpenDevelop.Launchers.Browser.DesignHost")
			.GetType("OpenDevelop.Launchers.Browser.DesignHost.Host", throwOnError: true)!
			.GetMethod("Run")!
			.CreateDelegate<Func<string, string[], Task>>()(token, fonts);
	}
}
