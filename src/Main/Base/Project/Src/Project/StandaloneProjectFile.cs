#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Project files that use no SDK and import nothing, such as a translation project (<c>.transproj</c>): they have the targets that
	/// they define themselves, so there is nothing to restore for them. Every project that .NET or Visual Studio builds imports something.
	/// The SDK of translation projects counts as nothing: it has no packages, and what it builds is no program.
	/// </summary>
	static class StandaloneProjectFile
	{
		const string TranslationSdk = "LeXtudio.Translation.Sdk";

		/// <summary>False also for a file that cannot be read.</summary>
		public static bool Is(string fileName)
		{
			try {
				return XDocument.Load(fileName).Root is { Name.LocalName: "Project" } root && IsTranslationSdkOrNone(root.Attribute("Sdk"))
					&& root.Descendants().All(element => element.Name.LocalName switch {
						"Sdk" => element.Attribute("Name") is { } name && IsTranslationSdkOrNone(name),
						// By its name, or by the path of its files in a repository that has the SDK's sources.
						"Import" => element.Attribute("Sdk") is { } sdk ? IsTranslationSdkOrNone(sdk)
							: ((string?)element.Attribute("Project") ?? "").Replace('\\', '/').Contains("/" + TranslationSdk + "/Sdk/Sdk.", StringComparison.OrdinalIgnoreCase),
						_ => true
					});
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException) {
				return false;
			}
		}

		/// <summary>A name may have a version: <c>LeXtudio.Translation.Sdk/0.1.0</c>. Several names, with ";" between them, are more than this SDK.</summary>
		static bool IsTranslationSdkOrNone(XAttribute? sdk)
			=> sdk == null || !sdk.Value.Contains(';') && sdk.Value.Split('/')[0].Trim().Equals(TranslationSdk, StringComparison.OrdinalIgnoreCase);
	}
}
