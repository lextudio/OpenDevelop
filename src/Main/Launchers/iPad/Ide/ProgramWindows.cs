using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>Opens and closes ../ProgramWindow.cs for the programs with windows in the <see cref="ProgramRuntime"/>, and gives them its input.</summary>
public static class ProgramWindows
{
	/// <summary>Opens a window with a title, and gives back what closes it.</summary>
	/// <param name="send">Takes a message for the program, see ../Windows/Surface.cs.</param>
	/// <param name="closed">Gets whether iPadOS has refused the window.</param>
	public delegate Action Opener(string title, Action<string> send, Action<bool> closed);

	static Opener? open;
	static readonly Dictionary<int, ProgramInput> windows = []; // On the main thread.

	public static void Connect(Func<string, Action<string>, Action<bool>, Action> open) => ProgramWindows.open = new Opener(open);

	/// <summary>Any thread.</summary>
	/// <param name="text">"open", a tab and the title, or "next": the program has taken the messages that it got.</param>
	internal static void Receive(int id, string text)
	{
		string[] message = text.Split('\t', 2);
		SD.MainThread.InvokeAsyncAndForget(() => {
			if (message[0] == "next") {
				if (windows.TryGetValue(id, out ProgramInput? input))
					input.SendNext();
			} else if (ProgramRuntime.IsRunning(id)) { // It may have been ended meanwhile.
				var input = windows[id] = new ProgramInput(id);
				input.Close = open!(message[1], input.Send, isRefused => {
					if (!windows.ContainsKey(id))
						return;
					if (isRefused)
						SD.StatusBar.SetMessage("iPadOS has not opened a window for the program", highlighted: true);
					input.Send("close");
				});
			}
		});
	}

	/// <summary>Any thread. The program has ended.</summary>
	internal static void Close(int id) => SD.MainThread.InvokeAsyncAndForget(() => {
		if (windows.Remove(id, out ProgramInput? input))
			input.Close?.Invoke();
	});

	/// <summary>
	/// Sends messages only when the program has taken the ones before. A program that a debugger has stopped takes none, and the pipe to it would be
	/// full after some moves of the mouse, with the IDE waiting for it.
	/// </summary>
	sealed class ProgramInput(int id)
	{
		readonly List<string> waiting = [];
		bool isTaking;

		public Action? Close { get; set; }

		public void Send(string message)
		{
			// Only the last place of the mouse counts.
			if (waiting.Count > 0 && IsMove(message) && IsMove(waiting[^1]))
				waiting[^1] = message;
			else
				waiting.Add(message);
			if (!isTaking)
				SendNext();
		}

		static bool IsMove(string message) => message.StartsWith("move\t", StringComparison.Ordinal);

		public void SendNext()
		{
			isTaking = waiting.Count > 0;
			if (isTaking)
				ProgramRuntime.SendToWindow(id, string.Join('\n', waiting));
			waiting.Clear();
		}
	}
}
