using System.Diagnostics;
using System.IO;
using System.IO.Pipelines;
using System.Runtime.Loader;
using ICorDebugSharp;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using OpenDevelop.Launchers.Ide;
using SharpDbg.Application;
using SharpDbg.Infrastructure.Debugger;
using SharpDbg.Infrastructure.Debugger.Models;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>
/// `dotnet SharpDbg.Cli.dll`: SharpDbg in the IDE's process, for a program in the program process. The IDE gives a console program a terminal first,
/// where it waits; the request to launch then attaches to it.
/// </summary>
sealed class DebugSession : IProgramProcess, ITerminalProcessStarter
{
	/// <summary>The adapter may wait for the program, and the IDE's window for this.</summary>
	static readonly TimeSpan longestEnd = TimeSpan.FromSeconds(2);
	static readonly TimeSpan longestStart = TimeSpan.FromSeconds(20);
	static string files = "";

	readonly ITerminalProcessStarter terminals;
	readonly Pipe requests = new(new PipeOptions(pauseWriterThreshold: 0)), answers = new(new PipeOptions(pauseWriterThreshold: 0));
	readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
	readonly DebugAdapter adapter;
	DebuggedProgram? program;

	/// <summary>Whether the program's main thread runs beside the thread that evaluates an expression.</summary>
	public static bool LetsScreenAnswer { get; set; }

	/// <param name="files">The folder of the unpacked files. The debugger's assemblies are with its add-in.</param>
	public static void Prepare(string files)
	{
		DebugSession.files = files;
		string folder = Path.Combine(files, "ide", "AddIns", "Debugger");
		AssemblyLoadContext.Default.Resolving += (context, name) => {
			string file = Path.Combine(folder, name.Name + ".dll");
			return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
		};
	}

	/// <param name="terminals">Starts the package's `dotnet` in a terminal.</param>
	public DebugSession(ProgramProcessStart start, ITerminalProcessStarter terminals)
	{
		this.terminals = terminals;
		adapter = new DebugAdapter(OpenLog(start.Arguments), Launch);
		adapter.Initialize(requests.Reader.AsStream(), answers.Writer.AsStream());
		// As SharpDbg.Cli does it.
		var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		adapter.ShutdownRequested += () => end.TrySetResult();
		_ = adapter.Connection.Completion.ContinueWith(_ => end.TrySetResult(), TaskScheduler.Default);
		_ = end.Task.ContinueWith(_ => End(), TaskScheduler.Default);
		adapter.Connection.Start();
	}

	void End()
	{
		program?.Dispose();
		answers.Writer.Complete();
		exit.TrySetResult(0);
	}

	/// <summary>The adapter's own file for its messages. The IDE shows the end of it when the start fails, and deletes it.</summary>
	static Action<string>? OpenLog(IReadOnlyList<string> arguments)
	{
		const string option = "--engineLogging=";
		if (arguments.FirstOrDefault(argument => argument.StartsWith(option, StringComparison.Ordinal)) is not { } logging)
			return null;
		var log = new StreamWriter(logging[option.Length..]) { AutoFlush = true };
		return message => {
			lock (log)
				log.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {message}");
		};
	}

	IInProcessProgram Launch(LaunchInfo launch, Action<string, bool> print)
	{
		if (program is not { IsNew: true }) {
			// Without a terminal, or started again.
			program?.Dispose();
			program = new DebuggedProgram();
			program.StartWithoutTerminal(launch, print);
		}
		program.IsNew = false;
		return program;
	}

	IReadOnlyList<string> ITerminalProcessStarter.Shells => [];

	async Task<ITerminalProcess> ITerminalProcessStarter.StartAsync(TerminalProcessStart start, CancellationToken cancellationToken)
	{
		program = new DebuggedProgram();
		return await program.StartInTerminalAsync(start, terminals, cancellationToken).ConfigureAwait(false);
	}

