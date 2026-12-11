// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.AndroidSdkManager
{
	/// <summary>
	/// The SDK location and the recently used ones, stored through the new API's settings (their old PropertyService values
	/// are moved over once by the IDE's <c>LegacySettingMigration</c>). Kept here, current through setting subscriptions,
	/// so the window reads them at once; a change applies at once and is stored in the background.
	/// </summary>
	static class AndroidSdkSettings
	{
		// Not contributions: the SDK Manager window is where the user picks them.
		internal static Setting<string> SdkPathSetting { get; } = Setting.String("ICSharpCode.AndroidSdkManager.SdkPath", "Android SDK location", "");
		internal static Setting<string[]> RecentPathsSetting { get; } = Setting.StringArray("ICSharpCode.AndroidSdkManager.RecentPaths", "Recent Android SDK locations", Array.Empty<string>());

		static OpenDevelopExtensibility extensibility;
		static volatile string sdkPath = "";
		static volatile string[] recentPaths = Array.Empty<string>();

		/// <summary>Reads the settings and follows them for the rest of the session; called once at startup.</summary>
		public static async Task InitializeAsync(OpenDevelopExtensibility value, CancellationToken cancellationToken)
		{
			extensibility = value;
			var settings = value.Settings();
			await settings.SubscribeAsync(SdkPathSetting, cancellationToken, v => sdkPath = v ?? "");
			await settings.SubscribeAsync(RecentPathsSetting, cancellationToken, v => recentPaths = v ?? Array.Empty<string>());
		}

		static void Store<T>(Setting<T> setting, T value)
		{
			if (extensibility != null)
				extensibility.Settings().WriteValueAsync(setting, value, CancellationToken.None).ContinueWith(
					t => ExtensionLog.For(typeof(AndroidSdkSettings).Assembly).Warn("Could not store " + setting.Id, t.Exception),
					CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
		}

		public static string SdkPath {
			get => sdkPath;
			set {
				sdkPath = value ?? "";
				Store(SdkPathSetting, sdkPath);
			}
		}

		public static IReadOnlyList<string> RecentPaths {
			get => recentPaths;
			set {
				recentPaths = value == null ? Array.Empty<string>() : new List<string>(value).ToArray();
				Store(RecentPathsSetting, recentPaths);
			}
		}
	}
}
