using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// The <c>.projitems</c> file of a shared project: what it lists, and edits to it. It evaluates on its own,
	/// without the CodeSharing targets the <c>.shproj</c> imports, which only Visual Studio installs.
	/// </summary>
	public sealed class SharedProjectItemsFile : IDisposable
	{
		const string ThisFileDirectory = "$(MSBuildThisFileDirectory)";

		/// <summary>One evaluated item. A wildcard gives several entries that share an element.</summary>
		public sealed class Entry
		{
			internal ProjectItemElement Element;
			internal readonly Dictionary<string, string> Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

			public string ItemType { get; internal set; }

			/// <summary>The full path of the file the item stands for.</summary>
			public string FullPath { get; internal set; }

			public string UnevaluatedInclude => Element.Include;

			public bool IsWildcard => Element.Include.IndexOfAny(new[] { '*', '?' }) >= 0 || Element.Include.Contains(';');

			public IEnumerable<string> MetadataNames => Metadata.Keys;

			/// <summary>The metadata value as the file writes it (MSBuild escaped), or null.</summary>
			public string GetMetadata(string name) => Metadata.TryGetValue(name, out var value) ? value : null;
		}

		List<Entry> entries = new List<Entry>();
		ProjectCollection collection;
		ProjectRootElement root;
		DateTime loadedWriteTime;
		DateTime unreadableWriteTime;

		public SharedProjectItemsFile(string path)
		{
			FilePath = Path.GetFullPath(path);
			Reload();
		}

		public string FilePath { get; }

		public IReadOnlyList<Entry> Entries => entries;

		public string RootNamespace { get; private set; }

		/// <summary>True when there is something new to read: a version that already failed to load does not count.</summary>
		public bool ChangedOnDisk {
			get {
				if (root.HasUnsavedChanges || !File.Exists(FilePath))
					return false;
				var written = File.GetLastWriteTimeUtc(FilePath);
				return written != loadedWriteTime && written != unreadableWriteTime;
			}
		}

		/// <summary>
		/// The <c>.projitems</c> a <c>.shproj</c> imports; by convention it has the same name. Any other path is
		/// returned as it is.
		/// </summary>
		/// <exception cref="System.Xml.XmlException">The <c>.shproj</c> is not well formed.</exception>
		public static string Locate(string path)
		{
			if (!path.EndsWith(".shproj", StringComparison.OrdinalIgnoreCase))
				return path;
			string import = XDocument.Load(path).Descendants().Where(e => e.Name.LocalName == "Import")
				.Select(e => (string)e.Attribute("Project"))
				.Where(p => p != null && p.EndsWith(".projitems", StringComparison.OrdinalIgnoreCase))
				.Select(p => p.Replace(ThisFileDirectory, string.Empty, StringComparison.OrdinalIgnoreCase))
				.FirstOrDefault(p => !p.Contains('$'));
			if (import != null)
				return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), import.Replace('\\', Path.DirectorySeparatorChar)));
			return Path.ChangeExtension(path, ".projitems");
		}

		/// <summary>Reads the file again. When that fails, what was loaded before stays, and <see cref="Save"/> refuses to overwrite the file.</summary>
		public void Reload()
		{
			var written = File.GetLastWriteTimeUtc(FilePath);
			var newCollection = new ProjectCollection();
			try {
				Load(newCollection);
			} catch {
				newCollection.Dispose();
				unreadableWriteTime = written;
				throw;
			}
			collection?.Dispose();
			collection = newCollection;
			loadedWriteTime = written;
		}

		void Load(ProjectCollection newCollection)
		{
			var newRoot = ProjectRootElement.Open(FilePath, newCollection, preserveFormatting: true);
			var project = new Microsoft.Build.Evaluation.Project(newRoot, null, null, newCollection);
			string directory = Path.GetDirectoryName(FilePath);
			var newEntries = new List<Entry>();
			foreach (var item in project.AllEvaluatedItems) {
				// Items an import brings belong to that file, not to this one.
				if (item.Xml.ContainingProject != newRoot)
					continue;
				var entry = new Entry {
					Element = item.Xml,
					ItemType = item.ItemType,
					FullPath = Path.GetFullPath(Path.Combine(directory, item.EvaluatedInclude.Replace('\\', Path.DirectorySeparatorChar)))
				};
				foreach (var metadata in item.DirectMetadata)
					entry.Metadata[metadata.Name] = ProjectCollection.Escape(metadata.EvaluatedValue);
				newEntries.Add(entry);
			}
			root = newRoot;
			entries = newEntries;
			RootNamespace = project.GetPropertyValue("Import_RootNamespace");
		}

		public Entry Add(string itemType, string fullPath, IEnumerable<KeyValuePair<string, string>> metadata = null)
		{
			var group = root.ItemGroups.LastOrDefault(g => string.IsNullOrEmpty(g.Condition)) ?? root.AddItemGroup();
			var entry = new Entry { Element = group.AddItem(itemType, IncludeFor(fullPath)), ItemType = itemType, FullPath = Path.GetFullPath(fullPath) };
			foreach (var pair in metadata ?? Enumerable.Empty<KeyValuePair<string, string>>()) {
				entry.Element.AddMetadata(pair.Key, pair.Value);
				entry.Metadata[pair.Key] = pair.Value;
			}
			entries.Add(entry);
			return entry;
		}

		/// <summary>Removes the item; a file that only a wildcard brings is excluded with a Remove element.</summary>
		public void Remove(Entry entry)
		{
			if (entry.IsWildcard) {
				var exclusion = root.CreateItemElement(entry.ItemType);
				exclusion.Remove = IncludeFor(entry.FullPath);
				var group = root.AddItemGroup();
				group.AppendChild(exclusion);
			} else {
				RemoveElement(entry.Element);
			}
			entries.Remove(entry);
		}

		/// <summary>Points the item at another file. A wildcard already follows the files on disk.</summary>
		public void SetFullPath(Entry entry, string fullPath)
		{
			// A file named in a ";" list does not follow the disk: exclude the old name and list the new one.
			if (IsNamedInList(entry)) {
				Replace(entry, entry.ItemType, Path.GetFullPath(fullPath));
				return;
			}
			if (!entry.IsWildcard)
				entry.Element.Include = IncludeFor(fullPath);
			entry.FullPath = Path.GetFullPath(fullPath);
		}

		public void SetItemType(Entry entry, string itemType)
		{
			if (entry.ItemType == itemType)
				return;
			Replace(entry, itemType, entry.FullPath);
		}

		bool IsNamedInList(Entry entry)
		{
			if (!entry.Element.Include.Contains(';'))
				return false;
			string include = IncludeFor(entry.FullPath);
			return entry.Element.Include.Split(';').Any(part => string.Equals(part.Trim(), include, StringComparison.OrdinalIgnoreCase));
		}

		// Writes the item anew; the Entry stays the same object for its holders.
		void Replace(Entry entry, string itemType, string fullPath)
		{
			var metadata = entry.Metadata.ToArray();
			Remove(entry);
			var added = Add(itemType, fullPath, metadata);
			entry.Element = added.Element;
			entry.ItemType = itemType;
			entry.FullPath = added.FullPath;
			entries[entries.IndexOf(added)] = entry;
		}

		/// <summary>Sets metadata (an MSBuild escaped value), or removes it (null).</summary>
		public void SetMetadata(Entry entry, string name, string value)
		{
			var element = entry.Element;
			if (entry.IsWildcard) {
				string include = IncludeFor(entry.FullPath);
				element = root.Items.FirstOrDefault(i => i.ItemType == entry.ItemType && i.Update == include);
				if (element == null) {
					element = root.CreateItemElement(entry.ItemType);
					element.Update = include;
					root.AddItemGroup().AppendChild(element);
				}
			}
			foreach (var existing in element.Metadata.Where(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray())
				element.RemoveChild(existing);
			if (value == null) {
				entry.Metadata.Remove(name);
			} else {
				element.AddMetadata(name, value);
				entry.Metadata[name] = value;
			}
		}

		/// <exception cref="IOException">The file changed on disk since it was loaded; it is left as it is.</exception>
		public void Save()
		{
			if (!root.HasUnsavedChanges)
				return;
			if (File.GetLastWriteTimeUtc(FilePath) != loadedWriteTime)
				throw new IOException(FilePath + " changed on disk since it was loaded, so it was not overwritten.");
			root.Save();
			loadedWriteTime = File.GetLastWriteTimeUtc(FilePath);
		}

		public void Dispose()
		{
			collection.Dispose();
		}

		string IncludeFor(string fullPath)
		{
			string relative = Path.GetRelativePath(Path.GetDirectoryName(FilePath), fullPath).Replace('/', '\\');
			return ThisFileDirectory + ProjectCollection.Escape(relative);
		}

		static void RemoveElement(ProjectElement element)
		{
			var parent = element.Parent;
			parent.RemoveChild(element);
			if (parent is ProjectItemGroupElement group && group.Count == 0)
				group.Parent.RemoveChild(group);
		}
	}
}
