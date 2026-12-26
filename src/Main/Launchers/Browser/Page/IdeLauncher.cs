using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Loader;
using System.Windows;

namespace OpenDevelop.Launchers.Browser;

/// <summary>
/// Puts the IDE's files into the page's file system and starts the IDE. The page's project names this class as its application; the page
/// owns the event loop. Whatever refers to an assembly of the IDE is in Services, which arrives with the IDE's files.
/// </summary>
public sealed partial class IdeLauncher
{
	const string IdeFolder = "/ide";
	const string ConfigurationFolder = "/config";
	const string HomeFolder = "/home";
	static readonly Stopwatch clock = Stopwatch.StartNew();

	/// <summary>Writes the archives that the page has downloaded, and the files kept from the last visit.</summary>
	[JSImport("globalThis.shell.unpack")]
	private static partial void Unpack(string folder);

	/// <summary>A parameter of the page's address, or an empty text.</summary>
	[JSImport("globalThis.shell.option")]
	private static partial string Option(string name);

	static void Log(string text) => Console.WriteLine($"[launcher] {clock.ElapsedMilliseconds} ms: {text}");

	/// <summary>The SDK's start code assigns the launcher to an <see cref="Application"/>.</summary>
	public static implicit operator Application(IdeLauncher _)
	{
		if (ProgramLauncher.IsWanted())
			return ProgramLauncher.Run();
		try {
			Unpack(IdeFolder);
			Log("files unpacked");
			Environment.SetEnvironmentVariable("HOME", HomeFolder);
			Environment.SetEnvironmentVariable("DEVFLOW_DISABLE", "1");
			foreach (string folder in new[] { HomeFolder, ConfigurationFolder, Path.GetTempPath() })
				Directory.CreateDirectory(folder);
			AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", IdeFolder + "/");
			AssemblyLoadContext.Default.Resolving += LoadFromIdeFolder;
			RunModuleInitializersOfIde();
			string[] files = Option("open").Split(';', StringSplitOptions.RemoveEmptyEntries);
			return CreateIde()(IdeFolder, ConfigurationFolder, files, Log);
		} catch (Exception e) {
			Log("start failed: " + e);
			throw;
		}
	}

	/// <summary>Asked only for what the page's runtime does not have itself.</summary>
	static Assembly? LoadFromIdeFolder(AssemblyLoadContext context, AssemblyName name)
	{
		string file = Path.Combine(IdeFolder, name.CultureName ?? "", name.Name + ".dll");
		return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
	}

	/// <summary>They read the entry assembly, as in a program that was started.</summary>
	static void RunModuleInitializersOfIde()
	{
		Assembly ide = AssemblyLoadContext.Default.LoadFromAssemblyPath(IdeFolder + "/OpenDevelop.dll");
		// One of them, WindowsFormsStartup, prepares Windows Forms unless another assembly was started.
		Assembly.SetEntryAssembly(typeof(IdeLauncher).Assembly);
		RuntimeHelpers.RunModuleConstructor(ide.ManifestModule.ModuleHandle);
		Assembly.SetEntryAssembly(ide);
	}

	/// <summary>BrowserStartup.Create of the Services project.</summary>
	static Func<string, string, string[], Action<string>, Application> CreateIde()
		=> Assembly.Load("OpenDevelop.Launchers.Browser.Services")
			.GetType("OpenDevelop.Launchers.Browser.BrowserStartup", throwOnError: true)!
			.GetMethod("Create")!
			.CreateDelegate<Func<string, string, string[], Action<string>, Application>>();
}
