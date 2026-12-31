#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ICSharpCode.SharpDevelop.Gui
{
	/// <summary>The titles of the open documents. Files of one name in different folders say which folder they are in.</summary>
	static class DocumentTitles
	{
		/// <summary>"hello.cs [src]" and "hello.cs [tests]" for two files of one name; the name alone for every other document.</summary>
		internal static IReadOnlyList<string> Of(IReadOnlyList<(string Name, string? File)> documents)
		{
			var titles = documents.Select(document => document.Name).ToArray();
			foreach (var sameName in Enumerable.Range(0, titles.Length).Where(i => documents[i].File != null).GroupBy(i => documents[i].Name, StringComparer.Ordinal)) {
				var folders = sameName.ToDictionary(i => i, i => Path.GetDirectoryName(documents[i].File) ?? "");
				foreach (int i in sameName) {
					var others = folders.Values.Where(folder => folder != folders[i]).ToList();
					// A document that is no file on the disk, such as a new one, may have no folder.
					if (others.Count > 0 && folders[i] != "")
						titles[i] += " [" + ShortestPart(folders[i], others) + "]";
				}
			}
			return titles;
		}

		/// <summary>As many of the last folders of the path as tell it from the others.</summary>
		static string ShortestPart(string folder, List<string> others)
		{
			char[] separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];
			var parts = folder.Split(separators, StringSplitOptions.RemoveEmptyEntries);
			var otherParts = others.Select(other => other.Split(separators, StringSplitOptions.RemoveEmptyEntries)).ToList();
			for (int count = 1; count < parts.Length; count++) {
				var end = parts.TakeLast(count).ToArray();
				if (!otherParts.Any(other => other.TakeLast(count).SequenceEqual(end, StringComparer.OrdinalIgnoreCase)))
					return string.Join(Path.DirectorySeparatorChar, end);
			}
			return folder;
		}
	}
}
