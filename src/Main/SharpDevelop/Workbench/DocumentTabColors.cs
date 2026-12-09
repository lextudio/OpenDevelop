// Copyright (c) 2026 LeXtudio Inc.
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

using System.Linq;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// The colors of colored document tabs: a fixed palette, and a key (a project name, a file extension)
	/// always gets the same entry, also in the next session.
	/// </summary>
	static class DocumentTabColors
	{
		// Mid-tone hues that read as a stripe and as a faint tint on both the light and the dark themes.
		static readonly Brush[] palette = new[] {
			"#4E8FD8", "#D9822B", "#4CAF6D", "#C2577A", "#8E6BC9", "#2FA7A0",
			"#C9A227", "#D65A4A", "#5C7C8A", "#7FA83A", "#B06AB3", "#3D9BD1",
		}.Select(Create).ToArray();

		static Brush Create(string color)
		{
			var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
			brush.Freeze();
			return brush;
		}

		/// <summary>The color for <paramref name="key"/> (compared without case), or null for no key.</summary>
		public static Brush For(string key)
		{
			if (string.IsNullOrEmpty(key))
				return null;
			// FNV-1a: string.GetHashCode differs from one process to the next.
			uint hash = 2166136261;
			foreach (char c in key.ToUpperInvariant()) {
				hash ^= c;
				hash *= 16777619;
			}
			return palette[hash % (uint)palette.Length];
		}
	}
}
