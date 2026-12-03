using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class BundledTerminalFontTests
{
	[UIFact]
	public void Nerd_faces_have_matching_cell_and_icon_advances()
	{
		var root = new DirectoryInfo(AppContext.BaseDirectory);
		while (root != null && !File.Exists(Path.Combine(root.FullName, "data", "fonts", "OpenMonoNerd", "OpenMonoNerd-Regular.ttf")))
			root = root.Parent;
		Assert.NotNull(root);
		var fontDirectory = Path.Combine(root!.FullName, "data", "fonts", "OpenMonoNerd");
		var family = new FontFamily(new Uri(fontDirectory + Path.DirectorySeparatorChar), "./#OpenMono Nerd");
		double? regularAdvance = null;
		foreach (var (style, weight, file) in new[] {
			(FontStyles.Normal, FontWeights.Normal, "OpenMonoNerd-Regular.ttf"),
			(FontStyles.Normal, FontWeights.Bold, "OpenMonoNerd-Bold.ttf"),
			(FontStyles.Italic, FontWeights.Normal, "OpenMonoNerd-Italic.ttf"),
			(FontStyles.Italic, FontWeights.Bold, "OpenMonoNerd-BoldItalic.ttf"),
		}) {
			var face = new Typeface(family, style, weight, FontStretches.Normal);
			Assert.True(face.TryGetGlyphTypeface(out var glyphs));
			Assert.Equal(file, Path.GetFileName(glyphs.FontUri.LocalPath));
			Assert.True(glyphs.CharacterToGlyphMap.TryGetValue('M', out var m));
			Assert.True(glyphs.CharacterToGlyphMap.TryGetValue(0xE700, out var icon));
			double advance = glyphs.AdvanceWidths[m];
			Assert.True(advance > 0);
			Assert.Equal(advance, glyphs.AdvanceWidths[icon], 3);
			if (regularAdvance.HasValue)
				Assert.Equal(regularAdvance.Value, advance, 3);
			else
				regularAdvance = advance;
		}
	}
}
