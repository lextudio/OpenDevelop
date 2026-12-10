using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>
	/// When a setting is shown or can be changed on the options page (VS's SettingRule, for
	/// <see cref="Setting.VisibleWhen"/> and <see cref="Setting.EnabledWhen"/>). The page evaluates it against the values
	/// on the page as the user edits them, and against the stored values of settings it does not show. OpenDevelop has no
	/// UI contexts: <see cref="UIContext"/> rules see them as off.
	/// </summary>
	public sealed class SettingRule
	{
		readonly JsonObject node;

		SettingRule(JsonObject node)
		{
			this.node = node;
		}

		static SettingRule Make(string op, params (string Name, JsonNode? Value)[] members)
		{
			var node = new JsonObject { ["op"] = op };
			foreach (var (name, value) in members)
				node[name] = value;
			return new SettingRule(node);
		}

		static string Id(string settingFullId) => string.IsNullOrEmpty(settingFullId) ? throw new ArgumentException("A setting id is needed.", nameof(settingFullId)) : settingFullId;

		static string Pattern(string pattern)
		{
			_ = new Regex(pattern ?? throw new ArgumentNullException(nameof(pattern))); // fail early on a bad pattern
			return pattern;
		}

		/// <summary>The value as stored text: True/False, an invariant number, or the string itself.</summary>
		static string Text(object value) => value switch {
			null => throw new ArgumentNullException(nameof(value)),
			bool b => b ? "True" : "False",
			IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
			_ => value.ToString() ?? "",
		};

		/// <summary>True while the setting <paramref name="settingFullId"/> has <paramref name="value"/>.</summary>
		public static SettingRule Equal(string settingFullId, object value) => Make("equal", ("setting", Id(settingFullId)), ("value", Text(value)));

		public static SettingRule Equal<T>(Setting<T> setting, T value)
			=> Make("equal", ("setting", (setting ?? throw new ArgumentNullException(nameof(setting))).FullId), ("value", setting.Format(value)));

		public static SettingRule NotEqual(string settingFullId, object value) => Make("notEqual", ("setting", Id(settingFullId)), ("value", Text(value)));

		public static SettingRule NotEqual<T>(Setting<T> setting, T value)
			=> Make("notEqual", ("setting", (setting ?? throw new ArgumentNullException(nameof(setting))).FullId), ("value", setting.Format(value)));

		/// <summary>True while the setting's text matches the regular expression <paramref name="pattern"/>.</summary>
		public static SettingRule Matches(string settingFullId, string pattern) => Make("matches", ("setting", Id(settingFullId)), ("pattern", Pattern(pattern)));

		public static SettingRule Matches(Setting<string> setting, string pattern)
			=> Matches((setting ?? throw new ArgumentNullException(nameof(setting))).FullId, pattern);

		public static SettingRule EnvironmentVariableEqual(string name, string value) => Make("envEqual", ("name", Id(name)), ("value", value ?? ""));

		public static SettingRule EnvironmentVariableNotEqual(string name, string value) => Make("envNotEqual", ("name", Id(name)), ("value", value ?? ""));

		public static SettingRule EnvironmentVariableMatches(string name, string pattern) => Make("envMatches", ("name", Id(name)), ("pattern", Pattern(pattern)));

		/// <summary>True when the state of the feature flag <paramref name="name"/> (a <see cref="Settings.FeatureFlag"/>) is <paramref name="expectedValue"/>; a flag nobody declares is off.</summary>
		public static SettingRule FeatureFlag(string name, bool expectedValue) => Make("featureFlag", ("name", Id(name)), ("expected", expectedValue));

		/// <summary>True when the UI context's state is <paramref name="expectedValue"/>; OpenDevelop has none, so every context is inactive.</summary>
		public static SettingRule UIContext(Guid context, bool expectedValue) => Make("uiContext", ("name", context.ToString()), ("expected", expectedValue));

		public static SettingRule And(params SettingRule[] rules) => Combine("and", rules);

		public static SettingRule Or(params SettingRule[] rules) => Combine("or", rules);

		public static SettingRule operator &(SettingRule left, SettingRule right) => And(left, right);

		public static SettingRule operator |(SettingRule left, SettingRule right) => Or(left, right);

		static SettingRule Combine(string op, SettingRule[] rules)
		{
			if (rules == null || rules.Length == 0 || rules.Any(r => r == null))
				throw new ArgumentException("A combined rule needs at least one rule.", nameof(rules));
			return Make(op, ("rules", new JsonArray(rules.Select(r => (JsonNode)r.node.DeepClone()).ToArray())));
		}

		/// <summary>The rule as JSON, as the extension's manifest carries it to the options page.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public string ToJson() => node.ToJsonString();

		/// <summary>A rule from <see cref="ToJson"/>; throws on text that is not one.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public static SettingRule FromJson(string json)
		{
			JsonNode? parsed = JsonNode.Parse(json ?? throw new ArgumentNullException(nameof(json)));
			return new SettingRule(parsed as JsonObject ?? throw new FormatException("A setting rule is a JSON object."));
		}

		/// <summary>
		/// Whether the rule holds, given each setting's current value as stored text (<paramref name="settingValue"/>, null
		/// for an unknown setting) and the environment (<paramref name="environmentVariable"/>). Values compare as numbers when
		/// both are numbers, as booleans ignoring case, and otherwise exactly. An unknown rule holds.
		/// </summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public bool Evaluate(Func<string, string?> settingValue, Func<string, string?> environmentVariable)
		{
			if (settingValue == null)
				throw new ArgumentNullException(nameof(settingValue));
			if (environmentVariable == null)
				throw new ArgumentNullException(nameof(environmentVariable));
			return Evaluate(node, settingValue, environmentVariable);
		}

		static bool Evaluate(JsonObject rule, Func<string, string?> settingValue, Func<string, string?> environmentVariable)
		{
			string? S(string name) => rule[name]?.GetValue<string>();
			switch (S("op")) {
				case "equal":
					return Same(settingValue(S("setting")!), S("value"));
				case "notEqual":
					return !Same(settingValue(S("setting")!), S("value"));
				case "matches":
					return settingValue(S("setting")!) is { } text && Regex.IsMatch(text, S("pattern")!);
				case "envEqual":
					return (environmentVariable(S("name")!) ?? "") == S("value");
				case "envNotEqual":
					return (environmentVariable(S("name")!) ?? "") != S("value");
				case "envMatches":
					return Regex.IsMatch(environmentVariable(S("name")!) ?? "", S("pattern")!);
				case "featureFlag":
					// A flag's state is stored as a setting of its name.
					return rule["expected"]?.GetValue<bool>() == Settings.FeatureFlag.IsOn(settingValue(S("name")!));
				case "uiContext":
					return rule["expected"]?.GetValue<bool>() == false;
				case "and":
					return Children(rule).All(r => Evaluate(r, settingValue, environmentVariable));
				case "or":
					return Children(rule).Any(r => Evaluate(r, settingValue, environmentVariable));
				default:
					return true;
			}
		}

		static IEnumerable<JsonObject> Children(JsonObject rule) => (rule["rules"] as JsonArray ?? new JsonArray()).OfType<JsonObject>();

		static bool Same(string? actual, string? expected)
		{
			if (actual == null || expected == null)
				return actual == expected;
			if (decimal.TryParse(actual, NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out decimal a)
				&& decimal.TryParse(expected, NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out decimal b))
				return a == b;
			if (bool.TryParse(actual, out bool x) && bool.TryParse(expected, out bool y))
				return x == y;
			return string.Equals(actual, expected, StringComparison.Ordinal);
		}

		public override string ToString() => ToJson();
	}

	/// <summary>How a <see cref="SettingMessage"/> is shown (VS's SettingMessageSeverity): as information, a warning or an error.</summary>
	public readonly record struct SettingMessageSeverity(string Name)
	{
		public static SettingMessageSeverity Info { get; } = new("info");
		public static SettingMessageSeverity Warning { get; } = new("warning");
		public static SettingMessageSeverity Error { get; } = new("error");

		public static implicit operator string(SettingMessageSeverity severity) => severity.Name ?? "info";

		public override string ToString() => Name ?? "info";
	}

	/// <summary>
	/// A note the options page shows under a setting (VS's SettingMessage), while its <see cref="VisibleWhen"/> rule holds
	/// and the setting itself is shown. It does not stop the page from saving.
	/// </summary>
	public sealed class SettingMessage
	{
		public SettingMessage(string text)
		{
			Text = text ?? throw new ArgumentNullException(nameof(text));
		}

		/// <summary>The text; "%Key%" is localized as a setting's display name is.</summary>
		public string Text { get; }

		public SettingMessageSeverity Severity { get; init; } = SettingMessageSeverity.Info;

		/// <summary>When the message is shown; null for always.</summary>
		public SettingRule? VisibleWhen { get; init; }
	}
}

