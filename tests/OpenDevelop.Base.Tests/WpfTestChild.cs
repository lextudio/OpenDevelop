using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using Xunit;
using Xunit.Sdk;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Runs one WPF test in a fresh test host. The process owns its Application/theme caches, so a
/// test that needs process-wide WPF state cannot be poisoned by another UIFact thread.
/// </summary>
internal static class WpfTestChild
{
	public static void Run(string filterOption, string filterValue, params (string Key, string Value)[] environment)
	{
		string host = Environment.ProcessPath!;
		Assert.True(File.Exists(host), host);
		var start = new ProcessStartInfo(host);
		if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase)) {
			start.ArgumentList.Add("exec");
			start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
		}
		start.ArgumentList.Add(filterOption);
		start.ArgumentList.Add(filterValue);
		start.Environment["LIBREWPF_WPF_CHILD"] = "1";
		start.Environment["DOTNET_ROLL_FORWARD"] = "LatestMajor";
		foreach (var (key, value) in environment)
			start.Environment[key] = value;

		RunToEnd(start, TimeSpan.FromMinutes(3));
	}

	/// <summary>
	/// Fails with the output of the program when it does not end with 0. One that takes longer than the limit is ended with
	/// everything it started, and its stacks are reported when dotnet-stack is installed.
	/// </summary>
	internal static void RunToEnd(ProcessStartInfo start, TimeSpan limit)
	{
		start.RedirectStandardOutput = start.RedirectStandardError = true;
		start.UseShellExecute = false;
		using Process process = Process.Start(start)!;
		var output = new Output(process);
		if (!process.WaitForExit(limit)) {
			string stacks = Stacks(process.Id);
			process.Kill(entireProcessTree: true);
			Assert.Fail($"The child process did not end within {limit.TotalSeconds:0} seconds.{Environment.NewLine}{output.Read()}{Environment.NewLine}{stacks}");
		}
		string text = output.Read();
		Assert.True(process.ExitCode == 0, $"The child process ended with {process.ExitCode}.{Environment.NewLine}{text}");
	}

	static string Stacks(int processId)
	{
		try {
			using Process tool = Process.Start(new ProcessStartInfo("dotnet-stack", ["report", "--process-id", processId.ToString(CultureInfo.InvariantCulture)]) {
				RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
			})!;
			var output = new Output(tool);
			if (!tool.WaitForExit(TimeSpan.FromSeconds(30)))
				tool.Kill(entireProcessTree: true);
			return output.Read();
		} catch (Win32Exception) {
			return "Its stacks are not known: dotnet-stack is not installed.";
		}
	}

	/// <summary>Both streams, read while the program runs, so that it never waits for a full pipe.</summary>
	sealed class Output
	{
		readonly StringBuilder text = new();
		readonly CountdownEvent open = new(2);

		public Output(Process process)
		{
			process.OutputDataReceived += Add;
			process.ErrorDataReceived += Add;
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
		}

		void Add(object sender, DataReceivedEventArgs e)
		{
			if (e.Data == null)
				open.Signal();
			else
				lock (text)
					text.AppendLine(e.Data);
		}

		/// <summary>Of a program that has ended. A program that it left running can keep the streams open: that is not waited for.</summary>
		public string Read()
		{
			open.Wait(TimeSpan.FromSeconds(10));
			lock (text)
				return text.ToString();
		}
	}
}

public sealed class WpfTestChildTests
{
	/// <summary>Without a limit the whole test run stood still, and nothing named the test.</summary>
	[Fact]
	public void AChildThatHangsIsEndedAndItsOutputReported()
	{
		var start = OperatingSystem.IsWindows()
			? new ProcessStartInfo("cmd.exe", ["/c", "echo started& ping -n 60 127.0.0.1"])
			: new ProcessStartInfo("/bin/sh", ["-c", "echo started; sleep 60; echo ended"]);
		var watch = Stopwatch.StartNew();

		var failure = Assert.Throws<FailException>(() => WpfTestChild.RunToEnd(start, TimeSpan.FromSeconds(2)));

		Assert.Contains("did not end within 2 seconds", failure.Message);
		Assert.Contains("started", failure.Message);
		Assert.True(watch.Elapsed < TimeSpan.FromSeconds(50), watch.Elapsed.ToString());
	}
}
