using System.Reflection;
using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.Browser.Build;

namespace OpenDevelop.Launchers.iPad.Programs;

/// <summary>What <see cref="ProgramContext"/> calls, by reflection.</summary>
public static class Program
{
	/// <summary>Returns at once.</summary>
	/// <param name="arguments">The program's assembly comes first.</param>
	/// <param name="environment">NAME=value</param>
	/// <param name="copies">A new folder for the changed files of the program.</param>
	/// <param name="answer">Gets a <see cref="RunMessage"/> and its text, on any thread. The last one is the exit.</param>
	public static void Start(string[] arguments, string folder, string[] environment, string copies, Action<int, string> answer)
	{
		ProgramRun.Copies = copies;
		Worker.Start(answer);
		Worker.StartThread(() => {
			ProgramRun.Connect(0);
			try {
				ProgramRun.Run(Path.GetFullPath(arguments[0], folder), arguments[1..], folder, environment);
			} finally {
				ProgramRun.CloseWindow();
			}
		});
	}

	public static Assembly? Load(AssemblyName name) => ProgramRun.LoadLibrary(name);

	/// <summary>A line, or a key, that the program asked for. Null is the end of its input.</summary>
	public static void Input(string? text) => ProgramRun.Answer(text);

	/// <summary>For the window of a WPF program, see ../Windows/Surface.cs.</summary>
	public static void SendToWindow(string messages) => ProgramRun.WindowMessages.Add(messages);

	/// <summary>Comes before <see cref="Fail"/>, on the thread of the exception.</summary>
	public static void ShowToDebugger(Exception exception) => ProgramRun.ShowToDebugger(exception);

	/// <summary>Nobody in the program has caught the exception.</summary>
	public static void Fail(Exception exception) => ProgramRun.Fail(exception);

	/// <summary>Ends the program without an answer.</summary>
	public static void Kill() => ProgramRun.Kill();
}
