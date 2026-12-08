using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>
	/// An extension's own object that converts to and from an object array item (VS's IArraySettingItemConvertible), for
	/// <see cref="SettingsWriteBatch.WriteSetting(Setting{ArraySettingItem[]}, IEnumerable{IArraySettingItemConvertible})"/>.
	/// </summary>
	public interface IArraySettingItemConvertible
	{
		/// <summary>Takes this object's values from <paramref name="item"/>.</summary>
		void ReadArraySettingItem(ArraySettingItem item);

		/// <summary>This object's values as an item.</summary>
		ArraySettingItem WriteArraySettingItem();
	}

	/// <summary>
	/// One item of a <see cref="Setting.ObjectArray"/> setting (VS's ArraySettingItem): its property values by property
	/// id. Values are bool, int, decimal or string, as the item's <see cref="ArraySettingItemProperty"/> declares.
	/// </summary>
	public sealed class ArraySettingItem
	{
		readonly Dictionary<string, object> values;

		public ArraySettingItem()
		{
			values = new Dictionary<string, object>(StringComparer.Ordinal);
		}

		public ArraySettingItem(IDictionary<string, object> values)
		{
			this.values = new Dictionary<string, object>(values ?? throw new ArgumentNullException(nameof(values)), StringComparer.Ordinal);
		}

		public int Count => values.Count;

		public IReadOnlyCollection<string> PropertyIdentifiers => values.Keys;

		public object this[string propertyId] {
			get => values[propertyId];
			set => values[propertyId] = value ?? throw new ArgumentNullException(nameof(value));
		}

		public void Add(string propertyId, object value) => values.Add(propertyId, value ?? throw new ArgumentNullException(nameof(value)));

		public bool Remove(string propertyId) => values.Remove(propertyId);

		public void Clear() => values.Clear();

		public bool ContainsProperty(string propertyId) => values.ContainsKey(propertyId);

		public T GetValue<T>(string propertyId) => (T)values[propertyId];

		public bool TryGetValue<T>(string propertyId, out T value)
		{
			if (values.TryGetValue(propertyId, out object? v) && v is T typed) {
				value = typed;
				return true;
			}
			value = default!;
			return false;
		}

		internal ArraySettingItem Clone() => new(values);
	}

	/// <summary>
	/// A property of the items of a <see cref="Setting.ObjectArray"/> setting (VS's ArraySettingItemProperty): one
	/// column of its table on the options page.
	/// </summary>
	public abstract class ArraySettingItemProperty
	{
		private protected ArraySettingItemProperty(string id, string displayName)
		{
			if (string.IsNullOrEmpty(id))
				throw new ArgumentException("An item property needs an id.", nameof(id));
			Id = id;
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
		}

		public string Id { get; }

		public string DisplayName { get; }

		/// <summary>The property's kind, as VS names it: boolean, string, integer, number or enum.</summary>
		public abstract string Type { get; }

		public string? Description { get; set; }

		public int? Order { get; set; }

		/// <summary>False to show the value without letting the user change it.</summary>
		public bool IsEditable { get; set; } = true;

		/// <summary>When set, no two items of the list may have the same value for this property; null for no constraint.</summary>
		public SettingUniquenessConstraint? Uniqueness { get; set; }

		/// <summary>When the options page lets the user edit this property of an item (VS's EnabledWhen); null for always.</summary>
		public ArraySettingItemPropertyRule? EnabledWhen { get; set; }

		/// <summary>Notes the options page shows for this property of an item, each while its rule holds for that item (VS's Messages).</summary>
		public ArraySettingItemPropertyMessage[] Messages { get; set; } = Array.Empty<ArraySettingItemPropertyMessage>();

		public Uri? HelpUri { get; set; }

		public string[] SearchKeywords { get; set; } = Array.Empty<string>();

		/// <summary>Tags such as <see cref="SettingTag.Performance"/> (VS's Tags); the options page's filter finds the setting by its item properties' tags.</summary>
		public SettingTag[] Tags { get; set; } = Array.Empty<SettingTag>();

		/// <summary>
		/// An environment variable whose value, when set and valid for this property, is the default of an item that leaves
		/// the property out (VS's EnvironmentVariableDefault); otherwise the declared default applies.
		/// </summary>
		public string? EnvironmentVariableDefault { get; set; }

		/// <summary>The default as a boxed bool, int, decimal or string.</summary>
		internal abstract object DefaultObject { get; }

		/// <summary>The default an item that leaves this property out takes: the environment variable's valid value, else <see cref="DefaultObject"/>.</summary>
		internal object EffectiveDefault
			=> string.IsNullOrEmpty(EnvironmentVariableDefault) || Environment.GetEnvironmentVariable(EnvironmentVariableDefault) is not { Length: > 0 } text
				? DefaultObject : Normalize(text) ?? Normalize(Parse(text)) ?? DefaultObject;

		// The variable's text as a bool, int or decimal when it reads as one, for those property types.
		static object? Parse(string text)
		{
			if (bool.TryParse(text, out bool flag))
				return flag;
			if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
				return number;
			if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value))
				return value;
			return null;
		}

		/// <summary>The value (a CLR value or a JSON element) as this property's type, or null when it is not one.</summary>
		internal abstract object? Normalize(object? value);

		internal static string InvariantText(object value) => value switch {
			bool b => b ? "True" : "False",
			int i => i.ToString(CultureInfo.InvariantCulture),
			decimal d => d.ToString(CultureInfo.InvariantCulture),
			_ => (string)value,
		};

		static string? Text(object? value) => value switch {
			string s => s,
			JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(),
			_ => null,
		};

		public sealed class Boolean : ArraySettingItemProperty<bool>
		{
			public Boolean(string id, string displayName, bool defaultValue) : base(id, displayName, defaultValue) { }

			public override string Type => "boolean";

			internal override object? Normalize(object? value) => value switch {
				bool b => b,
				JsonElement { ValueKind: JsonValueKind.True } => true,
				JsonElement { ValueKind: JsonValueKind.False } => false,
				_ => null,
			};
		}

		public sealed class String : ArraySettingItemProperty<string>
		{
			public String(string id, string displayName, string defaultValue) : base(id, displayName, defaultValue ?? throw new ArgumentNullException(nameof(defaultValue))) { }

			public override string Type => "string";

			public int MinStringLength { get; set; }

			public int? MaxStringLength { get; set; }

			/// <summary>A sample value the options page shows as a hint; null for none.</summary>
			public string? Example { get; set; }

			internal override object? Normalize(object? value)
				=> Text(value) is { } s && s.Length >= MinStringLength && !(s.Length > MaxStringLength) ? s : null;
		}

		public sealed class FormattedString : ArraySettingItemProperty<string>
		{
			public FormattedString(string id, string displayName, SettingStringFormat format, string defaultValue)
				: base(id, displayName, defaultValue ?? throw new ArgumentNullException(nameof(defaultValue)))
			{
				Format = format.Name.Length > 0 ? format : throw new ArgumentException("A format is required.", nameof(format));
				if (!format.Accepts(defaultValue))
					throw new ArgumentException($"The default is not in the {format.Name} format: {defaultValue}", nameof(defaultValue));
			}

			public override string Type => "string";

			public SettingStringFormat Format { get; }

			/// <summary>A sample value the options page shows as a hint; null for none.</summary>
			public string? Example { get; set; }

			internal override object? Normalize(object? value) => Text(value) is { } s && Format.Accepts(s) ? s : null;
		}

		public sealed class Integer : ArraySettingItemProperty<int>
		{
			public Integer(string id, string displayName, int defaultValue) : base(id, displayName, defaultValue) { }

			public override string Type => "integer";

			public int? Minimum { get; set; }

			public int? Maximum { get; set; }

			internal override object? Normalize(object? value)
			{
				int? number = value switch {
					int i => i,
					JsonElement { ValueKind: JsonValueKind.Number } e when e.TryGetInt32(out int i) => i,
					_ => null,
				};
				return number is int n && !(n < Minimum) && !(n > Maximum) ? n : null;
			}
		}

		public sealed class Decimal : ArraySettingItemProperty<decimal>
		{
			public Decimal(string id, string displayName, decimal defaultValue) : base(id, displayName, defaultValue) { }

			public override string Type => "number";

			public decimal? Minimum { get; set; }

			public decimal? Maximum { get; set; }

			internal override object? Normalize(object? value)
			{
				decimal? number = value switch {
					decimal d => d,
					int i => i,
					JsonElement { ValueKind: JsonValueKind.Number } e when e.TryGetDecimal(out decimal d) => d,
					_ => null,
				};
				return number is decimal n && !(n < Minimum) && !(n > Maximum) ? n : null;
			}
		}

		public sealed class Enum : ArraySettingItemProperty<string>
		{
			public Enum(string id, string displayName, EnumSettingEntry[] values, string defaultValue)
				: base(id, displayName, defaultValue ?? throw new ArgumentNullException(nameof(defaultValue)))
			{
				if (values == null || values.Length == 0 || values.Any(v => v == null || string.IsNullOrEmpty(v.Id)) || values.Select(v => v.Id).Distinct(StringComparer.Ordinal).Count() != values.Length)
					throw new ArgumentException("An enum property needs entries with distinct ids.", nameof(values));
				Values = values.ToArray();
				if (!Values.Any(v => v.Id == defaultValue))
					throw new ArgumentException("The default is not one of the entries: " + defaultValue, nameof(defaultValue));
			}

			public override string Type => "enum";

			/// <summary>When the user may type a value that is none of the entries (VS's AllowsFreeformInput); the entries are then suggestions.</summary>
			public bool AllowsFreeformInput { get; set; }

			public EnumSettingEntry[] Values { get; }

			public IEnumerable<string> EnumIds => Values.Select(v => v.Id);

			public IEnumerable<string> EnumDisplayNames => Values.Select(v => v.DisplayName);

			internal override object? Normalize(object? value)
				=> Text(value) is { } s && (Values.Any(v => v.Id == s) || (AllowsFreeformInput && s.Length > 0)) ? s : null;
		}
	}

	/// <summary>An item property whose values are <typeparamref name="T"/>s.</summary>
	public abstract class ArraySettingItemProperty<T> : ArraySettingItemProperty where T : notnull
	{
		private protected ArraySettingItemProperty(string id, string displayName, T defaultValue)
			: base(id, displayName)
		{
			DefaultValue = defaultValue;
		}

		public T DefaultValue { get; }

		internal override object DefaultObject => DefaultValue;
	}

	/// <summary>Reading and writing <see cref="Setting.ObjectArray"/> values: a JSON array of objects, one member per property.</summary>
	internal static class ObjectArrayStorage
	{
		/// <summary>The items with every property set (a missing one takes its default), or the reason they are invalid.</summary>
		internal static (ArraySettingItem[]? Items, string? Problem) Complete(IReadOnlyList<ArraySettingItemProperty> properties, IEnumerable<ArraySettingItem>? items, bool uniqueItems)
		{
			if (items == null)
				return (null, "the list is null");
			var result = new List<ArraySettingItem>();
			foreach (ArraySettingItem? item in items) {
				if (item == null)
					return (null, "an item is null");
				string? unknown = item.PropertyIdentifiers.FirstOrDefault(id => !properties.Any(p => p.Id == id));
				if (unknown != null)
					return (null, "no item property is called " + unknown);
				var complete = new ArraySettingItem();
				foreach (ArraySettingItemProperty property in properties) {
					object? value = item.ContainsProperty(property.Id) ? property.Normalize(item[property.Id]) : property.EffectiveDefault;
					if (value == null)
						return (null, $"{property.Id} = \"{item[property.Id]}\" is not a valid {property.Type}");
					complete.Add(property.Id, value);
				}
				result.Add(complete);
			}
			if (uniqueItems && result.Select(i => Key(properties, i)).Distinct(StringComparer.Ordinal).Count() != result.Count)
				return (null, "the items are not unique");
			foreach (ArraySettingItemProperty property in properties) {
				if (property.Uniqueness is { } uniqueness
					&& result.Select(i => ArraySettingItemProperty.InvariantText(i[property.Id])).Distinct(uniqueness.Comparer).Count() != result.Count)
					return (null, "two items have the same " + property.Id);
			}
			return (result.ToArray(), null);
		}

		static string Key(IReadOnlyList<ArraySettingItemProperty> properties, ArraySettingItem item)
			=> string.Join("\u0001", properties.Select(p => ArraySettingItemProperty.InvariantText(item[p.Id])));

		internal static string Write(IReadOnlyList<ArraySettingItemProperty> properties, IEnumerable<ArraySettingItem> items)
		{
			using var buffer = new System.IO.MemoryStream();
			using (var writer = new Utf8JsonWriter(buffer)) {
				writer.WriteStartArray();
				foreach (ArraySettingItem item in items) {
					writer.WriteStartObject();
					foreach (ArraySettingItemProperty property in properties) {
						writer.WritePropertyName(property.Id);
						switch (item[property.Id]) {
							case bool b: writer.WriteBooleanValue(b); break;
							case int i: writer.WriteNumberValue(i); break;
							case decimal d: writer.WriteNumberValue(d); break;
							default: writer.WriteStringValue((string)item[property.Id]); break;
						}
					}
					writer.WriteEndObject();
				}
				writer.WriteEndArray();
			}
			return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
		}

		/// <summary>The stored items, or null when the text is no JSON array of objects.</summary>
		internal static ArraySettingItem[]? Read(string stored)
		{
			try {
				using JsonDocument document = JsonDocument.Parse(stored);
				if (document.RootElement.ValueKind != JsonValueKind.Array)
					return null;
				var items = new List<ArraySettingItem>();
				foreach (JsonElement element in document.RootElement.EnumerateArray()) {
					if (element.ValueKind != JsonValueKind.Object)
						return null;
					var item = new ArraySettingItem();
					foreach (JsonProperty member in element.EnumerateObject())
						item[member.Name] = member.Value.Clone();
					items.Add(item);
				}
				return items.ToArray();
			} catch (JsonException) {
				return null;
			}
		}
	}
}

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>How an item property's values must differ across a list's items (VS's SettingUniquenessConstraint).</summary>
	public readonly struct SettingUniquenessConstraint : IEquatable<SettingUniquenessConstraint>
	{
		readonly string? name;

		SettingUniquenessConstraint(string name) => this.name = name;

		/// <summary>Values must differ, comparing text exactly.</summary>
		public static SettingUniquenessConstraint CaseSensitive { get; } = new("caseSensitive");

		/// <summary>Values must differ, ignoring case.</summary>
		public static SettingUniquenessConstraint CaseInsensitive { get; } = new("caseInsensitive");

		/// <summary>The constraint's manifest name.</summary>
		public string Name => name ?? "caseSensitive";

		internal StringComparer Comparer => Name == "caseInsensitive" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

		public static implicit operator string(SettingUniquenessConstraint constraint) => constraint.Name;

		public bool Equals(SettingUniquenessConstraint other) => Name == other.Name;

		public override bool Equals(object? obj) => obj is SettingUniquenessConstraint other && Equals(other);

		public override int GetHashCode() => Name.GetHashCode();

		public override string ToString() => Name;
	}
}
