#nullable enable
using System.IO;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Gui
{
	/// <summary>
	/// How the tab of a decompiled file says what it is. The text of the document looks like any other, so the tab is the only mark: a
	/// color, a lock, the title and the tooltip, never the color alone.
	/// </summary>
	static class DecompiledDocument
	{
		/// <summary>The resource with the color of the tab, one per theme.</summary>
		internal const string TabBrushKey = "DecompiledDocumentTab";
		internal const string TabIcon = "Icons.16x16.Lock";

		/// <summary>The assembly the file was decompiled from; null for every other file.</summary>
		internal static DecompiledFrom? Find(string? fileName) => ReadOnlyProjects.Find(fileName)?.DecompiledFrom;

		/// <summary>"JsonConvert [decompiled]": the file has the name of its type, and nobody looks for it on the disk. "Run.il [decompiled]" for its IL.</summary>
		internal static string Title(string fileName)
			=> StringParser.Parse("${res:MainWindow.DecompiledDocument.Title}", new StringTagPair("Name",
				fileName.EndsWith(".cs", System.StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(fileName) : Path.GetFileName(fileName)));

		/// <summary>A title as "JsonConvert" and " [decompiled]"; the second part is empty when it does not end like that. Together they are the title.</summary>
		internal static (string Name, string Suffix) SplitTitle(string title)
			=> title.EndsWith(']') && title.LastIndexOf(" [", System.StringComparison.Ordinal) is > 0 and var at ? (title[..at], title[at..]) : (title, "");

		/// <summary>A line of a list for the file: its name, and the folder it is in or the assembly it was decompiled from.</summary>
		internal static (string Name, string? Place) Describe(string fileName) => Find(fileName) is { } from
			? (Title(fileName), from.Name + " " + from.DisplayVersion)
			: (Path.GetFileName(fileName), Path.GetDirectoryName(fileName));

		/// <summary>The assembly, its version and its path instead of the file, which lies in a cache.</summary>
		internal static string ToolTip(DecompiledFrom from)
			=> StringParser.Parse("${res:MainWindow.DecompiledDocument.ToolTip}", new StringTagPair("Name", from.Name), new StringTagPair("Version", from.DisplayVersion))
				+ "\n" + StringParser.Parse("${res:MainWindow.DecompiledDocument.AssemblyVersion}", new StringTagPair("Version", from.AssemblyVersion.ToString()))
				+ "\n" + from.AssemblyFile;
	}
}
