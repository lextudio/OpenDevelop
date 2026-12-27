using System;
using System.Text.RegularExpressions;

namespace ICSharpCode.GitHubAddIn.Services;

/// <summary>A repository at GitHub and maybe a branch, as the user names them.</summary>
public sealed partial record RepositoryAddress(string Owner, string Name, string? Branch = null)
{
	/// <summary>"owner/name", the address of the repository's page or of one of its branches, or what git clone takes.</summary>
	/// <returns>Null when it is none of these.</returns>
	public static RepositoryAddress? Parse(string? text)
	{
		Match match = Pattern().Match(text?.Trim() ?? "");
		if (!match.Success)
			return null;
		string owner = match.Groups["owner"].Value, name = match.Groups["name"].Value;
		if (name is "." or ".." || owner is "." or "..")
			return null;
		string? branch = match.Groups["branch"] is { Success: true, Value: { Length: > 0 } value } ? Uri.UnescapeDataString(value) : null;
		return branch?.StartsWith('-') == true ? null : new(owner, name, branch);
	}

	public string FullName => Owner + "/" + Name;

	public string CloneAddress => $"https://github.com/{Owner}/{Name}";

	// An owner or a name with a hyphen at its beginning, which git could take for an option, does not exist.
	[GeneratedRegex(@"^(?:(?:https?://)?(?:www\.)?github\.com/|(?:ssh://)?git@github\.com[:/])?(?<owner>[A-Za-z0-9][\w-]*)/(?<name>[\w.][\w.-]*?)(?:\.git)?(?:/tree/(?<branch>[^?#\s]+?))?/?(?:[?#]\S*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex Pattern();
}
