using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ProcessRunnerTests
{
	static readonly bool windows = OperatingSystem.IsWindows();

	static ProcessRunner Shell(string command, Action<ProcessRunner> setUp)
	{
		var runner = new ProcessRunner { WorkingDirectory = Path.GetTempPath() };
		setUp(runner);
		if (windows)
			runner.StartCommandLine("cmd.exe /d /c " + command);
		else
			runner.Start("/bin/sh", "-c", command);
		return runner;
	}

	/// <summary>
	/// The IDE opens a file while a build starts: if the build's process inherits the pipe that git writes to, reading
	/// git's output ends only when the build does, and the IDE hung there on a CI runner.
	/// </summary>
	[Fact]
	public async Task OutputEnds_WhileLongRunningProcessesStart()
	{
		var longRunning = new ConcurrentBag<Process>();
		using var stop = new CancellationTokenSource();
		var starter = Task.Run(() => {
			while (!stop.IsCancellationRequested && longRunning.Count < 60) {
				var start = windows ? new ProcessStartInfo("ping", "-n 120 127.0.0.1") : new ProcessStartInfo("/bin/sleep", "120");
				start.UseShellExecute = false;
				start.CreateNoWindow = true;
				start.RedirectStandardOutput = true;
				longRunning.Add(Process.Start(start)!);
			}
		}, TestContext.Current.CancellationToken);
		try {
			for (int i = 0; i < 40; i++) {
				using var runner = Shell("exit 0", r => {
					r.RedirectStandardOutput = i % 2 == 0;
					r.RedirectStandardOutputAndErrorToSingleStream = i % 2 != 0;
				});
				using var reader = runner.OpenStandardOutputReader();
				Assert.Equal("", await reader.ReadToEndAsync(TestContext.Current.CancellationToken)
					.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
			}
		} finally {
			stop.Cancel();
			await starter;
			foreach (var process in longRunning) {
				process.Kill();
				process.Dispose();
			}
		}
		Assert.NotEmpty(longRunning);
	}

	/// <summary>The output stays open as long as a process that the killed one has started still runs.</summary>
	[Fact]
	public async Task Kill_AlsoEndsWhatTheProcessHasStarted()
	{
		using var runner = Shell(windows ? "echo started& ping -n 60 127.0.0.1 >&2" : "echo started; /bin/sleep 60; echo end", r => r.RedirectStandardOutputAndErrorToSingleStream = true);
		using var reader = runner.OpenStandardOutputReader();
		Assert.Equal("started", (await reader.ReadLineAsync(TestContext.Current.CancellationToken))?.Trim());
		await Task.Delay(500, TestContext.Current.CancellationToken); // for the second process to start
		runner.Kill();
		await reader.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
	}

	[Fact]
	public async Task SingleStream_HasOutputAndError_AndTheExitCode()
	{
		using var runner = Shell(windows ? "echo one& echo two 1>&2& exit 3" : "echo one; echo two 1>&2; exit 3",
			r => r.RedirectStandardOutputAndErrorToSingleStream = true);
		using var reader = runner.OpenStandardOutputReader();
		var text = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
		await runner.WaitForExitAsync();

		Assert.Contains("one", text);
		Assert.Contains("two", text);
		Assert.Equal(3, runner.ExitCode);
	}

	[Fact]
	public async Task SeparateStreams_EnvironmentChangesReachTheProcess()
	{
		using var runner = Shell(windows ? "echo [%OD_ADDED%]& echo error 1>&2" : "echo \"[$OD_ADDED]\"; echo error 1>&2", r => {
			r.RedirectStandardOutput = r.RedirectStandardError = true;
			r.EnvironmentVariables["OD_ADDED"] = "value";
		});
		Assert.Equal("[value]", (await runner.OpenStandardOutputReader().ReadToEndAsync(TestContext.Current.CancellationToken)).Trim());
		Assert.Equal("error", (await runner.OpenStandardErrorReader().ReadToEndAsync(TestContext.Current.CancellationToken)).Trim());
		runner.WaitForExit();
		Assert.Equal(0, runner.ExitCode);
	}

	[Fact]
	public void Arguments_SurviveTheCommandLine()
	{
		string[] arguments = { "plain", "", "two words", "say \"hi\"", @"C:\folder\", @"C:\my folder\", @"a\""b", "\\\"" };
		Assert.Equal(arguments, ProcessRunner.CommandLineToArgumentArray(ProcessRunner.ArgumentArrayToCommandLine(arguments)));
	}

	[Fact]
	public async Task Kill_EndsTheProcess()
	{
		using var runner = new ProcessRunner();
		runner.Start(windows ? "ping" : "/bin/sleep", windows ? new[] { "-n", "120", "127.0.0.1" } : new[] { "120" });
		Assert.False(runner.HasExited);
		runner.Kill();
		await runner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
		Assert.NotEqual(0, runner.ExitCode);
	}

	/// <summary>A program that is no process: it answers what it was started with and ends when it is told to.</summary>
	sealed class Page : IProgramProcessStarter, IProgramProcess
	{
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public ProgramProcessStart? Started;
		public IProgramProcess Start(ProgramProcessStart start)
		{
			Started = start;
			StandardOutput = new MemoryStream(Encoding.UTF8.GetBytes(string.Join("|", start.Arguments)));
			return this;
		}
		public int? ProcessId => null;
		public Stream? StandardInput => null;
		public Stream? StandardOutput { get; private set; }
		public Stream? StandardError => null;
		public Task<int> Exit => exit.Task;
		public bool WaitForExit(int millisecondsTimeout) => exit.Task.Wait(millisecondsTimeout);
		public void Kill(bool entireProcessTree) => End(137);
		public void End(int code) => exit.TrySetResult(code);
		public void Dispose() { }
	}

	[Fact]
	public async Task AStarter_ReplacesTheProcess()
	{
		var page = new Page();
		using var runner = new ProcessRunner(page) { WorkingDirectory = "/work", RedirectStandardOutputAndErrorToSingleStream = true };
		runner.EnvironmentVariables.Clear();
		runner.EnvironmentVariables["OD_ONLY"] = "value";
		runner.Start("some program", "two words", "", "plain");

		Assert.Equal("some program", page.Started!.Executable);
		Assert.Equal(new[] { "two words", "", "plain" }, page.Started.Arguments);
		Assert.Equal("/work", page.Started.WorkingDirectory);
		Assert.Equal(new[] { KeyValuePair.Create("OD_ONLY", "value") }, page.Started.Environment);
		Assert.Equal(ProgramOutput.Combined, page.Started.Output);
		Assert.Equal("two words||plain", await runner.OpenStandardOutputReader().ReadToEndAsync(TestContext.Current.CancellationToken));
		Assert.Same(runner.StandardOutput, runner.StandardError);

		Assert.False(runner.HasExited);
		page.End(5);
		await runner.WaitForExitAsync();
		Assert.Equal(5, runner.ExitCode);
	}

	[Theory]
	[InlineData(false, false, ProgramOutput.None)]
	[InlineData(true, false, ProgramOutput.OutputOnly)]
	[InlineData(false, true, ProgramOutput.ErrorOnly)]
	[InlineData(true, true, ProgramOutput.Separate)]
	public void TheStarter_IsAskedForTheStreamsThatAreRead(bool output, bool error, ProgramOutput expected)
	{
		var page = new Page();
		using var runner = new ProcessRunner(page) { RedirectStandardOutput = output, RedirectStandardError = error };
		runner.Start("program");
		Assert.Equal(expected, page.Started!.Output);
		Assert.Null(page.Started.Environment); // that of the IDE, untouched
	}

	[Fact]
	public async Task AChildProcess_ReadsItsInput_AndIsEndedWithItsChildren()
	{
		Assert.SkipWhen(windows, "needs a Unix shell");
		using var program = ChildProcessStarter.Instance.Start(new ProgramProcessStart {
			Executable = "/bin/sh",
			Arguments = new[] { "-c", "read name; sleep 60 & echo \"$name $!\"; wait" },
			RedirectInput = true,
			Output = ProgramOutput.OutputOnly,
		});
		Assert.NotNull(program.ProcessId);
		Assert.Null(program.StandardError);
		program.StandardInput!.Write("Lex\n"u8);
		program.StandardInput.Flush();
		using var reader = new StreamReader(program.StandardOutput!);
		string[] answer = (await reader.ReadLineAsync(TestContext.Current.CancellationToken))!.Split(' ');
		Assert.Equal("Lex", answer[0]);
		using var child = Process.GetProcessById(int.Parse(answer[1]));

		Assert.False(program.WaitForExit(0));
		program.Kill(entireProcessTree: true);
		Assert.True(program.WaitForExit(10000));
		Assert.True(program.Exit.IsCompletedSuccessfully);
		Assert.NotEqual(0, await program.Exit);
		Assert.True(child.WaitForExit(10000), "What the program had started is still running.");
	}

	[Fact]
	public void AProgramThatDoesNotExist_ThrowsAsBefore()
	{
		using var runner = new ProcessRunner { RedirectStandardOutputAndErrorToSingleStream = true };
		Assert.Throws<System.ComponentModel.Win32Exception>(() => runner.Start("no-such-program-od"));
	}
}
