using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ICSharpCode.SharpDevelop.Project.Sdk
{
	/// <summary>The Android SDK that builds use: the folders where Android debugging looks for adb, in the same order.</summary>
	public static class AndroidSdkLocator
	{
		/// <summary>The MSBuild property of the Android workload.</summary>
		public const string PropertyName = "AndroidSdkDirectory";

		/// <summary>The first SDK that has adb and a platform to build against, or null.</summary>
		public static string Find() => Find(Candidates());

		public static string Find(IEnumerable<string> candidates)
		{
			string adb = OperatingSystem.IsWindows() ? "adb.exe" : "adb";
			return candidates.FirstOrDefault(root => !string.IsNullOrWhiteSpace(root)
				&& File.Exists(Path.Combine(root, "platform-tools", adb))
				&& Directory.Exists(Path.Combine(root, "platforms")));
		}

		static IEnumerable<string> Candidates()
		{
			yield return Environment.GetEnvironmentVariable("ANDROID_HOME");
			yield return Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");
			string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			if (OperatingSystem.IsMacOS())
				yield return Path.Combine(home, "Library", "Android", "sdk");
			else if (OperatingSystem.IsWindows())
				yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk");
			else
				yield return Path.Combine(home, "Android", "Sdk");
		}
	}
}
