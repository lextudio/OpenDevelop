using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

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
		var start = new ProcessStartInfo(host)
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};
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

		using Process process = Process.Start(start)!;
		Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
		Task<string> errorTask = process.StandardError.ReadToEndAsync();
		bool exited = process.WaitForExit(180_000);
		string output = outputTask.GetAwaiter().GetResult();
		string error = errorTask.GetAwaiter().GetResult();
		Assert.True(exited, "The WPF child test timed out.");
		Assert.True(process.ExitCode == 0, "The WPF child test failed." + Environment.NewLine + output + Environment.NewLine + error);
	}
}
