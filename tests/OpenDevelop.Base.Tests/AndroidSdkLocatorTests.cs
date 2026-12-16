using System;
using System.IO;
using ICSharpCode.SharpDevelop.Project.Sdk;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class AndroidSdkLocatorTests
{
	[Fact]
	public void TheFirstFolderWithAdbAndPlatformsIsTheSdk()
	{
		string root = Directory.CreateTempSubdirectory("od-android-sdk-").FullName;
		try {
			string Sdk(string name, bool hasPlatforms)
			{
				string sdk = Path.Combine(root, name);
				string tools = Directory.CreateDirectory(Path.Combine(sdk, "platform-tools")).FullName;
				File.WriteAllText(Path.Combine(tools, OperatingSystem.IsWindows() ? "adb.exe" : "adb"), "");
				if (hasPlatforms)
					Directory.CreateDirectory(Path.Combine(sdk, "platforms"));
				return sdk;
			}
			string noPlatforms = Sdk("no-platforms", false), first = Sdk("first", true), second = Sdk("second", true);
			Assert.Equal(first, AndroidSdkLocator.Find(new[] { null, "", Path.Combine(root, "missing"), noPlatforms, first, second }));
			Assert.Null(AndroidSdkLocator.Find(new[] { noPlatforms }));
		} finally {
			Directory.Delete(root, recursive: true);
		}
	}
}
