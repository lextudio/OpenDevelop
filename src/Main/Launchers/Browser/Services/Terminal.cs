using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using Task = System.Threading.Tasks.Task;

namespace OpenDevelop.Launchers.Browser;

/// <summary>
/// One terminal: keys in, text with escape sequences out. It runs a <see cref="CommandLine"/> or a program, on the page's one thread.
/// </summary>
sealed class Terminal : ITerminalProcess
{
	public const string ShellName = "sh";
	/// <summary>Tells a terminal which run it is for, see <see cref="Expect"/>.</summary>
	public const string RunVariable = "OPENDEVELOP_RUN";
	/// <summary>Tells a program's worker the size of its terminal, as 80x24.</summary>
	public const string SizeVariable = "OPENDEVELOP_TERMINAL_SIZE";

	static readonly Dictionary<string, DotnetRun> expected = [];

	readonly Pipe output = new(new PipeOptions(pauseWriterThreshold: 0));
	readonly Decoder inputDecoder = Encoding.UTF8.GetDecoder();
	readonly Queue<string> keys = new();
	readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
	TaskCompletionSource<string>? wantedKey;
	DotnetRun? current;
	int rows;

	/// <param name="debuggerRun">The debug adapter whose program this terminal shows.</param>
	public Terminal(TerminalProcessStart start, DotnetRun? debuggerRun = null)
	{
		Environment = start.Environment.ToDictionary();
		Folder = Directory.Exists(start.WorkingDirectory) ? start.WorkingDirectory : Dotnet.Home;
		Columns = start.Columns;
		rows = start.Rows;
		DotnetRun? run = debuggerRun;
		if (Environment.Remove(RunVariable, out string? key))
			expected.Remove(key, out run);
		_ = Main(start, run, isDebugged: debuggerRun != null);
	}

	/// <summary>Keeps a run of the IDE for the terminal that is about to open. The result is the value of <see cref="RunVariable"/>.</summary>
	public static string Expect(DotnetRun run)
	{
		string key = run.Id.ToString();
		expected[key] = run;
		return key;
	}

	public static void Forget(DotnetRun run) => expected.Remove(run.Id.ToString());

	public int? ProcessId => null;
	public string CurrentDirectory => Folder;
	public Task<int> Exit => exit.Task;

	public string Folder { get; set; }
	public Dictionary<string, string> Environment { get; }
	public int Columns { get; private set; }
	/// <summary>What stands on the cursor's line, for the line editor to draw again.</summary>
	public string CursorLine { get; set; } = "";
	/// <summary>Ctrl+C was pressed since the command line last set this to false.</summary>
	public bool IsInterrupted { get; set; }

	async Task Main(TerminalProcessStart start, DotnetRun? run, bool isDebugged)
	{
		await Task.Yield(); // The caller gets its terminal first.
		int code;
		try {
			var commands = new CommandLine(this);
			if (run != null)
				code = isDebugged ? await ShowDebugged(run) : await Run(run);
			else if (Path.GetFileName(start.Executable) != ShellName)
				code = await commands.RunProgram(start.Executable, [.. start.Arguments ?? []]);
			else if (start.Arguments is ["-c", var line, ..])
				code = await commands.Execute(line);
			else
				code = await commands.RunInteractively();
		} catch (Exception e) {
			PrintError(e.Message);
			Console.WriteLine("[terminal] " + e);
			code = 1;
		}
		End(code);
	}

	void End(int code)
	{
		if (exit.TrySetResult(code))
			output.Writer.Complete();
	}

	#region Output

	/// <summary>Prints text as a terminal driver does: a line feed alone also returns.</summary>
	public void Print(string text)
	{
		if (text == "")
			return;
		text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
		int lineStart = text.LastIndexOfAny(['\n', '\r']);
		CursorLine = lineStart < 0 ? CursorLine + text : text[(lineStart + 1)..];
		if (CursorLine.Length > 4000)
			CursorLine = "";
		PrintRaw(text);
	}

	public void PrintError(string text) => Print($"\x1b[31m{text}\x1b[0m\n");

	public void PrintRaw(string text)
	{
		if (Exit.IsCompleted)
			return;
		output.Writer.Write(Encoding.UTF8.GetBytes(text));
		_ = output.Writer.FlushAsync();
	}

	public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
	{
		ReadResult result = await output.Reader.ReadAsync(cancellationToken);
		int count = (int)Math.Min(result.Buffer.Length, buffer.Length);
		ReadOnlySequence<byte> part = result.Buffer.Slice(0, count);
		part.CopyTo(buffer.Span);
		output.Reader.AdvanceTo(part.End);
		return count;
	}

