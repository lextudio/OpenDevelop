using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>
	/// A setting of an extension, declared once (typically as a static property) with
	/// <see cref="Setting.Boolean"/>, <see cref="Setting.String"/>, <see cref="Setting.Integer"/> or
	/// <see cref="Setting.Enum"/> and read and written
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

		/// <summary>As VisualStudio.Extensibility's <c>FullId</c>: here the same as <see cref="Id"/>, which already is the full dotted id.</summary>
		public string FullId => Id;

		// Declaration data, as VisualStudio.Extensibility's Setting has it. OpenDevelop stores and reads the value by Id
		// alone and has no Options page for extension settings yet, so these do not change behavior.

		public string? Description { get; set; }

		/// <summary>The category the setting is shown under; it does not change where the value is stored.</summary>
		public SettingCategory? ParentCategory { get; set; }

		public int? Order { get; set; }

		public string[] SearchKeywords { get; set; } = Array.Empty<string>();

		/// <summary>Tags such as <see cref="SettingTag.Performance"/> (VS's Tags); the options page's filter finds the setting by them.</summary>
		public SettingTag[] Tags { get; set; } = Array.Empty<SettingTag>();

		/// <summary>
		/// Further categories to show the setting in (VS's Placements); kept with the setting, while its options page shows
		/// it once, under <see cref="ParentCategory"/>.
		/// </summary>
		public SettingPlacement[] Placements { get; set; } = Array.Empty<SettingPlacement>();

		public bool? RequiresRestart { get; set; }

		/// <summary>
		/// An environment variable whose value, when it is set and valid, is the setting's value while nothing is stored
		/// (VS's EnvironmentVariableDefault); otherwise <c>DefaultValue</c> applies. Read in the extension's process.
		/// </summary>
		public string? EnvironmentVariableDefault { get; set; }

		public Uri? HelpUri { get; set; }

		/// <summary>When the options page shows the setting; null for always.</summary>
		public SettingRule? VisibleWhen { get; set; }

		/// <summary>When the options page lets the user change the setting; null for always.</summary>
		public SettingRule? EnabledWhen { get; set; }

		/// <summary>Notes the options page shows under the setting, each while its own rule holds.</summary>
		public SettingMessage[] Messages { get; set; } = Array.Empty<SettingMessage>();

		/// <summary>Buttons the options page shows under the setting, each running its <see cref="SettingAction.Execute"/>
		/// in the extension (VS's Actions).</summary>
		public SettingAction[] Actions { get; set; } = Array.Empty<SettingAction>();

		/// <summary>A sample value the options page shows as a hint for a text or list setting (VS's Example); null for none.</summary>
		public string? Example { get; set; }

		/// <summary>The item property an <see cref="Setting.ObjectArray"/> setting's table focuses in a new row (VS's InitialFocusProperty); null for the first.</summary>
		public string? InitialFocusProperty { get; set; }

		/// <summary>A list setting's fewest items (VS's MinArrayLength); ignored by other settings.</summary>
		public int MinArrayLength { get; set; }

		/// <summary>A list setting's most items, or null for no limit (VS's MaxArrayLength); ignored by other settings.</summary>
		public int? MaxArrayLength { get; set; }

		/// <summary>Whether the options page lets the user add and remove a list setting's items; <see cref="AllowAdditions"/> and
		/// <see cref="AllowRemovals"/> override it one way each.</summary>
		public bool AllowAdditionsAndRemovals { get; set; } = true;

		/// <summary>Whether the user can add items; null follows <see cref="AllowAdditionsAndRemovals"/>.</summary>
		public bool? AllowAdditions { get; set; }

		/// <summary>Whether the user can remove items; null follows <see cref="AllowAdditionsAndRemovals"/>.</summary>
		public bool? AllowRemovals { get; set; }

		/// <summary>Whether the user can change a list setting's existing items.</summary>
		public bool AllowItemEditing { get; set; } = true;

		/// <summary>Whether a list setting's item order matters (VS's ItemsAreOrdered); lists always keep their order.</summary>
		public bool ItemsAreOrdered { get; set; }

		/// <summary>
		/// Whether the user may pick one of a list setting's items as the default (VS's HasUserSelectableDefaultItem): the
		/// options page offers "Set as default" for the selected item, and
		/// <see cref="SettingsExtensibility.ReadDefaultItemIndexAsync{T}"/> reads which item it is.
		/// </summary>
		public bool HasUserSelectableDefaultItem { get; set; }

		/// <summary>True when <paramref name="length"/> items are within <see cref="MinArrayLength"/> and <see cref="MaxArrayLength"/>.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public bool AcceptsArrayLength(int length) => length >= MinArrayLength && !(length > MaxArrayLength);

		/// <summary>The stored text as this setting's value (boxed); the default when nothing readable is stored.</summary>
		/// <param name="alternate">Whether the flag of the setting's alternate default is on.</param>
		internal abstract object? ParseValue(string? stored, bool alternate);

		/// <summary>The feature flag that switches the setting's default; null when it has no alternate default.</summary>
		internal abstract string? AlternateDefaultFlag { get; }

		/// <summary>The alternate default as stored text, for the manifest; null when there is none.</summary>
		internal abstract string? FormatAlternateDefault();

		/// <summary>Whether a change of the stored value <paramref name="id"/> can change this setting's effective value.</summary>
		internal bool DependsOn(string id) => id == Id || id == AlternateDefaultFlag;

		internal async Task<bool> UsesAlternateDefaultAsync(Hosting.IExtensibilityHost host, CancellationToken cancellationToken)
			=> AlternateDefaultFlag is { } flag && FeatureFlag.IsOn(await host.ReadSettingAsync(flag, cancellationToken).ConfigureAwait(false));

		public static Setting<bool> Boolean(string id, string displayName, bool defaultValue) =>
			new(id, displayName, defaultValue, v => v ? "True" : "False", s => bool.TryParse(s, out bool v) ? v : null);

		public static Setting<string> String(string id, string displayName, string defaultValue) =>
			new(id, displayName, defaultValue ?? throw new ArgumentNullException(nameof(defaultValue)), v => v ?? throw new ArgumentNullException("value"), s => s);

		/// <summary>
		/// An integer setting; with <paramref name="minimum"/> or <paramref name="maximum"/> (VS's Setting.Integer
		/// Minimum and Maximum), a value outside the range cannot be written and a stored one reads as the default.
		/// </summary>
		public static Setting<int> Integer(string id, string displayName, int defaultValue, int? minimum = null, int? maximum = null)
		{
			if (minimum > maximum)
				throw new ArgumentException("The minimum is greater than the maximum.", nameof(minimum));
			bool InRange(int v) => !(v < minimum) && !(v > maximum);
			if (!InRange(defaultValue))
				throw new ArgumentOutOfRangeException(nameof(defaultValue), "The default is outside the setting's range.");
			return new(id, displayName, defaultValue,
				v => InRange(v) ? v.ToString(CultureInfo.InvariantCulture) : throw new ArgumentOutOfRangeException("value", v, $"{id} accepts {minimum?.ToString(CultureInfo.InvariantCulture) ?? "any"} to {maximum?.ToString(CultureInfo.InvariantCulture) ?? "any"}."),
				s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && InRange(v) ? v : null) {
				Minimum = minimum,
				Maximum = maximum,
			};
		}

		/// <summary>
		/// A decimal setting (VS's Setting.Decimal), stored in the invariant culture; with <paramref name="minimum"/> or
		/// <paramref name="maximum"/>, a value outside the range cannot be written and a stored one reads as the default.
		/// </summary>
		public static Setting<decimal> Decimal(string id, string displayName, decimal defaultValue, decimal? minimum = null, decimal? maximum = null)
		{
			if (minimum > maximum)
				throw new ArgumentException("The minimum is greater than the maximum.", nameof(minimum));
			bool InRange(decimal v) => !(v < minimum) && !(v > maximum);
			if (!InRange(defaultValue))
				throw new ArgumentOutOfRangeException(nameof(defaultValue), "The default is outside the setting's range.");
			return new(id, displayName, defaultValue,
				v => InRange(v) ? v.ToString(CultureInfo.InvariantCulture) : throw new ArgumentOutOfRangeException("value", v, $"{id} accepts {minimum?.ToString(CultureInfo.InvariantCulture) ?? "any"} to {maximum?.ToString(CultureInfo.InvariantCulture) ?? "any"}."),
				s => decimal.TryParse(s, NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out decimal v) && InRange(v) ? v : null) {
				DecimalMinimum = minimum,
				DecimalMaximum = maximum,
			};
		}

		/// <summary>
		/// A list of strings (VS's Setting.StringArray), stored as a JSON array. Every item must be
		/// <paramref name="minStringLength"/> to <paramref name="maxStringLength"/> characters long and, with
		/// <paramref name="uniqueItems"/>, distinct (ordinal); writing a list that breaks a rule throws, and a stored
		/// list that breaks one (or is no JSON string array) reads as the default.
		/// </summary>
		public static Setting<string[]> StringArray(string id, string displayName, string[] defaultValue, int minStringLength = 0, int? maxStringLength = null, bool uniqueItems = false)
		{
			if (defaultValue == null)
				throw new ArgumentNullException(nameof(defaultValue));
			if (minStringLength < 0 || maxStringLength < minStringLength)
				throw new ArgumentException("The string length range is empty or negative.", nameof(minStringLength));
			string? Problem(string[]? items)
			{
				if (items == null)
					return "the list is null";
				foreach (string? item in items) {
					if (item == null)
						return "an item is null";
					if (item.Length < minStringLength || item.Length > maxStringLength)
						return $"\"{item}\" is not {minStringLength} to {maxStringLength?.ToString(CultureInfo.InvariantCulture) ?? "any"} characters long";
				}
				if (uniqueItems && items.Distinct(StringComparer.Ordinal).Count() != items.Length)
					return "the items are not unique";
				return null;
			}
			if (Problem(defaultValue) is { } bad)
				throw new ArgumentException("The default is invalid: " + bad + ".", nameof(defaultValue));
			return new(id, displayName, defaultValue.ToArray(),
				v => Problem(v) is { } problem ? throw new ArgumentException($"{id}: {problem}.", "value") : System.Text.Json.JsonSerializer.Serialize(v),
				s => ParseList(s) is { } items && Problem(items) == null ? items : null) {
				MinStringLength = minStringLength,
				MaxStringLength = maxStringLength,
				UniqueItems = uniqueItems,
			};
		}

		/// <summary>
		/// A string in <paramref name="format"/> (VS's Setting.FormattedString). Writing text the format does not accept
		/// throws; such stored text reads as the default.
		/// </summary>
		public static Setting<string> FormattedString(string id, string displayName, SettingStringFormat format, string defaultValue)
		{
			if (format.Name.Length == 0)
				throw new ArgumentException("A format is required.", nameof(format));
			if (!format.Accepts(defaultValue))
				throw new ArgumentException($"The default is not in the {format.Name} format: {defaultValue}", nameof(defaultValue));
			return new(id, displayName, defaultValue,
				v => format.Accepts(v) ? v : throw new ArgumentException($"{id} takes the {format.Name} format: {v}", "value"),
				s => format.Accepts(s) ? s : null) {
				StringFormat = format,
			};
		}

		/// <summary>
		/// A list of strings in <paramref name="format"/> (VS's Setting.FormattedStringArray), stored as a JSON array;
		/// with <paramref name="uniqueItems"/> the items must be distinct (ordinal). A list breaking a rule cannot be
		/// written and reads as the default when stored.
		/// </summary>
		public static Setting<string[]> FormattedStringArray(string id, string displayName, SettingStringFormat format, string[] defaultValue, bool uniqueItems = false)
		{
			if (format.Name.Length == 0)
				throw new ArgumentException("A format is required.", nameof(format));
			if (defaultValue == null)
				throw new ArgumentNullException(nameof(defaultValue));
			string? Problem(string[]? items)
			{
				if (items == null)
					return "the list is null";
				foreach (string? item in items) {
					if (!format.Accepts(item))
						return $"\"{item}\" is not in the {format.Name} format";
				}
				return uniqueItems && items.Distinct(StringComparer.Ordinal).Count() != items.Length ? "the items are not unique" : null;
			}
			if (Problem(defaultValue) is { } bad)
				throw new ArgumentException("The default is invalid: " + bad + ".", nameof(defaultValue));
			return new(id, displayName, defaultValue.ToArray(),
				v => Problem(v) is { } problem ? throw new ArgumentException($"{id}: {problem}.", "value") : System.Text.Json.JsonSerializer.Serialize(v),
				s => ParseList(s) is { } items && Problem(items) == null ? items : null) {
				StringFormat = format,
				UniqueItems = uniqueItems,
			};
		}

		/// <summary>
		/// A selection of <paramref name="entries"/> (VS's Setting.EnumArray), stored as a JSON array of distinct entry
		/// ids. Writing an id that is no entry, or one id twice, throws; a stored list that does so reads as the default,
		/// or, with <paramref name="toleratesInvalidValues"/>, as its valid ids, each once.
		/// </summary>
		public static Setting<string[]> EnumArray(string id, string displayName, EnumSettingEntry[] entries, string[] defaultValue, bool toleratesInvalidValues = false)
		{
			HashSet<string> ids = EntryIds(entries);
			if (defaultValue == null)
				throw new ArgumentNullException(nameof(defaultValue));
			string? Problem(string[]? items)
			{
				if (items == null)
					return "the list is null";
				foreach (string? item in items) {
					if (item == null || !ids.Contains(item))
						return $"\"{item}\" is not one of {string.Join(", ", entries.Select(e => e.Id))}";
				}
				return items.Distinct(StringComparer.Ordinal).Count() != items.Length ? "an entry is selected twice" : null;
			}
			if (Problem(defaultValue) is { } bad)
				throw new ArgumentException("The default is invalid: " + bad + ".", nameof(defaultValue));
			return new(id, displayName, defaultValue.ToArray(),
				v => Problem(v) is { } problem ? throw new ArgumentException($"{id}: {problem}.", "value") : System.Text.Json.JsonSerializer.Serialize(v),
				s => ParseList(s) is { } items
					? toleratesInvalidValues ? items.Where(i => i != null && ids.Contains(i)).Distinct(StringComparer.Ordinal).ToArray()
					: Problem(items) == null ? items : null
					: null) {
				EnumEntries = entries.ToArray(),
				UniqueItems = true,
				ToleratesInvalidValues = toleratesInvalidValues,
			};
		}

		/// <summary>
		/// A list of items with the properties <paramref name="itemProperties"/> (VS's Setting.ObjectArray), stored as a
		/// JSON array of objects. An item missing a property gets the property's default; an unknown property, a value
		/// of the wrong type or out of its rules, or (with <paramref name="uniqueItems"/>) two equal items cannot be
		/// written, and a stored list with one reads as the default. Every read hands out new item objects.
		/// </summary>
		public static Setting<ArraySettingItem[]> ObjectArray(string id, string displayName, ArraySettingItemProperty[] itemProperties, ArraySettingItem[] defaultValue, bool uniqueItems = false)
		{
			if (itemProperties == null || itemProperties.Length == 0 || itemProperties.Any(p => p == null))
				throw new ArgumentException("An object array setting needs item properties.", nameof(itemProperties));
			if (itemProperties.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != itemProperties.Length)
				throw new ArgumentException("Item property ids must be distinct.", nameof(itemProperties));
			ArraySettingItemProperty[] properties = itemProperties.ToArray();
			var (defaults, bad) = ObjectArrayStorage.Complete(properties, defaultValue, uniqueItems);
			if (defaults == null)
				throw new ArgumentException("The default is invalid: " + bad + ".", nameof(defaultValue));
			return new(id, displayName, defaults,
				v => ObjectArrayStorage.Complete(properties, v, uniqueItems) is ({ } items, _) ? ObjectArrayStorage.Write(properties, items)
					: throw new ArgumentException($"{id}: {ObjectArrayStorage.Complete(properties, v, uniqueItems).Problem}.", "value"),
				s => ObjectArrayStorage.Read(s) is { } stored ? ObjectArrayStorage.Complete(properties, stored, uniqueItems).Items : null) {
				ItemProperties = properties,
				UniqueItems = uniqueItems,
			};
		}

		// A stored list: a JSON string array, or null when the text is not one.
		internal static string[]? ParseList(string stored)
		{
			try {
				return System.Text.Json.JsonSerializer.Deserialize<string[]>(stored);
			} catch (System.Text.Json.JsonException) {
				return null;
			}
		}

		static HashSet<string> EntryIds(EnumSettingEntry[] entries)
		{
			if (entries == null || entries.Length == 0)
				throw new ArgumentException("An enum setting needs at least one entry.", nameof(entries));
			var ids = new HashSet<string>(StringComparer.Ordinal);
			foreach (EnumSettingEntry entry in entries) {
				if (entry == null || string.IsNullOrEmpty(entry.Id) || entry.DisplayName == null)
					throw new ArgumentException("Every entry needs an id and a display name.", nameof(entries));
				if (!ids.Add(entry.Id))
					throw new ArgumentException("Entry id " + entry.Id + " is used twice.", nameof(entries));
			}
			return ids;
		}

		/// <summary>
		/// A setting that is one of <paramref name="entries"/>, stored as the entry's id (VS's Setting.Enum). Writing
		/// another value throws; a stored id that is not an entry reads as the default.
		/// </summary>
		public static Setting<string> Enum(string id, string displayName, string defaultValue, params EnumSettingEntry[] entries)
		{
			HashSet<string> ids = EntryIds(entries);
			if (defaultValue == null || !ids.Contains(defaultValue))
				throw new ArgumentException("The default is not one of the entries: " + defaultValue, nameof(defaultValue));
			return new(id, displayName, defaultValue,
				v => v != null && ids.Contains(v) ? v : throw new ArgumentException($"{id} accepts {string.Join(", ", entries.Select(e => e.Id))}: {v}", "value"),
				s => ids.Contains(s) ? s : null) {
				EnumEntries = entries.ToArray(),
			};
		}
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

		/// <summary>
		/// The default to use instead of <see cref="DefaultValue"/> while a feature flag is on (VS's AlternateDefault); null
		/// for none. A value the user stored, and <see cref="Setting.EnvironmentVariableDefault"/>, still win over it.
		/// </summary>
		public SettingAlternateDefault<T>? AlternateDefault {
			get => alternateDefault;
			set {
				if (value != null)
					_ = format(value.Default); // fail at the declaration, not when the flag is first switched on
				alternateDefault = value;
			}
		}

		SettingAlternateDefault<T>? alternateDefault;

		internal override string? AlternateDefaultFlag => alternateDefault?.FlagName;

		internal override string? FormatAlternateDefault() => alternateDefault == null ? null : Format(alternateDefault.Default);

		/// <summary>An <see cref="Setting.Integer"/> setting's lowest value, or null.</summary>
		public int? Minimum { get; internal init; }

		/// <summary>An <see cref="Setting.Integer"/> setting's highest value, or null.</summary>
		public int? Maximum { get; internal init; }

		/// <summary>A <see cref="Setting.Decimal"/> setting's lowest value, or null.</summary>
		public decimal? DecimalMinimum { get; internal init; }

		/// <summary>A <see cref="Setting.Decimal"/> setting's highest value, or null.</summary>
		public decimal? DecimalMaximum { get; internal init; }

		/// <summary>A <see cref="Setting.FormattedString"/> or <see cref="Setting.FormattedStringArray"/> setting's format (VS's Format); null for other settings.</summary>
		public SettingStringFormat? StringFormat { get; internal init; }

		/// <summary>A <see cref="Setting.ObjectArray"/> setting's item properties (VS's ItemProperties); null for other settings.</summary>
		public IReadOnlyList<ArraySettingItemProperty>? ItemProperties { get; internal init; }

		/// <summary>A <see cref="Setting.StringArray"/> setting's shortest item length.</summary>
		public int MinStringLength { get; internal init; }

		/// <summary>A <see cref="Setting.StringArray"/> setting's longest item length, or null.</summary>
		public int? MaxStringLength { get; internal init; }

		/// <summary>Whether a <see cref="Setting.StringArray"/> setting's items must be distinct.</summary>
		public bool UniqueItems { get; internal init; }

		/// <summary>Whether a <see cref="Setting.EnumArray"/> setting reads past stored ids that are no entry instead of falling back to the default.</summary>
		public bool ToleratesInvalidValues { get; internal init; }

		/// <summary>An <see cref="Setting.Enum"/> or <see cref="Setting.EnumArray"/> setting's entries; null for other settings.</summary>
		public IReadOnlyList<EnumSettingEntry>? EnumEntries { get; internal init; }

		internal string Format(T value) => value is System.Array list && !AcceptsArrayLength(list.Length)
			? throw new ArgumentException($"{Id} takes {MinArrayLength} to {MaxArrayLength?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "any number of"} items, not {list.Length}.", "value")
			: format(value);

		/// <summary>The stored text as a value; the default when nothing (or nothing readable, or a list of the wrong length) is stored.</summary>
		public T Parse(string? stored) => Parse(stored, alternate: false);

		/// <param name="alternate">Whether the flag of <see cref="AlternateDefault"/> is on.</param>
		internal T Parse(string? stored, bool alternate) => stored != null && TryParse(stored, out T value) ? value : CurrentDefault(alternate);

		bool TryParse(string text, out T value)
		{
			if (parse(text) is T parsed && (parsed is not System.Array list || AcceptsArrayLength(list.Length))) {
				value = parsed;
				return true;
			}
			value = default!;
			return false;
		}

		T DeclaredDefault(bool alternate) => Copy(alternate && alternateDefault != null ? alternateDefault.Default : DefaultValue);

		/// <summary>The value while nothing is stored: <see cref="Setting.EnvironmentVariableDefault"/>'s value when it is set and valid, else the default.</summary>
		T CurrentDefault(bool alternate)
			=> !string.IsNullOrEmpty(EnvironmentVariableDefault) && Environment.GetEnvironmentVariable(EnvironmentVariableDefault) is { Length: > 0 } text && TryParse(text, out T value)
				? value : DeclaredDefault(alternate);

		// A list default is handed out as a copy, so a caller changing it does not change the declaration.
		static T Copy(T value) => value switch {
			string[] items => (T)(object)items.ToArray(),
			ArraySettingItem[] objects => (T)(object)objects.Select(o => o.Clone()).ToArray(),
			_ => value,
		};

		internal override object? ParseValue(string? stored, bool alternate) => Parse(stored, alternate);

		/// <summary>The stored text as a read result: the default when nothing is stored, an error when the text is not a valid value.</summary>
		public SettingValue<T> Read(string? stored) => Read(stored, alternate: false);

		internal SettingValue<T> Read(string? stored, bool alternate)
		{
			if (stored == null)
				return new SettingValue<T>(Id, CurrentDefault(alternate), null);
			if (parse(stored) is not T value)
				return new SettingValue<T>(Id, DeclaredDefault(alternate), new SettingsReadValueConversionException(Id, $"{Id}: the stored value is not a valid {typeof(T).Name}."));
			if (value is System.Array list && !AcceptsArrayLength(list.Length))
				return new SettingValue<T>(Id, DeclaredDefault(alternate), new SettingsReadFailedValidationException(Id, $"{Id}: the stored list has {list.Length} items, outside {MinArrayLength} to {MaxArrayLength?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "any number"}."));
			return new SettingValue<T>(Id, value, null);
		}
	}

	/// <summary>
	/// A setting's read value (VS's SettingValue&lt;T&gt;): either a value, the default when nothing is stored, or the
	/// <see cref="Error"/> that kept the stored value from being read.
	/// </summary>
	public sealed class SettingValue<T>
	{
		readonly T valueOrDefault;

		internal SettingValue(string settingId, T valueOrDefault, SettingsReadException? error)
		{
			SettingId = settingId;
			this.valueOrDefault = valueOrDefault;
			Error = error;
		}

		/// <summary>The setting's full id (VS's SettingIdentifier).</summary>
		public string SettingId { get; }

		public bool Succeeded => Error == null;

		/// <summary>Why the stored value could not be read; null when it was.</summary>
		public SettingsReadException? Error { get; }

		/// <summary>The value; throws <see cref="Error"/> when the stored value could not be read.</summary>
		public T Value => Error == null ? valueOrDefault : throw Error;

		/// <summary>The value, or the setting's default when the stored value could not be read.</summary>
		public T ValueOrDefault => valueOrDefault;
	}

	/// <summary>A further category a setting appears in (VS's SettingPlacement).</summary>
	public sealed class SettingPlacement
	{
		/// <summary>A placement in the category with the full id <paramref name="category"/>.</summary>
		public SettingPlacement(string category)
		{
			Category = category ?? throw new ArgumentNullException(nameof(category));
		}

		public SettingPlacement(SettingCategory category)
			: this((category ?? throw new ArgumentNullException(nameof(category))).FullId)
		{
		}

		/// <summary>The category's full id.</summary>
		public string Category { get; }

		/// <summary>The setting's position in that category; null to follow the declaration order.</summary>
		public int? Order { get; set; }
	}

	/// <summary>A stored setting value could not be read (VS's SettingsReadException).</summary>
	public class SettingsReadException : Exception
	{
		public SettingsReadException(string settingId, string message, Exception? innerException = null)
			: base(message, innerException)
		{
			SettingId = settingId ?? throw new ArgumentNullException(nameof(settingId));
		}

		/// <summary>The full id of the setting that could not be read.</summary>
		public string SettingId { get; }
	}

	/// <summary>The stored text is not a value of the setting's type (VS's SettingsReadValueConversionException).</summary>
	public class SettingsReadValueConversionException : SettingsReadException
	{
		public SettingsReadValueConversionException(string settingId, string message, Exception? innerException = null)
			: base(settingId, message, innerException) { }
	}

	/// <summary>The stored value breaks the setting's constraints (VS's SettingsReadFailedValidationException).</summary>
	public class SettingsReadFailedValidationException : SettingsReadException
	{
		public SettingsReadFailedValidationException(string settingId, string message, Exception? innerException = null)
			: base(settingId, message, innerException) { }
	}

	/// <summary>A setting subscription: the host posts changed ids; a match delivers the value read at delivery.</summary>
	internal sealed class SettingChangedSubscription<T> : OrderedEventSubscription<string>
	{
		readonly Hosting.IExtensibilityHost host;
		readonly Setting<T> setting;
		readonly Action<T> handler;

		internal SettingChangedSubscription(Hosting.IExtensibilityHost host, Setting<T> setting, Action<T> handler)
			: base(host)
		{
			this.host = host;
			this.setting = setting;
			this.handler = handler;
		}

		/// <summary>Called by the host, on any thread, with the id of each changed setting; returns at once.</summary>
		internal void Post(string id)
		{
			if (setting.DependsOn(id))
				Enqueue(setting.Id);
		}

		protected override async Task DeliverAsync(string id, CancellationToken cancellationToken)
		{
			string? stored = await host.ReadSettingAsync(id, cancellationToken).ConfigureAwait(false);
			bool alternate = await setting.UsesAlternateDefaultAsync(host, cancellationToken).ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
			handler(setting.Parse(stored, alternate));
		}
	}

	/// <summary>
	/// A group of settings, as VisualStudio.Extensibility's <c>SettingCategory</c>: an id, a display name and an optional
	/// parent. OpenDevelop keeps it as declaration data (settings are stored by their own id).
	/// </summary>
	public sealed class SettingCategory
	{
		static readonly Regex IdPattern = new(@"^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

		public SettingCategory(string id, string displayName, SettingCategory? parentCategory = null)
		{
			if (id == null || !IdPattern.IsMatch(id))
				throw new ArgumentException("A category id is an identifier, such as \"myExtension\": " + id, nameof(id));
			Id = id;
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
			ParentCategory = parentCategory;
		}

		public string Id { get; }

		public string DisplayName { get; }

		public SettingCategory? ParentCategory { get; }

		/// <summary>The ids from the outermost category down to this one, joined by dots.</summary>
		public string FullId => ParentCategory == null ? Id : ParentCategory.FullId + "." + Id;

		public string? Description { get; set; }

		public int? Order { get; set; }

		public string[] SearchKeywords { get; set; } = Array.Empty<string>();

		public SettingTag[] Tags { get; set; } = Array.Empty<SettingTag>();

		public Uri? HelpUri { get; set; }

		public bool CanBeVisibleWhenEmpty { get; set; }

		/// <summary>Buttons the options page shows under the category's heading (VS's Actions); their
		/// <see cref="SettingAction.Execute"/> receives the category's <see cref="FullId"/>.</summary>
		public SettingAction[] Actions { get; set; } = Array.Empty<SettingAction>();

		/// <summary>A control the options page shows under the category's heading (VS's Preview), such as a sample of what
		/// the settings change; null for none.</summary>
		public SettingPreview? Preview { get; set; }

		/// <summary>VS generates an observer class from this; OpenDevelop has no source generator for it and ignores it.</summary>
		public bool GenerateObserverClass { get; set; }
	}

	/// <summary>One value of an <see cref="Setting.Enum"/> setting: the stored <see cref="Id"/> and the shown name.</summary>
	public sealed record EnumSettingEntry(string Id, string DisplayName);

	/// <summary>The kind of path a <see cref="SettingStringFormat.Path"/> setting holds.</summary>
	public readonly record struct SettingPathKind(string Name)
	{
		public static SettingPathKind File { get; } = new("file");
		public static SettingPathKind Folder { get; } = new("folder");
		public static SettingPathKind FileOrFolder { get; } = new("fileOrFolder");

		public static implicit operator string(SettingPathKind kind) => kind.Name;
	}

	/// <summary>
	/// The format of a <see cref="Setting.FormattedString"/> (VS's SettingStringFormat). Its <see cref="Name"/> is what
	/// the options page receives; <see cref="Accepts"/> is the check both the setting and the page apply. An empty
	/// string is accepted by every format (no value).
	/// </summary>
	public readonly struct SettingStringFormat
	{
		readonly Func<string, bool>? accepts;
		readonly string? name;

		SettingStringFormat(string name, Func<string, bool> accepts)
		{
			this.name = name;
			this.accepts = accepts;
		}

		/// <summary>The format's name, such as "date" or "path:folder"; empty for a default value.</summary>
		public string Name => name ?? string.Empty;

		public override string ToString() => Name;

		public static implicit operator string(SettingStringFormat format) => format.Name;

		/// <summary>Whether <paramref name="value"/> is in this format.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public bool Accepts(string? value) => value != null && (value.Length == 0 || accepts == null || accepts(value));

		/// <summary>A date, as yyyy-MM-dd.</summary>
		public static SettingStringFormat Date() => new("date", v => DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));

		/// <summary>A time of day, as HH:mm or HH:mm:ss.</summary>
		public static SettingStringFormat Time() => new("time", v => TimePattern.IsMatch(v));

		/// <summary>An e-mail address.</summary>
		public static SettingStringFormat Email() => new("email", v => EmailPattern.IsMatch(v));

		/// <summary>Two integers, as "x,y".</summary>
		public static SettingStringFormat IntegerPair() => new("integerPair", v => {
			string[] parts = v.Split(',');
			return parts.Length == 2 && parts.All(p => int.TryParse(p.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _));
		});

		/// <summary>An IPv4 address in dotted decimal form.</summary>
		public static SettingStringFormat Ipv4() => new("ipv4", v => {
			string[] parts = v.Split('.');
			return parts.Length == 4 && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit) && int.Parse(p, CultureInfo.InvariantCulture) <= 255);
		});

		/// <summary>Text of several lines; the options page edits it in a multi-line box.</summary>
		public static SettingStringFormat MultiLine() => new("multiLine", _ => true);

		/// <summary>A file or folder path. The format accepts any text; the options page refuses an absolute path, when the user changes it, that does not exist.</summary>
		public static SettingStringFormat Path(SettingPathKind kind) => new("path:" + kind.Name, _ => true);

		/// <summary>A value the options page masks. It is stored like any other setting, not encrypted.</summary>
		public static SettingStringFormat Secret() => new("secret", _ => true);

		/// <summary>An absolute URI.</summary>
		public static SettingStringFormat Uri() => new("uri", v => System.Uri.TryCreate(v, UriKind.Absolute, out _));

		/// <summary>The format with this <see cref="Name"/>, or null for an unknown name.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public static SettingStringFormat? FromName(string? name) => name switch {
			"date" => Date(),
			"time" => Time(),
			"email" => Email(),
			"integerPair" => IntegerPair(),
			"ipv4" => Ipv4(),
			"multiLine" => MultiLine(),
			"secret" => Secret(),
			"uri" => Uri(),
			{ } path when path.StartsWith("path:", StringComparison.Ordinal) => Path(new SettingPathKind(path.Substring(5))),
			_ => null,
		};

		// 00:00 to 23:59:59 (TimeOnly parsing also takes "24:00").
		static readonly Regex TimePattern = new(@"^([01][0-9]|2[0-3]):[0-5][0-9](:[0-5][0-9])?$", RegexOptions.CultureInvariant);

		static readonly Regex EmailPattern = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant);
	}

	/// <summary>The writes of one <see cref="SettingsExtensibility.WriteAsync"/> call (VS's SettingsWriteBatch).</summary>
	public sealed class SettingsWriteBatch
	{
		internal readonly List<KeyValuePair<string, string>> Values = new();
		// For each written id: the stored text read back as the value it stands for, formatted (null when nothing is stored).
		internal readonly Dictionary<string, Func<string?, bool, string>> Effective = new(StringComparer.Ordinal);
		internal readonly Dictionary<string, Setting> Settings = new(StringComparer.Ordinal);

		internal SettingsWriteBatch()
		{
		}

		/// <summary>Adds a write; an invalid value throws here, before anything is stored.</summary>
		public void WriteSetting<T>(Setting<T> setting, T value)
		{
			if (setting == null)
				throw new ArgumentNullException(nameof(setting));
			string text = setting.Format(value);
			Values.RemoveAll(v => v.Key == setting.Id);
			Values.Add(new KeyValuePair<string, string>(setting.Id, text));
			Effective[setting.Id] = (stored, alternate) => setting.Format(setting.Parse(stored, alternate));
			Settings[setting.Id] = setting;
		}

		/// <summary>Adds a write of an object array from the extension's own objects, each converted with
		/// <see cref="IArraySettingItemConvertible.WriteArraySettingItem"/>.</summary>
		public void WriteSetting(Setting<ArraySettingItem[]> setting, IEnumerable<IArraySettingItemConvertible> items)
		{
			if (items == null)
				throw new ArgumentNullException(nameof(items));
			WriteSetting(setting, items.Select(item => (item ?? throw new ArgumentException("An item cannot be null.", nameof(items))).WriteArraySettingItem()
				?? throw new InvalidOperationException(item.GetType() + ".WriteArraySettingItem returned null.")).ToArray());
		}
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
			return setting.Parse(stored, await setting.UsesAlternateDefaultAsync(extensibility.Host, cancellationToken).ConfigureAwait(false));
		}

		/// <summary>
		/// Whether the feature flag <paramref name="flagName"/> is on: the user switched it on under Tools &gt; Options &gt;
		/// Preview Features (see <see cref="FeatureFlag"/>). A flag nobody declares is off.
		/// </summary>
		public async Task<bool> IsFeatureFlagEnabledAsync(string flagName, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(flagName))
				throw new ArgumentException("A feature flag name is required.", nameof(flagName));
			cancellationToken.ThrowIfCancellationRequested();
			return FeatureFlag.IsOn(await extensibility.Host.ReadSettingAsync(flagName, cancellationToken).ConfigureAwait(false));
		}

		/// <summary>The stored id of a list setting's user-selected default item, beside the list itself.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public static string DefaultItemId(string settingId) => settingId + "#defaultItem";

		/// <summary>
		/// The index, in the list's effective value, of the item the user picked as its default on the options page (VS's
		/// <c>ArraySettingContent.DefaultItemIndex</c>); null when the setting does not offer one
		/// (<see cref="Setting.HasUserSelectableDefaultItem"/>), none was picked, or the picked item is no longer in the list.
		/// </summary>
		public async Task<int?> ReadDefaultItemIndexAsync<T>(Setting<T> setting, CancellationToken cancellationToken)
		{
			if (setting == null)
				throw new ArgumentNullException(nameof(setting));
			if (!typeof(T).IsArray)
				throw new ArgumentException($"{setting.Id} is not a list setting.", nameof(setting));
			cancellationToken.ThrowIfCancellationRequested();
			if (!setting.HasUserSelectableDefaultItem)
				return null;
			string? picked = await extensibility.Host.ReadSettingAsync(DefaultItemId(setting.Id), cancellationToken).ConfigureAwait(false);
			if (string.IsNullOrEmpty(picked))
				return null;
			string? stored = await extensibility.Host.ReadSettingAsync(setting.Id, cancellationToken).ConfigureAwait(false);
			string list = setting.Format(setting.Parse(stored, await setting.UsesAlternateDefaultAsync(extensibility.Host, cancellationToken).ConfigureAwait(false)));
			try {
				if (System.Text.Json.Nodes.JsonNode.Parse(picked) is not System.Text.Json.Nodes.JsonArray { Count: 1 } one
					|| System.Text.Json.Nodes.JsonNode.Parse(list) is not System.Text.Json.Nodes.JsonArray items)
					return null;
				for (int index = 0; index < items.Count; index++) {
					if (System.Text.Json.Nodes.JsonNode.DeepEquals(items[index], one[0]))
						return index;
				}
			} catch (System.Text.Json.JsonException) {
			}
			return null;
		}

		/// <summary>
		/// The setting's value as a read result (VS's ReadEffectiveValueAsync returning SettingValue): its
		/// <see cref="SettingValue{T}.Error"/> says why a stored value could not be read, where
		/// <see cref="ReadEffectiveValueAsync"/> silently uses the default.
		/// </summary>
		public async Task<SettingValue<T>> ReadValueAsync<T>(Setting<T> setting, CancellationToken cancellationToken)
		{
			if (setting == null)
				throw new ArgumentNullException(nameof(setting));
			cancellationToken.ThrowIfCancellationRequested();
			string? stored = await extensibility.Host.ReadSettingAsync(setting.Id, cancellationToken).ConfigureAwait(false);
			return setting.Read(stored, await setting.UsesAlternateDefaultAsync(extensibility.Host, cancellationToken).ConfigureAwait(false));
		}

		/// <summary>
		/// The effective values of several settings at once, as VisualStudio.Extensibility's ReadEffectiveValuesAsync: each
		/// setting's id maps to its stored value, or its default when none is stored.
		/// </summary>
		public Task<IReadOnlyDictionary<string, object?>> ReadEffectiveValuesAsync(IReadOnlyCollection<Setting> settings, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(settings);
			var values = new Dictionary<string, object?>(StringComparer.Ordinal);
			foreach (Setting setting in settings) {
				if (setting == null)
					throw new ArgumentException("A setting cannot be null.", nameof(settings));
				if (values.ContainsKey(setting.Id))
					throw new ArgumentException("Setting " + setting.Id + " is listed twice.", nameof(settings));
				values.Add(setting.Id, null);
			}
			cancellationToken.ThrowIfCancellationRequested();
			return ReadAllAsync(settings, values, cancellationToken);
		}

		// Validates synchronously, as the other members do; only the reads are awaited.
		async Task<IReadOnlyDictionary<string, object?>> ReadAllAsync(IReadOnlyCollection<Setting> settings, Dictionary<string, object?> values, CancellationToken cancellationToken)
		{
			foreach (Setting setting in settings)
				values[setting.Id] = setting.ParseValue(await extensibility.Host.ReadSettingAsync(setting.Id, cancellationToken).ConfigureAwait(false),
					await setting.UsesAlternateDefaultAsync(extensibility.Host, cancellationToken).ConfigureAwait(false));
			return values;
		}

		/// <summary>Stores <paramref name="value"/> for the setting.</summary>
		public Task WriteValueAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken)
		{
			if (setting == null)
				throw new ArgumentNullException(nameof(setting));
			cancellationToken.ThrowIfCancellationRequested();
			return extensibility.Host.WriteSettingAsync(setting.Id, setting.Format(value), cancellationToken);
		}

		/// <summary>
		/// Calls <paramref name="changeHandler"/> with the setting's effective value once at first and then after every
		/// change (VS's SubscribeAsync), in order and on the thread pool, until the result is disposed. A change
		/// delivers the value read when it is delivered, so a burst of changes may deliver one value more than once.
		/// </summary>
		public async Task<IDisposable> SubscribeAsync<T>(Setting<T> setting, CancellationToken cancellationToken, Action<T> changeHandler)
		{
			if (setting == null)
				throw new ArgumentNullException(nameof(setting));
			if (changeHandler == null)
				throw new ArgumentNullException(nameof(changeHandler));
			cancellationToken.ThrowIfCancellationRequested();
			var subscription = new SettingChangedSubscription<T>(extensibility.Host, setting, changeHandler);
			subscription.Attach(await extensibility.Host.SubscribeSettingChangesAsync(subscription.Post, cancellationToken).ConfigureAwait(false));
			subscription.Post(setting.Id);
			return subscription;
		}

		/// <summary>
		/// Stores the writes <paramref name="write"/> adds to the batch, together (VS's WriteAsync). A setting written
		/// twice keeps the last value. <paramref name="description"/> says what the change is for; OpenDevelop applies
		/// the batch without asking, so it is not shown.
		/// </summary>
		public Task<SettingsWriteResponse> WriteAsync(Action<SettingsWriteBatch> write, string description, CancellationToken cancellationToken)
		{
			if (write == null)
				throw new ArgumentNullException(nameof(write));
			if (description == null)
				throw new ArgumentNullException(nameof(description));
			var batch = new SettingsWriteBatch();
			write(batch);
			cancellationToken.ThrowIfCancellationRequested();
			if (batch.Values.Count == 0)
				return Task.FromResult(new SettingsWriteResponse(SettingsWriteResponse.ResultCode.Success, Array.Empty<SettingChangeResult>()));
			return WriteBatchAsync(batch, cancellationToken);
		}

		// Validates synchronously, as the other members do; the reads of the old values and the write are awaited.
		async Task<SettingsWriteResponse> WriteBatchAsync(SettingsWriteBatch batch, CancellationToken cancellationToken)
		{
			var changes = new List<SettingChangeResult>();
			foreach (var (id, text) in batch.Values) {
				string? stored = await extensibility.Host.ReadSettingAsync(id, cancellationToken).ConfigureAwait(false);
				bool alternate = await batch.Settings[id].UsesAlternateDefaultAsync(extensibility.Host, cancellationToken).ConfigureAwait(false);
				changes.Add(new SettingChangeResult(id, SettingChangeResult.ResultCode.PendingCommit, null,
					!string.Equals(batch.Effective[id](stored, alternate), text, StringComparison.Ordinal)));
			}
			await extensibility.Host.WriteSettingsAsync(batch.Values.ToArray(), cancellationToken).ConfigureAwait(false);
			return new SettingsWriteResponse(SettingsWriteResponse.ResultCode.Success, changes);
		}
	}

	/// <summary>
	/// The outcome of a <see cref="SettingsExtensibility.WriteAsync"/> (VS's SettingsWriteResponse). OpenDevelop stores a
	/// batch without asking and rejects an invalid value before storing anything (an exception from WriteSetting), so a
	/// returned response is always <see cref="ResultCode.Success"/>.
	/// </summary>
	public sealed class SettingsWriteResponse
	{
		public enum ResultCode
		{
			ChangeError,
			Success,
			PendingApproval,
		}

		public SettingsWriteResponse(ResultCode result, IReadOnlyCollection<SettingChangeResult> changeResults)
		{
			Result = result;
			ChangeResults = changeResults ?? throw new ArgumentNullException(nameof(changeResults));
		}

		public ResultCode Result { get; }

		/// <summary>One result for each setting the batch wrote, in the order they were last written.</summary>
		public IReadOnlyCollection<SettingChangeResult> ChangeResults { get; }
	}

	/// <summary>The outcome of one setting's write in a batch (VS's SettingChangeResult).</summary>
	public sealed class SettingChangeResult
	{
		public enum ResultCode
		{
			PendingCommit,
			PendingCommitWithoutValidation,
			Denied,
			InvalidValue,
		}

		public SettingChangeResult(string settingFullIdentifier, ResultCode result, string? message, bool commitWillChangeEffectiveValue)
		{
			SettingFullIdentifier = settingFullIdentifier ?? throw new ArgumentNullException(nameof(settingFullIdentifier));
			Result = result;
			Message = message;
			CommitWillChangeEffectiveValue = commitWillChangeEffectiveValue;
		}

		public string SettingFullIdentifier { get; }

		public ResultCode Result { get; }

		public bool Succeeded => Result is ResultCode.PendingCommit or ResultCode.PendingCommitWithoutValidation;

		/// <summary>Why the write was refused; null when it was not.</summary>
		public string? Message { get; }

		/// <summary>Whether the write changes the setting's effective value (false when it stores the value it already had).</summary>
		public bool CommitWillChangeEffectiveValue { get; }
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
