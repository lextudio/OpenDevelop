// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

using System;

namespace ICSharpCode.SharpDevelop.Editor
{
	/// <summary>
	/// Maps the language names used by consoles and templates ("C#", "VBNET", "Python") to a representative file
	/// extension, which is what the TextMate grammar registrations are keyed by.
	/// </summary>
	public static class HighlightingLanguages
	{
		/// <summary>The extension (with dot) for a language name, or null when the name is unknown.</summary>
		public static string GetExtension(string language)
		{
			switch ((language ?? "").Trim().ToUpperInvariant()) {
				case "C#": case "CSHARP": return ".cs";
				case "VB": case "VBNET": case "VB.NET": return ".vb";
				case "C++": case "C++.NET": case "CPP": return ".cpp";
				case "F#": case "FSHARP": return ".fs";
				case "PYTHON": case "IRONPYTHON": return ".py";
				case "RUBY": case "IRONRUBY": return ".rb";
				case "JAVASCRIPT": case "JS": return ".js";
				case "XML": return ".xml";
				case "HTML": return ".html";
				case "BOO": return ".boo";
				default: return null;
			}
		}
	}
}
