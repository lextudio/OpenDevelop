// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System.IO;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop;

/// <summary>Pictures, which the IDE itself does not show. As text they are of no use, and saving that text destroys them.</summary>
static class PictureFiles
{
	/// <summary>Whether the file is a picture and neither an add-in nor the user's choice in Open With names an editor for it.</summary>
	public static bool HasNoEditor(FileName fileName) => Path.GetExtension(fileName).ToLowerInvariant()
		is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico" or ".icns" or ".tif" or ".tiff" or ".webp"
		&& SD.DisplayBindingService.GetDefaultCodonPerFileName(fileName)?.Id is null or "AutoDetect";
}
