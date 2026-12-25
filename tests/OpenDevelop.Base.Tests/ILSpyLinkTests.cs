using ICSharpCode.ILSpy.Util;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Links in decompiled code and its documentation come from the opened assembly; only web pages are opened.</summary>
public sealed class ILSpyLinkTests
{
	[Theory]
	[InlineData("https://learn.microsoft.com/dotnet", true)]
	[InlineData("http://example.com/", true)]
	[InlineData("file:///Applications/Calculator.app", false)]
	[InlineData("\\\\server\\share\\tool.exe", false)]
	[InlineData("/bin/ls", false)]
	[InlineData("ms-settings:display", false)]
	[InlineData("javascript:alert(1)", false)]
	[InlineData("example.com", false)]
	[InlineData(null, false)]
	public void OnlyWebPages_AreOpened(string? link, bool opened)
	{
		Assert.Equal(opened, GlobalUtils.IsWebLink(link, out _));
	}
}
