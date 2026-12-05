using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>
	/// A setting of an extension, declared once (typically as a static property) with
	/// <see cref="Setting.Boolean"/>, <see cref="Setting.String"/> or <see cref="Setting.Integer"/> and read and written
	/// through <see cref="SettingsExtensibility"/>. The IDE persists it with its own settings.
	/// </summary>
	public abstract class Setting
	{
		static readonly Regex IdPattern = new(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+$", RegexOptions.CultureInvariant);

		private protected Setting(string id, string displayName)
		{
			if (id == null || !IdPattern.IsMatch(id))
				throw new ArgumentException("A setting id is dotted identifiers with at least one dot, such as \"myExtension.greeting\": " + id, nameof(id));
			Id = id;
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
		}

		/// <summary>The id the value is stored under; prefix it with the extension's own name to keep it unique.</summary>
		public string Id { get; }

		public string DisplayName { get; }

		public static Setting<bool> Boolean(string id, string displayName, bool defaultValue) =>
			new(id, displayName, defaultValue, v => v ? "True" : "False", s => bool.TryParse(s, out bool v) ? v : null);

		public static Setting<string> String(string id, string displayName, string defaultValue) =>
			new(id, displayName, defaultValue ?? throw new ArgumentNullException(nameof(defaultValue)), v => v ?? throw new ArgumentNullException("value"), s => s);

		public static Setting<int> Integer(string id, string displayName, int defaultValue) =>
			new(id, displayName, defaultValue, v => v.ToString(CultureInfo.InvariantCulture),
				s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null);
	}

	/// <summary>A setting whose value is a <typeparamref name="T"/>.</summary>
	public sealed class Setting<T> : Setting
	{
		readonly Func<T, string> format;
		readonly Func<string, object?> parse;

		internal Setting(string id, string displayName, T defaultValue, Func<T, string> format, Func<string, object?> parse)
			: base(id, displayName)
		{
			DefaultValue = defaultValue;
			this.format = format;
			this.parse = parse;
		}

		public T DefaultValue { get; }

		internal string Format(T value) => format(value);

		/// <summary>The stored text as a value; the default when nothing (or nothing readable) is stored.</summary>
		internal T Parse(string? stored) => stored != null && parse(stored) is T value ? value : DefaultValue;
	}

	/// <summary>The settings area: reads and writes <see cref="Setting{T}"/> values.</summary>
	public sealed class SettingsExtensibility
	{
		readonly OpenDevelopExtensibility extensibility;

		internal SettingsExtensibility(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
		}

		/// <summary>The setting's stored value, or its default when none is stored.</summary>
		public async Task<T> ReadEffectiveValueAsync<T>(Setting<T> setting, CancellationToken cancellationToken)
		{
			if (setting == null)
				throw new ArgumentNullException(nameof(setting));
			cancellationToken.ThrowIfCancellationRequested();
			string? stored = await extensibility.Host.ReadSettingAsync(setting.Id, cancellationToken).ConfigureAwait(false);
			return setting.Parse(stored);
		}

		/// <summary>Stores <paramref name="value"/> for the setting.</summary>
		public Task WriteValueAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken)
		{
			if (setting == null)
				throw new ArgumentNullException(nameof(setting));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.WriteSettingAsync(setting.Id, setting.Format(value), cancellationToken);
		}
	}
}

namespace OpenDevelop.Extensibility
{
	using OpenDevelop.Extensibility.Settings;

	public static class SettingsExtensibilityExtensions
	{
		/// <summary>The settings area of the IDE API.</summary>
		public static SettingsExtensibility Settings(this OpenDevelopExtensibility extensibility)
		{
			if (extensibility == null)
				throw new ArgumentNullException(nameof(extensibility));
			return new SettingsExtensibility(extensibility);
		}
	}
}
