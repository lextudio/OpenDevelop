using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class TerminalTextRendererTests
{
	[Fact]
	public void Draw_uses_italic_and_bold_italic_faces_and_dims_faint_text()
		=> TypographyRenderChild.Run("terminal");
}
