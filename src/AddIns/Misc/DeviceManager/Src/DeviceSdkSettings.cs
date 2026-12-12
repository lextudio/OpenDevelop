// Copyright (c) LeXtudio. Licensed under the MIT license.

using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.AndroidDeviceManager
{
	/// <summary>
	/// The Android SDK location, shared with the Android SDK Manager: the same new-API setting (its old PropertyService value
	/// is moved over once by the IDE's <c>LegacySettingMigration</c>), kept current through a subscription so it reads at once.
	/// </summary>
	static class DeviceSdkSettings
	{
		// The Android SDK Manager's setting; not a contribution, the SDK Manager window is where it is chosen.
		internal static Setting<string> SdkPathSetting { get; } = Setting.String("ICSharpCode.AndroidSdkManager.SdkPath", "Android SDK location", "");

		static OpenDevelopExtensibility extensibility;
		static volatile string sdkPath = "";

		/// <summary>Reads the setting and follows it for the rest of the session; called once at startup.</summary>
		public static async Task InitializeAsync(OpenDevelopExtensibility value, CancellationToken cancellationToken)
		{
			extensibility = value;
			await value.Settings().SubscribeAsync(SdkPathSetting, cancellationToken, v => sdkPath = v ?? "");
		}

		public static string SdkPath {
			get => sdkPath;
			set {
				sdkPath = value ?? "";
				extensibility?.Settings().WriteValueAsync(SdkPathSetting, sdkPath, CancellationToken.None).ContinueWith(
					t => ExtensionLog.For(typeof(DeviceSdkSettings).Assembly).Warn("Could not store " + SdkPathSetting.Id, t.Exception),
					CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
			}
		}
	}
}
