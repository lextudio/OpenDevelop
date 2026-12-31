using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ProgramOutputReadingTests
{
	static readonly bool windows = OperatingSystem.IsWindows();

	static IProgramProcess Shell(string windowsCommand, string command) => ChildProcessStarter.Instance.Start(new ProgramProcessStart {
		Executable = windows ? "powershell.exe" : "/bin/sh",
		Arguments = windows ? new[] { "-NoProfile", "-Command", windowsCommand } : new[] { "-c", command },
		Output = ProgramOutput.Separate,
	});

	/// <summary>A program that is no process: its output is there at once, and it ends when it is told to.</summary>
	sealed class Page(string output, string error) : IProgramProcess
	{
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public bool KilledWithChildren;
		public int? ProcessId => null;
		public Stream? StandardInput => null;
		public Stream? StandardOutput { get; } = new MemoryStream(Encoding.UTF8.GetBytes(output));
		public Stream? StandardError { get; } = new MemoryStream(Encoding.UTF8.GetBytes(error));
		public Task<int> Exit => exit.Task;
		public bool WaitForExit(int millisecondsTimeout) => exit.Task.Wait(millisecondsTimeout);
		public void Kill(bool entireProcessTree) { KilledWithChildren = entireProcessTree; End(137); }
		public void End(int code) => exit.TrySetResult(code);
		public void Dispose() { }
	}

	/// <summary>Abort in the IDE left "dotnet build" and what it had started running.</summary>
	[Fact]
	public async Task Cancelling_ends_the_process_and_its_children()
	{
		using var parent = Shell("$p = Start-Process ping.exe -ArgumentList '-n 60 127.0.0.1' -NoNewWindow -PassThru; Write-Output \"child $($p.Id)\"; $p.WaitForExit()",
			"sleep 60 & echo child $!; wait");
		var childId = new TaskCompletionSource<int>();
		using var cancellation = new CancellationTokenSource();
		var reading = parent.ReadLinesAsync(line => {
			if (line.StartsWith("child ", StringComparison.Ordinal))
				childId.TrySetResult(int.Parse(line["child ".Length..]));
		}, _ => { }, cancellation.Token);
		using var child = Process.GetProcessById(await childId.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
		Assert.False(reading.IsCompleted);
		cancellation.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
		Assert.True(parent.Exit.IsCompleted);
		Assert.True(child.WaitForExit(5000), "The child is still running.");
	}

	[Fact]
	public async Task All_lines_are_reported_before_the_exit_code()
	{
		using var program = Shell("1..3000 | % { \"line $_\" }; [Console]::Error.WriteLine('problem'); exit 3",
			"i=0; while [ $i -lt 3000 ]; do i=$((i+1)); echo line $i; done; echo problem 1>&2; exit 3");
		var output = new ConcurrentQueue<string>();
		var error = new ConcurrentQueue<string>();
		Assert.Equal(3, await program.ReadLinesAsync(output.Enqueue, error.Enqueue, TestContext.Current.CancellationToken));
		Assert.Equal(Enumerable.Range(1, 3000).Select(i => "line " + i), output);
		Assert.Equal(new[] { "problem" }, error);
	}

	/// <summary>F9 showed the output of a build only when it had ended.</summary>
	[Fact]
	public async Task Lines_to_show_are_reported_while_the_program_runs()
	{
		using var program = Shell("Write-Output first; Start-Sleep 60", "echo first; sleep 60 & wait");
		using var cancellation = new CancellationTokenSource();
		var shown = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
		var reading = program.ReadLinesInBatchesAsync(line => shown.TrySetResult(line), _ => { }, cancellation.Token);
		Assert.Equal("first", await shown.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
		Assert.False(reading.IsCompleted);
		cancellation.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
	}

	/// <summary>The list has no lock: lines of both streams are reported one after the other.</summary>
	[Fact]
	public async Task Lines_to_show_are_all_reported_in_order_before_the_exit_code()
	{
		var numbers = Enumerable.Range(1, 5000).Select(i => i.ToString()).ToArray();
		using var program = new Page(string.Join("\n", numbers), string.Join("\n", numbers.Select(n => "e" + n)));
		program.End(3);
		var lines = new System.Collections.Generic.List<string>();
		Assert.Equal(3, await program.ReadLinesInBatchesAsync(lines.Add, lines.Add, TestContext.Current.CancellationToken));
		Assert.Equal(numbers, lines.Where(line => line[0] != 'e'));
		Assert.Equal(numbers, lines.Where(line => line[0] == 'e').Select(line => line[1..]));
	}
	/// <summary>Read one after the other, the program blocks on the second stream and the reader on the first.</summary>
	[Fact]
	public void Reading_to_the_end_takes_both_streams_at_once()
	{
		using var program = Shell("[Console]::Error.Write('e' * 300000); [Console]::Out.Write('o' * 300000)",
			"head -c 300000 /dev/zero | tr '\\0' e 1>&2; head -c 300000 /dev/zero | tr '\\0' o");
		Assert.True(program.TryReadToEnd(30000, out var output, out var error));
		Assert.Equal(300000, output.Count(c => c == 'o'));
		Assert.Equal(300000, error.Count(c => c == 'e'));
		Assert.Equal(0, program.Exit.Result);
	}

	[Fact]
	public void Reading_to_the_end_gives_up_and_ends_the_program()
	{
		using var program = Shell("Start-Sleep 60", "sleep 60 & wait");
		var waited = Stopwatch.StartNew();
		Assert.False(program.TryReadToEnd(500, out _, out _));
		Assert.True(program.WaitForExit(10000));
		Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30));
	}

	/// <summary>Where the IDE starts no processes, its programs are the registered starter's.</summary>
	[Fact]
	public async Task A_program_that_is_no_process_is_read_the_same_way()
	{
		var page = new Page("错误 one\r\ntwo", "problem\n");
		var output = new ConcurrentQueue<string>();
		var error = new ConcurrentQueue<string>();
		int caller = Environment.CurrentManagedThreadId;
		var reading = page.ReadLinesAsync(line => {
			Assert.NotEqual(caller, Environment.CurrentManagedThreadId);
			output.Enqueue(line);
		}, error.Enqueue, TestContext.Current.CancellationToken);
		Thread.Sleep(200); // this thread cannot run the reports meanwhile
		Assert.False(reading.IsCompleted);
		page.End(5);
		Assert.Equal(5, await reading);
		Assert.Equal(new[] { "错误 one", "two" }, output);
		Assert.Equal(new[] { "problem" }, error);
	}

	[Fact]
	public async Task A_report_that_fails_ends_the_program()
	{
		var page = new Page("one\n", "");
		await Assert.ThrowsAsync<InvalidOperationException>(() => page.ReadLinesAsync(_ => throw new InvalidOperationException(), _ => { },
			TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		Assert.True(page.KilledWithChildren);
	}
}
