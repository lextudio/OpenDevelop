using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.LanguageServices;

/// <summary>Texts of the language services in the user's language.</summary>
static class ResourceText
{
	/// <summary>A string resource, or the English text where there are no resources (a unit test, a tool).</summary>
	public static string Get(string resource, string english)
	{
		try {
			return ResourceService.GetString(resource) ?? english;
		} catch (ResourceNotFoundException) {
			return english;
		}
	}
}