namespace OpenDevelop.Extensibility.Settings
{
	/// <summary>
	/// When an item property of an <see cref="Setting.ObjectArray"/> setting can be edited (VS's ArraySettingItemPropertyRule):
	/// the same conditions as <see cref="SettingRule"/>, where an id that names a property of the same item reads that item's
	/// value and any other id reads the setting with that full id.
	/// </summary>
	public sealed class ArraySettingItemPropertyRule
	{
		readonly SettingRule rule;

		ArraySettingItemPropertyRule(SettingRule rule) => this.rule = rule;

		/// <summary>True while the item property or setting <paramref name="id"/> has <paramref name="value"/>.</summary>
		public static ArraySettingItemPropertyRule Equal(string id, object value) => new(SettingRule.Equal(id, value));

		public static ArraySettingItemPropertyRule Equal<T>(Setting<T> setting, T value) => new(SettingRule.Equal(setting, value));

		public static ArraySettingItemPropertyRule NotEqual(string id, object value) => new(SettingRule.NotEqual(id, value));

		public static ArraySettingItemPropertyRule NotEqual<T>(Setting<T> setting, T value) => new(SettingRule.NotEqual(setting, value));

		public static ArraySettingItemPropertyRule Matches(string id, string pattern) => new(SettingRule.Matches(id, pattern));

