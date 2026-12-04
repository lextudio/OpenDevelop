using System;
using System.IO;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class BlazorInspectUriResolverTests
{
	[Fact]
	public void RejectsNullProfile()
	{
		Assert.False(BlazorInspectUriResolver.TryResolve(null, new Uri("ws://127.0.0.1:9222/devtools/browser/test"), out _));
	}

	[Fact]
	public void ExpandsBrowserEndpointIntoProxyEndpoint()
	{
		var directory = Path.Combine(Path.GetTempPath(), "OpenDevelop-inspect-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(Path.Combine(directory, "Properties"));
		File.WriteAllText(Path.Combine(directory, "Properties", "launchSettings.json"), "{\"profiles\":{\"Client\":{\"commandName\":\"Project\",\"applicationUrl\":\"https://localhost:7150\",\"inspectUri\":\"{wsProtocol}://{url.hostname}:{url.port}/_framework/debug/ws-proxy?browser={browserInspectUri}\"}}}");
		try {
			var provider = new AspNetCoreLaunchProfileProvider(directory, "Client");
			provider.LoadLaunchSettings();
			var profile = provider.GetProfile("Client");
			Assert.True(BlazorInspectUriResolver.TryResolve(profile, new Uri("ws://127.0.0.1:9222/devtools/browser/test"), out var proxy));
			Assert.Equal("wss://localhost:7150/_framework/debug/ws-proxy?browser=ws://127.0.0.1:9222/devtools/browser/test", proxy.ToString());
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}
}
