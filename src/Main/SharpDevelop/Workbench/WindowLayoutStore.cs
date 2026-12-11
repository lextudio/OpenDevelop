using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>A window layout the user saved under a name.</summary>
	sealed record SavedWindowLayout(string Name, string FileName);

	/// <summary>
	/// The window layouts the user saved: one file per layout, in a folder of their own, and an index with their names and
	/// order. A saved layout only changes when the user saves over it. The index is read again for every call, since a
	/// second IDE uses the same folder.
	/// </summary>
	sealed class WindowLayoutStore
	{
		const string IndexFileName = "Index.xml";
		readonly string directory;

		/// <param name="directory">The folder of the saved layouts; created when the first one is saved.</param>
		public WindowLayoutStore(string directory)
		{
			this.directory = directory;
		}

		string IndexPath => Path.Combine(directory, IndexFileName);

		public IReadOnlyList<SavedWindowLayout> Layouts => ReadIndex();

		public string GetPath(SavedWindowLayout layout) => Path.Combine(directory, layout.FileName);

		/// <summary>The saved layout of this name, which is compared without its case; null when there is none.</summary>
		public SavedWindowLayout Find(string name) => Find(ReadIndex(), name);

		static SavedWindowLayout Find(IEnumerable<SavedWindowLayout> layouts, string name)
			=> layouts.FirstOrDefault(layout => string.Equals(layout.Name, name, StringComparison.OrdinalIgnoreCase));

		/// <summary>Saves a layout, over the one of the same name when there is one.</summary>
		/// <param name="write">Writes the layout into the file it is given.</param>
		public void Save(string name, Action<string> write)
		{
			name = CheckName(name);
			Directory.CreateDirectory(directory);
			var layouts = ReadIndex();
			SavedWindowLayout existing = Find(layouts, name);
			string fileName = existing?.FileName ?? Guid.NewGuid().ToString("N") + ".xml";
			Replace(Path.Combine(directory, fileName), write);
			if (existing == null) {
				layouts.Add(new SavedWindowLayout(name, fileName));
				WriteIndex(layouts);
			}
		}

		/// <summary>Gives a layout another name.</summary>
		/// <returns>False when another layout has that name; nothing is changed then.</returns>
		public bool Rename(string name, string newName)
		{
			newName = CheckName(newName);
			var layouts = ReadIndex();
			int index = layouts.IndexOf(Find(layouts, name));
			if (index < 0 || Find(layouts, newName) is { } other && other != layouts[index])
				return false;
			layouts[index] = layouts[index] with { Name = newName };
			WriteIndex(layouts);
			return true;
		}

		public void Delete(string name)
		{
			var layouts = ReadIndex();
			SavedWindowLayout layout = Find(layouts, name);
			if (layout == null)
				return;
			layouts.Remove(layout);
			WriteIndex(layouts);
			File.Delete(GetPath(layout));
		}

		/// <summary>Moves a layout up (a negative offset) or down the list.</summary>
		public void Move(string name, int offset)
		{
			var layouts = ReadIndex();
			SavedWindowLayout layout = Find(layouts, name);
			if (layout == null)
				return;
			int index = Math.Clamp(layouts.IndexOf(layout) + offset, 0, layouts.Count - 1);
			layouts.Remove(layout);
			layouts.Insert(index, layout);
			WriteIndex(layouts);
		}

		/// <summary>
		/// Takes over the user-defined layouts of earlier versions, once: those of <c>LayoutConfig.xml</c>, and the files whose
		/// entry there was lost because the old layout editor dropped every layout it was not told about. The old files stay,
		/// for an earlier version of the IDE that is still used.
		/// </summary>
		/// <param name="layoutsDirectory">The folder earlier versions kept them in.</param>
		/// <param name="recoveredName">The name of a layout whose own is lost; it is given a number from 1.</param>
		public void ImportLegacyLayouts(string layoutsDirectory, Func<int, string> recoveredName)
		{
			if (File.Exists(IndexPath) || !Directory.Exists(layoutsDirectory))
				return;
			var found = new List<(string Name, string File)>();
			string config = Path.Combine(layoutsDirectory, "LayoutConfig.xml");
			if (File.Exists(config)) {
				try {
					found.AddRange(XDocument.Load(config).Root.Elements("Layout")
						.Select(layout => ((string)layout.Attribute("name"), (string)layout.Attribute("file")))
						.Where(layout => !string.IsNullOrWhiteSpace(layout.Item1) && IsPlainFileName(layout.Item2)));
				} catch (XmlException) {
					// The names are lost; the files are found below.
				}
			}
			// CreateCustom named them Path.GetRandomFileName() + ".xml".
			int number = 0;
			foreach (string file in Directory.GetFiles(layoutsDirectory, "*.xml").Select(Path.GetFileName).OrderBy(file => file, StringComparer.Ordinal)) {
				if (Regex.IsMatch(file, @"^[a-z0-9]{8}\.[a-z0-9]{3}\.xml$") && found.All(layout => layout.File != file))
					found.Add((recoveredName(++number), file));
			}

			var layouts = new List<SavedWindowLayout>();
			foreach (var (name, file) in found) {
				string source = Path.Combine(layoutsDirectory, file);
				if (!File.Exists(source) || Find(layouts, name.Trim()) != null)
					continue;
				Directory.CreateDirectory(directory);
				string fileName = Guid.NewGuid().ToString("N") + ".xml";
				File.Copy(source, Path.Combine(directory, fileName));
				layouts.Add(new SavedWindowLayout(name.Trim(), fileName));
			}
			// Also when there was none: a layout the user deletes later must not come back.
			Directory.CreateDirectory(directory);
			WriteIndex(layouts);
		}

		static string CheckName(string name)
			=> string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A window layout needs a name.", nameof(name)) : name.Trim();

		static bool IsPlainFileName(string file) => !string.IsNullOrEmpty(file) && Path.GetFileName(file) == file;

		List<SavedWindowLayout> ReadIndex()
		{
			if (!File.Exists(IndexPath))
				return new List<SavedWindowLayout>();
			return XDocument.Load(IndexPath).Root.Elements("Layout")
				.Select(layout => new SavedWindowLayout((string)layout.Attribute("name"), (string)layout.Attribute("file")))
				.Where(layout => !string.IsNullOrWhiteSpace(layout.Name) && IsPlainFileName(layout.FileName))
				.ToList();
		}

		void WriteIndex(IEnumerable<SavedWindowLayout> layouts)
		{
			var document = new XDocument(new XElement("WindowLayouts", layouts.Select(layout =>
				new XElement("Layout", new XAttribute("name", layout.Name), new XAttribute("file", layout.FileName)))));
			Replace(IndexPath, document.Save);
		}

		/// <summary>Writes a file beside the old one first, which is kept when writing fails.</summary>
		internal static void Replace(string path, Action<string> write)
		{
			string temporary = path + ".tmp";
			try {
				write(temporary);
				File.Move(temporary, path, overwrite: true);
			} finally {
				File.Delete(temporary);
			}
		}
	}
}
