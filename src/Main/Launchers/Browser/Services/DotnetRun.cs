namespace OpenDevelop.Launchers.Browser;

/// <summary>What the IDE writes to git, complete when it is closed.</summary>
sealed class GitInput : MemoryStream
{
	readonly TaskCompletionSource<string> text = new(TaskCreationOptions.RunContinuationsAsynchronously);
	public Task<string> Text => text.Task;

	protected override void Dispose(bool disposing)
	{
		text.TrySetResult(System.Text.Encoding.UTF8.GetString(ToArray()));
		base.Dispose(disposing);
	}
}

/// <summary>One run of `dotnet` in a worker of the page: a build, the debug adapter or a program of the user. Or one of `git`.</summary>
sealed class DotnetRun
{
	static readonly TimeSpan longestWait = TimeSpan.FromSeconds(1);
	static int lastId = 1000;
	readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public DotnetRun() => Input = new DebugAdapterInput(this);

	public int Id { get; } = ++lastId;
	public bool IsGit { get; init; }
	/// <summary>Somebody looks at the output of git: it gets colors and shows its progress.</summary>
	public bool IsForScreen { get; init; }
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
	public GitInput GitInput { get; } = new();
	public TextPipe Output { get; } = new();
	public TextPipe Error { get; } = new();
	public Task<int> Exit => exit.Task;

	/// <summary>The program that runs, or null for a command such as build.</summary>
	public string? ProgramFile => !IsGit && Arguments is [var file, ..] && file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? file : null;

	/// <summary>A caller may stop reading at the exit, so the exit waits for the reader, if there is one.</summary>
	async Task SetExitCode(int code)
	{
		if (RedirectsOutput && Terminal == null)
			await Task.WhenAny(Output.IsRead, Task.Delay(longestWait));
		exit.TrySetResult(code);
	}

	public void Receive(RunMessage kind, string text)
	{
		switch (kind) {
			case RunMessage.Exit:
				Output.End();
				Error.End();
				_ = SetExitCode(int.Parse(text));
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
