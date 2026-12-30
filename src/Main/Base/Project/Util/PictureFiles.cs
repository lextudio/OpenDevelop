// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System.IO;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop;

/// <summary>Pictures, which the IDE itself does not show. As text they are of no use, and saving that text destroys them.</summary>
static class PictureFiles
{
	/// <summary>Whether the file is a picture and neither an add-in nor the user's choice in Open With names an editor for it.</summary>
	public static bool HasNoEditor(FileName fileName) => Path.GetExtension(fileName).ToLowerInvariant()
		is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico" or ".icns" or ".tif" or ".tiff" or ".webp"
		&& SD.DisplayBindingService.GetDefaultCodonPerFileName(fileName)?.Id is null or "AutoDetect";
}

/// <summary>
/// Files that another program opens: a picture without an editor, or what the choice in Open With gives to a program of its
/// own or of the system. Only what the user opens starts that program, not a click that previews or the files that come back
/// with a solution.
/// </summary>
static class OtherProgramFiles
{
	public static bool Contains(FileName fileName) => PictureFiles.HasNoEditor(fileName)
		|| SD.DisplayBindingService.GetDefaultCodonPerFileName(fileName) is { } codon
		&& (codon.Id == "ShellExecute" || codon.Binding is ExternalProcessDisplayBinding);
}
