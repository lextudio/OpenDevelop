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

using System.Windows.Media;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// The surfaces that choose a font independently. There is deliberately no UserInterface
	/// role: the workbench still uses the system/theme font.
	/// </summary>
	public enum FontRole
	{
		CodeEditor,
		Terminal,
		Output,
		Decompiler,
	}

	/// <summary>
	/// Supplies the IDE's font defaults and validates a stored family name.
	/// </summary>
	/// <remarks>
	/// The bundled fonts are ordinary families once LibreWPF's ApplicationFonts registration has
	/// added <c>data/fonts</c> to the default lookup; consumers keep storing family names. The
	/// service exists for the default value and the safety net when a stored font is gone.
	/// </remarks>
	public interface IFontService
	{
		/// <summary>The family a role uses when the user has not chosen one.</summary>
		string GetDefaultFontFamily(FontRole role);

		/// <summary>
		/// Resolves a stored family name to a usable <see cref="FontFamily"/>, falling back to the
		/// role default when the name no longer has a glyph typeface.
		/// </summary>
		FontFamily ResolveFamily(string familyName);

		/// <summary>Whether a family name resolves to at least one glyph typeface.</summary>
		bool IsAvailable(string familyName);
	}
}
