using System;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using ICSharpCode.Core;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Evaluates <see cref="ActivationConstraint.ClientContext"/> constraints, which the OpenDevelop.Extensibility build
	/// writes into an extension's manifest as
	/// <c>&lt;Condition name="ExtensionClientContext" key="Shell.ActiveEditorFileName" pattern="\.cs$"/&gt;</c>.
	/// The key's current value must match the pattern (case-insensitive); an unknown key never matches.
	/// </summary>
	public sealed class ExtensionClientContextConditionEvaluator : IConditionEvaluator
	{
		static readonly ConcurrentDictionary<string, Regex> patterns = new ConcurrentDictionary<string, Regex>(StringComparer.Ordinal);

		public bool IsValid(object parameter, Condition condition)
		{
			return Matches(condition.Properties["key"], condition.Properties["pattern"], GetValue);
		}

		/// <summary>The current value of a client context key, or null when the key is unknown.</summary>
		static string GetValue(string key)
		{
			switch (key) {
				case ClientContextKey.Shell.ActiveEditorFileName:
					return SD.Workbench?.ActiveViewContent?.PrimaryFileName?.ToString() ?? string.Empty;
				default:
					return null;
			}
		}

		public static bool Matches(string key, string pattern, Func<string, string> valueOf)
		{
			if (string.IsNullOrEmpty(key) || pattern == null)
				return false;
			string value = valueOf(key);
			if (value == null)
				return false;
			Regex regex = patterns.GetOrAdd(pattern, p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
			return regex.IsMatch(value);
		}
	}
}
