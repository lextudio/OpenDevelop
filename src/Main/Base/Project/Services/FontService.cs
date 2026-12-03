// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.IO;
using System.Linq;
using System.Windows.Media;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// Default <see cref="IFontService"/>: bundled families when the font stack has them, the
	/// platform default otherwise. Stored values remain plain family names.
	/// </summary>
	public sealed class FontService : IFontService
	{
		public const string OpenMonoFamily = "OpenMono";
		public const string OpenMonoNerdFamily = "OpenMono Nerd";
		public const string MapleMonoCnFamily = "Maple Mono CN";

		public const string WindowsDefaultFamily = "Consolas";
		public const string OtherDefaultFamily = "Menlo";

		/// <summary>The family the IDE used before OpenMono; a stored value equal to it is treated as unset.</summary>
		public const string LegacyTerminalDefault = "Menlo, Consolas, DejaVu Sans Mono, Courier New";

		/// <summary>The terminal chain: the bundled Nerd face first, then the old fallbacks.</summary>
		public const string TerminalDefaultFamily = "OpenMono Nerd, " + LegacyTerminalDefault;

		/// <summary>Expand only the built-in defaults for rendering; preserve stored user choices.</summary>
		public static string RenderingFamilyName(string familyName)
		{
			if (string.Equals(familyName, OpenMonoFamily, StringComparison.OrdinalIgnoreCase))
				return OpenMonoFamily + ", " + MapleMonoCnFamily;
			if (string.Equals(familyName, OpenMonoNerdFamily, StringComparison.OrdinalIgnoreCase))
				return OpenMonoNerdFamily + ", " + MapleMonoCnFamily;
			if (string.Equals(familyName, TerminalDefaultFamily, StringComparison.OrdinalIgnoreCase))
				return OpenMonoNerdFamily + ", " + MapleMonoCnFamily + ", " + LegacyTerminalDefault;
			return familyName;
		}

		public static string PlatformDefaultFamily {
			get { return OperatingSystem.IsWindows() ? WindowsDefaultFamily : OtherDefaultFamily; }
		}

		/// <summary>The editor default, which the output window and ILSpy follow.</summary>
		public static string DefaultCodeEditorFamily {
			get { return IsFamilyAvailable(OpenMonoFamily) ? OpenMonoFamily : PlatformDefaultFamily; }
		}

		public string GetDefaultFontFamily(FontRole role)
		{
			switch (role) {
				case FontRole.Terminal:
					return IsFamilyAvailable(OpenMonoNerdFamily) ? OpenMonoNerdFamily : PlatformDefaultFamily;
				case FontRole.CodeEditor:
				case FontRole.Output:
				case FontRole.Decompiler:
				default:
					return DefaultCodeEditorFamily;
			}
		}

		public FontFamily ResolveFamily(string familyName)
		{
			if (string.IsNullOrWhiteSpace(familyName))
				return new FontFamily(DefaultCodeEditorFamily);
			if (IsFamilyAvailable(familyName))
				return new FontFamily(familyName);
			LoggingService.Warn("Font family '" + familyName + "' is not available; using " + DefaultCodeEditorFamily + ".");
			return new FontFamily(DefaultCodeEditorFamily);
		}

		public bool IsAvailable(string familyName)
		{
			return IsFamilyAvailable(familyName);
		}

		/// <summary>
		/// True when a family name resolves to at least one glyph typeface. A bare
		/// <c>new FontFamily(name)</c> can look non-empty while having no glyphs, so the typeface
		/// check is the only reliable test.
		/// </summary>
		public static bool IsFamilyAvailable(string familyName)
		{
			if (string.IsNullOrWhiteSpace(familyName))
				return false;
			try {
				return new FontFamily(familyName).GetTypefaces().Any(typeface => typeface.TryGetGlyphTypeface(out _));
			} catch (Exception ex) when (ex is not OutOfMemoryException) {
				return false;
			}
		}

		/// <summary>
		/// Whether a stored value is one of the pre-OpenMono defaults. Such a value is treated as
		/// "the user never chose a font" and migrated to the current default.
		/// </summary>
		public static bool IsLegacyPlatformDefault(string familyName)
		{
			if (string.IsNullOrWhiteSpace(familyName))
				return true;
			return string.Equals(familyName, WindowsDefaultFamily, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(familyName, OtherDefaultFamily, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Attaches <c>data/fonts</c> to the default font lookup. Must run before the first font
		/// enumeration (the splash warms the collection on a helper thread).
		/// </summary>
		/// <returns>The number of font files the font stack added, or 0 when the API is absent.</returns>
		public static int RegisterApplicationFonts(string applicationRootPath)
		{
			if (string.IsNullOrEmpty(applicationRootPath))
				return 0;
			string directory = Path.Combine(applicationRootPath, "data", "fonts");
			if (!Directory.Exists(directory)) {
				Console.Error.WriteLine("[fonts] no application font directory at " + directory);
				return 0;
			}

			try {
				int added = ApplicationFonts.AddDirectory(directory);
				Console.Error.WriteLine("[fonts] registered " + added + " file(s) from " + directory);
				return added;
			} catch (Exception ex) {
				Console.Error.WriteLine("[fonts] could not register " + directory + ": " + ex);
				return 0;
			}
		}
	}
}
