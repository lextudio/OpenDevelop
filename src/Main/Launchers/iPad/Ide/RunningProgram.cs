using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>One run of a program of the user, in the <see cref="ProgramRuntime"/>.</summary>
sealed class RunningProgram
{
	readonly DotnetRun run;
	readonly Action<RunMessage, string> receive;
	readonly CancellationTokenSource gone = new();
	BuildHost.ProgramTurn? turn;

	/// <param name="receive">Called on any thread, by one at a time. The exit code comes last.</param>
	public RunningProgram(DotnetRun run, Action<RunMessage, string> receive)
	{
		(this.run, this.receive) = (run, receive);
		new Thread(Start) { IsBackground = true, Name = "program" }.Start();
	}

	void Start()
	{
		try {
			// The folder is that of the process, and a build needs it as well.
			turn = BuildHost.TakeTurn(() => run.DebuggedProgram ?? Path.GetFileNameWithoutExtension(run.ProgramFile!), gone.Token);
		} catch (OperationCanceledException) {
			return;
		}
		try {
			if (!gone.IsCancellationRequested) {
				ProgramRuntime.Start(run, Receive);
				if (gone.IsCancellationRequested) // Meanwhile.
					ProgramRuntime.Kill(run);
				return;
			}
		} catch (Exception e) {
			receive(RunMessage.Error, e.Message + "\n");
			receive(RunMessage.Exit, "1");
		}
		turn.Dispose();
	}

	void Receive(RunMessage kind, string text)
	{
		if (kind == RunMessage.Exit)
			turn?.Dispose();
		if (!gone.IsCancellationRequested)
			receive(kind, text);
	}

	public void Input(string? text) => ProgramRuntime.Input(run, text);

	/// <summary>A message for the debug adapter.</summary>
	public void Debug(string message) => ProgramRuntime.Debug(run, message);

	public void Kill()
	{
		gone.Cancel();
		ProgramRuntime.Kill(run);
		turn?.Dispose();
	}
}
