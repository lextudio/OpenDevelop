using ICSharpCode.ContainerManager;
using Xunit;

namespace ContainerManager.Tests;

sealed class FakeRunner : ICommandRunner
{
	public List<string[]> Calls { get; } = new();
	public Func<string[], CommandResult> Respond { get; set; } = _ => new CommandResult(0, "", "");

	public Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
	{
		var args = arguments.ToArray();
		Calls.Add(args);
		return Task.FromResult(Respond(args));
	}
}

public class ContainerJsonTests
{
	const string ContainersJson = """
		[{"status":"running","networks":[{"address":"192.168.64.3/24"}],
		  "configuration":{"id":"web","image":{"reference":"docker.io/library/nginx:latest"},
		    "publishedPorts":[{"hostAddress":"0.0.0.0","hostPort":8080,"containerPort":80,"proto":"tcp"}],
		    "resources":{"cpus":4,"memoryInBytes":1073741824}}},
		 {"status":"stopped","configuration":{"id":"db","image":{"reference":"postgres:16"}}}]
		""";

	[Fact]
	public void ParsesContainers()
	{
		var list = ContainerJson.ParseContainers(ContainersJson);
		Assert.Equal(2, list.Count);
		Assert.Equal("web", list[0].Id);
		Assert.Equal("docker.io/library/nginx:latest", list[0].Image);
		Assert.Equal(ContainerState.Running, list[0].State);
		Assert.Equal("192.168.64.3/24", list[0].Address);
		Assert.Equal("0.0.0.0:8080->80/tcp", list[0].Ports.Single().ToString());
		Assert.Equal(4, list[0].Cpus);
		Assert.Equal(1073741824L, list[0].MemoryBytes);
		Assert.Equal(ContainerState.Stopped, list[1].State);
		Assert.Empty(list[1].Ports);
		Assert.Null(list[1].Cpus);
	}

	[Fact]
	public void KeysAreCaseInsensitiveAndMissingFieldsTolerated()
	{
		var list = ContainerJson.ParseContainers("""[{"Status":"Running","Configuration":{"ID":"x"}}]""");
		Assert.Equal("x", list.Single().Id);
		Assert.Equal(ContainerState.Running, list.Single().State);
		Assert.Equal("", list.Single().Image);
	}

	[Fact]
	public void ParsesImages()
	{
		var list = ContainerJson.ParseImages("""[{"reference":"docker.io/library/alpine:latest","descriptor":{"digest":"sha256:abc","size":1234}}]""");
		Assert.Equal("docker.io/library/alpine:latest", list.Single().Reference);
		Assert.Equal("sha256:abc", list.Single().Digest);
		Assert.Equal(1234L, list.Single().SizeBytes);
	}

	[Fact]
	public void EmptyOutputIsEmptyListAndGarbageIsAnError()
	{
		Assert.Empty(ContainerJson.ParseContainers(""));
		Assert.Throws<ContainerOperationException>(() => ContainerJson.ParseContainers("not json"));
	}
}

public class RealCliSampleTests
{
	// Captured from container 1.7.1 on macOS 27 (arm64), trimmed to the fields the add-in reads.
	const string Container = """[{"configuration":{"id":"odtest","image":{"descriptor":{"digest":"sha256:6944","size":9218},"reference":"docker.io/library/alpine:latest"},"publishedPorts":[{"containerPort":80,"count":1,"hostAddress":"0.0.0.0","hostPort":8081,"proto":"tcp"}],"resources":{"cpus":4,"memoryInBytes":1073741824}},"id":"odtest","status":{"networks":[{"hostname":"odtest","ipv4Address":"192.168.64.2/24"}],"state":"running"}}]""";
	const string Image = """[{"configuration":{"descriptor":{"digest":"sha256:6944","size":9218},"name":"docker.io/library/alpine:latest"},"id":"6944","variants":[{"digest":"sha256:ca85","size":4206972}]}]""";

	[Fact]
	public void ParsesRealContainer()
	{
		var c = ContainerJson.ParseContainers(Container).Single();
		Assert.Equal("odtest", c.Id);
		Assert.Equal("docker.io/library/alpine:latest", c.Image);
		Assert.Equal(ContainerState.Running, c.State);
		Assert.Equal("192.168.64.2/24", c.Address);
		Assert.Equal("0.0.0.0:8081->80/tcp", c.Ports.Single().ToString());
		Assert.Equal(4, c.Cpus);
	}

