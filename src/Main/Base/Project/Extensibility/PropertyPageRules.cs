using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// Reads the property pages of a project from MSBuild XAML rule files (<c>http://schemas.microsoft.com/build/2009/properties</c>),
	/// the format VS uses. The .NET SDK does not ship the rules of VS's own pages, so the IDE has its own in
	/// <c>data/projectrules</c>, which describe the properties its Project Options pages edit; a project adds the
	/// <c>PropertyPageSchema</c> items whose <c>Context</c> includes <c>Project</c>.
	/// </summary>
	public static class PropertyPageRules
	{
		const string Namespace = "http://schemas.microsoft.com/build/2009/properties";

		static readonly ConcurrentDictionary<string, (DateTime Written, PropertyPageSnapshot Page)> cache = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>The project's pages, ordered; the IDE's own come first when two have the same name.</summary>
		public static PropertyPageSnapshot[] For(IProject project)
		{
			var files = new List<string>();
			if (project is MSBuildBasedProject) {
				string directory = Path.Combine(SD.PropertyService.DataDirectory, "projectrules");
				if (Directory.Exists(directory))
					files.AddRange(Directory.GetFiles(directory, "*.xaml").OrderBy(f => f, StringComparer.Ordinal));
			}
			if (project is MSBuildBasedProject msbuild) {
				try {
					files.AddRange(msbuild.GetEvaluatedItems("PropertyPageSchema", "Context")
						.Where(item => item.Value.Split(';', StringSplitOptions.TrimEntries).Contains("Project", StringComparer.OrdinalIgnoreCase))
						.Select(item => item.Key));
				} catch (Exception ex) when (ex is Microsoft.Build.Exceptions.InvalidProjectFileException or InvalidOperationException) {
					LoggingService.Warn("Cannot read the PropertyPageSchema items of " + project.FileName, ex);
				}
			}
			return files.Select(Read).Where(page => page != null)
				.GroupBy(page => page.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
				.OrderBy(page => page.Order).ThenBy(page => page.Name, StringComparer.OrdinalIgnoreCase).ToArray();
		}

		/// <summary>
		/// The IDE's description of the properties of a launch profile of this <c>commandName</c>
		/// (<c>data/launchprofilerules/&lt;commandName&gt;.xaml</c>); null when it has none.
		/// </summary>
		public static PropertyPageSnapshot ForLaunchProfile(string commandName)
		{
			if (string.IsNullOrEmpty(commandName) || commandName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || commandName.Contains(".."))
				return null;
			return Read(Path.Combine(SD.PropertyService.DataDirectory, "launchprofilerules", commandName + ".xaml"));
		}

		/// <summary>One rule file as a page; null when it is missing or is not a rule.</summary>
		public static PropertyPageSnapshot Read(string path)
		{
			try {
				if (!File.Exists(path))
					return null;
				DateTime written = File.GetLastWriteTimeUtc(path);
				if (cache.TryGetValue(path, out var cached) && cached.Written == written)
					return cached.Page;
				var page = Parse(XDocument.Load(path), path);
				cache[path] = (written, page);
				return page;
			} catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException or FormatException) {
				LoggingService.Warn("Cannot read the property page rule " + path, ex);
				return null;
			}
		}

		/// <summary>The page a rule describes; null when the document is not a <c>Rule</c>.</summary>
		public static PropertyPageSnapshot Parse(XDocument document, string path)
		{
			XNamespace ns = Namespace;
			var rule = document.Root;
			if (rule == null || rule.Name != ns + "Rule")
				return null;
			var source = DataSource(rule.Element(ns + "Rule.DataSource"), ns);
			string name = (string)rule.Attribute("Name") ?? Path.GetFileNameWithoutExtension(path);
			var properties = new List<UIPropertySnapshot>();
			foreach (var element in rule.Elements()) {
				if (!TypeOf(element.Name.LocalName, out var type))
					continue;
				string localName = element.Name.LocalName;
				var own = DataSource(element.Element(ns + (localName + ".DataSource")), ns);
				var (storage, configurationIndependent) = Merge(own, source);
				string propertyName = (string)element.Attribute("Name");
				if (string.IsNullOrEmpty(propertyName))
					continue;
				properties.Add(new UIPropertySnapshot(propertyName, Text(element, "DisplayName") ?? propertyName) {
					Description = Text(element, "Description"),
					Type = type,
					Category = (string)element.Attribute("Category"),
					Order = properties.Count,
					IsVisible = Flag(element, "Visible", true),
					IsReadOnly = Flag(element, "ReadOnly", false),
					ConfigurationIndependent = configurationIndependent,
					Storage = storage,
					HelpUrl = (string)element.Attribute("HelpUrl"),
					SearchTerms = element.Element(ns + (localName + ".Metadata"))?.Elements(ns + "NameValuePair")
						.FirstOrDefault(p => (string)p.Attribute("Name") == "SearchTerms")?.Attribute("Value")?.Value,
					Editors = element.Element(ns + (localName + ".ValueEditors"))?.Elements(ns + "ValueEditor")
						.Where(e => !string.IsNullOrEmpty((string)e.Attribute("EditorType")))
						.Select(e => new UIPropertyEditorSnapshot((string)e.Attribute("EditorType")) {
							Metadata = (e.Element(ns + "ValueEditor.Metadata")?.Elements(ns + "NameValuePair") ?? Enumerable.Empty<XElement>())
								.Where(p => !string.IsNullOrEmpty((string)p.Attribute("Name")))
								.GroupBy(p => (string)p.Attribute("Name")).ToDictionary(g => g.Key, g => (string)g.Last().Attribute("Value") ?? string.Empty),
						}).ToArray() ?? Array.Empty<UIPropertyEditorSnapshot>(),
					SupportedValues = type != UIPropertyType.Enum ? Array.Empty<SupportedValueSnapshot>() : element.Elements(ns + "EnumValue")
						.Where(v => !string.IsNullOrEmpty((string)v.Attribute("Name")))
						.Select(v => new SupportedValueSnapshot((string)v.Attribute("Name"), Text(v, "DisplayName") ?? (string)v.Attribute("Name"))).ToArray(),
				});
			}
			var categories = rule.Element(ns + "Rule.Categories")?.Elements(ns + "Category")
				.Where(c => !string.IsNullOrEmpty((string)c.Attribute("Name")))
				.Select((c, index) => new PropertyCategorySnapshot((string)c.Attribute("Name"), Text(c, "DisplayName") ?? (string)c.Attribute("Name")) {
					Description = Text(c, "Description"),
					Order = index,
				}).ToArray() ?? Array.Empty<PropertyCategorySnapshot>();
			return new PropertyPageSnapshot(name, Text(rule, "DisplayName") ?? name) {
				Description = Text(rule, "Description"),
				Order = int.TryParse((string)rule.Attribute("Order"), out int order) ? order : int.MaxValue,
				Kind = (string)rule.Attribute("PageTemplate") ?? "generic",
				RuleFile = path,
				Categories = categories,
				Properties = properties,
				ItemType = rule.Element(ns + "Rule.DataSource")?.Element(ns + "DataSource")?.Attribute("ItemType")?.Value is { Length: > 0 } itemType ? itemType : null,
			};
		}

		static bool TypeOf(string elementName, out UIPropertyType type)
		{
			switch (elementName) {
				case "StringProperty": type = UIPropertyType.String; return true;
				case "BoolProperty": type = UIPropertyType.Bool; return true;
				case "IntProperty": type = UIPropertyType.Int; return true;
				case "EnumProperty": type = UIPropertyType.Enum; return true;
				case "DynamicEnumProperty": type = UIPropertyType.DynamicEnum; return true;
				case "StringListProperty": type = UIPropertyType.StringList; return true;
				default: type = default; return false;
			}
		}

		readonly record struct Source(string Persistence, bool? HasConfigurationCondition);

		static Source DataSource(XElement holder, XNamespace ns)
		{
			var element = holder?.Element(ns + "DataSource");
			if (element == null)
				return default;
			return new Source((string)element.Attribute("Persistence"),
				bool.TryParse((string)element.Attribute("HasConfigurationCondition"), out bool conditioned) ? conditioned : null);
		}

		static (ProjectPropertyStorage Storage, bool ConfigurationIndependent) Merge(Source first, Source fallback)
		{
			string persistence = first.Persistence ?? fallback.Persistence;
			bool conditioned = first.HasConfigurationCondition ?? fallback.HasConfigurationCondition ?? true;
			var storage = string.Equals(persistence, "UserFile", StringComparison.OrdinalIgnoreCase) ? ProjectPropertyStorage.UserFile : ProjectPropertyStorage.ProjectFile;
			return (storage, !conditioned);
		}

		static bool Flag(XElement element, string attribute, bool fallback)
			=> bool.TryParse((string)element.Attribute(attribute), out bool value) ? value : fallback;

		/// <summary>An attribute, with the IDE's <c>${res:...}</c> resources resolved.</summary>
		static string Text(XElement element, string attribute)
		{
			string value = (string)element.Attribute(attribute);
			return string.IsNullOrEmpty(value) ? null : value.Contains("${", StringComparison.Ordinal) ? StringParser.Parse(value) : value;
		}
	}
}
