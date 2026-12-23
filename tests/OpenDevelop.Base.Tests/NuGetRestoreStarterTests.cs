using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.NuGet;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The restore after a package change goes through the replaceable starter, for where the IDE can start no process.</summary>
public class NuGetRestoreStarterTests
{
	/// <summary>A program that is no process: its output is there at once, and it ends when it is told to.</summary>
	sealed class Page : IProgramProcessStarter, IProgramProcess
	{
		readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public ProgramProcessStart? Started;
		public bool Killed;
		public IProgramProcess Start(ProgramProcessStart start)
		{
			Started = start;
			return this;
		}
		public int? ProcessId => null;
		public Stream? StandardInput => null;
		public Stream? StandardOutput { get; } = new MemoryStream(Encoding.UTF8.GetBytes("one\ntwo\n"));
		public Stream? StandardError { get; } = new MemoryStream(Encoding.UTF8.GetBytes("problem\n"));
		public Task<int> Exit => exit.Task;
		public bool WaitForExit(int millisecondsTimeout) => exit.Task.Wait(millisecondsTimeout);
		public void Kill(bool entireProcessTree) { Killed = true; End(137); }
		public void End(int code) => exit.TrySetResult(code);
		public void Dispose() { }
	}

	static readonly string project = Path.Combine(Path.GetTempPath(), "some folder", "App.csproj");

	[Fact]
	public async Task Restore_StartsThroughTheStarter_AndReturnsWhatItPrinted()
	{
		var page = new Page();
		var restore = NuGetProjectPackageOperationService.RunDotNetRestoreAsync(page, project, TestContext.Current.CancellationToken);
		Assert.Equal("dotnet", page.Started!.Executable);
		Assert.Equal(new[] { "restore", project }, page.Started.Arguments);
		Assert.Equal(Path.GetDirectoryName(project), page.Started.WorkingDirectory);
		Assert.False(restore.IsCompleted);
		page.End(1);
		var result = await restore;
		Assert.Equal(1, result.ExitCode);
		Assert.Equal(new[] { "one", "two", "" }, result.Output.Split(Environment.NewLine));
		Assert.Equal("problem" + Environment.NewLine, result.Error);
	}

	[Fact]
	public async Task CancellingTheRestore_EndsIt()
	{
		var page = new Page();
		using var cancellation = new CancellationTokenSource();
		var restore = NuGetProjectPackageOperationService.RunDotNetRestoreAsync(page, project, cancellation.Token);
		cancellation.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => restore);
		Assert.True(page.Killed);
	}
}
