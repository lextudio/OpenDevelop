#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.SharpDevelop.Designer.Remote
{
	/// <summary>The groups that NuGet packages name for their controls in the Toolbox, in the file that Visual Studio reads:
	/// <c>tools/VisualStudioToolsManifest.xml</c> (https://learn.microsoft.com/nuget/guides/create-ui-controls). The list of files in the
	/// project's restored packages says which packages have one.</summary>
	public static class PackageToolboxManifests
	{
		public const string Wpf = "WPF";
		public const string WindowsForms = "WinForms";
		const string ManifestPath = "tools/VisualStudioToolsManifest.xml";

		sealed record Entry(string Assembly, string Framework, string Group, string Type);

		static readonly Dictionary<string, (DateTime Stamp, List<Entry> Entries)> read = new(StringComparer.Ordinal);

		/// <summary>The group of each listed type, by the name of its assembly without the extension. An assembly without an entry has no
		/// manifest for this framework, or one that names no group.</summary>
		/// <param name="framework"><see cref="Wpf"/> or <see cref="WindowsForms"/>. An entry of an old package that names none is for both.</param>
		public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Find(string projectFileName, string framework)
			=> Entries(projectFileName)
				.Where(entry => entry.Framework.Length == 0 || entry.Framework.Equals(framework, StringComparison.OrdinalIgnoreCase))
				.GroupBy(entry => entry.Assembly, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(group => group.Key,
					group => (IReadOnlyDictionary<string, string>)group.GroupBy(entry => entry.Type, StringComparer.Ordinal)
						.ToDictionary(type => type.Key, type => type.First().Group, StringComparer.Ordinal),
					StringComparer.OrdinalIgnoreCase);

		/// <summary>The controls of an assembly to show: those that its package lists, with their group, or all when it lists none of them.</summary>
		public static IEnumerable<ToolboxMetadataDiscovery.ControlInfo> Select(IReadOnlyCollection<ToolboxMetadataDiscovery.ControlInfo> controls,
			IReadOnlyDictionary<string, string>? groups)
		{
			if (groups == null || !controls.Any(control => groups.ContainsKey(control.FullName)))
				return controls;
			var listed = controls.Where(control => groups.ContainsKey(control.FullName)).ToList();
			listed.ForEach(control => control.PackageGroup = groups[control.FullName]);
			return listed;
		}

		static List<Entry> Entries(string projectFileName)
		{
			var assets = string.IsNullOrEmpty(projectFileName) ? "" : Path.Combine(Path.GetDirectoryName(projectFileName) ?? "", "obj", "project.assets.json");
			if (!File.Exists(assets))
				return new List<Entry>();
			lock (read)
			{
				try
				{
					var stamp = File.GetLastWriteTimeUtc(assets);
					if (read.TryGetValue(assets, out var known) && known.Stamp == stamp)
						return known.Entries;
					var entries = Manifests(assets).SelectMany(Read).ToList();
					read[assets] = (stamp, entries);
					return entries;
				}
				catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
				{
					// A restore is writing the file: the next page that is opened reads it.
					return new List<Entry>();
				}
			}
		}

		static List<string> Manifests(string assets)
		{
			var result = new List<string>();
			using var document = JsonDocument.Parse(File.ReadAllText(assets));
			if (!document.RootElement.TryGetProperty("packageFolders", out var folders) || !document.RootElement.TryGetProperty("libraries", out var libraries))
				return result;
			foreach (var library in libraries.EnumerateObject())
			{
				if (!library.Value.TryGetProperty("path", out var path) || !library.Value.TryGetProperty("files", out var files))
					continue;
				var manifest = files.EnumerateArray().Select(file => file.GetString()!).FirstOrDefault(file => file.Equals(ManifestPath, StringComparison.OrdinalIgnoreCase));
				if (manifest != null && folders.EnumerateObject().Select(folder => Path.Combine(folder.Name, path.GetString()!, manifest)).FirstOrDefault(File.Exists) is { } file)
					result.Add(file);
			}
			return result;
		}

		static IEnumerable<Entry> Read(string manifest)
		{
			try
			{
				// Without settings a reader refuses a document type definition.
				using var reader = XmlReader.Create(manifest);
				return (from file in XDocument.Load(reader).Descendants().Where(element => element.Name.LocalName == "File")
					from items in file.Elements().Where(element => element.Name.LocalName == "ToolboxItems")
					from item in items.Elements().Where(element => element.Name.LocalName == "Item")
					let entry = new Entry(AssemblyName(Text(file, "Reference")), Text(items, "UIFramework"), Text(items, "VSCategory"), Text(item, "Type"))
					where entry.Assembly.Length > 0 && entry.Group.Length > 0 && entry.Type.Length > 0
					select entry).ToList();
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException)
			{
				return Array.Empty<Entry>();
			}
		}

		static string Text(XElement element, string attribute) => element.Attribute(attribute)?.Value.Trim() ?? "";

		// The names of assemblies have dots, so only a real extension is taken off.
		static string AssemblyName(string reference)
		{
			var name = reference[(reference.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];
			return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
		}
	}
}
