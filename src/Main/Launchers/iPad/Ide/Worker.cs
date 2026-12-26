using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.iPad.Ide;

/// <summary>Collects what programs print. It is on the IDE's side, because a stop of the debugger stops everything on the other.</summary>
static partial class Worker
{
	public static void Start() => _ = Task.Run(SendAnswers);

	static void Answer(int run, int kind, string text) => ProgramRuntime.Receive(run, (RunMessage)kind, text);
}
