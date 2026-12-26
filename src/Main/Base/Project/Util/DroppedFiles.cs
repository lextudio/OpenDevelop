#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;

namespace ICSharpCode.SharpDevelop;

/// <summary>
/// The files of a drag. One from the Projects pad also has the files that belong to the dragged ones, such as the designer code
/// of a form, for a file manager. Inside OpenDevelop only the dragged files themselves are meant.
/// </summary>
public static class DroppedFiles
{
	const string OwnFormat = "OpenDevelop.DraggedFiles";

	/// <summary>Says which files of the drag the user dragged.</summary>
	public static void SetOwn(DataObject data, IEnumerable<string> paths) => data.SetData(OwnFormat, string.Join('\n', paths));

	/// <summary>The dragged files, or null when there are none.</summary>
	public static string[]? Get(IDataObject data)
		=> data.GetDataPresent(OwnFormat) && data.GetData(OwnFormat) is string { Length: > 0 } own
			? own.Split('\n')
			: data.GetData(DataFormats.FileDrop) as string[];
}
