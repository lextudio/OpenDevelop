using System.Reflection;
using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.Browser.Build;
using OpenDevelop.Launchers.Browser.Build.Debugging;

namespace OpenDevelop.Launchers.iPad.Programs;

/// <summary>What <see cref="ProgramContext"/> calls, by reflection.</summary>
public static class Program
{
	/// <summary>Returns at once.</summary>
	/// <param name="arguments">The program's assembly comes first, or that of the debug adapter.</param>
	/// <param name="environment">NAME=value</param>
	/// <param name="answer">Gets a <see cref="RunMessage"/> and its text, one at a time. The last one is the exit.</param>
	public static void Start(string[] arguments, string folder, string[] environment, Action<int, string> answer)
	{
		Worker.Start(answer);
		Worker.StartThread(() => {
			if (Path.GetFileName(arguments[0]) == DebugAdapter.FileName) {
				DebugAdapter.Run(0);
				return;
			}
			ProgramRun.Connect(0);
			ProgramRun.Run(Path.GetFullPath(arguments[0], folder), arguments[1..], folder, environment);
		});
	}

	public static Assembly? Load(AssemblyName name) => ProgramRun.LoadLibrary(name);

	/// <summary>A line, or a key, that the program asked for. Null is the end of its input.</summary>
	public static void Input(string? text) => ProgramRun.Answer(text);

	/// <summary>A request to the debug adapter.</summary>
	public static void Debug(string message) => DebugAdapter.Receive(message);

	/// <summary>Nobody in the program has caught the exception.</summary>
	public static void Fail(Exception exception) => ProgramRun.Fail(exception);

	/// <summary>Ends the program without an answer.</summary>
	public static void Kill() => ProgramRun.Kill();
}