	#endregion

	#region Input

	public void Write(ReadOnlySpan<byte> data)
	{
		var characters = new char[inputDecoder.GetCharCount(data, flush: false)];
		inputDecoder.GetChars(data, characters, flush: false);
		for (int at = 0; at < characters.Length;) {
			int length = KeyLength(characters.AsSpan(at));
			string key = new(characters, at, length);
			at += length;
			if (key == "\x03" && current != null) {
				keys.Clear();
				PrintRaw("^C\r\n");
				Interrupt();
			} else if (wantedKey is { } wanted) {
				wantedKey = null;
				wanted.SetResult(key);
			} else {
				keys.Enqueue(key);
			}
		}
	}

	/// <summary>A character, or a whole escape sequence.</summary>
	static int KeyLength(ReadOnlySpan<char> text)
	{
		if (text.Length < 2)
			return 1;
		if (char.IsHighSurrogate(text[0]))
			return 2;
		if (text[0] != '\x1b')
			return 1;
		if (text[1] == 'O')
			return Math.Min(3, text.Length);
		if (text[1] != '[')
			return 2;
		int length = 2;
		while (length < text.Length && text[length] is < '@' or > '~')
			length++;
		return Math.Min(length + 1, text.Length);
	}

	public Task<string> ReadKey()
	{
		if (keys.TryDequeue(out string? key))
			return Task.FromResult(key);
		wantedKey = new(TaskCreationOptions.RunContinuationsAsynchronously);
		return wantedKey.Task;
	}

	#endregion

	#region Programs

	/// <summary>Runs `dotnet` in this terminal.</summary>
	public Task<int> Run(params string[] arguments) => Run(new DotnetRun { Folder = Folder, Arguments = arguments });

	public Task<int> RunGit(string[] arguments) => Run(new DotnetRun { IsGit = true, Folder = Folder, Arguments = arguments, IsForScreen = Redirection == null });

	async Task<int> Run(DotnetRun run)
	{
		run.Environment = [.. run.Environment, .. Environment.Select(variable => $"{variable.Key}={variable.Value}"), $"{SizeVariable}={Columns}x{rows}"];
		run.RedirectsOutput = true;
		run.Terminal = Receive;
		current = run;
		try {
			Dotnet.Start(run);
			return await run.Exit;
		} finally {
			current = null;
		}
	}

	/// <summary>The debug adapter runs the program; this terminal only shows it.</summary>
	async Task<int> ShowDebugged(DotnetRun run)
	{
		if (run.DebugTerminal is not { } terminal)
			return 1; // The debugger has stopped waiting for it.
		run.Terminal = Receive;
		current = run;
		terminal.TrySetResult($"{Columns}x{rows}");
		try {
			int code = await run.Exit;
			return IsInterrupted ? 130 : code;
		} finally {
			current = null;
		}
	}

	void Receive(DotnetRun run, RunMessage kind, string text)
	{
		if (kind is RunMessage.ReadsLine or RunMessage.ReadsKey)
			_ = Answer(run, kind);
		else if (kind == RunMessage.Output && Redirection != null)
			Redirection.Append(text);
		else
			Print(text);
	}

	/// <summary>Takes the output of the running command, in place of the screen.</summary>
	public StringBuilder? Redirection { get; set; }

	async Task Answer(DotnetRun run, RunMessage kind)
	{
		string? text = kind == RunMessage.ReadsKey ? await ReadKey() : await new LineEditor(this).ReadLine();
		if (!run.Exit.IsCompleted)
			Dotnet.Answer(run, text);
		else if (kind == RunMessage.ReadsKey)
			keys.Enqueue(text!); // The program ended meanwhile: the key is for the command line.
	}

	void Interrupt()
	{
		IsInterrupted = true;
		if (current is not { Exit.IsCompleted: false } run)
			return;
		if (run.DebugTerminal != null) {
			Dispatcher.CurrentDispatcher.BeginInvoke(() => {
				if (SD.Debugger.IsDebugging)
					SD.Debugger.Stop();
			});
			return;
		}
		Dotnet.Kill(run);
		run.Receive(RunMessage.Exit, "130");
	}

	#endregion

	public void Resize(int columns, int rows)
	{
		Columns = columns;
		this.rows = rows;
	}

	public void Kill()
	{
		if (Exit.IsCompleted)
			return;
		Interrupt();
		End(137);
	}

	public void Dispose() => Kill();
}
