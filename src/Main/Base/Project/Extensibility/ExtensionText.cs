using System.Text.RegularExpressions;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// VisualStudio.Extensibility's localized strings at run time: a text that is a whole "%Key%" (a tool window title,
	/// a prompt message, a progress or output channel name, a diagnostic message) is the extension's string resource
	/// Key, read from its .vsextension/string-resources.json. The manifest generator maps the same form in configurations
	/// to ${res:Key} at build time.
	/// </summary>
	public static class ExtensionText
	{
		static readonly Regex ResourceKey = new(@"^%([^%\s]+)%$", RegexOptions.CultureInvariant);

		/// <summary>The string resource a whole "%Key%" names; any other text, or a key without a resource, unchanged.</summary>
		public static string Localize(string text)
		{
			if (string.IsNullOrEmpty(text))
				return text;
			var match = ResourceKey.Match(text);
			if (!match.Success)
				return text;
			try {
				return ResourceService.GetString(match.Groups[1].Value);
			} catch (ResourceNotFoundException) {
				return text;
			}
		}

		/// <summary>A whole "%Key%" as the ${res:Key} reference a window parses when it shows it; any other text unchanged.</summary>
		public static string ToResourceReference(string text)
		{
			if (string.IsNullOrEmpty(text))
				return text;
			var match = ResourceKey.Match(text);
			return match.Success ? "${res:" + match.Groups[1].Value + "}" : text;
		}
	}
}
