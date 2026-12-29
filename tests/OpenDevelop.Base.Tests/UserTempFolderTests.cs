using System;
using System.IO;
using ICSharpCode.SharpDevelop.Util;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class UserTempFolderTests
{
	[Fact]
	public void LinuxUsesTheCacheFolderOfTheUser()
	{
		Assert.Equal(Path.Combine("/home/a", ".cache", "OpenDevelop"), UserTempFolder.ForLinux(null, "/home/a"));
		Assert.Equal(Path.Combine("/c", "OpenDevelop"), UserTempFolder.ForLinux("/c", "/home/a"));
		Assert.Equal(Path.Combine("/home/a", ".cache", "OpenDevelop"), UserTempFolder.ForLinux("relative", "/home/a"));
		Assert.Equal(Path.GetTempPath(), UserTempFolder.ForLinux("", ""));
	}

	[Fact]
	public void OnlyLinuxLeavesTheTempFolder()
	{
		Assert.Equal(!OperatingSystem.IsLinux(), UserTempFolder.Location == Path.GetTempPath());
	}
}
