using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Parser;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class CommentTagScannerTests
{
	static readonly string[] tokens = { "TODO", "FIXME" };

	static string[] Scan(string fileName, string text) =>
		CommentTagScanner.Scan(FileName.Create("/work/" + fileName), text, tokens)
			.Select(t => $"{t.Region.BeginLine},{t.Region.BeginColumn} {t.Key}{t.CommentString}").ToArray();

	[Theory]
	[InlineData("a.cs", "int a; // TODO: x", "1,8 TODO: x")]
	[InlineData("a.cs", "var u = \"http://x\"; // TODO: x", "1,21 TODO: x")]
	[InlineData("a.cs", "var u = \"a\\\"//\"; // TODO: x", "1,18 TODO: x")]
	[InlineData("a.cs", "var u = @\"c:\\\"; // TODO: x", "1,17 TODO: x")]
	[InlineData("a.cs", "var u = '\"'; // TODO: x", "1,14 TODO: x")]
	[InlineData("a.cs", "var u = '\\''; // TODO: x", "1,15 TODO: x")]
	[InlineData("a.cs", "/* see http://x */ // TODO: x", "1,20 TODO: x")]
	[InlineData("a.cs", "/*\n// TODO: x\n*/", "2,1 TODO: x")]
	[InlineData("a.cs", "var u = @\"\n// TODO: text\n\"; // TODO: x", "3,4 TODO: x")]
	[InlineData("a.cs", "var u = \"\"\"\n// TODO: text \"\n\"\"\"; // TODO: x", "3,6 TODO: x")]
	[InlineData("a.fs", "let f (x: 'a) = x // TODO: x", "1,19 TODO: x")]
	[InlineData("a.ts", "let u = 'http://x' // TODO: x", "1,20 TODO: x")]
	[InlineData("a.vb", "Dim a ' TODO: x", "1,7 TODO: x")]
	[InlineData("a.vb", "Dim a = \"it's\" ' TODO: x", "1,16 TODO: x")]
	[InlineData("a.vb", "Dim a = \"it\"\"'s\" ' TODO: x", "1,18 TODO: x")]
	[InlineData("a.vb", "REM TODO: x", "1,1 TODO: x")]
	[InlineData("a.vb", "a = 1 : rem FIXME: x", "1,9 FIXME: x")]
	public void Finds_the_task_of_the_first_real_line_comment(string fileName, string text, string expected)
	{
		Assert.Equal(new[] { expected }, Scan(fileName, text));
	}

	[Theory]
	[InlineData("a.cs", "var u = \"// TODO: x\";")]
	[InlineData("a.cs", "// XTODO: x")]
	[InlineData("a.cs", "// todo: x")]
	[InlineData("a.cs", "/* TODO: x */")]
	[InlineData("a.cs", "/// TODO: x")]
	[InlineData("a.vb", "Dim a = \"' TODO: x\"")]
	[InlineData("a.vb", "Remove TODO")]
	[InlineData("a.vb", "a = b.Rem TODO")]
	[InlineData("a.vb", "a = b // TODO: x")]
	public void Ignores_other_text(string fileName, string text)
	{
		Assert.Empty(Scan(fileName, text));
	}
}