	[Fact]
	public void ParsesRealImage()
	{
		var i = ContainerJson.ParseImages(Image).Single();
		Assert.Equal("docker.io/library/alpine:latest", i.Reference);
		Assert.Equal("sha256:6944", i.Digest);
		Assert.Equal(4206972L, i.SizeBytes);
	}
}

public class RunOptionsTests
{
	[Fact]
	public void BuildsArgumentsInOrder()
	{
		var args = new RunOptions {
			Image = "nginx", Name = "web", Ports = new[] { "8080:80" }, Environment = new[] { "A=1" },
			Volumes = new[] { "/a:/b" }, Cpus = 2, Memory = "1G", Command = new[] { "sleep", "9" },
		}.ToArguments();
		Assert.Equal(new[] { "run", "-d", "--name", "web", "-p", "8080:80", "-e", "A=1", "-v", "/a:/b", "-c", "2", "-m", "1G", "nginx", "sleep", "9" }, args);
	}

	[Fact]
	public void ValuesWithShellSyntaxStayOneArgument()
	{
		var args = new RunOptions { Image = "img", Environment = new[] { "X=a; rm -rf /" } }.ToArguments();
		Assert.Contains("X=a; rm -rf /", args);
	}

	[Fact]
	public void ImageIsRequired() =>
		Assert.Throws<ContainerOperationException>(() => new RunOptions().ToArguments());

	[Fact]
	public void BuildArguments() =>
		Assert.Equal(new[] { "build", "-t", "app:1", "-f", "Containerfile", "/src" }, new BuildOptions("/src", "app:1", "Containerfile").ToArguments());
}

public class AppleContainerRuntimeTests
{
	static (AppleContainerRuntime Runtime, FakeRunner Runner) Create(string? exe = "/usr/local/bin/container")
	{
		var runner = new FakeRunner();
		return (new AppleContainerRuntime(() => exe, runner), runner);
	}

	[Fact]
	public async Task StopMapsToOneCommand()
	{
		var (rt, runner) = Create();
		await rt.StopAsync("web");
		Assert.Equal(new[] { "stop", "web" }, runner.Calls.Single());
	}

	[Fact]
	public async Task ListUsesJsonFormat()
	{
		var (rt, runner) = Create();
		runner.Respond = _ => new CommandResult(0, "[]", "");
		await rt.ListContainersAsync();
		await rt.ListImagesAsync();
		Assert.Equal(new[] { "list", "--all", "--format", "json" }, runner.Calls[0]);
		Assert.Equal(new[] { "image", "list", "--format", "json" }, runner.Calls[1]);
	}

	[Fact]
	public async Task FailureCarriesStderr()
	{
		var (rt, runner) = Create();
		runner.Respond = _ => new CommandResult(1, "", "no such container");
		var ex = await Assert.ThrowsAsync<ContainerOperationException>(() => rt.DeleteAsync("x"));
		Assert.Contains("no such container", ex.Message);
	}

	[Fact]
	public async Task OperandStartingWithDashIsRejectedBeforeRunning()
	{
		var (rt, runner) = Create();
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.StopAsync("--all"));
		Assert.Empty(runner.Calls);
	}

	[Fact]
	public async Task MissingToolReportsUnavailable()
	{
		var (rt, runner) = Create(null);
		var status = await rt.GetStatusAsync();
		Assert.False(status.Available);
		Assert.Empty(runner.Calls);
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.StopAsync("web"));
	}

	[Fact]
	public async Task StatusDetectsRunningService()
	{
		var (rt, runner) = Create();
		runner.Respond = a => a[0] == "--version" ? new CommandResult(0, "container 0.5.0\n", "")
			: new CommandResult(0, "apiserver is running", "");
		var status = await rt.GetStatusAsync();
		Assert.True(status.Available);
		Assert.True(status.ServiceRunning);
		Assert.Equal("container 0.5.0", status.Version);
	}

	[Fact]
	public async Task StatusDetectsStoppedService()
	{
		var (rt, runner) = Create();
		runner.Respond = a => a[0] == "--version" ? new CommandResult(0, "container 0.5.0", "")
			: new CommandResult(1, "", "apiserver is not running");
		Assert.False((await rt.GetStatusAsync()).ServiceRunning);
	}

	[Fact]
	public void ShellAndLogsCommandsForTerminal()
	{
		var (rt, _) = Create();
		Assert.Equal(new[] { "exec", "-it", "web", "sh" }, rt.ShellCommand("web").Arguments);
		Assert.Equal(new[] { "logs", "-f", "web" }, rt.LogsCommand("web").Arguments);
	}
}

