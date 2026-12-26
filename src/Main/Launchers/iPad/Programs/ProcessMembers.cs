using System.Net;
using System.Net.Sockets;
using System.Reflection;
using OpenDevelop.Launchers.Browser.Build;

namespace OpenDevelop.Launchers.iPad.Programs;

/// <summary>The member of .NET that a method of <see cref="ProcessMembers"/> replaces. The object of an instance member is the first parameter.</summary>
[AttributeUsage(AttributeTargets.Method)]
sealed class ReplacesAttribute(Type type, string name) : Attribute
{
	public Type Type => type;
	public string Name => name;
}

/// <summary>What a program would tell the whole process, or ask it.</summary>
public static class ProcessMembers
{
	/// <summary>SIGABRT, as FailFast ends a process.</summary>
	const int Aborted = 134;

	[Replaces(typeof(Environment), "Exit")]
	public static void Exit(int exitCode) => ProgramRun.End(exitCode);

	[Replaces(typeof(Environment), "FailFast")]
	public static void FailFast(string? message) => FailFast(message, null);

	[Replaces(typeof(Environment), "FailFast")]
	public static void FailFast(string? message, Exception? exception)
	{
		Console.Error.WriteLine($"Process terminated. {message}\n{exception}");
		ProgramRun.End(Aborted);
	}

	[Replaces(typeof(Environment), "get_ExitCode")]
	public static int GetExitCode() => ProgramRun.ExitCode;

	[Replaces(typeof(Environment), "set_ExitCode")]
	public static void SetExitCode(int value) => ProgramRun.ExitCode = value;

	[Replaces(typeof(Environment), "GetCommandLineArgs")]
	public static string[] GetCommandLineArgs() => [.. ProgramRun.CommandLine];

	[Replaces(typeof(Environment), "get_CommandLine")]
	public static string GetCommandLine() => string.Join(' ', ProgramRun.CommandLine.Select(argument => argument.Contains(' ') || argument == "" ? $"\"{argument}\"" : argument));

	[Replaces(typeof(AppContext), "get_BaseDirectory")]
	public static string GetBaseDirectory() => ProgramRun.Home;

	[Replaces(typeof(AppDomain), "get_BaseDirectory")]
	public static string GetBaseDirectory(AppDomain domain) => ProgramRun.Home;

	[Replaces(typeof(Assembly), "GetEntryAssembly")]
	public static Assembly? GetEntryAssembly() => ProgramRun.Assembly;

	[Replaces(typeof(Assembly), "get_Location")]
	public static string GetLocation(Assembly assembly) => ProgramRun.FileOf(assembly) ?? assembly.Location;

	[Replaces(typeof(Thread), "Start")]
	public static void Start(Thread thread) => ProgramRun.Start(thread);

	[Replaces(typeof(Thread), "Start")]
	public static void Start(Thread thread, object? parameter)
	{
		ProgramRun.Remember(thread);
		thread.Start(parameter);
	}

	[Replaces(typeof(Socket), "Listen")]
	public static void Listen(Socket socket) => Listen(socket, int.MaxValue);

	[Replaces(typeof(Socket), "Listen")]
	public static void Listen(Socket socket, int waiting)
	{
		ProgramRun.Remember(socket);
		socket.Listen(waiting);
	}

	[Replaces(typeof(TcpListener), "Start")]
	public static void Start(TcpListener listener)
	{
		ProgramRun.Remember(listener);
		listener.Start();
	}

	[Replaces(typeof(HttpListener), "Start")]
	public static void Start(HttpListener listener)
	{
		ProgramRun.Remember(listener);
		listener.Start();
	}

	/// <summary>Called at every turn of a loop and every call.</summary>
	public static void CheckEnd() => ProgramRun.CheckEnd();
}
