using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class CjkFallbackTests
{
	[Fact]
	public void OpenMono_falls_back_to_a_real_CJK_glyph_instead_of_the_missing_glyph_box()
		=> TypographyRenderChild.Run("cjk");
}
