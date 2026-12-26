using System.IO;
using System.IO.Pipelines;
using System.Runtime.Loader;
using System.Text;
using ICorDebugSharp;
using OpenDevelop.Launchers.Browser;
using SharpDbg.Application;
using SharpDbg.Infrastructure.Debugger;
using SharpDbg.Infrastructure.Debugger.Models;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>`dotnet SharpDbg.Cli.dll`: SharpDbg in the IDE's own runtime. The program that it debugs is in the <see cref="ProgramRuntime"/>.</summary>
sealed class DebugSession : IRun
{
	/// <summary>The adapter may wait for the program, and the IDE's window for this.</summary>
	static readonly TimeSpan longestEnd = TimeSpan.FromSeconds(2);

	readonly DotnetRun run;
	readonly Action<RunMessage, string> receive;
	readonly Pipe requests = new(new PipeOptions(pauseWriterThreshold: 0));
	readonly DebugAdapter adapter;
	DebuggedProgram? program;

	/// <param name="ide">The folder of the IDE. The debugger's assemblies are with its add-in.</param>
	public static void Prepare(string ide)
	{
		string folder = Path.Combine(ide, "AddIns", "Debugger");
		AssemblyLoadContext.Default.Resolving += (context, name) => {
			string file = Path.Combine(folder, name.Name + ".dll");
			return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
		};
	}

	/// <param name="receive">Called on any thread. The exit code comes last.</param>
	public DebugSession(DotnetRun run, Action<RunMessage, string> receive)
	{
		(this.run, this.receive) = (run, receive);
		adapter = new DebugAdapter(OpenLog(run.Arguments), (launch, print) => program = new DebuggedProgram(this, launch, print));
		adapter.Initialize(requests.Reader.AsStream(), new Answers(receive));
		// As SharpDbg.Cli does it.
		var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		adapter.ShutdownRequested += () => end.TrySetResult();
		run.Input.Closed = () => requests.Writer.Complete();
		_ = adapter.Connection.Completion.ContinueWith(_ => end.TrySetResult(), TaskScheduler.Default);
		_ = end.Task.ContinueWith(_ => {
			adapter.DapAborted_ShutdownDebugger();
			// The terminal shows it as the program's.
			receive(RunMessage.Exit, run.DebugTerminal != null && program?.Exit is { IsCompleted: true } exit ? exit.Result.ToString() : "0");
		}, TaskScheduler.Default);
		adapter.Connection.Start();
	}

	/// <summary>The adapter's own file for its messages. The IDE shows the end of it when the start fails, and deletes it.</summary>
	static Action<string>? OpenLog(string[] arguments)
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

	/// <param name="message">A request of the Debug Adapter Protocol, without the header.</param>
	public void Debug(string message)
	{
		byte[] body = Encoding.UTF8.GetBytes(message);
		_ = requests.Writer.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), .. body]);
	}

	public void Input(string? text) => program?.Input(text);

	public void Kill()
	{
		Task.Run(adapter.DapAborted_ShutdownDebugger).Wait(longestEnd);
		program?.Kill();
	}

	/// <summary>The adapter's messages.</summary>
	sealed class Answers(Action<RunMessage, string> receive) : OneWayStream(writes: true)
	{
		readonly Decoder decoder = Encoding.UTF8.GetDecoder();

		public override void Write(ReadOnlySpan<byte> buffer)
		{
			var text = new char[decoder.GetCharCount(buffer, flush: false)];
			decoder.GetChars(buffer, text, flush: false);
			receive(RunMessage.Output, new string(text));
		}
	}

	sealed class DebuggedProgram(DebugSession session, LaunchInfo launch, Action<string, bool> print) : IInProcessProgram
	{
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
		RunningProgram? running;

		public Task<int> Exit => exit.Task;

		// "dotnet", and the program's assembly as the first argument.
		string Name => Path.GetFileNameWithoutExtension(launch.Arguments[0]);

		public ICorDebug CreateCorDebug() => ProgramRuntime.CreateCorDebug();

		public void Start() => running = new RunningProgram(new DotnetRun {
			Arguments = [.. launch.Arguments],
			Folder = launch.Cwd ?? Path.GetDirectoryName(launch.Arguments[0])!,
			Environment = [.. session.run.Environment, .. launch.Env.Select(variable => $"{variable.Key}={variable.Value}")],
		}, Receive);

		public void Input(string? text) => running?.Input(text);

		public void Kill()
		{
			running?.Kill();
			exit.TrySetResult(Dotnet.Killed);
		}

		void Receive(RunMessage kind, string text)
		{
			bool isError = kind == RunMessage.Error;
			if (kind == RunMessage.Exit) {
				print($"The program '{Name}' has exited with code {text}.\n", false);
				exit.TrySetResult(int.Parse(text));
			} else if (kind is not (RunMessage.Output or RunMessage.Error))
				session.receive(kind, text);
			else if (session.run.DebugTerminal != null)
				session.receive(isError ? RunMessage.ProgramError : RunMessage.ProgramOutput, text);
			else
				print(text, isError);
		}
	}
}