public class LocatorTests
{
	[Fact]
	public void NotMacOSIsNull() =>
		Assert.Null(ContainerCliLocator.Locate(false, _ => null, _ => true));

	[Fact]
	public void OverrideWinsOverPath() =>
		Assert.Equal("/x/container", ContainerCliLocator.Locate(true,
			n => n == ContainerCliLocator.OverrideVariable ? "/x/container" : "/usr/bin", _ => true));

	[Fact]
	public void MissingOverrideDoesNotFallBack() =>
		Assert.Null(ContainerCliLocator.Locate(true,
			n => n == ContainerCliLocator.OverrideVariable ? "/gone" : "/usr/bin", p => p != "/gone"));

	[Fact]
	public void FallsBackToInstallerLocation() =>
		Assert.Equal("/usr/local/bin/container", ContainerCliLocator.Locate(true, _ => null, p => p == "/usr/local/bin/container"));
}

public class ServiceTests
{
	[Fact]
	public async Task FailedOperationIsRecordedAndSnapshotRefreshed()
	{
		var runner = new FakeRunner();
		runner.Respond = a => a[0] switch {
			"--version" => new CommandResult(0, "container 1", ""),
			"system" => new CommandResult(0, "running", ""),
			"stop" => new CommandResult(1, "", "boom"),
			_ => new CommandResult(0, "[]", ""),
		};
		var service = new ContainerService(new AppleContainerRuntime(() => "/c", runner));
		var changes = 0;
		service.Changed += (_, _) => changes++;
		Assert.False(await service.ExecuteAsync(r => r.StopAsync("web")));
		Assert.Contains("boom", service.LastError);
		Assert.True(service.Status.ServiceRunning);
		Assert.Equal(1, changes);
	}
}

public class WslcTests
{
	// Shaped from wslc's ToContainerOutput / ToImageOutput in microsoft/WSL (not captured from a live Windows machine).
	const string ContainerLines =
		"{\"ID\":\"3f2a1b9c8d7e\",\"Image\":\"alpine:latest\",\"Names\":\"web\",\"State\":\"running\",\"Status\":\"Up 3 seconds\",\"Ports\":\"0.0.0.0:8080->80/tcp, 443->443/tcp\"}\n" +
		"{\"ID\":\"aaaa\",\"Image\":\"redis\",\"Names\":\"\",\"State\":\"exited\",\"Ports\":\"\"}\n";
	const string ImageLines =
		"{\"ID\":\"sha256:abc\",\"Repository\":\"docker.io/library/alpine\",\"Tag\":\"latest\",\"Digest\":\"sha256:ddd\",\"Size\":\"4.2MB\"}\n" +
		"{\"ID\":\"sha256:def\",\"Repository\":\"<none>\",\"Tag\":\"<none>\",\"Digest\":\"<none>\",\"Size\":\"1.5 GB\"}\n";

	static (WslcRuntime Runtime, FakeRunner Runner) Create(string? exe = @"C:\Windows\System32\wslc.exe")
	{
		var runner = new FakeRunner();
		return (new WslcRuntime(() => exe, runner), runner);
	}

	[Fact]
	public void ParsesJsonLineContainers()
	{
		var list = WslcJson.ParseContainers(ContainerLines);
		Assert.Equal(2, list.Count);
		Assert.Equal("web", list[0].Id);
		Assert.Equal(ContainerState.Running, list[0].State);
		Assert.Equal(new[] { "0.0.0.0:8080->80/tcp", "0.0.0.0:443->443/tcp" }, list[0].Ports.Select(p => p.ToString()));
		Assert.Equal("aaaa", list[1].Id);
		Assert.Equal(ContainerState.Stopped, list[1].State);
	}

	[Fact]
	public void ParsesImagesIncludingUntagged()
	{
		var list = WslcJson.ParseImages(ImageLines);
		Assert.Equal("docker.io/library/alpine:latest", list[0].Reference);
		Assert.Equal((long)(4.2 * 1024 * 1024), list[0].SizeBytes);
		Assert.Equal("sha256:def", list[1].Reference);
		Assert.Equal((long)(1.5 * 1024 * 1024 * 1024), list[1].SizeBytes);
	}

