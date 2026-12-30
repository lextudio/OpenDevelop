using ICSharpCode.SharpDevelop.Designer.Surface;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class CodeBehindNoticeTests
{
	[Fact]
	public void AFailureGoesOnceTheProviderHasRun()
	{
		var notice = new CodeBehindNotice();
		notice.Fail("broken");
		Assert.Equal("broken", notice.Text);
		Assert.True(notice.Succeeded());
		Assert.Null(notice.Text);
		Assert.False(notice.Succeeded());
	}

	[Fact]
	public void AHintStaysWhenTheDocumentIsSaved()
	{
		var notice = new CodeBehindNotice();
		notice.Fail("broken");
		notice.Report("hint");
		Assert.False(notice.Succeeded());
		Assert.Equal("hint", notice.Text);
		notice.Clear();
		Assert.Null(notice.Text);
	}
}
