using System.Net;
using System.Text;
using ICSharpCode.SharpDevelop.NuGet;
using NuGet.Configuration;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class NuGetPackageUpdateFrameworkTests : IDisposable
{
	readonly HttpListener listener = new();
	readonly CancellationTokenSource stop = new();
	readonly Task serving;
	readonly string baseUrl;
	// A fresh root per instance: NuGet caches a source's service index in-process by URL, and the probed port can be
	// handed out again to a later test, which then never requests /index.json from this server.
	readonly string root = "/" + Guid.NewGuid().ToString("N") + "/";
	readonly Dictionary<string, string> pages = new();
	// Runs on the server thread for each request, before the response is written.
	volatile Action<string>? onRequest;

	public NuGetPackageUpdateFrameworkTests()
	{
		var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
		probe.Start();
		baseUrl = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}{root}";
		probe.Stop();
		listener.Prefixes.Add(baseUrl);
		listener.Start();
		serving = Task.Run(Serve);
	}

	public void Dispose()
	{
		stop.Cancel();
		listener.Close();
		try { serving.Wait(2000); } catch (AggregateException) { }
	}

	PackageSource Feed(string name = "TestFeed") => new(baseUrl + "index.json", name);

	void Serves(string id, string version, string framework, bool listed = true)
	{
		pages[$"/reg/{id.ToLowerInvariant()}/index.json"] = $$"""
			{"@id":"{{baseUrl}}reg/{{id.ToLowerInvariant()}}/index.json","count":1,"items":[
			  {"@id":"{{baseUrl}}reg/{{id.ToLowerInvariant()}}/page/{{version}}/{{version}}.json","count":1,"lower":"{{version}}","upper":"{{version}}","items":[
			    {"catalogEntry":{"id":"{{id}}","version":"{{version}}","listed":{{listed.ToString().ToLowerInvariant()}},"dependencyGroups":[{"targetFramework":"{{framework}}","dependencies":[]}]}
			    }
			  ]}
			]}
			""";
	}

	void Serve()
	{
		while (!stop.IsCancellationRequested) {
			HttpListenerContext context;
			try { context = listener.GetContext(); } catch { return; }
			string path = context.Request.Url!.AbsolutePath;
			if (path.StartsWith(root, StringComparison.Ordinal))
				path = path.Substring(root.Length - 1);
			onRequest?.Invoke(path);
			string body = path == "/index.json"
				? $$"""{"version":"3.0.0","resources":[{"@id":"{{baseUrl}}reg/","@type":"RegistrationsBaseUrl/3.6.0"}]}"""
				: pages.GetValueOrDefault(path);
			byte[] bytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
			context.Response.StatusCode = body == null ? 404 : 200;
			context.Response.ContentType = "application/json";
			context.Response.OutputStream.Write(bytes, 0, bytes.Length);
			context.Response.Close();
		}
	}
	static NuGetFramework Net8 => NuGetFramework.Parse("net8.0");

	static NuGet.Protocol.Core.Types.IPackageSearchMetadata Metadata(params string[] dependencyFrameworks)
	{
		var groups = dependencyFrameworks.Select(f => new PackageDependencyGroup(NuGetFramework.Parse(f), Array.Empty<PackageDependency>()));
		return new PackageSearchMetadataBuilder.ClonedPackageSearchMetadata {
			Identity = new PackageIdentity("Pkg", NuGetVersion.Parse("2.0.0")),
			DependencySets = groups.ToList(),
		};
	}

	[Fact]
	public void SupportsFramework_ADependencyGroupFits_ReturnsTrue()
		=> Assert.True(NuGetPackageUpdateService.SupportsFramework(Metadata("netstandard2.0"), Net8));

	[Fact]
	public void SupportsFramework_NoDependencyGroupFits_ReturnsFalse()
		=> Assert.False(NuGetPackageUpdateService.SupportsFramework(Metadata("net48", "net462"), Net8));

	[Fact]
	public void SupportsFramework_NoGroupsDeclared_KeepsThePackage()
		=> Assert.True(NuGetPackageUpdateService.SupportsFramework(Metadata(), Net8));

	[Fact]
	public void SupportsFramework_UnknownProjectFramework_KeepsThePackage()
		=> Assert.True(NuGetPackageUpdateService.SupportsFramework(Metadata("net48"), null));

	[Fact]
	public void SupportsFrameworks_MultiTargeting_RequiresEveryFramework()
	{
		var frameworks = new[] { Net8, NuGetFramework.Parse("net48") };
		Assert.True(NuGetPackageUpdateService.SupportsFrameworks(Metadata("netstandard2.0"), frameworks));
		Assert.False(NuGetPackageUpdateService.SupportsFrameworks(Metadata("net8.0"), frameworks));
		Assert.True(NuGetPackageUpdateService.SupportsFrameworks(Metadata("net48"), null));
	}

	[Fact]
	public async Task ValidateVersionAcceptsAnExactUnlistedCompatibleVersion()
	{
		Serves("Exact.Pkg", "2.0.0", "netstandard2.0", listed: false);

		var result = await new NuGetPackageUpdateService().ValidateVersionAsync(new[] { Feed() }, "Exact.Pkg", NuGetVersion.Parse("2.0.0"), new[] { Net8 }, CancellationToken.None);

		Assert.True(result.Found);
		Assert.True(result.SupportsTargetFrameworks);
		Assert.Empty(result.FailureMessage);
	}

	[Fact]
	public async Task ValidateVersionReportsAnIncompatibleExactVersion()
	{
		Serves("Exact.Pkg", "2.0.0", "net48");

		var result = await new NuGetPackageUpdateService().ValidateVersionAsync(new[] { Feed() }, "Exact.Pkg", NuGetVersion.Parse("2.0.0"), new[] { Net8 }, CancellationToken.None);

		Assert.True(result.Found);
		Assert.False(result.SupportsTargetFrameworks);
	}

	[Fact]
	public async Task ValidateVersionUsesTheFirstCompatibleSource()
	{
		Serves("Exact.Pkg", "2.0.0", "netstandard2.0");

		var result = await new NuGetPackageUpdateService().ValidateVersionAsync(new[] { new PackageSource("http://localhost:1/index.json", "Unavailable"), Feed("Compatible") }, "Exact.Pkg", NuGetVersion.Parse("2.0.0"), new[] { Net8 }, CancellationToken.None);

		Assert.True(result.SupportsTargetFrameworks);
		Assert.Equal("Compatible", result.SourceName);
	}

	[Fact]
	public async Task ValidateVersionDistinguishesAnUnavailableSourceFromAnAbsentPackage()
	{
		var result = await new NuGetPackageUpdateService().ValidateVersionAsync(new[] { new PackageSource("http://localhost:1/index.json", "Unavailable") }, "Exact.Pkg", NuGetVersion.Parse("2.0.0"), new[] { Net8 }, CancellationToken.None);

		Assert.False(result.Found);
		Assert.Contains("Unavailable", result.FailureMessage);
	}

	[Fact]
	public async Task ValidateVersionHonorsCancellationWhileASourceRequestIsInFlight()
	{
		using var cancellation = new CancellationTokenSource();
		// Cancel once the service-index request has arrived, then hold the response so the client observes
		// the cancellation mid-request. Without the filtered rethrow the generic catch would swallow it.
		onRequest = path => {
			if (path != "/index.json")
				return;
			cancellation.Cancel();
			Thread.Sleep(1000);
		};

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new NuGetPackageUpdateService().ValidateVersionAsync(new[] { Feed() }, "Exact.Pkg", NuGetVersion.Parse("2.0.0"), new[] { Net8 }, cancellation.Token));
	}

	[Fact]
	public async Task ValidateVersionHonorsACancellationRequestedBeforeAnySourceIsTouched()
	{
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new NuGetPackageUpdateService().ValidateVersionAsync(new[] { Feed() }, "Exact.Pkg", NuGetVersion.Parse("2.0.0"), new[] { Net8 }, cancellation.Token));
	}
}
