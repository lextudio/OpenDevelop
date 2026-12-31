using System.Text.RegularExpressions;
using ICSharpCode.SharpDevelop.Gui;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the Output window makes links of.</summary>
public sealed class OutputLinkPatternsTests
{
	static string? Place(Regex pattern, string line)
		=> pattern.Match(line) is { Success: true } match ? string.Join("|", match.Groups.Cast<Group>().Skip(1).Select(g => g.Value)) : null;

	[Theory]
	[InlineData("   at N.Sums.Bad() in /src/My Tests/T.cs:line 7", "/src/My Tests/T.cs|7")]
	[InlineData("    at N.Sums.Bad() in /src/T.cs:7", "/src/T.cs|7")]
	[InlineData(@"   at N.Sums.Bad() in C:\T2\T.cs:line 7", @"C:\T2\T.cs|7")]
	[InlineData(@"    at N.Sums.Bad() in C:\T2\T.cs:7", @"C:\T2\T.cs|7")]
	[InlineData("   at System.Number.Parse(String s)", null)]
	[InlineData("Now listening on: http://localhost:5000", null)]
	public void StackFrames(string line, string? place) => Assert.Equal(place, Place(OutputLinkPatterns.StackFrame, line));

	[Theory]
	[InlineData("/src/T.cs(10,5): error CS1002: ; expected [/src/T.csproj]", "/src/T.cs|10|5")]
	[InlineData("        /src/T.cs(9,0): at N.Sums.Row(Int32 n)", "/src/T.cs|9|0")]
	[InlineData(@"C:\T2\T.cs(10,5): error CS1002: ; expected", @"C:\T2\T.cs|10|5")]
	[InlineData("see https://example.com/a(1,2)", null)]
	[InlineData("and/or(1,2)", null)]
	public void LinesAndColumns(string line, string? place) => Assert.Equal(place, Place(OutputLinkPatterns.LineAndColumn, line));

	[Theory]
	[InlineData("/src/a.cpp(12): error C2065", "/src/a.cpp|12")]
	[InlineData(@"C:\src\a.cpp(12) : error C2065", @"C:\src\a.cpp|12")]
	public void LinesOnly(string line, string place) => Assert.Equal(place, Place(OutputLinkPatterns.LineOnly, line));

	[Fact]
	public void OnlyAFileThatExistsIsALink()
	{
		string file = Path.Combine(Directory.CreateTempSubdirectory("links #1 ").FullName, "a b%20.cs");
		try {
			File.WriteAllText(file, "");
			Assert.Equal(file, OutputLinkPatterns.ExistingFile(OutputLinkPatterns.LineAndColumn.Match(file + "(1,2): error"))?.LocalPath);
			Assert.Null(OutputLinkPatterns.ExistingFile(OutputLinkPatterns.LineAndColumn.Match(file + ".gone(1,2): error")));
			Assert.Null(OutputLinkPatterns.ExistingFile(OutputLinkPatterns.LineAndColumn.Match(Path.GetDirectoryName(file) + "(1,2)")));
		} finally {
			Directory.Delete(Path.GetDirectoryName(file)!, true);
		}
	}
}
