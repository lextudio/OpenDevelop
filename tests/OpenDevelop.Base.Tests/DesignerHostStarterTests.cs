using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using System.Reflection;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Nerdbank.Streams;
using StreamJsonRpc;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Hosts that are no child process, and what the desktop's child process must keep doing.</summary>
public class DesignerHostStarterTests
{
	sealed class Client : DesignerHostProcessClient
	{
		readonly IDesignerHostStarter? starter;
		readonly string script;
		public Client(IDesignerHostStarter? starter, string script = "") => (this.starter, this.script) = (starter, script);
		public Task StartAsync() => StartAsync(TestContext.Current.CancellationToken);
		public new Task StartAsync(CancellationToken cancellationToken) => base.StartAsync(cancellationToken);
		protected override IDesignerHostStarter Starter => starter ?? base.Starter;
		public TimeSpan Busy { get; init; }
		protected override TimeSpan BusyLimit => Busy;
		// Any file that exists: the shell below does not look at it.
		protected override string GetChildDllPath() => typeof(Client).Assembly.Location;
		protected override string DotnetHostPath => "/bin/sh";
		protected override string BuildCommandLine(string childDll, int port, string token) => $"-c \"{script}\"";
		protected override void ConfigureStart(DesignerHostStart start)
		{
			start.Arguments.Add("--own");
			start.Environment["OD_STARTER_TEST"] = "from the start";
		}
	}

	/// <summary>A host in this process that answers the handshake.</summary>
	sealed class InProcessStarter : IDesignerHostStarter, IDesignerHostConnection
	{
		readonly TaskCompletionSource<int?> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
		string token = "";
		public DesignerHostStart? Start;
		public int? ProcessId { get; init; }
		public bool SharesProcess { get; init; }
		public Func<TimeSpan?> Worked { get; init; } = () => null;
		public TimeSpan? ProcessorTime => Worked();
		public int ReportedProcessId { get; init; }
		public Stream Stream { get; private set; } = Stream.Null;
		public int Asked;
		public bool HasExited { get { Asked++; return exited.Task.IsCompleted; } }
		public Task<int?> Exited => exited.Task;
		public int Kills, Disposals;
		/// <summary>Answers "session/flush" when set.</summary>
		public Func<Task<DesignerEditSet>>? Flush;
		/// <summary>Closes the host's side of the channel, as the end of a real host does.</summary>
		public Action CloseChannel = () => { };
		public void Kill() { Kills++; End(null); }
		public void Dispose() { Disposals++; End(null); }
		public void End(int? code) => exited.TrySetResult(code);

		public bool CanStart(string hostAssembly) => true;

		public Task<IDesignerHostConnection> StartAsync(DesignerHostStart start, CancellationToken cancellationToken)
		{
			Start = start;
			token = start.Token;
			start.Output("before the connection");
			var (ide, host) = FullDuplexStream.CreatePair();
			var rpc = new JsonRpc(new HeaderDelimitedMessageHandler(host, host, DesignerJsonRpc.CreateFormatter()));
			rpc.AddLocalRpcMethod("initialize", (string token, int protocolVersion, string sessionId) => {
				Assert.Equal(this.token, token);
				return new HostHandshake { ProtocolVersion = protocolVersion, ProcessId = ReportedProcessId, SessionId = sessionId };
			});
			rpc.AddLocalRpcMethod("session/flush", new Func<string, string, long, Task<DesignerEditSet>>((sessionId, documentId, baseVersion) => Flush!()));
			rpc.StartListening();
			CloseChannel = rpc.Dispose;
			Stream = ide;
			return Task.FromResult<IDesignerHostConnection>(this);
		}
	}

	[Fact]
	public async Task A_host_without_a_process_connects_over_the_starters_stream()
	{
		var starter = new InProcessStarter { ProcessId = null, ReportedProcessId = 4711 };
		using var client = new Client(starter);
		var lines = new List<string>();
		client.OutputLineReceived += (_, line) => { lock (lines) lines.Add(line); };
		await client.StartAsync();

		Assert.True(client.IsAlive);
		Assert.Equal(0, client.ProcessId);
		Assert.Contains("--own", starter.Start!.Arguments);
		Assert.Contains("before the connection", client.ChildLog);
		lock (lines) Assert.Contains("before the connection", lines);
	}

