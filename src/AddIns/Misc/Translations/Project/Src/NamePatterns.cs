using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ICSharpCode.Translations;

/// <summary>
/// The names of texts that a translation project puts forward for a first round (its property <see cref="StartHereProperty"/>): a
/// list separated with ";", in which "*" stands for any characters and "!" before a pattern takes its names out again.
/// </summary>
public sealed class NamePatterns
{
	public const string StartHereProperty = "StartHere";

	readonly List<Regex> included, excluded;

	public NamePatterns(string? list)
	{
		var patterns = (list ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToLookup(p => p[0] == '!');
		included = patterns[false].Select(ToRegex).ToList();
		excluded = patterns[true].Select(p => ToRegex(p[1..])).ToList();

		static Regex ToRegex(string pattern) => new("^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.CultureInvariant);
	}

	public bool IsEmpty => included.Count == 0;
	public bool Matches(string name) => included.Any(p => p.IsMatch(name)) && !excluded.Any(p => p.IsMatch(name));
}
