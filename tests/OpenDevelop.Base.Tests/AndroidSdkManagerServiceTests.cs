using System;
using System.IO;
using System.Threading.Tasks;
using ICSharpCode.AndroidSdkManager;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// InstallAsync answers sdkmanager's license prompts on standard input. An sdkmanager that ends without reading them
/// (it failed, or there was nothing to accept) must not turn the install into a broken-pipe error.
/// </summary>
public sealed class AndroidSdkManagerServiceTests
{
	[Theory]
	[InlineData(0, true)]
	[InlineData(1, false)]
	public async Task Install_WhenSdkManagerEndsWithoutReadingTheAnswers_ReportsItsExitCode(int exitCode, bool expected)
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The fake sdkmanager is a shell script.");
		string root = Path.Combine(Path.GetTempPath(), "od-sdkmanager-" + Guid.NewGuid().ToString("N"));
		try {
			string bin = Directory.CreateDirectory(Path.Combine(root, "cmdline-tools", "latest", "bin")).FullName;
			string script = Path.Combine(bin, "sdkmanager");
			File.WriteAllText(script, "#!/bin/sh\nexit " + exitCode + "\n");
			File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

			var service = new AndroidSdkManagerService();
			// The script often ends before the answers are written: repeat to hit that order.
			for (int i = 0; i < 10; i++)
				Assert.Equal(expected, await service.InstallAsync(root, new[] { "platforms;android-10" }));
		} finally {
			try { Directory.Delete(root, true); } catch (IOException) { }
		}
	}
}
