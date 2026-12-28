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
			// Like a program that brings its own WPF: its output folder has all of these.
			snapshot.ReferencedAssemblyPaths.AddRange(Directory.GetFiles(Path.GetDirectoryName(WpfSurfaceHostRpcTests.HostDll())!, "*.dll"));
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
		Assert.Contains(output, line => line.Contains("program begins, "));
		Assert.Contains(output, line => line.Contains(" references and the project: name ") && line.Contains("list WPF's own 1 in ") && line.Contains("; slowest: "));
	}
}
