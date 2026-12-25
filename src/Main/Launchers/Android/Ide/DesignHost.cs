using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>
/// Serves one `dotnet exec .../WpfDesign.SurfaceHost.dll --port N --token T` of the IDE in the designer process, which ends with it. The host's
/// own libraries come from its folder, WPF from the package.
/// </summary>
public static class DesignHost
{
	const string HostAssembly = "WpfDesign.SurfaceHost.dll";

	static void Log(string text) => Console.WriteLine("[designer] " + text);

	internal static string SocketPath(string files) => Path.Combine(WorkerProtocol.SocketFolder(files), "design");

	public static void Run(string files, string[] fonts, Assembly launcher)
	{
		string path = SocketPath(files);
		var listener = WorkerProtocol.Listen(path);
		using var program = new WorkerProtocol(listener.Accept());
		// A second program waits for the next process.
		listener.Dispose();
		File.Delete(path);

		int code = 1;
		int host = Array.FindIndex(program.Arguments, argument => Path.GetFileName(argument) == HostAssembly);
		if (host < 0)
			program.Error.WriteLine($"dotnet {string.Join(' ', program.Arguments)}: not available on Android");
		else
			code = RunHost(program, files, program.Arguments[host], program.Arguments[(host + 1)..], fonts, launcher);
		program.SendExitCode(code);
		Log("ended with " + code);
	}

	static int RunHost(WorkerProtocol program, string files, string hostAssembly, string[] arguments, string[] fonts, Assembly launcher)
	{
		program.Gone.Register(() => Environment.Exit(0));
		foreach (var (name, value) in program.Environment)
			Environment.SetEnvironmentVariable(name, value);
		string host = Path.GetDirectoryName(hostAssembly)!;
		Directory.SetCurrentDirectory(program.Folder);
		AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", host + "/");
		AssemblyLoadContext.Default.Resolving += (context, name) => new[] { host, Path.Combine(files, "ide") }
			.Select(folder => Path.Combine(folder, name.Name + ".dll")).FirstOrDefault(File.Exists) is { } file ? context.LoadFromAssemblyPath(file) : null;
		// The designed program is not this process's program.
		Assembly.SetEntryAssembly(launcher);
		TextWriter log = Console.Out;
		Console.SetOut(new Both(program.Output, log));
		Console.SetError(new Both(program.Error, log));
		try {
			return AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(host, "OpenDevelop.Android.DesignHost.dll"))
				.GetType("OpenDevelop.Launchers.Android.DesignHost.Host", throwOnError: true)!
				.GetMethod("Run")!.CreateDelegate<Func<string[], string[], int>>()(arguments, fonts);
		} catch (Exception ex) {
			Console.Error.WriteLine(ex);
			return 1;
		} finally {
			Console.SetOut(log);
		}
	}

	/// <summary>Writes to the IDE and to the device's log.</summary>
	sealed class Both(TextWriter ide, TextWriter log) : TextWriter
	{
		public override Encoding Encoding => ide.Encoding;

		public override void Write(char value)
		{
			ide.Write(value);
			log.Write(value);
		}

		public override void Write(string? value)
		{
			ide.Write(value);
			log.Write(value);
		}

		public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

		public override void WriteLine(string? value) => Write(value + "\n");

		public override void Flush()
		{
			ide.Flush();
			log.Flush();
		}
	}
}
