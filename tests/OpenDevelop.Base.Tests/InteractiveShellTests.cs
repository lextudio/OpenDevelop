using ICSharpCode.SharpDevelop.Gui;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class InteractiveShellTests
{
	[Theory]
	[InlineData("let a = 1", "let a = 1")]
	[InlineData("\r\n  \r\nlet a = 1  \r\n\r\n", "let a = 1")]
	[InlineData("    let f x =\n        x * 2\n\n    f 1", "let f x =\n    x * 2\n\nf 1")]
	[InlineData("let f x =\n        x * 2", "let f x =\n        x * 2")] // selected from behind the indentation
	[InlineData("    a\n  b", "  a\nb")]
	[InlineData(" \n\t\n", "")]
	public void Normalize_KeepsTheShapeOfTheCode(string code, string expected) => Assert.Equal(expected, InteractiveShell.Normalize(code));
}
