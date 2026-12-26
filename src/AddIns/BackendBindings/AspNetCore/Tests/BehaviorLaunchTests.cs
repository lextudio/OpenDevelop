using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using ICSharpCode.AspNetCore;
using ICSharpCode.AspNetCore.AddIn;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace AspNetCore.Tests;

/// <summary>The behavior names the built assembly only for the duration of a debugger launch.</summary>
public sealed class BehaviorLaunchTests : IDisposable
{
	/// <summary>An IProject that answers only the file names the behavior reads.</summary>
	public class ProjectProxy : DispatchProxy
	{
		public string ProjectFile = "";
		public string Assembly = "";

		protected override object Invoke(MethodInfo targetMethod, object[] args)
		{
			switch (targetMethod.Name) {
				case "get_FileName": return FileName.Create(ProjectFile);
				case "get_OutputAssemblyFullPath": return FileName.Create(Assembly);
				case "GetItemsOfType": return new List<ProjectItem>();
			}
			return targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void) ? Activator.CreateInstance(targetMethod.ReturnType) : null;
		}
	}

	/// <summary>The next behavior in the chain: records what the start info is at the moment the project would be started.</summary>
	sealed class Recorder : ProjectBehavior
	{
		public Func<ProcessStartInfo> CreateInfo = () => null;
		public readonly List<(bool Debugging, ProcessStartInfo Info)> Starts = new();
		public override void Start(bool withDebugging) => Starts.Add((withDebugging, CreateInfo()));
		public override void StartWithHotReload(bool withDebugging) => Starts.Add((withDebugging, CreateInfo()));
	}

	readonly string directory = Path.Combine(Path.GetTempPath(), "od-behavior-launch-" + Guid.NewGuid().ToString("N"));
	readonly string assembly;
	readonly AspNetCoreProjectBehavior behavior = new();
	readonly Recorder recorder = new();

	public BehaviorLaunchTests()
	{
		Directory.CreateDirectory(Path.Combine(directory, "Properties"));
		File.WriteAllText(Path.Combine(directory, "Properties", "launchSettings.json"),
			"{ \"profiles\": { \"Web\": { \"commandName\": \"Project\", \"applicationUrl\": \"http://localhost:7000\" } } }");
		assembly = Path.Combine(directory, "Web.dll");
		File.WriteAllText(assembly, "");
		var project = DispatchProxy.Create<IProject, ProjectProxy>();
		((ProjectProxy)(object)project).ProjectFile = Path.Combine(directory, "Web.csproj");
		((ProjectProxy)(object)project).Assembly = assembly;
		var flags = BindingFlags.Instance | BindingFlags.NonPublic;
		typeof(ProjectBehavior).GetMethod("SetProject", flags)!.Invoke(behavior, new object[] { project });
		typeof(ProjectBehavior).GetMethod("SetNext", flags)!.Invoke(behavior, new object[] { recorder });
		recorder.CreateInfo = behavior.CreateStartInfo;
	}

	public void Dispose() => Directory.Delete(directory, recursive: true);

	[Fact]
	public void OnlyTheDebuggerLaunchNamesTheAssemblyAndTheModeDoesNotLeak()
	{
		behavior.Start(withDebugging: true);
		behavior.Start(withDebugging: false);

		Assert.Equal(2, recorder.Starts.Count);
		Assert.True(recorder.Starts[0].Debugging);
		Assert.Equal(assembly, recorder.Starts[0].Info.FileName);
		Assert.False(recorder.Starts[1].Debugging);
		Assert.Contains("run", recorder.Starts[1].Info.ArgumentList);
		// After a debugger launch, direct callers (Run Without Debugging, profiler, coverage) still get `dotnet run`.
		Assert.Contains("run", behavior.CreateStartInfo().ArgumentList);
	}

	[Fact]
	public void F5ThroughHotReloadAlsoLaunchesTheBuiltAssemblyUnderTheDebugger()
	{
		behavior.StartWithHotReload(withDebugging: true);
		behavior.StartWithHotReload(withDebugging: false);

		Assert.Equal(assembly, recorder.Starts[0].Info.FileName);
		Assert.Contains("run", recorder.Starts[1].Info.ArgumentList);
		Assert.Contains("run", behavior.CreateStartInfo().ArgumentList);
	}

	sealed class Opener : ISystemOpener
	{
		public readonly TaskCompletionSource<string> Link = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public void OpenLink(string address) => Link.TrySetResult(address);
		public void OpenFile(string path) { }
		public void OpenFolder(string path) { }
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task EveryStartOpensThePageOnceItAnswers(bool hotReload)
	{
		var opener = new Opener();
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(ISystemOpener), opener);
		using var server = new TcpListener(IPAddress.Loopback, 0);
		server.Start();
		string url = "http://127.0.0.1:" + ((IPEndPoint)server.LocalEndpoint).Port;
		File.WriteAllText(Path.Combine(directory, "Properties", "launchSettings.json"),
			"{ \"profiles\": { \"Web\": { \"commandName\": \"Project\", \"launchBrowser\": true, \"applicationUrl\": \"" + url + "\" } } }");

		if (hotReload)
			behavior.StartWithHotReload(withDebugging: true);
		else
			behavior.Start(withDebugging: false);
		using (var client = await server.AcceptTcpClientAsync(TestContext.Current.CancellationToken))
			await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), TestContext.Current.CancellationToken);

		Assert.Equal(url, (await opener.Link.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).TrimEnd('/'));
	}

	[Fact]
	public void ADebuggerLaunchWithoutABuiltAssemblyFailsInsteadOfFallingBackToDotnetRun()
	{
		File.Delete(assembly);

		var failure = Assert.Throws<ProjectStartException>(() => behavior.Start(withDebugging: true));

		Assert.Contains("build the project", failure.Message);
		Assert.Contains("run", behavior.CreateStartInfo().ArgumentList);
	}
}
