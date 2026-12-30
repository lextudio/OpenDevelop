using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The debug adapter where the IDE starts no processes: a registered starter runs it, and the session cannot tell.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class DapAdapterStarterTests : IDisposable
{
	readonly AdapterFileFolder adapterFile = new();

	public DapAdapterStarterTests() => SD.InitializeForUnitTests(); // the session asks the settings for the SDK

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		adapterFile.Dispose();
	}

	/// <summary>Answers every request, over streams in memory.</summary>
	class PageAdapter : IProgramProcessStarter, IProgramProcess
	{
		readonly Pipe input = new(), output = new(), error = new();
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public ProgramProcessStart? Started;
		public readonly List<string> Commands = new();
		public JsonNode? Launch;
		public bool Killed, Disposed;
		/// <summary>How many times it answers that the program has no thread yet.</summary>
		public int AnswersWithoutThread;

		public IProgramProcess Start(ProgramProcessStart start)
		{
			Started = start;
			_ = Task.Run(ServeAsync);
			return this;
		}

		async Task ServeAsync()
		{
			using var reader = new StreamReader(input.Reader.AsStream(), Encoding.UTF8);
			while (await reader.ReadLineAsync() is { } header) {
				await reader.ReadLineAsync();
				var text = new char[int.Parse(header["Content-Length:".Length..])];
				await reader.ReadBlockAsync(text, 0, text.Length);
				var request = JsonNode.Parse(new string(text))!;
				lock (Commands)
					Commands.Add((string)request["command"]!);
				if ((string?)request["command"] == "launch")
					Launch = request["arguments"];
				var threads = new JsonArray();
				if ((string?)request["command"] == "threads" && AnswersWithoutThread-- <= 0)
					threads.Add(new JsonObject { ["id"] = 7, ["name"] = "Main" });
				byte[] body = Encoding.UTF8.GetBytes(new JsonObject {
					["seq"] = 1, ["type"] = "response", ["request_seq"] = (int)request["seq"]!, ["success"] = true,
					["command"] = (string)request["command"]!, ["body"] = new JsonObject { ["threads"] = threads }
				}.ToJsonString());
				await output.Writer.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
				await output.Writer.WriteAsync(body);
			}
		}

		public async Task SendEventAsync(string name, JsonObject content)
		{
			byte[] body = Encoding.UTF8.GetBytes(new JsonObject { ["seq"] = 2, ["type"] = "event", ["event"] = name, ["body"] = content }.ToJsonString());
			await output.Writer.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
			await output.Writer.WriteAsync(body);
		}

		public async Task SayAsync(string line) => await error.Writer.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));

		public void End(int code)
		{
			output.Writer.Complete();
			error.Writer.Complete();
			exit.TrySetResult(code);
		}

		public int? ProcessId => null;
		public Task<int> Exit => exit.Task;
		public bool WaitForExit(int millisecondsTimeout) => exit.Task.Wait(millisecondsTimeout);
		public void Kill(bool entireProcessTree) { Killed = true; End(137); }
		public Stream StandardInput => input.Writer.AsStream();
		public Stream StandardOutput => output.Reader.AsStream();
		public Stream StandardError => error.Reader.AsStream();
		public void Dispose() => Disposed = true;
	}

	/// <summary>Also gives the program that it runs a terminal.</summary>
	sealed class PageAdapterWithTerminal : PageAdapter, ITerminalProcessStarter
	{
		public IReadOnlyList<string> Shells => [];
		public Task<ITerminalProcess> StartAsync(TerminalProcessStart start, CancellationToken cancellationToken) => throw new NotSupportedException();
	}

	[Theory]
	[InlineData(3, 3)]
	[InlineData(0, null)] // also what SharpDbg says when it does not know
	public async Task TheExitCodeIsKnownWhenTheProgramHasEnded(int told, int? expected)
	{
		var adapter = new PageAdapter();
		using var session = new DapSession(sharpDbgArtifactsPathFromRepoRoot: adapterFile.Path) { AdapterStarter = adapter };
		var ended = new TaskCompletionSource<int?>();
		int times = 0;
		session.Exited += () => {
			times++;
			ended.TrySetResult(session.DebuggeeExitCode);
		};
		await session.StartAsync(typeof(DapAdapterStarterTests).Assembly.Location, "/work", false, [], DapLaunchMode.Launch,
			TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

		await adapter.SendEventAsync("exited", new JsonObject { ["exitCode"] = told });

		Assert.Equal(expected, await ended.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
		Assert.Equal(1, times);
	}

	/// <summary>F5: the IDE would start the program suspended and attach to it.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task AnAdapterThatIsNoProcess_LaunchesTheProgramItself_InItsOwnTerminalWhenItHasOne(bool hasTerminal)
	{
		var adapter = hasTerminal ? new PageAdapterWithTerminal() : new PageAdapter();
		string program = typeof(DapAdapterStarterTests).Assembly.Location;
		ITerminalProcessStarter? offered = null;
		IReadOnlyList<string>? inTerminal = null;
		IReadOnlyDictionary<string, string>? variables = null;
		string[]? before = null;
		using var session = new DapSession(sharpDbgArtifactsPathFromRepoRoot: adapterFile.Path) { AdapterStarter = adapter };
		session.TerminalLauncher = (executable, arguments, folder, environment, starter) => {
			(offered, inTerminal, variables) = (starter, arguments, environment);
			lock (adapter.Commands)
				before = adapter.Commands.ToArray();
			return Task.FromResult<int?>(null);
		};
		await session.StartAsync(program, "/work", false, ["one", "two words"], DapLaunchMode.AttachToSuspendedProcess,
			TestContext.Current.CancellationToken, [new("NAME", "value")]).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

		Assert.Equal(new[] { "initialize", "launch" }, adapter.Commands);
		Assert.Equal(program, (string?)adapter.Launch!["program"]);
		Assert.Equal(new[] { "one", "two words" }, adapter.Launch["args"]!.AsArray().Select(argument => (string?)argument));
		Assert.Equal("value", (string?)adapter.Launch["env"]!["NAME"]);
		Assert.False(session.OwnsDebuggeeProcess); // Restart is the adapter's business
		Assert.Equal(hasTerminal, session.TerminalLauncher != null);
		if (!hasTerminal) {
			Assert.Null(inTerminal);
			return;
		}
		Assert.Same(adapter, offered);
		Assert.Equal(new[] { "initialize" }, before);
		Assert.Equal(new[] { program, "one", "two words" }, inTerminal);
		Assert.Equal("value", variables!["NAME"]);
	}

	static Task StartAsync(DapSession session) => session.StartElsewhereAsync("some-host", (folder, file) => new[] { "run", file }, "dotnet", "/app/App.dll",
		null, null, null, false, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

	[Fact]
	public async Task TheSessionTalksToWhatTheStarterStarted()
	{
		var adapter = new PageAdapter();
		using var session = new DapSession(sharpDbgArtifactsPathFromRepoRoot: adapterFile.Path) { AdapterStarter = adapter };
		var said = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
		var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		session.OutputReceived += text => said.TrySetResult(text);
		session.Exited += () => exited.TrySetResult();
		await StartAsync(session);

		Assert.Equal("some-host", adapter.Started!.Executable);
		Assert.Equal(new[] { "run", "SharpDbg.Cli.dll" }, adapter.Started.Arguments);
		Assert.True(adapter.Started.RedirectInput);
		Assert.Equal(ProgramOutput.Separate, adapter.Started.Output);
		Assert.Equal(new[] { "initialize", "launch" }, adapter.Commands);
		Assert.True(session.IsRunning);

		await adapter.SayAsync("a word");
		Assert.Equal("a word" + Environment.NewLine, await said.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

		adapter.End(0);
		await exited.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		Assert.False(session.IsRunning);
		Assert.True(adapter.Disposed);
	}

	/// <summary>Stop ends an adapter that stays, and the end it caused is not reported as one of the adapter's own.</summary>
	[Fact]
	public async Task StopEndsTheAdapter()
	{
		var adapter = new PageAdapter();
		using var session = new DapSession(sharpDbgArtifactsPathFromRepoRoot: adapterFile.Path) { AdapterStarter = adapter };
		await StartAsync(session);
		session.Stop();
		Assert.True(adapter.Killed);
		Assert.Contains("disconnect", adapter.Commands);
		Assert.False(session.IsRunning);
	}

	/// <summary>Break All right after an attach comes before the adapter has heard of the program's threads.</summary>
	[Fact]
	public async Task BreakWaitsForTheFirstThread()
	{
		var adapter = new PageAdapter { AnswersWithoutThread = 2 };
		using var session = new DapSession(sharpDbgArtifactsPathFromRepoRoot: adapterFile.Path) { AdapterStarter = adapter };
		await StartAsync(session);
		session.Break();
		string[] expected = ["initialize", "launch", "threads", "threads", "threads", "pause"];
		for (int i = 0; i < 100 && CommandsSoFar().Length < expected.Length; i++)
			await Task.Delay(50, TestContext.Current.CancellationToken);
		Assert.Equal(expected, CommandsSoFar());

		string[] CommandsSoFar()
		{
			lock (adapter.Commands)
				return adapter.Commands.ToArray();
		}
	}

	[Fact]
	public async Task AnAdapterThatHasEndedBeforeTheSessionConnects_IsReportedWithWhatItSaid()
	{
		var adapter = new PageAdapter();
		await adapter.SayAsync("no runtime here");
		adapter.End(131);
		using var session = new DapSession(sharpDbgArtifactsPathFromRepoRoot: adapterFile.Path) { AdapterStarter = adapter };
		var error = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(session));
		Assert.Contains("no runtime here", error.Message);
		Assert.Contains("131", error.Message);
	}
}
