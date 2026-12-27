using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>
/// Runs one `dotnet exec Tests.dll --server ...` of the Unit Tests pad in the tests' process, which ends with it. The test program then talks to the
/// IDE through a TCP port, as on a desktop.
/// </summary>
public static class TestHost
{
	static void Log(string text) => Console.WriteLine("[tests] " + text);

	internal static string SocketPath(string files) => Path.Combine(WorkerProtocol.SocketFolder(files), "tests");
	internal static string BellPath(string files) => Path.Combine(WorkerProtocol.SocketFolder(files), "bell");

	/// <summary>For the IDE's process: an idle process for the tests would take 200 MB, so it is started when a `dotnet` asks for it.</summary>
	internal static void StartWhenAsked(string files, Action start)
	{
		var listener = WorkerProtocol.Listen(BellPath(files));
		new Thread(() => {
			while (true) {
				try {
					listener.Accept().Dispose();
				} catch (SocketException) {
					continue; // It was stopped before.
				}
				start();
			}
		}) { IsBackground = true, Name = "tests" }.Start();
	}

	public static void Run(string files)
	{
		// The others wait at this socket until the process ends, and then for the next one: a solution can have several projects with tests.
		using var listener = WorkerProtocol.Listen(SocketPath(files));
		Socket client;
		WorkerProtocol program;
		while (true) {
			client = listener.Accept();
			try {
				client.Send(new byte[sizeof(int)]); // "Taken", see Native/dotnet.c
				program = new WorkerProtocol(client);
				break;
			} catch (Exception ex) when (ex is SocketException or IOException) {
				client.Dispose(); // It was stopped while it waited.
			}
		}
		program.Gone.Register(() => Process.GetCurrentProcess().Kill());
		AppDomain.CurrentDomain.UnhandledException += (_, e) => {
			BuiltProgram.Report(e.ExceptionObject, program.Error);
			program.SendExitCode(BuiltProgram.Aborted);
			Process.GetCurrentProcess().Kill();
		};
		AppDomain.CurrentDomain.ProcessExit += (_, _) => program.SendExitCode(Environment.ExitCode);
		string file = Path.GetFullPath(program.Arguments[1], program.Folder);
		BuiltProgram.TakeEnvironment(program, file);
		int code = BuiltProgram.CallInConsole(file, program.Arguments[2..], new ProgramConsole(program, ProgramConsole.ProcessOf(client)), files);
		Log($"{file}: exit {code}");
		program.SendExitCode(code);
	}
}
