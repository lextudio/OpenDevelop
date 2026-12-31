using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using System.Windows.Input;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Gui;
using OpenDevelop.Terminal;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A terminal whose program is not a process of the operating system, and the desktop's starter behind the same interface.</summary>
public sealed class TerminalSessionTests
{
	static readonly TerminalColors Colors = new(0x000000, 0xffffff, true);
	static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task StarterGetsTheRequest_AndItsProgramIsShownAndTyped()
	{
		var starter = new FakeStarter();
		var session = await StartAsync(starter, ["one", "two words"], new Dictionary<string, string> { ["OD_TEST"] = "value" });
		var program = starter.Program;
		try {
			Assert.Equal("program", starter.Start!.Executable);
			Assert.Equal(["one", "two words"], starter.Start.Arguments);
			Assert.Equal("/somewhere", starter.Start.WorkingDirectory);
			Assert.Equal((40, 10), (starter.Start.Columns, starter.Start.Rows));
			Assert.Equal("value", starter.Start.Environment["OD_TEST"]);
			Assert.Equal("xterm-256color", starter.Start.Environment["TERM"]);
			Assert.Null(session.Pid);
			Assert.Equal("/elsewhere", session.CurrentDirectory);

			program.Print("hello \u4e2d");
			await WaitForAsync(session, "hello \u4e2d");
			session.Send("typed\r");
			Assert.Equal("typed\r", program.Input);
			program.Print("\u001b[6n"); // the terminal answers with the cursor's position while it processes output
			await WaitUntilAsync(() => program.Input == "typed\r\u001b[1;9R");
			session.Resize(50, 12, 8, 16);
			Assert.Equal((50, 12), program.Size);
		} finally {
			session.Dispose();
		}
		Assert.Equal(1, program.Disposed);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ArgumentsKeepTheDifferenceBetweenNoneAndAShell(bool shell)
	{
		var starter = new FakeStarter();
		using var session = await StartAsync(starter, shell ? null : []);
		if (shell)
			Assert.Null(starter.Start!.Arguments);
		else
			Assert.Empty(starter.Start!.Arguments);
	}

	/// <summary>Windows reports AltGr as Ctrl+Alt: German AltGr+Q is @, AltGr+7 is {, Polish AltGr+Shift+L is &#x141;. The character comes as text input.</summary>
	[UIFact]
	public async Task ACharacterTypedWithAltGrReachesTheProgramOnce()
	{
		const ModifierKeys ctrlAlt = ModifierKeys.Control | ModifierKeys.Alt;
		var starter = new FakeStarter();
		using var session = await StartAsync(starter);
		var view = new TerminalView { Session = session };
		var original = KeyBindingService.IsAltGrDown;
		string Press(Key key, ModifierKeys modifiers, string? typed)
		{
			int before = starter.Program.Input.Length;
			bool handled = view.HandleKey(key, modifiers);
			if (!handled && typed != null) // a key that is handled types no text
				view.TypeText(typed);
			return starter.Program.Input[before..];
		}
		try {
			KeyBindingService.IsAltGrDown = () => true;
			Assert.Equal("@", Press(Key.Q, ctrlAlt, "@"));
			Assert.Equal("{", Press(Key.D7, ctrlAlt, "{"));
			Assert.Equal("\\", Press(Key.Oem4, ctrlAlt, "\\"));
			Assert.Equal("\u0141", Press(Key.L, ctrlAlt | ModifierKeys.Shift, "\u0141"));
			Assert.Equal("\u001b[1;7A", Press(Key.Up, ctrlAlt, null)); // no character: the program gets the key
			KeyBindingService.IsAltGrDown = () => false; // the left Ctrl and Alt keys, and every other system
			Assert.Equal("\u001b\u0011", Press(Key.Q, ctrlAlt, null));
			Assert.Equal("\u001bq", Press(Key.Q, ModifierKeys.Alt, null));
			Assert.Equal("\u0011", Press(Key.Q, ModifierKeys.Control, null));
		} finally {
			KeyBindingService.IsAltGrDown = original;
			view.Session = null;
		}
	}

	[Fact]
	public async Task ExitNoticeFollowsOutputThatIsReadAfterTheExit()
	{
		var starter = new FakeStarter();
		using var session = await StartAsync(starter);
		var program = starter.Program;
		program.End(3);
		await WaitUntilAsync(() => session.HasExited);
		Assert.Equal(3, session.ExitCode);
		// A slow reader: longer than a second in all, never a second without output.
		for (int i = 1; i <= 4; i++) {
			await Task.Delay(400, Token);
			program.Print($"line {i}\r\n");
		}
		program.CloseOutput();
		var text = await WaitForAsync(session, "[Process exited with code 3]");
		Assert.True(text.IndexOf("line 4", StringComparison.Ordinal) is var last and >= 0 && last < text.IndexOf("[Process", StringComparison.Ordinal), text);
	}

	[Fact]
	public async Task ExitNoticeComesWhenTheOutputNeverEnds()
	{
		var starter = new FakeStarter();
		using var session = await StartAsync(starter);
		starter.Program.Print("last words");
		await WaitForAsync(session, "last words");
		starter.Program.End(0);
		await WaitForAsync(session, "[Process exited with code 0]");
	}

	[Fact]
	public async Task StarterThatCannotStartPassesItsExceptionOn()
	{
		var error = await Assert.ThrowsAsync<IOException>(() => StartAsync(new FakeStarter { Error = new IOException("no such program") }));
		Assert.Equal("no such program", error.Message);
	}

	[Fact]
	public async Task DesktopStarterReportsAProgramThatEndsAtOnce()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses /bin/sh.");
		for (int i = 0; i < 20; i++) {
			using var process = await PortaPtyStarter.Instance.StartAsync(new TerminalProcessStart {
				Executable = "/bin/sh", Arguments = ["-c", "exit 7"], WorkingDirectory = "/", Columns = 80, Rows = 24,
				Environment = new Dictionary<string, string> { ["PATH"] = "/bin:/usr/bin" },
			}, Token);
			Assert.Equal(7, await process.Exit.WaitAsync(TimeSpan.FromSeconds(10), Token));
			process.Kill(); // does nothing now
		}
	}

