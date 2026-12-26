using System.Collections;
using System.Diagnostics;
using System.IO;
using System.IO.Pipelines;
using System.Text;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using Nerdbank.Streams;
using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>
/// Runs `dotnet build` and its relatives in the IDE's own process, through <see cref="BuildHost"/>, and what they built through
/// <see cref="ProgramStarter"/>. iPadOS starts no other program.
/// </summary>
sealed class DotnetInProcess : IProgramProcessStarter
{
	readonly ProgramStarter programs = new();

	/// <param name="bundle">The application's bundle.</param>
	public DotnetInProcess(string dotnet, string bundle)
	{
		BuildHost.UseSdk(dotnet);
		ProgramRuntime.Prepare(bundle);
	}

	public IProgramProcess Start(ProgramProcessStart start)
	{
		// How the IDE runs a web project that it does not debug.
		if (start.Arguments.ToArray() is ["run", "--no-build", "--project", var file, .. var arguments] && OutputOf(file) is { } output)
			return programs.Start(new ProgramProcessStart {
				Executable = start.Executable,
				Arguments = [output, .. arguments.Skip(1)], // after "--"
				WorkingDirectory = start.WorkingDirectory,
				Environment = start.Environment,
				RedirectInput = start.RedirectInput,
				Output = start.Output,
			});
		bool isCommand = Path.GetFileNameWithoutExtension(start.Executable) == "dotnet" && !start.Arguments.FirstOrDefault("").EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
		return isCommand ? StartCommand(start) : programs.Start(start);
	}

	static string? OutputOf(string project) => SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(candidate => candidate.FileName == FileName.Create(project))?.OutputAssemblyFullPath;

	public static IProgramProcess StartCommand(ProgramProcessStart start) => new Program(start);

	/// <summary>Runs `dotnet` to its end and returns its exit code, output and error output; cancelling ends it.</summary>
	public static (int, string, string) Run(ProcessStartInfo start, CancellationToken cancelled)
	{
		using var program = new Program(new ProgramProcessStart {
			Executable = start.FileName,
			Arguments = [.. start.ArgumentList],
			WorkingDirectory = start.WorkingDirectory,
			Environment = start.Environment.Where(variable => variable.Value != null).Select(variable => KeyValuePair.Create(variable.Key, variable.Value!)),
			Output = ProgramOutput.Separate,
		});
		using var registration = cancelled.Register(() => program.Kill(entireProcessTree: true));
		int code = program.Exit.GetAwaiter().GetResult();
		return (code, new StreamReader(program.StandardOutput!).ReadToEnd(), new StreamReader(program.StandardError!).ReadToEnd());
	}

	/// <summary>The program's side of <see cref="WorkerProtocol"/>, which is Native/dotnet.c on Android.</summary>
	sealed class Program : IProgramProcess
	{
		/// <summary>The exit code of a program that was killed.</summary>
		const int Killed = 137;

		readonly Stream channel;
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
		// Without a limit: a reader may wait for the exit first.
		readonly Pipe output = new(new(pauseWriterThreshold: 0)), error = new(new(pauseWriterThreshold: 0));
		readonly ProgramProcessStart start;

		public Program(ProgramProcessStart start)
		{
			this.start = start;
			(channel, var host) = FullDuplexStream.CreatePair();
			BuildHost.Serve(host);
			var environment = start.Environment ?? Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(entry => KeyValuePair.Create((string)entry.Key, (string)entry.Value!));
			using (var writer = new BinaryWriter(channel, Encoding.UTF8, leaveOpen: true)) {
				WriteText(string.IsNullOrEmpty(start.WorkingDirectory) ? Environment.CurrentDirectory : start.WorkingDirectory);
				WriteList([.. start.Arguments]);
				WriteList([.. environment.Select(variable => variable.Key + "=" + variable.Value)]);

				void WriteText(string text)
				{
					byte[] bytes = Encoding.UTF8.GetBytes(text);
					writer.Write(bytes.Length);
					writer.Write(bytes);
				}

				void WriteList(string[] texts)
				{
					writer.Write(texts.Length);
					foreach (string text in texts)
						WriteText(text);
				}
			}
			new Thread(Read) { IsBackground = true, Name = "dotnet output" }.Start();
		}

		void Read()
		{
			int code = Killed;
			try {
				var reader = new BinaryReader(channel);
				while (true) {
					uint kind = reader.ReadUInt32(), value = reader.ReadUInt32();
					if (kind == WorkerProtocol.ExitKind) {
						code = (int)value;
						break;
					}
					var pipe = kind == WorkerProtocol.ErrorKind && start.Output != ProgramOutput.Combined ? error : output;
					pipe.Writer.WriteAsync(reader.ReadBytes((int)value)).AsTask().Wait();
				}
			} catch (Exception ex) when (ex is IOException or InvalidOperationException) {
				// Killed, or the build host failed and has written why to the log.
			}
			output.Writer.Complete();
			error.Writer.Complete();
			exit.TrySetResult(code);
			channel.Dispose();
		}

		public int? ProcessId => null;
		public Task<int> Exit => exit.Task;
		public bool WaitForExit(int millisecondsTimeout) => exit.Task.Wait(millisecondsTimeout);
		public void Kill(bool entireProcessTree) => channel.Dispose();
		public Stream? StandardInput => start.RedirectInput ? Stream.Null : null;
		public Stream? StandardOutput { get => field ??= start.Output is ProgramOutput.None or ProgramOutput.ErrorOnly ? null : output.Reader.AsStream(); }
		public Stream? StandardError { get => field ??= start.Output is ProgramOutput.Separate or ProgramOutput.ErrorOnly ? error.Reader.AsStream() : null; }

		// The streams hold nothing but memory, and the program goes on.
		public void Dispose() { }
	}
}
