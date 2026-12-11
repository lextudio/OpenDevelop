// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.SharpDevelop.NuGet
{
	/// <summary>Edits the PackageVersion items of a Central Package Management <c>Directory.Packages.props</c>.</summary>
	public static class CentralPackageVersionsFile
	{
		/// <summary>A PackageVersion declaration, retaining its item or containing-group condition.</summary>
		public sealed class Entry
		{
			public Entry(string id, string version, string condition) { Id = id; Version = version; Condition = condition; }
			public string Id { get; }
			public string Version { get; }
			public string Condition { get; }
			public bool IsConditional => !string.IsNullOrWhiteSpace(Condition);
		}

		/// <summary>Reads every valid declaration; callers must evaluate conditions against a project before editing.</summary>
		public static System.Collections.Generic.IReadOnlyList<Entry> ReadEntries(string propsFile)
		{
			XDocument document = XDocument.Load(propsFile);
			return document.Descendants().Where(e => e.Name.LocalName == "PackageVersion")
				.Select(e => new {
					Id = (string)e.Attribute("Include") ?? (string)e.Attribute("Update"),
					Version = VersionOf(e),
					Condition = ConditionOf(e)
				})
				.Where(e => !string.IsNullOrEmpty(e.Id) && !string.IsNullOrEmpty(e.Version))
				.Select(e => new Entry(e.Id, e.Version, e.Condition)).ToArray();
		}

		// <PackageVersion Version="1.0"/> and <PackageVersion><Version>1.0</Version></PackageVersion> are both valid MSBuild.
		static string VersionOf(XElement element)
			=> (string)element.Attribute("Version") ?? element.Elements().FirstOrDefault(child => child.Name.LocalName == "Version")?.Value;

		/// <summary>Whether a declaration of the package depends on a condition; <see cref="Set"/> refuses such a package.</summary>
		public static bool HasConditionalDeclaration(string propsFile, string packageId)
			=> XDocument.Load(propsFile).Descendants().Any(e => e.Name.LocalName == "PackageVersion"
				&& string.Equals((string)e.Attribute("Include") ?? (string)e.Attribute("Update"), packageId, StringComparison.OrdinalIgnoreCase)
				&& !string.IsNullOrWhiteSpace(ConditionOf(e)));

		static string ConditionOf(XElement element)
		{
			string group = element.Parent?.Name.LocalName == "ItemGroup" ? (string)element.Parent.Attribute("Condition") : null;
			string item = (string)element.Attribute("Condition");
			if (string.IsNullOrWhiteSpace(group)) return item ?? string.Empty;
			if (string.IsNullOrWhiteSpace(item)) return group;
			// Both conditions are cumulative in MSBuild. Keep a stable combined display/key rather
			// than pretending the item condition replaces the containing group's condition.
			return "(" + group + ") And (" + item + ")";
		}
		/// <summary>
		/// The versions an unconditional <c>PackageVersion</c> entry gives each package id (ids compare
		/// ignoring case). Entries in conditional item groups are skipped, as in <see cref="Set"/>.
		/// </summary>
		public static System.Collections.Generic.Dictionary<string, string> Read(string propsFile)
		{
			var versions = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			XDocument document = XDocument.Load(propsFile);
			foreach (XElement element in document.Descendants().Where(e => e.Name.LocalName == "PackageVersion")) {
				if (element.Attribute("Condition") != null || element.Parent?.Attribute("Condition") != null) {
					continue;
				}
				string id = (string)element.Attribute("Include") ?? (string)element.Attribute("Update");
				string version = (string)element.Attribute("Version");
				if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(version) && !versions.ContainsKey(id)) {
					versions[id] = version;
				}
			}
			return versions;
		}

		/// <summary>
		/// Sets or adds an unconditional <c>&lt;PackageVersion Include="id" Version="version" /&gt;</c>, keeping
		/// the file's layout. It refuses an id that already has any conditional declaration: adding or updating
		/// a default pin would otherwise silently change target-framework-specific resolution.
		/// </summary>
		public static void Set(string propsFile, string packageId, string version)
		{
			// Independent of how (or whether) the version is spelled: any conditional declaration of this id blocks the edit.
			if (HasConditionalDeclaration(propsFile, packageId)) {
				throw new InvalidOperationException("The package has conditional PackageVersion entries. Select the target condition before changing its version.");
			}
			SetCore(propsFile, packageId, version, condition: null, addWhenMissing: true);
		}

		/// <summary>
		/// Changes one existing conditional declaration. The condition must be the exact condition on the
		/// <c>PackageVersion</c> or its containing <c>ItemGroup</c>; this deliberately never creates a
		/// conditional pin, because choosing a condition is a caller/UI decision rather than an install default.
		/// </summary>
		public static void SetConditional(string propsFile, string packageId, string condition, string version)
		{
			if (string.IsNullOrWhiteSpace(condition)) throw new ArgumentException("A conditional package version needs its condition.", nameof(condition));
			SetCore(propsFile, packageId, version, condition, addWhenMissing: false);
		}

		static void SetCore(string propsFile, string packageId, string version, string condition, bool addWhenMissing)
		{
			// Remember how the file was written: XDocument.Save would add an XML declaration, drop a
			// byte-order mark and turn CRLF into LF, so the edit would show up as a rewrite of the whole file.
			byte[] original = File.ReadAllBytes(propsFile);
			bool hasBom = original.Length >= 3 && original[0] == 0xEF && original[1] == 0xBB && original[2] == 0xBF;
			bool usesCrLf = Encoding.UTF8.GetString(original).Contains("\r\n");
			XDocument document = XDocument.Load(propsFile, LoadOptions.PreserveWhitespace);
			XElement root = document.Root;
			XNamespace ns = root.Name.Namespace;

			Func<XElement, string> entryCondition = ConditionOf;
			Func<XElement, bool> isTarget = element =>
				string.Equals(entryCondition(element), condition ?? string.Empty, StringComparison.Ordinal);

			XElement existing = root.Descendants(ns + "PackageVersion").FirstOrDefault(element =>
				isTarget(element)
				&& string.Equals((string)element.Attribute("Include") ?? (string)element.Attribute("Update"), packageId, StringComparison.OrdinalIgnoreCase));
			if (existing != null) {
				XElement versionChild = existing.Elements().FirstOrDefault(child => child.Name.LocalName == "Version");
				if (versionChild != null && existing.Attribute("Version") == null)
					versionChild.Value = version;
				else
					existing.SetAttributeValue("Version", version);
			} else if (!addWhenMissing) {
				throw new InvalidOperationException("The conditional PackageVersion entry was not found.");
			} else {
				var added = new XElement(ns + "PackageVersion", new XAttribute("Include", packageId), new XAttribute("Version", version));
				XElement last = root.Descendants(ns + "PackageVersion").LastOrDefault(isTarget);
				if (last != null) {
					// Same indentation as the previous entry.
					string indent = (last.PreviousNode as XText)?.Value ?? Environment.NewLine + "    ";
					last.AddAfterSelf(new XText(indent), added);
				} else {
					root.Add(new XText(Environment.NewLine + "  "), new XElement(ns + "ItemGroup", new XText(Environment.NewLine + "    "), added, new XText(Environment.NewLine + "  ")), new XText(Environment.NewLine));
				}
			}
			var settings = new XmlWriterSettings {
				OmitXmlDeclaration = document.Declaration == null,
				Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom),
				NewLineHandling = NewLineHandling.Replace,
				NewLineChars = usesCrLf ? "\r\n" : "\n",
			};
			using (XmlWriter writer = XmlWriter.Create(propsFile, settings)) {
				document.Save(writer);
			}
		}
	}
}
