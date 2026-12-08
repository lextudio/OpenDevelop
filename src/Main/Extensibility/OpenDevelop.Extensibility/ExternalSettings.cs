using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>What an external setting operation's failure affects (VS's ExternalSettingsErrorScope).</summary>
	public enum ExternalSettingsErrorScope
	{
		/// <summary>Only the setting the operation was for.</summary>
		Setting,

		/// <summary>The whole provider: none of its settings can be shown.</summary>
		Provider,
	}

	/// <summary>Whether an external setting is shown and can be changed (VS's ExternalSettingAvailability).</summary>
	public sealed class ExternalSettingAvailability
	{
		public ExternalSettingAvailability(bool isVisible, bool isEnabled, string? disabledMessage = null)
		{
			IsVisible = isVisible;
			IsEnabled = isEnabled;
			DisabledMessage = disabledMessage;
		}

		public bool IsVisible { get; }

		public bool IsEnabled { get; }

		/// <summary>Why the setting cannot be changed; shown under it while it is disabled.</summary>
		public string? DisabledMessage { get; }

		/// <summary>Shown and enabled.</summary>
		public static ExternalSettingAvailability Available { get; } = new(true, true);
	}

	/// <summary>The outcome of writing an external setting (VS's ExternalSettingOperationResult).</summary>
	public readonly struct ExternalSettingOperationResult
	{
		ExternalSettingOperationResult(string? errorMessage, ExternalSettingsErrorScope scope, bool isTransient)
		{
			ErrorMessage = errorMessage;
			Scope = scope;
			IsTransient = isTransient;
		}

		/// <summary>Why the operation failed; null on success.</summary>
		public string? ErrorMessage { get; }

		public ExternalSettingsErrorScope Scope { get; }

		/// <summary>Whether trying again later may succeed.</summary>
		public bool IsTransient { get; }

		public bool IsFailure => ErrorMessage != null;

		public bool IsSuccess => ErrorMessage == null;

		public static ExternalSettingOperationResult Success() => new(null, ExternalSettingsErrorScope.Setting, false);

		public static ExternalSettingOperationResult Failure(string errorMessage, ExternalSettingsErrorScope scope = ExternalSettingsErrorScope.Setting, bool isTransient = false)
			=> new(string.IsNullOrEmpty(errorMessage) ? throw new ArgumentException("A failure needs a message.", nameof(errorMessage)) : errorMessage, scope, isTransient);
	}

	/// <summary>The outcome of reading an external setting: its value and availability, or a failure (VS's ExternalSettingOperationResult&lt;T&gt;).</summary>
	public readonly struct ExternalSettingOperationResult<T>
	{
		readonly ExternalSettingAvailability? availability;

		ExternalSettingOperationResult(T value, ExternalSettingAvailability? availability, string? errorMessage, ExternalSettingsErrorScope scope, bool isTransient)
		{
			Value = value;
			this.availability = availability;
			ErrorMessage = errorMessage;
			Scope = scope;
			IsTransient = isTransient;
		}

		/// <summary>Why the operation failed; null on success.</summary>
		public string? ErrorMessage { get; }

		public ExternalSettingsErrorScope Scope { get; }

		/// <summary>Whether trying again later may succeed.</summary>
		public bool IsTransient { get; }

		public bool IsFailure => ErrorMessage != null;

		public bool IsSuccess => ErrorMessage == null;

		/// <summary>The value read; the type's default on failure.</summary>
		public T Value { get; }

		public ExternalSettingAvailability Availability => availability ?? ExternalSettingAvailability.Available;

		public static ExternalSettingOperationResult<T> Success(T value, ExternalSettingAvailability? availability = null) => new(value, availability, null, ExternalSettingsErrorScope.Setting, false);

		public static ExternalSettingOperationResult<T> Failure(string errorMessage, ExternalSettingsErrorScope scope = ExternalSettingsErrorScope.Setting, bool isTransient = false)
			=> new(default!, null, string.IsNullOrEmpty(errorMessage) ? throw new ArgumentException("A failure needs a message.", nameof(errorMessage)) : errorMessage, scope, isTransient);

		public static implicit operator ExternalSettingOperationResult<T>(T value) => Success(value);

		/// <summary>The outcome without the value (VS's result type derives from it; a struct converts instead).</summary>
		public static implicit operator ExternalSettingOperationResult(ExternalSettingOperationResult<T> result)
			=> result.IsSuccess ? ExternalSettingOperationResult.Success() : ExternalSettingOperationResult.Failure(result.ErrorMessage!, result.Scope, result.IsTransient);

		/// <summary>The same result with the value boxed.</summary>
		public ExternalSettingOperationResult<object?> ToUntyped()
			=> IsSuccess ? ExternalSettingOperationResult<object?>.Success(Value, Availability) : ExternalSettingOperationResult<object?>.Failure(ErrorMessage!, Scope, IsTransient);
	}

	/// <summary>
	/// A setting whose value lives in the extension's own store, not the IDE's (VS's ExternalSetting): the options page asks
	/// the <see cref="ExternalSettingsProvider"/> for the value when it opens and hands the new value back when it is saved.
	/// </summary>
	public abstract partial class ExternalSetting
	{
		private protected ExternalSetting(string id, string displayName)
		{
			if (string.IsNullOrWhiteSpace(id) || id.Contains('.') || !char.IsLetter(id[0]) || id.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
				throw new ArgumentException("An external setting id is an identifier, such as \"lineLength\": " + id, nameof(id));
			Id = id;
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
		}

		/// <summary>The setting's id within its provider.</summary>
		public string Id { get; }

		public string DisplayName { get; }

		public string? Description { get; set; }

		public int? Order { get; set; }

		public string[] SearchKeywords { get; set; } = Array.Empty<string>();

		/// <summary>Tags such as <see cref="SettingTag.Performance"/> (VS's Tags); the options page's filter finds the setting by them.</summary>
		public SettingTag[] Tags { get; set; } = Array.Empty<SettingTag>();

		/// <summary>
		/// Why this setting cannot be used here (VS's UnsupportedMessage): when set, the options page shows the setting
		/// disabled with this message and never reads or writes its value.
		/// </summary>
		public string? UnsupportedMessage { get; set; }

		public Uri? HelpUri { get; set; }

		/// <summary>When the options page shows the setting; null for always. Rules name other settings of the provider by their id.</summary>
		public SettingRule? VisibleWhen { get; set; }

		/// <summary>When the options page lets the user change the setting; null for always.</summary>
		public SettingRule? EnabledWhen { get; set; }

		/// <summary>Notes the options page shows under the setting.</summary>
		public SettingMessage[] Messages { get; set; } = Array.Empty<SettingMessage>();

		/// <summary>The value's kind, as VS names it: boolean, string, integer, number or enum.</summary>
		public abstract string Type { get; }

		/// <summary>
		/// Runs item action <paramref name="actionIndex"/> of a list setting on the single item that
		/// <paramref name="itemListText"/> (a one-item list as invariant text) holds.
		/// </summary>
		internal virtual Task RunItemActionAsync(int actionIndex, string itemListText, Commands.IClientContext clientContext, CancellationToken cancellationToken)
			=> throw new InvalidOperationException(Id + " has no item actions.");

		/// <summary>Whether item action <paramref name="actionIndex"/> is available for the single item <paramref name="itemListText"/>
		/// holds: false for no such action or an invalid item, else the action's IsEnabled (true when it has none).</summary>
		internal virtual Task<bool> IsItemActionEnabledAsync(int actionIndex, string itemListText, CancellationToken cancellationToken)
			=> Task.FromResult(false);

		/// <summary>The value as invariant text, as the IDE's own settings store it.</summary>
		internal abstract Task<(string? Value, ExternalSettingOperationResult Result, ExternalSettingAvailability Availability)> ReadAsync(CancellationToken cancellationToken);

		/// <summary>
		/// Asks an enum setting with a GetEnumValues callback for its current entries, which then check its values; null
		/// entries for a setting whose entries are fixed, or with the error the callback reported.
		/// </summary>
		internal virtual Task<(IReadOnlyList<EnumSettingEntry>? Entries, string? Error)> RefreshEntriesAsync(CancellationToken cancellationToken)
			=> Task.FromResult<(IReadOnlyList<EnumSettingEntry>?, string?)>((null, null));

		/// <summary>Calls a GetEnumValues callback; the entries it gave, or the error.</summary>
		private protected async Task<(IReadOnlyList<EnumSettingEntry>? Entries, string? Error)> GetEntriesAsync(
			Func<string, CancellationToken, Task<ExternalSettingOperationResult<EnumSettingEntry[]>>> getEnumValues, CancellationToken cancellationToken)
		{
			ExternalSettingOperationResult<EnumSettingEntry[]> result = await getEnumValues(Id, cancellationToken).ConfigureAwait(false);
			if (result.IsFailure)
				return (null, result.ErrorMessage);
			EnumSettingEntry[] entries = result.Value ?? Array.Empty<EnumSettingEntry>();
			if (entries.Any(e => e == null || string.IsNullOrEmpty(e.Id)) || entries.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count() != entries.Length)
				return (null, $"{Id}: GetEnumValues gave an entry without an id, or an id twice.");
			return (entries, null);
		}

		/// <summary>Checks and stores invariant text; a message list (possibly empty) when the value was refused before it was stored.</summary>
		internal abstract Task<(IReadOnlyList<SettingMessage> Problems, ExternalSettingOperationResult? Result)> WriteAsync(string value, CancellationToken cancellationToken);

		/// <summary>A setting whose value is a <typeparamref name="T"/>, read and written through delegates (VS's ExternalSetting.Setting&lt;T&gt;).</summary>
		public abstract class Setting<T> : ExternalSetting
		{
			public delegate Task<ExternalSettingOperationResult<T>> GetValueDelegate(string settingId, CancellationToken cancellationToken);

			public delegate Task<ExternalSettingOperationResult> SetValueDelegate(T value, string settingId, CancellationToken cancellationToken);

			public delegate Task<IReadOnlyList<SettingMessage>> ValidateValueDelegate(T value, string settingId, CancellationToken cancellationToken);

			private protected Setting(string id, string displayName) : base(id, displayName)
			{
			}

			/// <summary>Reads the value from the extension's store; required.</summary>
			public GetValueDelegate? GetValue { get; set; }

			/// <summary>Stores a value; null makes the setting read-only.</summary>
			public SetValueDelegate? SetValue { get; set; }

			/// <summary>Checks a value before it is stored; error messages refuse it. Null accepts every valid value.</summary>
			public ValidateValueDelegate? ValidateValue { get; set; }

			private protected abstract string FormatValue(T value);

			/// <summary>The value of invariant text, or null with the reason it is not one.</summary>
			private protected abstract (T Value, string? Problem) ParseText(string text);

			internal override async Task<(string? Value, ExternalSettingOperationResult Result, ExternalSettingAvailability Availability)> ReadAsync(CancellationToken cancellationToken)
			{
				if (GetValue == null)
					return (null, ExternalSettingOperationResult.Failure($"{Id} has no GetValue."), ExternalSettingAvailability.Available);
				ExternalSettingOperationResult<T> result = await GetValue(Id, cancellationToken).ConfigureAwait(false);
				ExternalSettingAvailability availability = result.Availability;
				if (SetValue == null && availability.IsEnabled)
					availability = new ExternalSettingAvailability(availability.IsVisible, false, availability.DisabledMessage);
				return (result.IsSuccess ? FormatValue(result.Value) : null, result, availability);
			}

			internal override async Task<(IReadOnlyList<SettingMessage> Problems, ExternalSettingOperationResult? Result)> WriteAsync(string value, CancellationToken cancellationToken)
			{
				var (parsed, problem) = ParseText(value);
				if (problem != null)
					return (new[] { new SettingMessage(problem) { Severity = SettingMessageSeverity.Error } }, null);
				if (SetValue == null)
					return (Array.Empty<SettingMessage>(), ExternalSettingOperationResult.Failure($"{DisplayName} cannot be changed."));
				if (ValidateValue != null) {
					IReadOnlyList<SettingMessage> messages = await ValidateValue(parsed, Id, cancellationToken).ConfigureAwait(false) ?? Array.Empty<SettingMessage>();
					SettingMessage[] errors = messages.Where(m => m != null && m.Severity == SettingMessageSeverity.Error).ToArray();
					if (errors.Length > 0)
						return (errors, null);
				}
				ExternalSettingOperationResult result = await SetValue(parsed, Id, cancellationToken).ConfigureAwait(false);
				return (Array.Empty<SettingMessage>(), result);
			}
		}

		public sealed class Boolean : Setting<bool>
		{
			public Boolean(string id, string displayName) : base(id, displayName) { }

			public override string Type => "boolean";

			private protected override string FormatValue(bool value) => value ? "True" : "False";

			private protected override (bool Value, string? Problem) ParseText(string text)
				=> bool.TryParse(text, out bool value) ? (value, null) : (false, $"\"{text}\" is not true or false");
		}

		public sealed class String : Setting<string>
		{
			public String(string id, string displayName) : base(id, displayName) { }

			public override string Type => "string";

			public int? MinStringLength { get; set; }

			public int? MaxStringLength { get; set; }

			/// <summary>A sample value the options page shows as a hint; null for none.</summary>
			public string? Example { get; set; }

			private protected override string FormatValue(string value) => value ?? string.Empty;

			private protected override (string Value, string? Problem) ParseText(string text)
				=> text.Length < (MinStringLength ?? 0) || text.Length > MaxStringLength
					? (text, $"\"{text}\" is not {MinStringLength ?? 0} to {MaxStringLength?.ToString(CultureInfo.InvariantCulture) ?? "any"} characters long")
					: (text, null);
		}

		public sealed class Integer : Setting<int>
		{
			public Integer(string id, string displayName) : base(id, displayName) { }

			public override string Type => "integer";

			public int? Minimum { get; set; }

			public int? Maximum { get; set; }

			private protected override string FormatValue(int value) => value.ToString(CultureInfo.InvariantCulture);

			private protected override (int Value, string? Problem) ParseText(string text)
				=> int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && !(value < Minimum) && !(value > Maximum)
					? (value, null) : (0, $"\"{text}\" is not a whole number from {Minimum?.ToString(CultureInfo.InvariantCulture) ?? "any"} to {Maximum?.ToString(CultureInfo.InvariantCulture) ?? "any"}");
		}

		public sealed class Decimal : Setting<decimal>
		{
			public Decimal(string id, string displayName) : base(id, displayName) { }

			public override string Type => "number";

			public decimal? Minimum { get; set; }

			public decimal? Maximum { get; set; }

			private protected override string FormatValue(decimal value) => value.ToString(CultureInfo.InvariantCulture);

			private protected override (decimal Value, string? Problem) ParseText(string text)
				=> decimal.TryParse(text, NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out decimal value) && !(value < Minimum) && !(value > Maximum)
					? (value, null) : (0, $"\"{text}\" is not a number from {Minimum?.ToString(CultureInfo.InvariantCulture) ?? "any"} to {Maximum?.ToString(CultureInfo.InvariantCulture) ?? "any"}");
		}

		/// <summary>
		/// One of a list of entries, stored by entry id: fixed entries given to the constructor, or entries the
		/// <see cref="GetEnumValues"/> callback gives each time the options page reads the provider (VS's form).
		/// </summary>
		public sealed class Enum : Setting<string>
		{
			public Enum(string id, string displayName, EnumSettingEntry[] entries) : base(id, displayName)
			{
				if (entries == null || entries.Length == 0 || entries.Any(e => e == null))
					throw new ArgumentException("An enum setting needs entries.", nameof(entries));
				Entries = entries.ToArray();
			}

			/// <summary>An enum setting whose entries come from <see cref="GetEnumValues"/>, as VS declares one.</summary>
			public Enum(string id, string displayName) : base(id, displayName)
			{
				Entries = Array.Empty<EnumSettingEntry>();
			}

			public override string Type => "enum";

			/// <summary>The entries: the fixed ones, or those <see cref="GetEnumValues"/> gave last.</summary>
			public IReadOnlyList<EnumSettingEntry> Entries { get; private set; }

			/// <summary>Gives the current entries (VS's GetEnumValues); <see cref="ExternalSettingsProvider.NotifyEnumSettingChoicesChanged"/> makes an open page ask again.</summary>
			public Func<string, CancellationToken, Task<ExternalSettingOperationResult<EnumSettingEntry[]>>>? GetEnumValues { get; set; }

			internal override async Task<(IReadOnlyList<EnumSettingEntry>? Entries, string? Error)> RefreshEntriesAsync(CancellationToken cancellationToken)
			{
				if (GetEnumValues == null)
					return (null, null);
				var (entries, error) = await GetEntriesAsync(GetEnumValues, cancellationToken).ConfigureAwait(false);
				if (entries != null)
					Entries = entries;
				return (entries, error);
			}

			private protected override string FormatValue(string value) => value ?? string.Empty;

			private protected override (string Value, string? Problem) ParseText(string text)
				=> Entries.Any(e => e.Id == text) ? (text, null) : (text, $"\"{text}\" is not one of {string.Join(", ", Entries.Select(e => e.Id))}");
		}
	}

	/// <summary>
	/// A list external setting (VS's ExternalArraySetting&lt;T&gt;): the options page checks the length and the editing flags,
	/// then each item through <see cref="ValidateItem"/>, then the whole list through ValidateValue.
	/// </summary>
	public abstract class ExternalArraySetting<T> : ExternalSetting.Setting<T[]>
	{
		/// <summary>Checks one item of the list being stored; error messages refuse the list.</summary>
		public delegate Task<IReadOnlyList<SettingMessage>> ValidateItemDelegate(T item, int index, T[] items, string settingId, CancellationToken cancellationToken);

		private protected ExternalArraySetting(string id, string displayName) : base(id, displayName) { }

		public int MinArrayLength { get; set; }

		public int? MaxArrayLength { get; set; }

		public bool AllowAdditionsAndRemovals { get; set; } = true;

		public bool? AllowAdditions { get; set; }

		public bool? AllowRemovals { get; set; }

		public bool AllowItemEditing { get; set; } = true;

		public bool ItemsAreOrdered { get; set; }

		/// <summary>Checks each item before the list is stored; null accepts every valid item.</summary>
		public ValidateItemDelegate? ValidateItem { get; set; }

		/// <summary>Whether <see cref="ValidateItem"/> is set.</summary>
		public bool HasArrayItemValidation => ValidateItem != null;

		/// <summary>Buttons the options page shows under the list, each acting on the selected item (VS's ItemActions).</summary>
		public ExternalArrayItemAction<T>[] ItemActions { get; set; } = Array.Empty<ExternalArrayItemAction<T>>();

		internal sealed override async Task<bool> IsItemActionEnabledAsync(int actionIndex, string itemListText, CancellationToken cancellationToken)
		{
			if (ItemActions == null || actionIndex < 0 || actionIndex >= ItemActions.Length || ItemActions[actionIndex] is not { } action || itemListText == null)
				return false;
			T[]? items = ParseItems(itemListText);
			if (items is not { Length: 1 } || ItemProblem(items[0]) is not null)
				return false;
			return action.IsEnabled == null || await action.IsEnabled(items[0], Id, cancellationToken).ConfigureAwait(false);
		}

		internal sealed override async Task RunItemActionAsync(int actionIndex, string itemListText, Commands.IClientContext clientContext, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(clientContext);
			if (ItemActions == null || actionIndex < 0 || actionIndex >= ItemActions.Length || ItemActions[actionIndex] == null)
				throw new InvalidOperationException($"{Id} has no item action {actionIndex}.");
			T[]? items = ParseItems(itemListText ?? throw new ArgumentNullException(nameof(itemListText)));
			if (items is not { Length: 1 } || ItemProblem(items[0]) is not null)
				throw new FormatException($"\"{itemListText}\" is not one valid item of {Id}.");
			ExternalArrayItemAction<T> action = ItemActions[actionIndex];
			if (action.IsEnabled != null && !await action.IsEnabled(items[0], Id, cancellationToken).ConfigureAwait(false))
				throw new InvalidOperationException($"{action.Title} is not available for this item.");
			if (action.Execute != null)
				await action.Execute(items[0], Id, clientContext, cancellationToken).ConfigureAwait(false);
		}

		/// <summary>Why one item is not valid for this list, or null.</summary>
		private protected abstract string? ItemProblem(T item);

		/// <summary>True when two items count as the same for <c>ItemsAreUnique</c>; false when duplicates are allowed.</summary>
		private protected virtual bool RequiresUniqueItems => false;

		private protected abstract T[]? ParseItems(string text);

		private protected sealed override (T[] Value, string? Problem) ParseText(string text)
		{
			T[]? items = ParseItems(text);
			if (items == null)
				return (Array.Empty<T>(), $"\"{text}\" is not a list");
			if (items.Length < MinArrayLength || items.Length > MaxArrayLength)
				return (items, $"it takes {MinArrayLength} to {MaxArrayLength?.ToString(CultureInfo.InvariantCulture) ?? "any number of"} items, not {items.Length}");
			foreach (T item in items) {
				if (ItemProblem(item) is { } problem)
					return (items, problem);
			}
			if (RequiresUniqueItems && items.Select(Format1).Distinct(StringComparer.Ordinal).Count() != items.Length)
				return (items, "the items are not unique");
			return (items, null);
		}

		private protected abstract string Format1(T item);

		internal override async Task<(IReadOnlyList<SettingMessage> Problems, ExternalSettingOperationResult? Result)> WriteAsync(string value, CancellationToken cancellationToken)
		{
			if (ValidateItem != null) {
				var (items, problem) = ParseText(value);
				if (problem == null) {
					for (int i = 0; i < items.Length; i++) {
						IReadOnlyList<SettingMessage> messages = await ValidateItem(items[i], i, items, Id, cancellationToken).ConfigureAwait(false) ?? Array.Empty<SettingMessage>();
						SettingMessage[] errors = messages.Where(m => m != null && m.Severity == SettingMessageSeverity.Error).ToArray();
						if (errors.Length > 0)
							return (errors, null);
					}
				}
			}
			return await base.WriteAsync(value, cancellationToken).ConfigureAwait(false);
		}
	}

	public abstract partial class ExternalSetting
	{
		/// <summary>
		/// A group of external settings shown under its own heading (VS's ExternalSetting.Category). It holds no value; its
		/// settings' ids stay unique across the whole provider, and its <see cref="VisibleWhen"/> also hides its settings.
		/// </summary>
		public sealed class Category : ExternalSetting
		{
			public Category(string id, string displayName, ExternalSetting[] settings) : base(id, displayName)
			{
				Settings = settings ?? throw new ArgumentNullException(nameof(settings));
				if (settings.Any(s => s == null))
					throw new ArgumentException("A category's settings must not be null.", nameof(settings));
			}

			public ExternalSetting[] Settings { get; }

			public override string Type => "category";

			internal override Task<(string? Value, ExternalSettingOperationResult Result, ExternalSettingAvailability Availability)> ReadAsync(CancellationToken cancellationToken)
				=> throw new InvalidOperationException(Id + " is a category and holds no value.");

			internal override Task<(IReadOnlyList<SettingMessage> Problems, ExternalSettingOperationResult? Result)> WriteAsync(string value, CancellationToken cancellationToken)
				=> throw new InvalidOperationException(Id + " is a category and holds no value.");
		}

		/// <summary>
		/// The settings that hold values, each with its categories (outermost first), in declaration order.
		/// </summary>
		internal static IEnumerable<(ExternalSetting Setting, Category[] Path)> Flatten(IEnumerable<ExternalSetting> settings, Category[]? path = null)
		{
			path ??= Array.Empty<Category>();
			foreach (ExternalSetting setting in settings) {
				if (setting is Category category) {
					foreach (var inner in Flatten(category.Settings, path.Append(category).ToArray()))
						yield return inner;
				} else {
					yield return (setting, path);
				}
			}
		}

		public sealed class FormattedString : Setting<string>
		{
			public FormattedString(string id, string displayName, SettingStringFormat format) : base(id, displayName)
				=> Format = format.Name.Length > 0 ? format : throw new ArgumentException("A format is required.", nameof(format));

			public override string Type => "string";

			public SettingStringFormat Format { get; }

			public string? Example { get; set; }

			private protected override string FormatValue(string value) => value ?? string.Empty;

			private protected override (string Value, string? Problem) ParseText(string text)
				=> Format.Accepts(text) ? (text, null) : (text, $"\"{text}\" is not in the {Format.Name} format");
		}

		public sealed class StringArray : ExternalArraySetting<string>
		{
			public StringArray(string id, string displayName) : base(id, displayName) { }

			public override string Type => "array";

			public int? MinStringLength { get; set; }

			public int? MaxStringLength { get; set; }

			public bool ItemsAreUnique { get; set; }

			public string? Example { get; set; }

			private protected override bool RequiresUniqueItems => ItemsAreUnique;

			private protected override string FormatValue(string[] value) => System.Text.Json.JsonSerializer.Serialize(value ?? Array.Empty<string>());

			private protected override string Format1(string item) => item;

			private protected override string[]? ParseItems(string text) => Settings.Setting.ParseList(text);

			private protected override string? ItemProblem(string item)
				=> item.Length < (MinStringLength ?? 0) || item.Length > MaxStringLength
					? $"\"{item}\" is not {MinStringLength ?? 0} to {MaxStringLength?.ToString(CultureInfo.InvariantCulture) ?? "any"} characters long" : null;
		}

		public sealed class FormattedStringArray : ExternalArraySetting<string>
		{
			public FormattedStringArray(string id, string displayName, SettingStringFormat format) : base(id, displayName)
				=> Format = format.Name.Length > 0 ? format : throw new ArgumentException("A format is required.", nameof(format));

			public override string Type => "array";

			public SettingStringFormat Format { get; }

			public bool ItemsAreUnique { get; set; }

			public string? Example { get; set; }

			private protected override bool RequiresUniqueItems => ItemsAreUnique;

			private protected override string FormatValue(string[] value) => System.Text.Json.JsonSerializer.Serialize(value ?? Array.Empty<string>());

			private protected override string Format1(string item) => item;

			private protected override string[]? ParseItems(string text) => Settings.Setting.ParseList(text);

			private protected override string? ItemProblem(string item) => Format.Accepts(item) ? null : $"\"{item}\" is not in the {Format.Name} format";
		}

		/// <summary>
		/// A selection of entries, stored as their ids (VS's EnumArray): fixed entries given to the constructor, or entries
		/// the <see cref="GetEnumValues"/> callback gives each time the options page reads the provider.
		/// </summary>
		public sealed class EnumArray : ExternalArraySetting<string>
		{
			public EnumArray(string id, string displayName, EnumSettingEntry[] entries) : base(id, displayName)
			{
				if (entries == null || entries.Length == 0 || entries.Any(e => e == null))
					throw new ArgumentException("An enum setting needs entries.", nameof(entries));
				Entries = entries.ToArray();
			}

			/// <summary>An enum array whose entries come from <see cref="GetEnumValues"/>, as VS declares one.</summary>
			public EnumArray(string id, string displayName) : base(id, displayName)
			{
				Entries = Array.Empty<EnumSettingEntry>();
			}

			public override string Type => "array";

			/// <summary>The entries: the fixed ones, or those <see cref="GetEnumValues"/> gave last.</summary>
			public IReadOnlyList<EnumSettingEntry> Entries { get; private set; }

			/// <summary>Gives the current entries (VS's GetEnumValues); <see cref="ExternalSettingsProvider.NotifyEnumSettingChoicesChanged"/> makes an open page ask again.</summary>
			public Func<string, CancellationToken, Task<ExternalSettingOperationResult<EnumSettingEntry[]>>>? GetEnumValues { get; set; }

			internal override async Task<(IReadOnlyList<EnumSettingEntry>? Entries, string? Error)> RefreshEntriesAsync(CancellationToken cancellationToken)
			{
				if (GetEnumValues == null)
					return (null, null);
				var (entries, error) = await GetEntriesAsync(GetEnumValues, cancellationToken).ConfigureAwait(false);
				if (entries != null)
					Entries = entries;
				return (entries, error);
			}

			/// <summary>Whether a value the provider reports may name ids that are no entry; the page then skips them.</summary>
			public bool ToleratesInvalidValues { get; set; }

			private protected override bool RequiresUniqueItems => true;

			private protected override string FormatValue(string[] value)
				=> System.Text.Json.JsonSerializer.Serialize((value ?? Array.Empty<string>()).Where(v => !ToleratesInvalidValues || Entries.Any(e => e.Id == v)).ToArray());

			private protected override string Format1(string item) => item;

			private protected override string[]? ParseItems(string text) => Settings.Setting.ParseList(text);

			private protected override string? ItemProblem(string item)
				=> Entries.Any(e => e.Id == item) ? null : $"\"{item}\" is not one of {string.Join(", ", Entries.Select(e => e.Id))}";
		}

		/// <summary>A list of items with typed properties (VS's ObjectArray, whose properties are ExternalArraySettingItemProperty).</summary>
		public sealed class ObjectArray : ExternalArraySetting<ArraySettingItem>
		{
			public ObjectArray(string id, string displayName, ArraySettingItemProperty[] itemProperties) : base(id, displayName)
			{
				if (itemProperties == null || itemProperties.Length == 0 || itemProperties.Any(p => p == null))
					throw new ArgumentException("An object array needs item properties.", nameof(itemProperties));
				ItemProperties = itemProperties.ToArray();
			}

			public override string Type => "array";

			public IReadOnlyList<ArraySettingItemProperty> ItemProperties { get; }

			/// <summary>The property a new row starts editing in; null for the first.</summary>
			public string? InitialFocusProperty { get; set; }

			private protected override string FormatValue(ArraySettingItem[] value)
				=> ObjectArrayStorage.Complete(ItemProperties, value ?? Array.Empty<ArraySettingItem>(), false) is ({ } items, _)
					? ObjectArrayStorage.Write(ItemProperties, items)
					: throw new InvalidOperationException($"{Id}: {ObjectArrayStorage.Complete(ItemProperties, value, false).Problem}.");

			private protected override string Format1(ArraySettingItem item) => ObjectArrayStorage.Write(ItemProperties, new[] { item });

			private protected override ArraySettingItem[]? ParseItems(string text)
				=> ObjectArrayStorage.Read(text) is { } stored ? ObjectArrayStorage.Complete(ItemProperties, stored, false).Items : null;

			private protected override string? ItemProblem(ArraySettingItem item) => null;
		}
	}

	/// <summary>Describes an <see cref="ExternalSettingsProvider"/> (VS's ExternalSettingsProviderConfiguration).</summary>
	public sealed class ExternalSettingsProviderConfiguration
	{
		public ExternalSettingsProviderConfiguration(string id, string displayName, SettingCategory? parentCategory, ExternalSetting[] settings)
		{
			if (string.IsNullOrWhiteSpace(id) || !char.IsLetter(id[0]) || id.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
				throw new ArgumentException("A provider id is an identifier, such as \"editorConfig\": " + id, nameof(id));
			Id = id;
			DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
			ParentCategory = parentCategory;
			Settings = settings ?? throw new ArgumentNullException(nameof(settings));
			if (settings.Any(s => s == null))
				throw new ArgumentException("The settings must be distinct and not null.", nameof(settings));
			// Ids are unique across categories too: the page and the rules name a setting by its id alone.
			static IEnumerable<ExternalSetting> All(IEnumerable<ExternalSetting> level)
				=> level.SelectMany(s => s is ExternalSetting.Category c ? All(c.Settings).Prepend(s) : new[] { s });
			var duplicate = All(settings).GroupBy(s => s.Id).FirstOrDefault(g => g.Count() > 1);
			if (duplicate != null)
				throw new ArgumentException("The settings must be distinct and not null: " + duplicate.Key, nameof(settings));
		}

		public string Id { get; }

		/// <summary>The id with its categories' ids, dotted.</summary>
		public string FullId => ParentCategory == null ? Id : ParentCategory.FullId + "." + Id;

		/// <summary>The options page's title.</summary>
		public string DisplayName { get; }

		public SettingCategory? ParentCategory { get; }

		public ExternalSetting[] Settings { get; }

		public string? Description { get; set; }

		/// <summary>Notes whose text the extension gives each time the page opens (VS's DynamicMessages), shown above the settings.</summary>
		public ExternalDynamicMessage[] DynamicMessages {
			get => dynamicMessages;
			set {
				ExternalDynamicMessage[] messages = value ?? throw new ArgumentNullException(nameof(value));
				var duplicate = messages.GroupBy(m => m?.Id).FirstOrDefault(g => g.Count() > 1);
				if (messages.Any(m => m == null) || duplicate != null)
					throw new ArgumentException("The dynamic messages must be distinct and not null" + (duplicate != null ? ": " + duplicate.Key : "."), nameof(value));
				dynamicMessages = messages;
			}
		}
		ExternalDynamicMessage[] dynamicMessages = Array.Empty<ExternalDynamicMessage>();

		/// <summary>When the page shows the provider's settings; null for always. Its rules name settings of the provider by id.</summary>
		public SettingRule? VisibleWhen { get; set; }

		/// <summary>When the page lets the user change the provider's settings; null for always.</summary>
		public SettingRule? EnabledWhen { get; set; }

		/// <summary>Where the values are kept, shown on the page (for example ".editorconfig").</summary>
		public string? BackingStoreDescription { get; set; }

		public string[] SearchKeywords { get; set; } = Array.Empty<string>();

		/// <summary>Tags such as <see cref="SettingTag.Performance"/> (VS's Tags); kept with the setting, not shown yet.</summary>
		public SettingTag[] Tags { get; set; } = Array.Empty<SettingTag>();

		public Uri? HelpUri { get; set; }
	}

	/// <summary>
	/// An options page whose settings an extension keeps itself ([Contribution], VS's ExternalSettingsProvider): the IDE shows
	/// the settings of <see cref="ExternalSettingsProviderConfiguration"/> and reads and writes their values through their
	/// delegates, in process or in the extension's add-in host.
	/// </summary>
	public abstract class ExternalSettingsProvider : ExtensionPart
	{
		public abstract ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration { get; }

		/// <summary>
		/// Opens where the values are kept, such as a configuration file (VS's OpenBackingStoreAsync). The options page offers
		/// an "Open" button only when a provider overrides this; the default does nothing.
		/// </summary>
		public virtual Task OpenBackingStoreAsync(Commands.IClientContext clientContext, CancellationToken cancellationToken) => Task.CompletedTask;

		/// <summary>
		/// Refreshes values the provider caches (VS's RefreshCacheAsync, whose ExternalSettingActionResult is an
		/// <see cref="ExternalSettingOperationResult"/> here). The IDE calls it each time an options page reads the provider,
		/// before the values; a failure is shown on every setting of the page instead of its value.
		/// </summary>
		public virtual Task<ExternalSettingOperationResult> RefreshCacheAsync(CancellationToken cancellationToken)
			=> Task.FromResult(ExternalSettingOperationResult.Success());

		/// <summary>VS's SuspendAsync: the IDE is about to store values from the options page; a provider watching its store
		/// can stop reacting to its own writes until <see cref="ResumeAsync"/>.</summary>
		public virtual Task SuspendAsync(CancellationToken cancellationToken) => Task.CompletedTask;

		/// <summary>VS's ResumeAsync: the IDE finished storing the options page's values (it is called even when one failed).</summary>
		public virtual Task ResumeAsync(CancellationToken cancellationToken) => Task.CompletedTask;

		// Raised by every Notify* call: an open options page of this provider reads its values and messages again.
		internal event Action? Changed;

		void RaiseChanged() => Changed?.Invoke();

		/// <summary>The stored values changed outside the page (VS's NotifySettingValuesChanged): an open page reads them
		/// again, keeping the user's edits if there are any.</summary>
		public void NotifySettingValuesChanged() => RaiseChanged();

		/// <inheritdoc cref="NotifySettingValuesChanged()"/>
		public void NotifySettingValuesChanged(IEnumerable<string> settingIds) => RaiseChanged();

		/// <summary>A dynamic message's text changed: an open page asks for the texts again.</summary>
		public void NotifyDynamicMessageTextChanged() => RaiseChanged();

		/// <inheritdoc cref="NotifyDynamicMessageTextChanged()"/>
		public void NotifyDynamicMessageTextChanged(string messageId) => RaiseChanged();

		/// <summary>VS's NotifyEnumSettingChoicesChanged: an open page reads the values again, and asks each GetEnumValues
		/// callback for its entries.</summary>
		public void NotifyEnumSettingChoicesChanged(string settingId) => RaiseChanged();

		/// <summary>An error the provider reported is gone: an open page reads the values again.</summary>
		public void NotifyErrorConditionResolved() => RaiseChanged();

		/// <summary>VS's NotifyRevalidationRequired: an open page reads the values (and their availability) again.</summary>
		public void NotifyRevalidationRequired() => RaiseChanged();

		/// <summary>True when <paramref name="providerType"/> overrides <see cref="OpenBackingStoreAsync"/>.</summary>
		public static bool CanOpenBackingStore(Type providerType)
			=> providerType != null && typeof(ExternalSettingsProvider).IsAssignableFrom(providerType)
				&& providerType.GetMethod(nameof(OpenBackingStoreAsync), new[] { typeof(Commands.IClientContext), typeof(CancellationToken) })?.DeclaringType != typeof(ExternalSettingsProvider);
	}

	/// <summary>A button under an external list setting that acts on the selected item (VS's ExternalArrayItemAction).</summary>
	public abstract class ExternalArrayItemAction
	{
		private protected ExternalArrayItemAction(string title)
		{
			if (string.IsNullOrWhiteSpace(title))
				throw new ArgumentException("An item action needs a title.", nameof(title));
			Title = title;
		}

		/// <summary>The button's text; "%Key%" is localized as other display names are.</summary>
		public string Title { get; }

		/// <summary>The button's tooltip; null for none.</summary>
		public string? Description { get; init; }

		/// <summary>
		/// The action's claim to be the item's default (VS's DefaultActionPriority): double-clicking a table row runs the
		/// action with the highest positive priority. The buttons keep the declared order.
		/// </summary>
		public int DefaultActionPriority { get; init; }

		/// <summary>The list's item type.</summary>
		public abstract Type ItemType { get; }
	}

	/// <inheritdoc cref="ExternalArrayItemAction"/>
	public sealed class ExternalArrayItemAction<T> : ExternalArrayItemAction
	{
		/// <summary>Runs the action on <paramref name="item"/> of the list <paramref name="settingId"/> (VS passes a SettingIdentifier).</summary>
		public delegate Task ExecuteDelegate(T item, string settingId, Commands.IClientContext clientContext, CancellationToken cancellationToken);

		/// <summary>Whether the action may run on <paramref name="item"/>; checked when it is clicked.</summary>
		public delegate Task<bool> IsEnabledDelegate(T item, string settingId, CancellationToken cancellationToken);

		public ExternalArrayItemAction(string title) : base(title) { }

		public ExecuteDelegate? Execute { get; init; }

		public IsEnabledDelegate? IsEnabled { get; init; }

		public override Type ItemType => typeof(T);
	}

	/// <summary>A note on an external settings page whose text the extension gives when the page opens (VS's ExternalDynamicMessage).</summary>
	public sealed class ExternalDynamicMessage
	{
		/// <summary>Gives the note's text; null or empty shows nothing.</summary>
		public delegate Task<string> GetTextDelegate(CancellationToken cancellationToken);

		public ExternalDynamicMessage(string id)
		{
			if (string.IsNullOrWhiteSpace(id) || !char.IsLetter(id[0]) || id.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
				throw new ArgumentException("A dynamic message id is an identifier, such as \"storeState\": " + id, nameof(id));
			Id = id;
		}

		public string Id { get; }

		public GetTextDelegate? GetText { get; init; }
	}

	/// <summary>One external setting's value as the options page receives it. A dynamic message comes as an entry whose id is
	/// <see cref="DynamicMessagePrefix"/> and the message's id, its text as the value.</summary>
	/// <param name="Choices">An enum setting's entries from its GetEnumValues callback; null when its entries are fixed.</param>
	public sealed record ExternalSettingValue(string Id, string? Value, string? ErrorMessage, bool IsVisible, bool IsEnabled, string? DisabledMessage,
		EnumSettingEntry[]? Choices = null)
	{
		/// <summary>Starts the id of a dynamic message's entry; no setting id can start with it.</summary>
		public const string DynamicMessagePrefix = "#";
	}

	/// <summary>Why an external setting value was not stored: the messages that refused it, or the provider's error.</summary>
	public sealed record ExternalSettingWriteResult(string Id, string[] Problems, string? ErrorMessage);

	/// <summary>Reads and writes a provider's external settings for the options page (the extension side of the page).</summary>
	public sealed class ExternalSettingsHost
	{
		readonly ExternalSettingsProviderConfiguration configuration;
		readonly ExternalSettingsProvider provider;

		public ExternalSettingsHost(ExternalSettingsProvider provider)
		{
			this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
			configuration = provider.ExternalSettingsProviderConfiguration ?? throw new InvalidOperationException(provider.GetType() + ".ExternalSettingsProviderConfiguration returned null.");
		}

		/// <summary>Every setting's value, in declaration order; a failing setting carries its error instead.</summary>
		public async Task<ExternalSettingValue[]> ReadAsync(CancellationToken cancellationToken)
		{
			var values = new List<ExternalSettingValue>();
			string? refreshError;
			try {
				ExternalSettingOperationResult refreshed = await provider.RefreshCacheAsync(cancellationToken).ConfigureAwait(false);
				refreshError = refreshed.ErrorMessage;
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				refreshError = ex.Message;
			}
			if (refreshError != null) {
				foreach (ExternalSetting setting in ExternalSetting.Flatten(configuration.Settings).Select(s => s.Setting))
					values.Add(new ExternalSettingValue(setting.Id, null, refreshError, true, false, null));
				return values.ToArray();
			}
			foreach (ExternalSetting setting in ExternalSetting.Flatten(configuration.Settings).Select(s => s.Setting)) {
				if (setting.UnsupportedMessage != null) {
					values.Add(new ExternalSettingValue(setting.Id, null, null, true, false, setting.UnsupportedMessage));
					continue;
				}
				try {
					// Entries first: they check the value, and the page lists them.
					var (entries, entriesError) = await setting.RefreshEntriesAsync(cancellationToken).ConfigureAwait(false);
					if (entriesError != null) {
						values.Add(new ExternalSettingValue(setting.Id, null, entriesError, true, false, null));
						continue;
					}
					var (value, result, availability) = await setting.ReadAsync(cancellationToken).ConfigureAwait(false);
					values.Add(new ExternalSettingValue(setting.Id, value, result.ErrorMessage, availability.IsVisible, availability.IsEnabled, availability.DisabledMessage,
						entries?.ToArray()));
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					values.Add(new ExternalSettingValue(setting.Id, null, ex.Message, true, false, null));
				}
			}
			foreach (ExternalDynamicMessage message in configuration.DynamicMessages) {
				string id = ExternalSettingValue.DynamicMessagePrefix + message.Id;
				try {
					string? text = message.GetText == null ? null : await message.GetText(cancellationToken).ConfigureAwait(false);
					values.Add(new ExternalSettingValue(id, text, null, !string.IsNullOrEmpty(text), true, null));
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					values.Add(new ExternalSettingValue(id, null, ex.Message, false, true, null));
				}
			}
			return values.ToArray();
		}

		/// <summary>Raised when the provider calls one of its Notify* methods.</summary>
		public event Action? Changed {
			add => provider.Changed += value;
			remove => provider.Changed -= value;
		}

		/// <summary>Opens the provider's backing store (<see cref="ExternalSettingsProvider.OpenBackingStoreAsync"/>).</summary>
		public Task OpenBackingStoreAsync(Commands.IClientContext clientContext, CancellationToken cancellationToken)
			=> provider.OpenBackingStoreAsync(clientContext ?? throw new ArgumentNullException(nameof(clientContext)), cancellationToken);

		/// <summary>Runs item action <paramref name="actionIndex"/> of the list <paramref name="settingId"/> on the one item
		/// <paramref name="itemListText"/> holds (a one-item list as invariant text).</summary>
		public Task RunItemActionAsync(string settingId, int actionIndex, string itemListText, Commands.IClientContext clientContext, CancellationToken cancellationToken)
		{
			ExternalSetting setting = ExternalSetting.Flatten(configuration.Settings).Select(s => s.Setting).FirstOrDefault(s => s.Id == settingId)
				?? throw new ArgumentException($"{configuration.Id} has no setting {settingId}.", nameof(settingId));
			return setting.RunItemActionAsync(actionIndex, itemListText, clientContext, cancellationToken);
		}

		/// <summary>Whether item action <paramref name="actionIndex"/> of the list <paramref name="settingId"/> is available for the one
		/// item <paramref name="itemListText"/> holds; false for an unknown setting or action.</summary>
		public Task<bool> IsItemActionEnabledAsync(string settingId, int actionIndex, string itemListText, CancellationToken cancellationToken)
		{
			ExternalSetting? setting = ExternalSetting.Flatten(configuration.Settings).Select(s => s.Setting).FirstOrDefault(s => s.Id == settingId);
			return setting == null ? Task.FromResult(false) : setting.IsItemActionEnabledAsync(actionIndex, itemListText, cancellationToken);
		}

		/// <summary>Stores the changed values in order; the results of those that were not stored.</summary>
		public async Task<ExternalSettingWriteResult[]> WriteAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
		{
			if (values == null)
				throw new ArgumentNullException(nameof(values));
			var failures = new List<ExternalSettingWriteResult>();
			if (values.Count == 0)
				return failures.ToArray();
			await provider.SuspendAsync(cancellationToken).ConfigureAwait(false);
			try {
				await WriteEachAsync(values, failures, cancellationToken).ConfigureAwait(false);
			} finally {
				await provider.ResumeAsync(CancellationToken.None).ConfigureAwait(false);
			}
			return failures.ToArray();
		}

		async Task WriteEachAsync(IReadOnlyDictionary<string, string> values, List<ExternalSettingWriteResult> failures, CancellationToken cancellationToken)
		{
			foreach (KeyValuePair<string, string> pair in values) {
				ExternalSetting setting = ExternalSetting.Flatten(configuration.Settings).Select(s => s.Setting).FirstOrDefault(s => s.Id == pair.Key)
					?? throw new ArgumentException($"{configuration.Id} has no setting {pair.Key}.", nameof(values));
				if (setting.UnsupportedMessage != null) {
					failures.Add(new ExternalSettingWriteResult(setting.Id, Array.Empty<string>(), setting.UnsupportedMessage));
					continue;
				}
				try {
					// A value is checked against the entries the callback gives now.
					var (_, entriesError) = await setting.RefreshEntriesAsync(cancellationToken).ConfigureAwait(false);
					if (entriesError != null) {
						failures.Add(new ExternalSettingWriteResult(setting.Id, Array.Empty<string>(), entriesError));
						continue;
					}
					var (problems, result) = await setting.WriteAsync(pair.Value ?? string.Empty, cancellationToken).ConfigureAwait(false);
					if (problems.Count > 0 || result?.IsFailure == true)
						failures.Add(new ExternalSettingWriteResult(setting.Id, problems.Select(p => p.Text).ToArray(), result?.ErrorMessage));
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					failures.Add(new ExternalSettingWriteResult(setting.Id, Array.Empty<string>(), ex.Message));
				}
			}
		}
	}
}
