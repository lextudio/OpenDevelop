using System;
using System.Diagnostics.CodeAnalysis;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>
	/// A preview feature the user can switch on ([Contribution] static property). Tools &gt; Options &gt; Preview Features lists
	/// the flags of every installed extension; each is off until the user switches it on. VisualStudio.Extensibility only
	/// names Visual Studio's own flags; here an extension declares its flags itself, and the rest takes them by name as VS
	/// does: <see cref="ActivationConstraint.FeatureFlag"/>, <see cref="SettingRule.FeatureFlag"/>,
	/// <see cref="SettingAlternateDefault{T}"/> and <see cref="SettingsExtensibility.IsFeatureFlagEnabledAsync"/>.
	/// </summary>
	[Experimental(ExtensibilityContract.OpenDevelopOnlyDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
	public sealed class FeatureFlag
	{
		/// <param name="name">A dotted name that is unique among settings and flags, such as <c>myExtension.newParser</c>.</param>
		/// <param name="displayName">The text beside the check box; "%Key%" is localized as a setting's display name is.</param>
		public FeatureFlag(string name, string displayName)
		{
			Setting = Settings.Setting.Boolean(name, displayName, defaultValue: false);
		}

		/// <summary>The flag's name.</summary>
		public string Name => Setting.Id;

		public string DisplayName => Setting.DisplayName;

		/// <summary>What the feature does, shown under the check box.</summary>
		public string? Description { get; init; }

		/// <summary>True when a change takes effect only after a restart; the options page says so.</summary>
		public bool RequiresRestart { get; init; }

		/// <summary>The flag's state as a setting, for example to subscribe to its changes.</summary>
		public Setting<bool> Setting { get; }

		/// <summary>Whether the stored text of a flag means it is on.</summary>
		internal static bool IsOn(string? stored) => bool.TryParse(stored, out bool on) && on;

		public override string ToString() => Name;
	}

	/// <summary>
	/// Another default for a setting while the feature flag <see cref="FlagName"/> is on, as VS's
	/// <c>SettingAlternateDefault&lt;T&gt;</c>; see <see cref="Setting{T}.AlternateDefault"/>.
	/// </summary>
	public sealed class SettingAlternateDefault<T>
	{
		public SettingAlternateDefault(string flagName, T @default)
		{
			FlagName = string.IsNullOrEmpty(flagName) ? throw new ArgumentException("A feature flag name is required.", nameof(flagName)) : flagName;
			Default = @default;
		}

		/// <summary>The name of the <see cref="FeatureFlag"/>.</summary>
		public string FlagName { get; }

		public T Default { get; }
	}
}
