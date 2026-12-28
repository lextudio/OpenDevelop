using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>The lines that tell where the first page of a host takes its time.</summary>
public sealed class StartTraceTests
{
	[Fact]
	public async Task TheFirstPage_TellsTheTimeOfEachStepOfTheReferences()
	{
		// Like a program that brings its own WPF: its output folder has all of these.
		var output = await OpenAsync(Directory.GetFiles(Path.GetDirectoryName(WpfSurfaceHostRpcTests.HostDll())!, "*.dll"));
		Assert.Contains(output, line => line.Contains("program begins, "));
		Assert.Contains(output, line => line.Contains(" references and the project: ") && line.Contains("list WPF's own 1 in ") && line.Contains(" name ") && line.Contains("; slowest: "));
	}

	/// <summary>Windows checks each new file for viruses when it is opened, which took 14 seconds in the output of a new project.</summary>
	[Fact]
	public async Task CopiesOfWpfInTheOutput_AreNotOpened()
	{
		var folder = Directory.CreateTempSubdirectory("copies-of-wpf-").FullName;
		try
		{
			var files = new[] { "PresentationCore.dll", "PresentationFramework.Luna.dll" }.Select(name => Path.Combine(folder, name)).ToArray();
			foreach (var file in files)
				File.WriteAllText(file, "");
			var line = Assert.Single(await OpenAsync(files), line => line.Contains(" 2 references and the project: "));
			Assert.Contains("register 2 in ", line);
			Assert.DoesNotContain("name ", line);
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}

	static async Task<string[]> OpenAsync(string[] references)
	{
		const string variable = "OPENDEVELOP_DESIGNER_TRACE";
		var output = new ConcurrentQueue<string>();
		var before = Environment.GetEnvironmentVariable(variable);
		Environment.SetEnvironmentVariable(variable, "1");
		WpfSurfaceHostClient.OutputLineSink = output.Enqueue;
		try
		{
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
			using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
			var snapshot = WpfSurfaceHostRpcTests.Snapshot(1, "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Button Content=\"a\" /></Grid>");
			snapshot.ReferencedAssemblyPaths.AddRange(references);
			var opened = await client.OpenAsync(snapshot, timeout.Token);
			Assert.True(opened.Accepted, opened.Error);
			while (!output.Any(line => line.Contains("picture drawn")))
				await Task.Delay(50, timeout.Token);
		}
		finally
		{
			WpfSurfaceHostClient.OutputLineSink = null;
			Environment.SetEnvironmentVariable(variable, before);
		}
		foreach (var line in output)
			TestContext.Current.TestOutputHelper?.WriteLine(line);
		return output.ToArray();
	}
}
