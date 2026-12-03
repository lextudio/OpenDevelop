using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class MapleFallbackTests
{
	[Fact]
	public void Built_in_editor_and_terminal_families_use_Maple_for_CJK()
		=> TypographyRenderChild.Run("maple");
}
