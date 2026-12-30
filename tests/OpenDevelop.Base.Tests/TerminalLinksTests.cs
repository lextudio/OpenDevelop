using OpenDevelop.Terminal;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class TerminalLinksTests
{
	[Theory]
	[InlineData("src/Main/a.cs:40", "src/Main/a.cs", 40, 0)]
	[InlineData(@"src\Main\a.cs:40:7", @"src\Main\a.cs", 40, 7)]
	[InlineData(@".\src\a.cs(3,5)", @".\src\a.cs", 3, 5)]
	[InlineData(@"..\lib\a.b.cs", @"..\lib\a.b.cs", 0, 0)]
	[InlineData(@"src\Main/a.cs", @"src\Main/a.cs", 0, 0)]
	[InlineData(@"C:\x\a.cs:12", @"C:\x\a.cs", 12, 0)]
	[InlineData("/x/a.cs(4)", "/x/a.cs", 4, 0)]
	[InlineData("a.cs:9", "a.cs", 9, 0)]
	public void APathIsOneLinkWithEitherSeparator(string link, string path, int line, int column)
	{
		var found = Assert.Single(TerminalLinks.Find("at " + link + " end"));
		Assert.Equal(new TerminalLinkCandidate(TerminalLinkKind.File, 3, link.Length, path, line, column), found);
	}

	[Theory]
	[InlineData("a.cs")]
	[InlineData(@"DOMAIN\user")]
	[InlineData("and/or")]
	public void OtherTextIsNoLink(string text) => Assert.Empty(TerminalLinks.Find(text));
}