		public static ArraySettingItemPropertyRule Matches(Setting<string> setting, string pattern) => new(SettingRule.Matches(setting, pattern));

		public static ArraySettingItemPropertyRule EnvironmentVariableEqual(string name, string value) => new(SettingRule.EnvironmentVariableEqual(name, value));

		public static ArraySettingItemPropertyRule EnvironmentVariableNotEqual(string name, string value) => new(SettingRule.EnvironmentVariableNotEqual(name, value));

		public static ArraySettingItemPropertyRule EnvironmentVariableMatches(string name, string pattern) => new(SettingRule.EnvironmentVariableMatches(name, pattern));

		/// <inheritdoc cref="SettingRule.FeatureFlag"/>
		public static ArraySettingItemPropertyRule FeatureFlag(string name, bool expectedValue) => new(SettingRule.FeatureFlag(name, expectedValue));

		/// <inheritdoc cref="SettingRule.UIContext"/>
		public static ArraySettingItemPropertyRule UIContext(Guid context, bool expectedValue) => new(SettingRule.UIContext(context, expectedValue));

		public static ArraySettingItemPropertyRule And(params ArraySettingItemPropertyRule[] rules) => new(SettingRule.And(Unwrap(rules)));

		public static ArraySettingItemPropertyRule Or(params ArraySettingItemPropertyRule[] rules) => new(SettingRule.Or(Unwrap(rules)));

		public static ArraySettingItemPropertyRule operator &(ArraySettingItemPropertyRule left, ArraySettingItemPropertyRule right) => And(left, right);

		public static ArraySettingItemPropertyRule operator |(ArraySettingItemPropertyRule left, ArraySettingItemPropertyRule right) => Or(left, right);

		static SettingRule[] Unwrap(ArraySettingItemPropertyRule[] rules)
		{
			if (rules == null || rules.Length == 0 || rules.Any(r => r == null))
				throw new ArgumentException("A combined rule needs at least one rule.", nameof(rules));
			return rules.Select(r => r.rule).ToArray();
		}

		/// <summary>The rule as JSON, in the same form as <see cref="SettingRule.ToJson"/>.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public string ToJson() => rule.ToJson();

		/// <summary>A rule from <see cref="ToJson"/>; throws on text that is not one.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public static ArraySettingItemPropertyRule FromJson(string json) => new(SettingRule.FromJson(json));

		/// <summary>Whether the rule holds; <paramref name="value"/> gives an item property's or a setting's value as stored text.</summary>
		[Experimental(ExtensibilityContract.HostDiagnosticId, UrlFormat = ExtensibilityContract.ExperimentalUrl)]
		public bool Evaluate(Func<string, string?> value, Func<string, string?> environmentVariable) => rule.Evaluate(value, environmentVariable);

		public override string ToString() => ToJson();
	}

	/// <summary>A note on an item property of an ObjectArray setting (VS's ArraySettingItemPropertyMessage), shown for an item
	/// while its <see cref="VisibleWhen"/> rule holds for that item.</summary>
	public sealed class ArraySettingItemPropertyMessage
	{
		public ArraySettingItemPropertyMessage(string text)
		{
			Text = text ?? throw new ArgumentNullException(nameof(text));
		}

		public string Text { get; }

		public SettingMessageSeverity Severity { get; init; } = SettingMessageSeverity.Info;

		/// <summary>When the note is shown; null for always.</summary>
		public ArraySettingItemPropertyRule? VisibleWhen { get; init; }
	}
}