	[Fact]
	public void The_process_starter_has_only_the_hosts_that_are_deployed()
	{
		string deployed = typeof(Client).Assembly.Location;
		Assert.True(ProcessDesignerHostStarter.Instance.CanStart(deployed));
		Assert.False(ProcessDesignerHostStarter.Instance.CanStart(deployed + ".missing"));
		// Without a location the path is relative; the current directory must not decide.
		Assert.False(ProcessDesignerHostStarter.Instance.CanStart(Path.GetRelativePath(Environment.CurrentDirectory, deployed)));
	}

	[Fact]
	public async Task A_process_id_that_the_starter_knows_must_match_the_handshake()
	{
		var starter = new InProcessStarter { ProcessId = 1, ReportedProcessId = 2 };
		using var client = new Client(starter);
		await Assert.ThrowsAsync<InvalidDataException>(client.StartAsync);
		Assert.False(client.IsAlive);
		Assert.Equal(1, starter.Kills);
		Assert.Equal(1, starter.Disposals);
	}

	[Fact]
	public async Task The_end_of_the_host_is_announced_once_with_its_exit_code()
	{
		var starter = new InProcessStarter();
		using var client = new Client(starter);
		int announced = 0;
		var ended = new TaskCompletionSource();
		client.HostExited += (_, _) => { Interlocked.Increment(ref announced); ended.TrySetResult(); };
		await client.StartAsync();
		// The designers ask at every selection: not a question to the system.
		starter.Asked = 0;
		Assert.True(client.IsAlive);
		Assert.Equal(0, starter.Asked);
		starter.End(9);
		await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		await Task.Delay(100, TestContext.Current.CancellationToken);
		Assert.Equal(1, announced);
		Assert.False(client.IsAlive);
		Assert.Contains("exit code 00000009 (9)", client.ChildLog);
	}

