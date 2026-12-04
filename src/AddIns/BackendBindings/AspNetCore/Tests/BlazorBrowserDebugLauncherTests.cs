using System;
using System.IO;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class BlazorBrowserDebugLauncherTests
{
	[Fact]
	public void CreatesIsolatedRemoteDebugLaunch()
	{
		var root = Path.Combine(Path.GetTempPath(), "OpenDevelop-browser-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		var browser = Path.Combine(root, "browser");
		File.WriteAllText(browser, string.Empty);
		var profile = Path.Combine(root, "profile");
		try {
			Assert.True(BlazorBrowserDebugLauncher.TryCreate(browser, "https://localhost:5001", profile, 9222, out var start));
			Assert.Equal(Path.GetFullPath(browser), start.FileName);
			Assert.Contains("--remote-debugging-port=9222", start.ArgumentList);
			Assert.Contains("--user-data-dir=" + Path.GetFullPath(profile), start.ArgumentList);
			Assert.Contains("https://localhost:5001", start.ArgumentList);
			Assert.True(Directory.Exists(profile));
		} finally {
			Directory.Delete(root, recursive: true);
		}
	}

	[Fact]
	public void RejectsInvalidPort()
	{
		Assert.False(BlazorBrowserDebugLauncher.TryCreate("missing", "https://localhost", Path.GetTempPath(), 0, out _));
	}

	[Fact]
	public void RejectsMissingBrowserOrBlankUrlOrProfile()
	{
		var root = Path.Combine(Path.GetTempPath(), "OpenDevelop-browser-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		var browser = Path.Combine(root, "browser");
		File.WriteAllText(browser, string.Empty);
		try {
			Assert.False(BlazorBrowserDebugLauncher.TryCreate(Path.Combine(root, "missing"), "https://localhost", Path.Combine(root, "p"), 9222, out _));
			Assert.False(BlazorBrowserDebugLauncher.TryCreate(browser, " ", Path.Combine(root, "p"), 9222, out _));
			Assert.False(BlazorBrowserDebugLauncher.TryCreate(browser, "https://localhost", " ", 9222, out _));
			Assert.False(BlazorBrowserDebugLauncher.TryCreate(browser, "https://localhost", Path.Combine(root, "p"), 65536, out _));
			Assert.False(Directory.Exists(Path.Combine(root, "p")));
		} finally {
			Directory.Delete(root, recursive: true);
		}
	}
}
