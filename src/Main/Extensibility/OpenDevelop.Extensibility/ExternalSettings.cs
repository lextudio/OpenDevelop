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
	public class ExternalSettingOperationResult
	{
		private protected ExternalSettingOperationResult(string? errorMessage, ExternalSettingsErrorScope scope, bool isTransient)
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
	public sealed class ExternalSettingOperationResult<T> : ExternalSettingOperationResult
	{
		ExternalSettingOperationResult(T value, ExternalSettingAvailability? availability, string? errorMessage, ExternalSettingsErrorScope scope, bool isTransient)
			: base(errorMessage, scope, isTransient)
		{
			Value = value;
			Availability = availability ?? ExternalSettingAvailability.Available;
		}

		/// <summary>The value read; the type's default on failure.</summary>
		public T Value { get; }

		public ExternalSettingAvailability Availability { get; }

		public static ExternalSettingOperationResult<T> Success(T value, ExternalSettingAvailability? availability = null) => new(value, availability, null, ExternalSettingsErrorScope.Setting, false);

		public static new ExternalSettingOperationResult<T> Failure(string errorMessage, ExternalSettingsErrorScope scope = ExternalSettingsErrorScope.Setting, bool isTransient = false)
			=> new(default!, null, string.IsNullOrEmpty(errorMessage) ? throw new ArgumentException("A failure needs a message.", nameof(errorMessage)) : errorMessage, scope, isTransient);

		public static implicit operator ExternalSettingOperationResult<T>(T value) => Success(value);

		/// <summary>The same result with the value boxed.</summary>
		public ExternalSettingOperationResult<object?> ToUntyped()
			=> IsSuccess ? ExternalSettingOperationResult<object?>.Success(Value, Availability) : ExternalSettingOperationResult<object?>.Failure(ErrorMessage!, Scope, IsTransient);
	}

	/// <summary>
	/// A setting whose value lives in the extension's own store, not the IDE's (VS's ExternalSetting): the options page asks
	/// the <see cref="ExternalSettingsProvider"/> for the value when it opens and hands the new value back when it is saved.
	/// </summary>
	public abstract class ExternalSetting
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

		public Uri? HelpUri { get; set; }

		/// <summary>When the options page shows the setting; null for always. Rules name other settings of the provider by their id.</summary>
		public SettingRule? VisibleWhen { get; set; }

		/// <summary>When the options page lets the user change the setting; null for always.</summary>
		public SettingRule? EnabledWhen { get; set; }

		/// <summary>Notes the options page shows under the setting.</summary>
		public SettingMessage[] Messages { get; set; } = Array.Empty<SettingMessage>();

		/// <summary>The value's kind, as VS names it: boolean, string, integer, number or enum.</summary>
		public abstract string Type { get; }

		/// <summary>The value as invariant text, as the IDE's own settings store it.</summary>
		internal abstract Task<(string? Value, ExternalSettingOperationResult Result, ExternalSettingAvailability Availability)> ReadAsync(CancellationToken cancellationToken);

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

			private protected abstract string Format(T value);

			/// <summary>The value of invariant text, or null with the reason it is not one.</summary>
			private protected abstract (T Value, string? Problem) Parse(string text);

			internal override async Task<(string? Value, ExternalSettingOperationResult Result, ExternalSettingAvailability Availability)> ReadAsync(CancellationToken cancellationToken)
			{
				if (GetValue == null)
					return (null, ExternalSettingOperationResult.Failure($"{Id} has no GetValue."), ExternalSettingAvailability.Available);
				ExternalSettingOperationResult<T> result = await GetValue(Id, cancellationToken).ConfigureAwait(false)
					?? ExternalSettingOperationResult<T>.Failure($"{Id}'s GetValue returned null.");
				ExternalSettingAvailability availability = result.Availability;
				if (SetValue == null && availability.IsEnabled)
					availability = new ExternalSettingAvailability(availability.IsVisible, false, availability.DisabledMessage);
				return (result.IsSuccess ? Format(result.Value) : null, result, availability);
			}

			internal override async Task<(IReadOnlyList<SettingMessage> Problems, ExternalSettingOperationResult? Result)> WriteAsync(string value, CancellationToken cancellationToken)
			{
				var (parsed, problem) = Parse(value);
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
				ExternalSettingOperationResult result = await SetValue(parsed, Id, cancellationToken).ConfigureAwait(false)
					?? ExternalSettingOperationResult.Failure($"{Id}'s SetValue returned null.");
				return (Array.Empty<SettingMessage>(), result);
			}
		}

		public sealed class Boolean : Setting<bool>
		{
			public Boolean(string id, string displayName) : base(id, displayName) { }

			public override string Type => "boolean";

			private protected override string Format(bool value) => value ? "True" : "False";

			private protected override (bool Value, string? Problem) Parse(string text)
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

			private protected override string Format(string value) => value ?? string.Empty;

			private protected override (string Value, string? Problem) Parse(string text)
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

			private protected override string Format(int value) => value.ToString(CultureInfo.InvariantCulture);

			private protected override (int Value, string? Problem) Parse(string text)
				=> int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && !(value < Minimum) && !(value > Maximum)
					? (value, null) : (0, $"\"{text}\" is not a whole number from {Minimum?.ToString(CultureInfo.InvariantCulture) ?? "any"} to {Maximum?.ToString(CultureInfo.InvariantCulture) ?? "any"}");
		}

		public sealed class Decimal : Setting<decimal>
		{
			public Decimal(string id, string displayName) : base(id, displayName) { }

			public override string Type => "number";

			public decimal? Minimum { get; set; }

			public decimal? Maximum { get; set; }

			private protected override string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture);

			private protected override (decimal Value, string? Problem) Parse(string text)
				=> decimal.TryParse(text, NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out decimal value) && !(value < Minimum) && !(value > Maximum)
					? (value, null) : (0, $"\"{text}\" is not a number from {Minimum?.ToString(CultureInfo.InvariantCulture) ?? "any"} to {Maximum?.ToString(CultureInfo.InvariantCulture) ?? "any"}");
		}

		/// <summary>One of a fixed list of entries, stored by entry id.</summary>
		public sealed class Enum : Setting<string>
		{
			public Enum(string id, string displayName, EnumSettingEntry[] entries) : base(id, displayName)
			{
				if (entries == null || entries.Length == 0 || entries.Any(e => e == null))
					throw new ArgumentException("An enum setting needs entries.", nameof(entries));
				Entries = entries.ToArray();
			}

			public override string Type => "enum";

			public IReadOnlyList<EnumSettingEntry> Entries { get; }

			private protected override string Format(string value) => value ?? string.Empty;

			private protected override (string Value, string? Problem) Parse(string text)
				=> Entries.Any(e => e.Id == text) ? (text, null) : (text, $"\"{text}\" is not one of {string.Join(", ", Entries.Select(e => e.Id))}");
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
			var duplicate = settings.GroupBy(s => s?.Id).FirstOrDefault(g => g.Count() > 1);
			if (settings.Any(s => s == null) || duplicate != null)
				throw new ArgumentException("The settings must be distinct and not null" + (duplicate != null ? ": " + duplicate.Key : "."), nameof(settings));
		}

		public string Id { get; }

		/// <summary>The id with its categories' ids, dotted.</summary>
		public string FullId => ParentCategory == null ? Id : ParentCategory.FullId + "." + Id;

		/// <summary>The options page's title.</summary>
		public string DisplayName { get; }

		public SettingCategory? ParentCategory { get; }

		public ExternalSetting[] Settings { get; }

		public string? Description { get; set; }

		/// <summary>Where the values are kept, shown on the page (for example ".editorconfig").</summary>
		public string? BackingStoreDescription { get; set; }

		public string[] SearchKeywords { get; set; } = Array.Empty<string>();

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
	}

	/// <summary>One external setting's value as the options page receives it.</summary>
	public sealed record ExternalSettingValue(string Id, string? Value, string? ErrorMessage, bool IsVisible, bool IsEnabled, string? DisabledMessage);

	/// <summary>Why an external setting value was not stored: the messages that refused it, or the provider's error.</summary>
	public sealed record ExternalSettingWriteResult(string Id, string[] Problems, string? ErrorMessage);

	/// <summary>Reads and writes a provider's external settings for the options page (the extension side of the page).</summary>
	public sealed class ExternalSettingsHost
	{
		readonly ExternalSettingsProviderConfiguration configuration;

		public ExternalSettingsHost(ExternalSettingsProvider provider)
		{
			if (provider == null)
				throw new ArgumentNullException(nameof(provider));
			configuration = provider.ExternalSettingsProviderConfiguration ?? throw new InvalidOperationException(provider.GetType() + ".ExternalSettingsProviderConfiguration returned null.");
		}

		/// <summary>Every setting's value, in declaration order; a failing setting carries its error instead.</summary>
		public async Task<ExternalSettingValue[]> ReadAsync(CancellationToken cancellationToken)
		{
			var values = new List<ExternalSettingValue>();
			foreach (ExternalSetting setting in configuration.Settings) {
				try {
					var (value, result, availability) = await setting.ReadAsync(cancellationToken).ConfigureAwait(false);
					values.Add(new ExternalSettingValue(setting.Id, value, result.ErrorMessage, availability.IsVisible, availability.IsEnabled, availability.DisabledMessage));
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					values.Add(new ExternalSettingValue(setting.Id, null, ex.Message, true, false, null));
				}
			}
			return values.ToArray();
		}

		/// <summary>Stores the changed values in order; the results of those that were not stored.</summary>
		public async Task<ExternalSettingWriteResult[]> WriteAsync(IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
		{
			if (values == null)
				throw new ArgumentNullException(nameof(values));
			var failures = new List<ExternalSettingWriteResult>();
			foreach (KeyValuePair<string, string> pair in values) {
				ExternalSetting setting = configuration.Settings.FirstOrDefault(s => s.Id == pair.Key)
					?? throw new ArgumentException($"{configuration.Id} has no setting {pair.Key}.", nameof(values));
				try {
					var (problems, result) = await setting.WriteAsync(pair.Value ?? string.Empty, cancellationToken).ConfigureAwait(false);
					if (problems.Count > 0 || result?.IsFailure == true)
						failures.Add(new ExternalSettingWriteResult(setting.Id, problems.Select(p => p.Text).ToArray(), result?.ErrorMessage));
				} catch (Exception ex) when (ex is not OperationCanceledException) {
					failures.Add(new ExternalSettingWriteResult(setting.Id, Array.Empty<string>(), ex.Message));
				}
			}
			return failures.ToArray();
		}
	}
}
