using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ProcessCancellationTests
{
	/// <summary>A shell that prints the id of a child of its own and waits for it; the child lives for a minute.</summary>
	static Process StartParent()
	{
		var info = OperatingSystem.IsWindows()
			? new ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoProfile", "-Command",
				"$p = Start-Process ping.exe -ArgumentList '-n 60 127.0.0.1' -NoNewWindow -PassThru; Write-Output \"child $($p.Id)\"; $p.WaitForExit()" } }
			: new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "sleep 60 & echo child $!; wait" } };
		info.UseShellExecute = false;
		info.RedirectStandardOutput = true;
		return Process.Start(info)!;
	}

	/// <summary>Abort in the IDE left "dotnet build" and what it had started running.</summary>
	[Fact]
	public async Task Cancelling_ends_the_process_and_its_children()
	{
		using var parent = StartParent();
		string? line;
		do
			line = await parent.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken);
		while (line != null && !line.StartsWith("child ", StringComparison.Ordinal));
		Assert.NotNull(line);
		using var child = Process.GetProcessById(int.Parse(line["child ".Length..]));
		using var cancellation = new CancellationTokenSource();

		var wait = parent.WaitForExitOrKillAsync(cancellation.Token);
		Assert.False(wait.IsCompleted);
		cancellation.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
		Assert.True(parent.HasExited);
		Assert.True(child.WaitForExit(5000), "The child is still running.");
	}

	[Fact]
	public async Task Without_cancellation_it_waits_for_the_end()
	{
		var info = OperatingSystem.IsWindows()
			? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/d", "/c", "exit 3" } }
			: new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "exit 3" } };
		using var process = Process.Start(info)!;
		await process.WaitForExitOrKillAsync(CancellationToken.None);
		Assert.Equal(3, process.ExitCode);
	}
}
