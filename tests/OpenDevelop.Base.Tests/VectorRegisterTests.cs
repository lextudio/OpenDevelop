using ICSharpCode.SharpDevelop.Gui.Pads;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class VectorRegisterTests
{
	[Fact]
	public void AVectorIsDescribedAsNumbers_TheLowestFirst()
	{
		// 1.5 and 2 as doubles
		Assert.Equal("double: 1.5, 2\nfloat: 0, 1.9375, 0, 2\nlong: 4609434218613702656, 4611686018427387904\nint: 0, 1073217536, 0, 1073741824",
			VectorRegister.Describe("0x40000000000000003FF8000000000000"));
	}

	[Theory]
	[InlineData("0x000000016FDFE2A0")]
	[InlineData("0x4000000000000000zFF8000000000000")]
	[InlineData("")]
	[InlineData(null)]
	public void AnotherValueIsNot(string? value) => Assert.Null(VectorRegister.Describe(value));
}
