using System;
using System.IO;
using System.Threading.Tasks;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class BrowserDebugRuntimeIntegrationTests
{
	[Fact]
	public async Task InstalledChromiumCanLaunchAndAcceptADevToolsConnection()
	{
		var executable = ChromiumExecutableLocator.FindInstalled();
		Assert.SkipUnless(Environment.GetEnvironmentVariable("OD_RUN_BROWSER_INTEGRATION") == "1" && executable is not null,
			"Set OD_RUN_BROWSER_INTEGRATION=1 and install a Chromium-family browser to run the real browser integration test.");
		var port = BrowserDebugPortAllocator.FindFreePort();
		var profile = Path.Combine(Path.GetTempPath(), "OpenDevelop-BrowserDebug-" + Guid.NewGuid().ToString("N"));
		try {
			Assert.True(BlazorBrowserDebugLauncher.TryCreate(executable, "about:blank", profile, port, out var startInfo));

			await using var runtime = await BlazorBrowserDebugRuntime.StartAsync(
				startInfo, new Uri($"http://127.0.0.1:{port}/json/version"), TimeSpan.FromSeconds(15));
			Assert.NotNull(runtime.Session);
			await using var pageSession = await BrowserDebugSession.CreatePageViaDevToolsAsync(
				new Uri($"http://127.0.0.1:{port}/json/version"));
			var runtimeResult = await pageSession.Domains.EnableRuntimeAsync();
			Assert.Equal(System.Text.Json.JsonValueKind.Object, runtimeResult.ValueKind);
		} finally {
			try { Directory.Delete(profile, recursive: true); } catch (IOException) { }
		}
	}
}
