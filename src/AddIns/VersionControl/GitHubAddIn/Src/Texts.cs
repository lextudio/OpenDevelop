using ICSharpCode.Core;

namespace ICSharpCode.GitHubAddIn;

static class Texts
{
	/// <summary>A text of the user interface, in the user's language.</summary>
	public static string Get(string key) => StringParser.Parse("${res:GitHub." + key + "}");

	public static string Get(string key, object value) => string.Format(Get(key), value);
}
