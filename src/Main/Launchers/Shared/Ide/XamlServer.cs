using System.Diagnostics;
using System.IO;
using System.Runtime.Loader;
using Nerdbank.Streams;

namespace OpenDevelop.Launchers.Ide;

/// <summary>Runs the XAML language server in this process. It uses the IDE's Roslyn, so only its own assemblies are packed.</summary>
static class XamlServer
{
	const string Server = "WinUiXaml.LanguageServer";

	/// <summary>Runs `dotnet` for the server where it cannot start a program, see the server's DotnetCommand. Set before the first document opens.</summary>
	public static Func<ProcessStartInfo, CancellationToken, (int ExitCode, string Output, string Error)>? RunDotnet { get; set; }

	/// <param name="commandLine">exec, the server's assembly, its arguments.</param>
	public static Stream? Start(IReadOnlyList<string> commandLine)
	{
		if (commandLine.Count < 2 || Path.GetFileNameWithoutExtension(commandLine[1]) != Server)
			return null;
		var (near, far) = FullDuplexStream.CreatePair();
		Task.Run(() => RunAsync(Path.GetDirectoryName(commandLine[1])!, far, [.. commandLine.Skip(2)])).ContinueWith(ended => {
			IdeStart.Log("XAML service ended" + (ended.Exception == null ? "" : ": " + ended.Exception));
			near.Dispose();
		}, TaskScheduler.Default);
		return near;
	}

	static Task<int> RunAsync(string folder, Stream stream, string[] arguments)
	{
		// They are found by name once they are loaded.
		foreach (string library in new[] { "WinUiXaml.Xaml", "WinUiXaml.Workspace" })
			AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(folder, library + ".dll"));
		if (RunDotnet != null)
			Type.GetType("WinUiXaml.Workspace.DotnetCommand, WinUiXaml.Workspace", throwOnError: true)!.GetProperty("Run")!.SetValue(null, RunDotnet);
		return AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(folder, Server + ".dll"))
			.GetType(Server + ".ServerHost", throwOnError: true)!
			.GetMethod("RunAsync")!.CreateDelegate<Func<Stream, Stream, string[], Task<int>>>()(stream, stream, arguments);
	}
}
