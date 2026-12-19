using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat.Providers;

/// <summary>Writes the model names of all agents in one form, "GPT-6.2 Sol", "Opus 5.5", "DeepSeek V4.1 Flash", and tells old versions from new.</summary>
internal static partial class ChatModelNames
{
	[GeneratedRegex(@"\d+(\.\d+)*", RegexOptions.CultureInvariant)]
	private static partial Regex Number();

	// A hyphen stays only in front of a version that belongs to the name: GPT-6.2, GLM-5.4.
	[GeneratedRegex(@"(?<=^[A-Z]+)-(?=\d)", RegexOptions.CultureInvariant)]
	private static partial Regex VersionHyphen();

	[GeneratedRegex(@"\s+\d{4}(?=\s|$)", RegexOptions.CultureInvariant)]
	private static partial Regex Snapshot();

	/// <param name="name">The name the CLI gives; some give the id again.</param>
	/// <param name="id">The model's id: a snapshot date that is not part of it is left out of the name.</param>
	public static string Format(string? name, string id)
	{
		string text = string.IsNullOrWhiteSpace(name) ? id : name.Trim();
		text = VersionHyphen().Replace(text, "\u0001").Replace('-', ' ').Replace('_', ' ').Replace(':', ' ').Replace('\u0001', '-');
		text = Snapshot().Replace(text, match => id.Contains(match.Value.Trim(), StringComparison.Ordinal) ? match.Value : "");
		return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
			.Select(word => char.IsAsciiLetterLower(word[0]) ? char.ToUpperInvariant(word[0]) + word[1..] : word));
	}

	/// <summary>Marks the newest version of each family as common: Opus 5.5, not Opus 5 as well.</summary>
	public static IReadOnlyList<ChatModelChoice> MarkNewest(IReadOnlyList<ChatModelChoice> models)
	{
		var newest = models.GroupBy(model => Family(model.Name).Name, StringComparer.OrdinalIgnoreCase)
			.Select(family => family.MaxBy(model => Family(model.Name).Version)!.Id)
			.ToHashSet(StringComparer.Ordinal);
		return models.Select(model => model with { IsCommon = newest.Contains(model.Id) }).ToArray();
	}

	static (string Name, Version Version) Family(string name)
	{
		var match = Number().Match(name);
		if (!match.Success)
			return (name, new Version(0, 0));
		string version = match.Value.Contains('.') ? match.Value : match.Value + ".0";
		return (name.Remove(match.Index, match.Length), Version.TryParse(version, out var parsed) ? parsed : new Version(0, 0));
	}

	/// <summary>How a reasoning effort is shown.</summary>
	public static string Effort(string id) => id switch {
		"none" => ChatStrings.Text("Effort.None"),
		"minimal" => ChatStrings.Text("Effort.Minimal"),
		"low" => ChatStrings.Text("Effort.Low"),
		"medium" => ChatStrings.Text("Effort.Medium"),
		"high" => ChatStrings.Text("Effort.High"),
		"xhigh" => ChatStrings.Text("Effort.XHigh"),
		"max" => ChatStrings.Text("Effort.Max"),
		_ => id.Length == 0 ? id : char.ToUpperInvariant(id[0]) + id[1..],
	};

	/// <summary>200000 as "200K context".</summary>
	public static string Context(long tokens)
		=> ChatStrings.Format("Context", tokens >= 1_000_000 ? (tokens / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "M" : tokens / 1000 + "K");
}
