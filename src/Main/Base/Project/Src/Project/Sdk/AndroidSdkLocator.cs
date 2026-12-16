using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Project.Sdk
{
	/// <summary>
	/// The Android SDK that builds and debugging use: the one chosen in Tools > Android SDK Manager, else ANDROID_HOME,
	/// ANDROID_SDK_ROOT and the platform's usual folder.
	/// </summary>
	public static class AndroidSdkLocator
	{
		/// <summary>The MSBuild property of the Android workload.</summary>
		public const string PropertyName = "AndroidSdkDirectory";

		/// <summary>The Android SDK Manager's setting (its AndroidSdkSettings), which the Device Manager shares.</summary>
		const string ChosenSdkSetting = "ICSharpCode.AndroidSdkManager.SdkPath";

		/// <summary>
		/// Names the SDK to a dotnet process that is about to start. MSBuild reads the variable as a property that a project can
		/// still set itself. A value the IDE was started with stays.
		/// </summary>
		public static void AddTo(IDictionary<string, string> environment)
		{
			if (!environment.ContainsKey(PropertyName) && Find() is { } sdk)
				environment[PropertyName] = sdk;
		}

		/// <summary>The adb of that SDK, or null.</summary>
		public static string FindAdb() => Find() is { } sdk ? AdbOf(sdk) : null;

		/// <summary>The first SDK that has adb and a platform to build against, or null.</summary>
		public static string Find() => Find(Candidates());

		public static string Find(IEnumerable<string> candidates)
		{
			return candidates.FirstOrDefault(root => !string.IsNullOrWhiteSpace(root)
				&& File.Exists(AdbOf(root))
				&& Directory.Exists(Path.Combine(root, "platforms")));
		}

		static string AdbOf(string sdk) => Path.Combine(sdk, "platform-tools", OperatingSystem.IsWindows() ? "adb.exe" : "adb");

		static IEnumerable<string> Candidates()
		{
			yield return SD.PropertyService.Get<string>(SDExtensibilityHost.SettingKey(ChosenSdkSetting), null);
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