	[Fact]
	public async Task DesktopStarterReportsAProgramThatDoesNotExistAsAnExitCode()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "About the Unix helper.");
		using var process = await PortaPtyStarter.Instance.StartAsync(new TerminalProcessStart {
			Executable = Path.Combine(AppContext.BaseDirectory, "no-such-program"), Arguments = [], WorkingDirectory = "/", Columns = 80, Rows = 24,
		}, Token);
		Assert.NotEqual(0, await process.Exit.WaitAsync(TimeSpan.FromSeconds(10), Token));
	}

	[Fact]
	public async Task DesktopSessionEndsItsProgramWhenItCloses()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses /bin/sh.");
		var session = await TerminalSession.StartAsync("/bin/sh", "/", 80, 24, Colors, ["-c", "echo started; exec sleep 60"], starter: PortaPtyStarter.Instance);
		int pid = Assert.NotNull(session.Pid);
		await WaitForAsync(session, "started");
		Assert.False(session.HasExited);
		session.Dispose();
		await WaitUntilAsync(() => !IsRunning(pid));
	}

	static bool IsRunning(int pid)
	{
		try {
			using var process = System.Diagnostics.Process.GetProcessById(pid);
			return !process.HasExited;
		} catch (ArgumentException) {
			return false;
		}
	}

	static Task<TerminalSession> StartAsync(FakeStarter starter, IReadOnlyList<string>? arguments = null, IReadOnlyDictionary<string, string>? environment = null)
		=> TerminalSession.StartAsync("program", "/somewhere", 40, 10, Colors, arguments, environment, starter);

	static async Task<string> WaitForAsync(TerminalSession session, string expected)
	{
		string text = "";
		await WaitUntilAsync(() => (text = Text(session)).Contains(expected, StringComparison.Ordinal), () => $"'{expected}' is not on the screen: {text}");
		return text;
	}

	static string Text(TerminalSession session)
	{
		var snapshot = session.GetSnapshot();
		var text = new StringBuilder();
		for (int y = 0; y < snapshot.Rows; y++) {
			for (int x = 0; x < snapshot.Columns; x++) {
				var cell = snapshot.Cells[y * snapshot.Columns + x];
				if ((cell.Flags & CellFlags.Spacer) == 0)
					text.Append(cell.Text ?? " ");
			}
			text.AppendLine();
		}
		return text.ToString();
	}

	static async Task WaitUntilAsync(Func<bool> condition, Func<string>? message = null)
	{
		for (var until = DateTime.UtcNow.AddSeconds(10); !condition(); await Task.Delay(20, Token))
			Assert.True(DateTime.UtcNow < until, message?.Invoke() ?? "Timed out.");
	}

	sealed class FakeStarter : ITerminalProcessStarter
	{
		public TerminalProcessStart? Start;
		public Exception? Error;
		public readonly FakeProgram Program = new();
		public IReadOnlyList<string> Shells => ["program"];

		public Task<ITerminalProcess> StartAsync(TerminalProcessStart start, CancellationToken cancellationToken)
		{
			Start = start;
			return Error == null ? Task.FromResult<ITerminalProcess>(Program) : Task.FromException<ITerminalProcess>(Error);
		}
	}

	sealed class FakeProgram : ITerminalProcess
	{
		readonly Channel<byte[]> output = Channel.CreateUnbounded<byte[]>();
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
		readonly ConcurrentQueue<byte[]> input = new();
		public (int, int) Size;
		public int Disposed;

		public void Print(string text) => output.Writer.TryWrite(Encoding.UTF8.GetBytes(text));
		public void End(int code) => exit.SetResult(code);
		public void CloseOutput() => output.Writer.Complete();
		public string Input => Encoding.UTF8.GetString([.. input.SelectMany(b => b)]);

		public int? ProcessId => null;
		public string CurrentDirectory => "/elsewhere";
		public Task<int> Exit => exit.Task;
		public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
		{
			if (!await output.Reader.WaitToReadAsync(cancellationToken) || !output.Reader.TryRead(out var data))
				return 0;
			data.CopyTo(buffer);
			return data.Length;
		}
		public void Write(ReadOnlySpan<byte> data) => input.Enqueue(data.ToArray());
		public void Resize(int columns, int rows) => Size = (columns, rows);
		public void Kill() { }
		public void Dispose() { Disposed++; output.Writer.TryComplete(); exit.TrySetResult(-1); }
	}
}
