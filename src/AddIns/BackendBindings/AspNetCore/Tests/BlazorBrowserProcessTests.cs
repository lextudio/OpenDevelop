using System;
using System.Diagnostics;
using System.Threading.Tasks;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class BlazorBrowserProcessTests
{
	[Fact]
	public void RejectsMissingStartInfo()
	{
		Assert.Throws<ArgumentNullException>(() => BlazorBrowserProcess.Start(null));
	}

	[Fact]
	public async Task DisposeKillsTheProcessAndWaitsForItToExit()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses /bin/sleep as the stand-in browser.");
		var startInfo = new ProcessStartInfo("/bin/sleep") { UseShellExecute = false };
		startInfo.ArgumentList.Add("60");
		var browser = BlazorBrowserProcess.Start(startInfo);
		var id = browser.Id;
		await browser.DisposeAsync();
		Assert.Throws<ArgumentException>(() => Process.GetProcessById(id));
	}
}