	public int? ProcessId => null;
	public Task<int> Exit => exit.Task;
	public bool WaitForExit(int millisecondsTimeout) => exit.Task.Wait(millisecondsTimeout);
	public Stream StandardInput => requests.Writer.AsStream();
	public Stream StandardOutput => answers.Reader.AsStream();
	public Stream StandardError => Stream.Null;

	public void Kill(bool entireProcessTree)
	{
		if (exit.Task.IsCompleted)
			return;
		Task.Run(adapter.DapAborted_ShutdownDebugger).Wait(longestEnd);
		program?.Kill();
		End();
	}

	public void Dispose() { }

	/// <summary>One run of the program, which is started before the debugger attaches.</summary>
	sealed class DebuggedProgram : IInProcessProgram, IDisposable
	{
		readonly DebugChannel.Listener channel = new(files);
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
		Action kill = () => { };

		/// <summary>Whether it still waits for its launch request.</summary>
		public bool IsNew { get; set; } = true;

		public Task<int> Exit => exit.Task;

		/// <summary>The main thread of a process has the number of the process.</summary>
		public int? ThreadBesideEvaluation => LetsScreenAnswer ? channel.Program.Result.ProcessId : null;

		public async Task<ITerminalProcess> StartInTerminalAsync(TerminalProcessStart start, ITerminalProcessStarter terminals, CancellationToken cancellationToken)
		{
			var terminal = await terminals.StartAsync(new() {
				Executable = start.Executable,
				Arguments = start.Arguments,
				WorkingDirectory = start.WorkingDirectory,
				Environment = new Dictionary<string, string>(start.Environment) { [DebugChannel.Variable] = channel.Path },
				Columns = start.Columns,
				Rows = start.Rows,
			}, cancellationToken).ConfigureAwait(false);
			kill = terminal.Kill;
			_ = terminal.Exit.ContinueWith(end => Ended(end.Result), TaskScheduler.Default);
			return terminal;
		}

		public void StartWithoutTerminal(LaunchInfo launch, Action<string, bool> print)
		{
			var environment = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(variable => (string)variable.Key, variable => (string?)variable.Value ?? "");
			foreach (var (name, value) in launch.Env)
				environment[name] = value;
			environment[DebugChannel.Variable] = channel.Path;
			// "dotnet", and the program's assembly as the first argument.
			var process = ChildProcessStarter.Instance.Start(new() {
				Executable = Path.Combine(files, "dotnet", "dotnet"),
				Arguments = launch.Arguments,
				WorkingDirectory = launch.Cwd ?? Path.GetDirectoryName(launch.Arguments[0]),
				Environment = environment,
				Output = ProgramOutput.Separate,
			});
			kill = () => process.Kill(true);
			var output = Task.WhenAll(CopyAsync(process.StandardOutput!, false), CopyAsync(process.StandardError!, true));
			_ = output.ContinueWith(async _ => Ended(await process.Exit.ConfigureAwait(false)), TaskScheduler.Default);

			async Task CopyAsync(Stream stream, bool isError)
			{
				using var reader = new StreamReader(stream);
				var text = new char[4096];
				while (await reader.ReadAsync(text).ConfigureAwait(false) is > 0 and var count)
					print(new string(text, 0, count), isError);
			}
		}

		void Ended(int exitCode)
		{
			channel.Fail(exitCode);
			exit.TrySetResult(exitCode);
		}

		public ICorDebug CreateCorDebug()
		{
			if (!channel.Program.Wait(longestStart))
				throw new TimeoutException("The program's process does not answer.");
			return ProgramDebugger.Create(Path.Combine(files, "ide", "AddIns", "Debugger"), channel.Program.Result);
		}

		public void Start() => channel.Go();

		/// <summary>The program's threads may be suspended, so its process cannot end itself.</summary>
		public void Kill()
		{
			if (exit.Task.IsCompleted)
				return;
			ProgramScreen.Close();
			if (channel.Program is { IsCompletedSuccessfully: true, Result: var waiting })
				try {
					Process.GetProcessById(waiting.ProcessId).Kill();
				} catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {
					// It has ended.
				}
			kill();
		}

		public void Dispose()
		{
			Kill();
			channel.Dispose();
		}
	}
}
