using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.Browser.Build;

static partial class Worker
{
	/// <summary>What a program gets for its main thread elsewhere; iPadOS gives another thread 512 KB.</summary>
	const int StackSize = 8 << 20;

	static Action<int, string> answer = null!;

	public static void Start(Action<int, string> answer)
	{
		Worker.answer = answer;
		_ = Task.Run(SendAnswers);
	}

	static void Answer(int run, int kind, string text)
	{
		answer(kind, text);
		if ((RunMessage)kind == RunMessage.Exit)
			answers.Writer.TryComplete();
	}

	public static void StartThread(ThreadStart run) => ProgramRun.Start(new Thread(() => {
		try {
			run();
		} catch (Exception) when (ProgramRun.HasEnded) {
			// See ProgramRun.CheckEnd.
		}
	}, StackSize) { IsBackground = true });
}
