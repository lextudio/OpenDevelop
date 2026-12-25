using System.Text;
using System.Threading.Channels;
using OpenDevelop.Launchers.Browser;

/// <summary>What the runs have to tell, on its way to the IDE. The platform's part has Answer, which hands it on.</summary>
static partial class Worker
{
	const int LongestAnswer = 1 << 16;

	static readonly Channel<(int Run, RunMessage Kind, string Text)> answers = Channel.CreateBounded<(int, RunMessage, string)>(4096);

	/// <summary>A program may print without end: the IDE gets at most 20 answers a second.</summary>
	public static TimeSpan PauseOfAnswers { get; set; } = TimeSpan.FromMilliseconds(50);

	/// <summary>Called on threads of runs; waits while the IDE does not keep up.</summary>
	public static void Send(int run, RunMessage kind, string text)
	{
		if (!answers.Writer.TryWrite((run, kind, text)))
			answers.Writer.WriteAsync((run, kind, text)).AsTask().Wait();
	}

	static async Task SendAnswers()
	{
		while (await answers.Reader.WaitToReadAsync()) {
			SendWaitingAnswers();
			await Task.Delay(PauseOfAnswers);
		}
	}

	/// <summary>Pieces of the same output go as one.</summary>
	static void SendWaitingAnswers()
	{
		(int Run, RunMessage Kind)? current = null;
		var text = new StringBuilder();
		while (text.Length < LongestAnswer && answers.Reader.TryRead(out var next)) {
			if (current != (next.Run, next.Kind) || next.Text == "") { // Every question is one of its own.
				SendCurrent();
				current = (next.Run, next.Kind);
			}
			text.Append(next.Text);
		}
		SendCurrent();

		void SendCurrent()
		{
			if (current is var (run, kind))
				Answer(run, (int)kind, text.ToString());
			text.Clear();
		}
	}
}
