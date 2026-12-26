using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.Browser.Build;

static class Worker
{
	/// <summary>What a program gets for its main thread elsewhere; iPadOS gives another thread 512 KB.</summary>
	const int StackSize = 8 << 20;

	static Action<int, string> answer = null!;

	public static void Start(Action<int, string> answer) => Worker.answer = answer;

	/// <summary>At once: a stop of the debugger must not hold back what the program printed before.</summary>
	public static void Send(int run, RunMessage kind, string text) => answer((int)kind, text);

	public static void StartThread(ThreadStart run) => ProgramRun.Start(new Thread(() => {
		try {
			run();
		} catch (Exception) when (ProgramRun.HasEnded) {
			// See ProgramRun.CheckEnd.
		}
	}, StackSize) { IsBackground = true });
}
