using System;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>A well-known tag of a setting or options page (VS's SettingTag); it converts to its text.</summary>
	public readonly struct SettingTag : IEquatable<SettingTag>
	{
		readonly string value;

		SettingTag(string value) => this.value = value;

		/// <summary>The setting affects accessibility.</summary>
		public static SettingTag Accessibility { get; } = new SettingTag("accessibility");

		/// <summary>The setting affects performance.</summary>
		public static SettingTag Performance { get; } = new SettingTag("performance");

		public static implicit operator string(SettingTag tag) => tag.value ?? string.Empty;

		public static bool operator ==(SettingTag left, SettingTag right) => left.Equals(right);

		public static bool operator !=(SettingTag left, SettingTag right) => !left.Equals(right);

		public bool Equals(SettingTag other) => string.Equals(value, other.value, StringComparison.Ordinal);

		public override bool Equals(object? obj) => obj is SettingTag other && Equals(other);

		public override int GetHashCode() => value == null ? 0 : StringComparer.Ordinal.GetHashCode(value);

		public override string ToString() => value ?? string.Empty;
	}
}
