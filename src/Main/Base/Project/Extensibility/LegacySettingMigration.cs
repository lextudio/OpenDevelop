// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Globalization;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Moves settings an add-in stored under its own PropertyService keys before it was ported to OpenDevelop.Extensibility
	/// to the keys its <c>Setting</c>s are stored under, once, so that users keep their choices. Runs at startup, before
	/// extensions read their settings.
	/// </summary>
	public static class LegacySettingMigration
	{
		enum Kind { Boolean, Integer, Decimal, String, StringList }

		static readonly (string LegacyKey, string SettingId, Kind Kind)[] moves = {
			("Terminal.DefaultShell", "OpenDevelop.Terminal.DefaultShell", Kind.String),
			("Terminal.FontFamily", "OpenDevelop.Terminal.FontFamily", Kind.String),
			("Terminal.FontSize", "OpenDevelop.Terminal.FontSize", Kind.Decimal),
			("Terminal.ScrollbackLines", "OpenDevelop.Terminal.ScrollbackLines", Kind.Integer),
			("Terminal.VisualBell", "OpenDevelop.Terminal.VisualBell", Kind.Boolean),
			("AndroidSdkManager.SdkPath", "ICSharpCode.AndroidSdkManager.SdkPath", Kind.String),
			("AndroidSdkManager.RecentPaths", "ICSharpCode.AndroidSdkManager.RecentPaths", Kind.StringList),
		};

		public static void Run(Properties properties)
		{
			if (properties == null)
				throw new ArgumentNullException(nameof(properties));
			foreach (var (legacyKey, settingId, kind) in moves) {
				if (!properties.Contains(legacyKey))
					continue;
				string key = SDExtensibilityHost.SettingKey(settingId);
				// A value stored under the new key is newer than the legacy one.
				if (!properties.Contains(key) && Format(properties, legacyKey, kind) is { } value)
					properties.Set(key, value);
				properties.Remove(legacyKey);
			}
		}

		// The text the Setting of that kind parses (see Setting.Boolean, Integer, Decimal, String and StringArray); null when unreadable.
		static string Format(Properties properties, string key, Kind kind)
		{
			switch (kind) {
				case Kind.Boolean:
					return properties.Get(key, (bool?)null) is bool b ? (b ? "True" : "False") : null;
				case Kind.Integer:
					return properties.Get(key, (int?)null)?.ToString(CultureInfo.InvariantCulture);
				case Kind.Decimal:
					return properties.Get(key, (double?)null) is double d && !double.IsNaN(d) && !double.IsInfinity(d)
						? ((decimal)d).ToString(CultureInfo.InvariantCulture) : null;
				case Kind.StringList:
					return System.Text.Json.JsonSerializer.Serialize(System.Linq.Enumerable.ToArray(properties.GetList<string>(key)));
				default:
					return properties.Get(key, (string)null);
			}
		}
	}
}