	[Fact]
	public async Task A_call_that_the_host_does_not_survive_fails_at_once_with_the_hosts_last_words()
	{
		var called = new TaskCompletionSource();
		var starter = new InProcessStarter { Flush = () => { called.SetResult(); return new TaskCompletionSource<DesignerEditSet>().Task; } };
		using var client = new Client(starter);
		await client.StartAsync();
		var call = client.InvokeAsync<DesignerEditSet>("session/flush", new { sessionId = "s", documentId = "d", baseVersion = 1L }, TestContext.Current.CancellationToken);
		await called.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		starter.Start!.Output("the host's last words");
		starter.CloseChannel();
		var error = await Assert.ThrowsAsync<IOException>(() => call.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		Assert.Contains("ended before it completed 'session/flush'", error.Message);
		Assert.Contains("the host's last words", error.Message);
	}

	[Fact]
	public async Task A_host_at_work_may_take_longer_than_the_limit()
	{
		var answer = new TaskCompletionSource<DesignerEditSet>();
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var starter = new InProcessStarter { Worked = () => watch.Elapsed, Flush = () => answer.Task };
		using var client = new Client(starter) { Busy = TimeSpan.FromMinutes(1) };
		await client.StartAsync();
		var call = client.InvokeAsync<DesignerEditSet>("session/flush", new { sessionId = "s", documentId = "d", baseVersion = 1L }, TestContext.Current.CancellationToken, TimeSpan.FromMilliseconds(50));
		await Task.Delay(500, TestContext.Current.CancellationToken);
		Assert.False(call.IsCompleted);
		Assert.Contains("still works on 'session/flush'", client.ChildLog);
		answer.SetResult(new DesignerEditSet());
		Assert.NotNull(await call.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		Assert.Equal(0, starter.Kills);
	}

	/// <summary>One that does nothing is given up at the limit of the call, one that computes without end at the other limit.</summary>
	[Theory]
	[InlineData(false, 60000)]
	[InlineData(true, 300)]
	public async Task A_host_that_hangs_is_ended(bool computes, int busyMilliseconds)
	{
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var starter = new InProcessStarter { Worked = () => computes ? watch.Elapsed : TimeSpan.FromSeconds(1), Flush = () => new TaskCompletionSource<DesignerEditSet>().Task };
		using var client = new Client(starter) { Busy = TimeSpan.FromMilliseconds(busyMilliseconds) };
		await client.StartAsync();
		var call = client.InvokeAsync<DesignerEditSet>("session/flush", new { sessionId = "s", documentId = "d", baseVersion = 1L }, TestContext.Current.CancellationToken, TimeSpan.FromMilliseconds(50));
		await Assert.ThrowsAsync<TimeoutException>(() => call.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		Assert.Equal(1, starter.Kills);
		Assert.Equal(computes, client.ChildLog.Contains("still works"));
	}

	/// <summary>With the limit of the Roslyn host: it is never ended while it computes, and still given up when it does nothing.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task The_Roslyn_host_is_only_ended_when_it_does_nothing(bool computes)
	{
		using var roslyn = new RoslynHostProcessTransport("ICSharpCode.Roslyn.Host.dll");
		var limit = (TimeSpan)typeof(RoslynHostProcessTransport).GetProperty("BusyLimit", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(roslyn)!;
		var answer = new TaskCompletionSource<DesignerEditSet>();
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var starter = new InProcessStarter { Worked = () => computes ? watch.Elapsed : TimeSpan.FromSeconds(1), Flush = () => answer.Task };
		using var client = new Client(starter) { Busy = limit };
		await client.StartAsync();
		var call = client.InvokeAsync<DesignerEditSet>("session/flush", new { sessionId = "s", documentId = "d", baseVersion = 1L }, TestContext.Current.CancellationToken, TimeSpan.FromMilliseconds(50));
		if (!computes) {
			await Assert.ThrowsAsync<TimeoutException>(() => call.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
			Assert.Equal(1, starter.Kills);
			return;
		}
		await Task.Delay(500, TestContext.Current.CancellationToken);
		Assert.False(call.IsCompleted);
		answer.SetResult(new DesignerEditSet());
		Assert.NotNull(await call.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		Assert.Equal(0, starter.Kills);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task A_slow_call_ends_its_host_only_when_that_has_a_process(bool sharesProcess)
	{
		var answer = new TaskCompletionSource<DesignerEditSet>();
		var starter = new InProcessStarter { SharesProcess = sharesProcess, Flush = () => answer.Task };
		using var client = new Client(starter);
		await client.StartAsync();
		var call = client.InvokeAsync<DesignerEditSet>("session/flush", new { sessionId = "s", documentId = "d", baseVersion = 1L }, TestContext.Current.CancellationToken, TimeSpan.FromMilliseconds(50));
		if (!sharesProcess) {
			await Assert.ThrowsAsync<TimeoutException>(() => call.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
			Assert.Equal(1, starter.Kills);
			return;
		}
		await Task.Delay(500, TestContext.Current.CancellationToken);
		Assert.False(call.IsCompleted);
		answer.SetResult(new DesignerEditSet());
		Assert.NotNull(await call.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		Assert.Equal(0, starter.Kills);
		Assert.True(client.IsAlive);
	}

	[Fact]
	public async Task Disposing_the_client_is_not_announced_as_the_end_of_the_host()
	{
		var starter = new InProcessStarter();
		var client = new Client(starter);
		bool announced = false;
		client.HostExited += (_, _) => announced = true;
		await client.StartAsync();
		client.Dispose();
		await Task.Delay(100, TestContext.Current.CancellationToken);
		Assert.False(announced);
		Assert.Equal(1, starter.Disposals);
	}

	[Fact]
	public async Task A_child_that_dies_before_it_connects_reports_its_log_and_exit_code()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "needs a Unix shell");
		using var client = new Client(null, "echo $OD_STARTER_TEST; echo why >&2; sleep 0.3; exit 3");
		var ended = new TaskCompletionSource();
		client.HostExited += (_, _) => ended.TrySetResult();
		var started = Stopwatch.StartNew();
		var error = await Assert.ThrowsAsync<InvalidOperationException>(client.StartAsync);
		Assert.True(started.Elapsed < TimeSpan.FromSeconds(10), "It waited for the connection of a dead child.");
		Assert.Contains("exited before connecting (exit code 3)", error.Message);
		Assert.Contains("from the start", error.Message);
		Assert.Contains("why", error.Message);
		await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task A_child_that_is_still_starting_does_not_outlive_its_client(bool dispose)
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "needs a Unix shell");
		using var client = new Client(null, "echo pid $$; exec sleep 60");
		var pid = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
		client.OutputLineReceived += (_, line) => { if (line.StartsWith("pid ")) pid.TrySetResult(int.Parse(line[4..])); };
		using var cancellation = new CancellationTokenSource();
		var start = client.StartAsync(cancellation.Token);
		using var child = Process.GetProcessById(await pid.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		if (dispose)
			client.Dispose();
		else
			cancellation.Cancel();
		if (dispose)
			await Assert.ThrowsAsync<InvalidOperationException>(() => start);
		else
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
		Assert.True(child.WaitForExit(5000), "The child is still running.");
	}

	/// <summary>A child that connects and then neither answers nor ends when its channel closes.</summary>
	sealed class HungChild : DesignerHostProcessClient
	{
		public int Released;
		public Task StartAsync() => StartAsync(TestContext.Current.CancellationToken);
		protected override string GetChildDllPath() => typeof(Client).Assembly.Location;
		protected override string DotnetHostPath => "/bin/bash";
		protected override string BuildCommandLine(string childDll, int port, string token) => $"-c \"exec 3<>/dev/tcp/127.0.0.1/{port}; exec sleep 60\"";
		protected override Task OnConnectedAsync(JsonRpc rpc, string token, CancellationToken cancellationToken) => Task.CompletedTask;
		protected override void OnDisposed() => Released++;
	}

	[Fact]
	public async Task Ending_a_hung_host_does_not_keep_the_caller_and_leaves_no_child()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "needs a Unix shell");
		var client = new HungChild();
		await client.StartAsync();
		using var child = Process.GetProcessById(client.ProcessId);
		var watch = Stopwatch.StartNew();
		var ending = client.DisposeAsync().AsTask();
		Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), "The caller waited for the host.");
		Assert.False(client.IsAlive);
		Assert.False(ending.IsCompleted);
		await ending.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
		Assert.True(child.WaitForExit(1000), "The child is still running.");
		Assert.Equal(1, client.Released);
		client.Dispose();
		await client.DisposeAsync();
		Assert.Equal(1, client.Released);
	}

	[Fact]
	public async Task A_host_that_is_still_being_ended_does_not_outlive_the_application()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "needs a Unix shell");
		var client = new HungChild();
		await client.StartAsync();
		using var child = Process.GetProcessById(client.ProcessId);
		var ending = client.DisposeAsync().AsTask();
		DesignerHostProcessClient.EndRemaining();
		Assert.True(child.WaitForExit(1000), "The child is still running.");
		Assert.Equal(1, client.Released);
		await ending.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
		Assert.Equal(1, client.Released);
	}

	sealed class LimitRecorder : DesignerHostProcessClient
	{
		public readonly Dictionary<string, TimeSpan?> Limits = new();
		public override TimeSpan OpenTimeout => TimeSpan.FromMinutes(2);
		protected override string GetChildDllPath() => "";
		public override Task<T> InvokeAsync<T>(string method, object arguments, CancellationToken cancellationToken, TimeSpan? timeout = null, bool terminateHostOnTimeout = true)
		{
			Limits[method] = timeout;
			return Task.FromResult(default(T)!);
		}
	}

	/// <summary>The first document of a WPF host took up to 28 s on a small machine; the limit of an ordinary operation ended the host.</summary>
	[Fact]
	public async Task Opening_a_document_has_the_hosts_own_limit()
	{
		using var client = new LimitRecorder();
		var document = new DesignerDocumentRpcClient(client, "s", "d");
		await document.OpenAsync(new DesignerDocumentSnapshot(), cancellationToken: TestContext.Current.CancellationToken);
		await document.UndoAsync(1, TestContext.Current.CancellationToken);
		Assert.Equal(TimeSpan.FromMinutes(2), client.Limits["session/open"]);
		Assert.Null(client.Limits["design/undo"]);
	}

	sealed class Document : RecoverableDesignerDocumentHostClient
	{
		public Document(DesignerHostProcessClient connection, string accepted) : base(connection)
			=> SetRecoverySnapshot(new DesignerDocumentSnapshot { Files = { new DesignerSourceFileSnapshot { FileName = "a.xaml", Text = accepted } } });
	}

	[Fact]
	public async Task The_text_to_save_is_the_hosts_answer_however_late_it_comes()
	{
		var answer = new TaskCompletionSource<DesignerEditSet>();
		var starter = new InProcessStarter { Flush = () => answer.Task };
		using var client = new Client(starter);
		await client.StartAsync();
		var text = new Document(client, "accepted before").GetCurrentTextOrRecoveryAsync(3, "loaded", TestContext.Current.CancellationToken);
		await Task.Delay(200, TestContext.Current.CancellationToken);
		Assert.False(text.IsCompleted, "An older text was offered while the answer was on its way.");
		answer.SetResult(new DesignerEditSet { Files = { new DesignerSourceFileSnapshot { FileName = "a.xaml", Text = "newest" } } });
		Assert.Equal("newest", await text.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
	}

	[Fact]
	public async Task The_text_to_save_is_the_last_accepted_one_when_the_host_is_gone()
	{
		var starter = new InProcessStarter();
		using var client = new Client(starter);
		await client.StartAsync();
		starter.End(1);
		Assert.Equal("accepted before", await new Document(client, "accepted before").GetCurrentTextOrRecoveryAsync(3, "loaded", TestContext.Current.CancellationToken));
	}
}
