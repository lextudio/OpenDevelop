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

		/// <summary>"JsonConvert [decompiled]": the file has the name of its type, and nobody looks for it on the disk.</summary>
		internal static string Title(string fileName)
			=> StringParser.Parse("${res:MainWindow.DecompiledDocument.Title}", new StringTagPair("Name", Path.GetFileNameWithoutExtension(fileName)));

		/// <summary>The assembly, its version and its path instead of the file, which lies in a cache.</summary>
		internal static string ToolTip(DecompiledFrom from)
			=> StringParser.Parse("${res:MainWindow.DecompiledDocument.ToolTip}", new StringTagPair("Name", from.Name), new StringTagPair("Version", from.DisplayVersion))
				+ "\n" + StringParser.Parse("${res:MainWindow.DecompiledDocument.AssemblyVersion}", new StringTagPair("Version", from.AssemblyVersion.ToString()))
				+ "\n" + from.AssemblyFile;
	}
}
