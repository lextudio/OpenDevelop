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
	/// </summary>
	static class StandaloneProjectFile
	{
		/// <summary>False also for a file that cannot be read.</summary>
		public static bool Is(string fileName)
		{
			try {
				return XDocument.Load(fileName).Root is { Name.LocalName: "Project" } root && root.Attribute("Sdk") == null
					&& !root.Descendants().Any(element => element.Name.LocalName is "Import" or "Sdk");
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException) {
				return false;
			}
		}
	}
}
