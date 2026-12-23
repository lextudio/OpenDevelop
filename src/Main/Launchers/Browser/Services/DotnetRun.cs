namespace OpenDevelop.Launchers.Browser;

/// <summary>What a worker tells about a run. The numbers are those of the worker's messages.</summary>
enum RunMessage
{
	Output = 1,
	Error = 2,
	/// <summary>The text is the exit code.</summary>
	Exit = 3,
	ReadsLine = 4,
	ReadsKey = 5,
	/// <summary>Of the program that a debug adapter runs; <see cref="Output"/> is the adapter's own then.</summary>
	ProgramOutput = 6,
	ProgramError = 7,
}

/// <summary>One run of `dotnet` in a worker of the page: a build, the debug adapter or a program of the user.</summary>
sealed class DotnetRun
{
	static int lastId = 1000;
	readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public DotnetRun() => Input = new DebugAdapterInput(this);

	public int Id { get; } = ++lastId;
	public string Folder { get; init; } = "";
	public string[] Arguments { get; init; } = [];
	/// <summary>NAME=value</summary>
	public string[] Environment { get; set; } = [];
	/// <summary>The caller reads the output. If not, a program shows in a terminal.</summary>
	public bool RedirectsOutput { get; set; }
	/// <summary>The caller writes the input.</summary>
	public bool RedirectsInput { get; init; }
	/// <summary>Errors go into the output, in the order they come.</summary>
	public bool CombinesErrors { get; init; }
	public DateTime Started { get; } = DateTime.Now;

	/// <summary>The name of the program that a debug adapter runs, once it is known.</summary>
	public string? DebuggedProgram { get; set; }
	/// <summary>Set for a debug adapter whose program gets a terminal: completes with the terminal's size when it is there.</summary>
	public TaskCompletionSource<string>? DebugTerminal { get; set; }
	/// <summary>Shows what the program prints, and answers what it reads.</summary>
	public Action<DotnetRun, RunMessage, string>? Terminal { get; set; }

	public DebugAdapterInput Input { get; }
	public TextPipe Output { get; } = new();
	public TextPipe Error { get; } = new();
	public Task<int> Exit => exit.Task;

	/// <summary>The program that runs, or null for a command such as build.</summary>
	public string? ProgramFile => Arguments is [var file, ..] && file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? file : null;

	public void Receive(RunMessage kind, string text)
	{
		switch (kind) {
			case RunMessage.Exit:
				Output.End();
				Error.End();
				exit.TrySetResult(int.Parse(text));
				break;
			case RunMessage.ProgramOutput:
				Terminal?.Invoke(this, RunMessage.Output, text);
				break;
			case RunMessage.ProgramError:
				Terminal?.Invoke(this, RunMessage.Error, text);
				break;
			case RunMessage.ReadsLine or RunMessage.ReadsKey:
				Terminal?.Invoke(this, kind, text);
				break;
			// What a debug adapter prints itself is for the IDE, not for the terminal of its program.
			case var _ when Terminal != null && DebugTerminal == null:
				Terminal(this, kind, text);
				break;
			case RunMessage.Output:
				Output.Write(text);
				break;
			case RunMessage.Error:
				(CombinesErrors ? Output : Error).Write(text);
				break;
		}
	}
}
