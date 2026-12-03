using Xunit;

using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Base.Tests;

public sealed class FontServiceTests
{
	[Theory]
	[InlineData("", true)]
	[InlineData("Consolas", true)]
	[InlineData("Menlo", true)]
	[InlineData("consolas", true)]
	[InlineData("JetBrains Mono", false)]
	[InlineData("OpenMono", false)]
	public void Only_the_pre_OpenMono_defaults_count_as_unset(string familyName, bool expected)
	{
		Assert.Equal(expected, FontService.IsLegacyPlatformDefault(familyName));
	}

	[Fact]
	public void A_family_without_a_glyph_typeface_is_not_available()
	{
		// A bare FontFamily can report typefaces and still have no glyphs; this is the check the
		// editor default and the stored-setting fallback rely on.
		Assert.False(FontService.IsFamilyAvailable("OpenMono Not Installed 9F3A2"));
	}

	[Fact]
	public void The_terminal_default_starts_with_the_bundled_nerd_family_and_keeps_the_old_fallbacks()
	{
		Assert.StartsWith(FontService.OpenMonoNerdFamily, FontService.TerminalDefaultFamily);
		Assert.Contains(FontService.LegacyTerminalDefault, FontService.TerminalDefaultFamily);
	}

	[Theory]
	[InlineData("OpenMono", "OpenMono, Maple Mono CN")]
	[InlineData("OpenMono Nerd", "OpenMono Nerd, Maple Mono CN")]
	[InlineData("OpenMono Nerd, Menlo, Consolas, DejaVu Sans Mono, Courier New", "OpenMono Nerd, Maple Mono CN, Menlo, Consolas, DejaVu Sans Mono, Courier New")]
	[InlineData("JetBrains Mono", "JetBrains Mono")]
	[InlineData("OpenMono, Custom Font", "OpenMono, Custom Font")]
	public void Only_built_in_choices_gain_the_rendering_fallback(string input, string expected)
		=> Assert.Equal(expected, FontService.RenderingFamilyName(input));
}