	[Fact]
	public async Task CommandsAreNestedUnderContainerAndImage()
	{
		var (rt, runner) = Create();
		runner.Respond = _ => new CommandResult(0, "", "");
		await rt.StopAsync("web");
		await rt.DeleteAsync("web");
		await rt.DeleteImageAsync("alpine");
		await rt.ListContainersAsync();
		Assert.Equal(new[] { "container", "stop", "web" }, runner.Calls[0]);
		Assert.Equal(new[] { "container", "remove", "web" }, runner.Calls[1]);
		Assert.Equal(new[] { "image", "remove", "alpine" }, runner.Calls[2]);
		Assert.Equal(new[] { "container", "list", "--all", "--format", "json" }, runner.Calls[3]);
	}

	[Fact]
	public void RunUsesCpusFlag() =>
		Assert.Equal(new[] { "container", "run", "-d", "--cpus", "2", "-m", "1G", "alpine" },
			Create().Runtime.RunArguments(new RunOptions { Image = "alpine", Cpus = 2, Memory = "1G" }));

	[Fact]
	public void BuildAndTerminalCommands()
	{
		var (rt, _) = Create();
		Assert.Equal(new[] { "container", "exec", "-it", "web", "sh" }, rt.ShellCommand("web").Arguments);
		Assert.Equal(new[] { "container", "logs", "--follow", "web" }, rt.LogsCommand("web").Arguments);
	}

	[Fact]
	public async Task StatusRunningWhenListSucceedsAndNotWhenItFails()
	{
		var (rt, runner) = Create();
		runner.Respond = a => a[0] == "version" ? new CommandResult(0, "wslc 3.0.5", "") : new CommandResult(0, "", "");
		var ok = await rt.GetStatusAsync();
		Assert.True(ok.Available && ok.ServiceRunning);
		runner.Respond = a => a[0] == "version" ? new CommandResult(0, "wslc 3.0.5", "") : new CommandResult(1, "", "components missing");
		var bad = await rt.GetStatusAsync();
		Assert.True(bad.Available);
		Assert.False(bad.ServiceRunning);
		Assert.Contains("components missing", bad.Detail);
	}

	[Fact]
	public async Task MissingToolIsUnavailable() =>
		Assert.False((await Create(null).Runtime.GetStatusAsync()).Available);

	[Fact]
	public void LocatorOnlyOnWindowsAndHonoursOverride()
	{
		Assert.Null(WslcCliLocator.Locate(false, _ => null, _ => true));
		Assert.Equal(@"D:\x\wslc.exe", WslcCliLocator.Locate(true, n => n == WslcCliLocator.OverrideVariable ? @"D:\x\wslc.exe" : null, _ => true));
		Assert.Equal(Path.Combine(@"C:\Windows", "System32", "wslc.exe"),
			WslcCliLocator.Locate(true, n => n == "SystemRoot" ? @"C:\Windows" : null, p => p.EndsWith("wslc.exe")));
	}
}

sealed class FakeSdk : IWslcSdk
{
	public List<string> Calls { get; } = new();
	public string SessionName => "opendevelop";
	public string? Version => "3.0.5";
	public IReadOnlyList<string> Missing { get; set; } = Array.Empty<string>();
	public IReadOnlyList<string> MissingComponents() => Missing;
	public Task StartAsync(string n, CancellationToken ct) { Calls.Add("start " + n); return Task.CompletedTask; }
	public Task StopAsync(string n, bool kill, CancellationToken ct) { Calls.Add((kill ? "kill " : "stop ") + n); return Task.CompletedTask; }
	public Task DeleteAsync(string n, CancellationToken ct) { Calls.Add("delete " + n); return Task.CompletedTask; }
	public Task<string> InspectAsync(string n, CancellationToken ct) => Task.FromResult("{}");
	public Task<string> RunAsync(RunOptions o, CancellationToken ct) { Calls.Add("run " + o.Image); return Task.FromResult("id1"); }
	public Task PullImageAsync(string r, CancellationToken ct) { Calls.Add("pull " + r); return Task.CompletedTask; }
	public Task DeleteImageAsync(string r, CancellationToken ct) { Calls.Add("rmi " + r); return Task.CompletedTask; }
	public Task<IReadOnlyList<ImageInfo>> ListImagesAsync(CancellationToken ct) =>
		Task.FromResult<IReadOnlyList<ImageInfo>>(new[] { new ImageInfo("alpine:latest", null, 1) });
	public Func<Exception?>? Fail { get; set; }
}

