using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using ICSharpCode.SharpDevelop.Project.Sdk;
using log4net;
using log4net.Appender;
using log4net.Repository.Hierarchy;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>Prepares the process for the IDE and starts it.</summary>
public static class Starter
{
	// As it is at the start, see SeparateLog.
	static readonly TextWriter console = Console.Out;

	/// <summary>/private/var for /var, as the compiler writes it into the symbols. The debugger compares paths.</summary>
	static string GetRealPath(string folder)
	{
		string before = Directory.GetCurrentDirectory();
		Directory.SetCurrentDirectory(folder);
		string path = Directory.GetCurrentDirectory();
		Directory.SetCurrentDirectory(before);
		return path;
	}

	/// <param name="bundle">The application's bundle.</param>
	/// <param name="data">The folder with Documents and Library.</param>
	/// <param name="launcher">The assembly of the application.</param>
	/// <param name="openLink">Opens a web address in the browser.</param>
	public static Application Create(string bundle, string data, Assembly launcher, Action<string> openLink)
	{
		IdeStart.Log("starting");
		data = GetRealPath(data);
		string ide = Path.Combine(bundle, "ide"), dotnet = Path.Combine(bundle, "dotnet"), home = Path.Combine(data, "Documents");
		bool hasSdk = Directory.Exists(dotnet);
		Environment.SetEnvironmentVariable("HOME", home);
		if (hasSdk) {
			Environment.SetEnvironmentVariable("DOTNET_ROOT", dotnet);
			// The XAML service looks for it, although nothing starts it.
			Environment.SetEnvironmentVariable("DOTNET_HOST_PATH", Path.Combine(dotnet, "dotnet"));
			XamlServer.RunDotnet = DotnetInProcess.Run;
			// The packed packages are in the bundle, where NuGet cannot write.
			Environment.SetEnvironmentVariable("NUGET_PACKAGES", Path.Combine(data, "Library", "nuget"));
			Environment.SetEnvironmentVariable("NUGET_FALLBACK_PACKAGES", Path.Combine(dotnet, "packages"));
			// MSBuild reads these once, and here the IDE uses it before the first build does. Its folder has to be the SDK's: the IDE's has no
			// NuGet.targets, and a restore would do nothing.
			Environment.SetEnvironmentVariable("MSBUILD_EXE_PATH", Path.Combine(Directory.GetDirectories(Path.Combine(dotnet, "sdk")).Single(), "MSBuild.dll"));
			Environment.SetEnvironmentVariable("MSBUILDSINGLELOADCONTEXT", "1");
		}
		IdeStart.Prepare(ide, launcher);
		ConnectInMemory();
		return IdeStart.Create(ide, Path.Combine(data, "Library", "OpenDevelop"), home, otherFiles: null, services => {
			services.AddService(typeof(ISystemOpener), new LinkOpener(openLink, "the iPad"));
			if (hasSdk) {
				services.AddService(typeof(BundledDotNetSdk), new BundledDotNetSdk(dotnet));
				services.AddService(typeof(IProgramProcessStarter), new DotnetInProcess(dotnet, Path.Combine(bundle, "programs")));
			}
		}, () => {
			SeparateLog();
			SetProjectsFolder(Path.Combine(home, "OpenDevelop Projects"));
		}, () => DesignerNotice.Connect("on the iPad", alsoXaml: true), allowUserAddIns: false);
	}

	/// <summary>For new projects. The IDE would ask .NET for the documents, and get the path with the link; a stored path ends with an update of the application.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)] // See ConnectInMemory.
	static void SetProjectsFolder(string folder)
	{
		if (!Directory.Exists(ProjectAndSolutionOptions.DefaultProjectCreationPath) || ProjectAndSolutionOptions.DefaultProjectCreationPath.StartsWith("/var/", StringComparison.Ordinal))
			ProjectAndSolutionOptions.DefaultProjectCreationPath = folder;
	}

	/// <summary>.NET for iOS has no named pipes.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)] // For the types of the IDE's program, see IdeStart.Prepare.
	static void ConnectInMemory() => InMemoryLanguageServers.Enabled = true;

	/// <summary>Sends the IDE's log to the console of the start. A build in this process takes the console's place, and a line of the IDE in its
	/// output would make a list of properties unreadable.</summary>
	static void SeparateLog()
	{
		foreach (var logger in LogManager.GetAllRepositories().OfType<Hierarchy>().SelectMany(hierarchy => hierarchy.GetCurrentLoggers().OfType<Logger>().Append(hierarchy.Root)))
			foreach (var appender in logger.Appenders.ToArray().OfType<AppenderSkeleton>().Where(appender => appender.GetType().Name.Contains("Console"))) {
				var separate = new TextWriterAppender { Writer = console, ImmediateFlush = true, Layout = appender.Layout };
				separate.ActivateOptions();
				logger.RemoveAppender(appender);
				logger.AddAppender(separate);
			}
	}
}