public class WslcSdkHybridTests
{
	static (WslcRuntime Runtime, FakeRunner Runner, FakeSdk Sdk) Create()
	{
		var runner = new FakeRunner();
		var sdk = new FakeSdk();
		return (new WslcRuntime(() => "wslc.exe", runner, sdk), runner, sdk);
	}

	[Fact]
	public async Task LifecycleGoesThroughSdkNotCli()
	{
		var (rt, runner, sdk) = Create();
		await rt.StartAsync("web"); await rt.StopAsync("web"); await rt.KillAsync("web"); await rt.DeleteAsync("web");
		await rt.PullImageAsync("alpine"); await rt.DeleteImageAsync("alpine");
		Assert.Equal(new[] { "start web", "stop web", "kill web", "delete web", "pull alpine", "rmi alpine" }, sdk.Calls);
		Assert.Empty(runner.Calls);
		Assert.Equal("id1", await rt.RunAsync(new RunOptions { Image = "alpine" }));
		Assert.Single((await rt.ListImagesAsync()));
	}

	[Fact]
	public async Task ListingShellLogsAndBuildUseCliInTheSdkSession()
	{
		var (rt, runner, _) = Create();
		runner.Respond = _ => new CommandResult(0, "", "");
		await rt.ListContainersAsync();
		await rt.BuildAsync(new BuildOptions("/src", "app:1"));
		Assert.Equal(new[] { "container", "list", "--session", "opendevelop", "--all", "--format", "json" }, runner.Calls[0]);
		Assert.Equal(new[] { "image", "build", "--session", "opendevelop", "-t", "app:1", "/src" }, runner.Calls[1]);
		Assert.Equal(new[] { "container", "exec", "--session", "opendevelop", "-it", "web", "sh" }, rt.ShellCommand("web").Arguments);
		Assert.Equal(new[] { "container", "logs", "--session", "opendevelop", "--follow", "web" }, rt.LogsCommand("web").Arguments);
		Assert.Equal(new[] { "container", "run", "--session", "opendevelop", "-d", "alpine" }, rt.RunArguments(new RunOptions { Image = "alpine" }));
	}

	[Fact]
	public async Task PerContainerLimitsAreRejectedNotIgnored()
	{
		var (rt, _, sdk) = Create();
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.RunAsync(new RunOptions { Image = "alpine", Memory = "1G" }));
		Assert.Empty(sdk.Calls);
	}

	[Fact]
	public async Task StatusReportsMissingComponents()
	{
		var (rt, _, sdk) = Create();
		Assert.True((await rt.GetStatusAsync()).ServiceRunning);
		sdk.Missing = new[] { "VirtualMachinePlatform" };
		var s = await rt.GetStatusAsync();
		Assert.False(s.ServiceRunning);
		Assert.Contains("VirtualMachinePlatform", s.Detail);
	}

	[Fact]
	public async Task SdkOperandCannotBeAFlag()
	{
		var (rt, _, sdk) = Create();
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.StopAsync("--all"));
		Assert.Empty(sdk.Calls);
	}
}

public class WslcSdkParsingTests
{
	[Fact]
	public void PortSpecs()
	{
		Assert.Equal((8080, 80, 0), WslcSdkBinding.ParsePortSpec("8080:80"));
		Assert.Equal(1, WslcSdkBinding.ParsePortSpec("53:53/udp").Protocol);
		Assert.Throws<ContainerOperationException>(() => WslcSdkBinding.ParsePortSpec("80"));
		Assert.Throws<ContainerOperationException>(() => WslcSdkBinding.ParsePortSpec("a:b"));
	}

	[Fact]
	public void VolumeSpecsKeepDriveColonAndReadOnly()
	{
		Assert.Equal((@"C:\data", "/data", 0), WslcSdkBinding.ParseVolumeSpec(@"C:\data:/data"));
		Assert.Equal((@"C:\data", "/data", 1), WslcSdkBinding.ParseVolumeSpec(@"C:\data:/data:ro"));
		Assert.Throws<ContainerOperationException>(() => WslcSdkBinding.ParseVolumeSpec(@"C:\data"));
	}
}
