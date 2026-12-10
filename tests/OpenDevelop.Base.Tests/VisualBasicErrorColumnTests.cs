using System;
using System.IO;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class VisualBasicErrorColumnTests
{
	// Lines and columns as the .NET 11 Visual Basic compiler printed them.
	[Theory]
	[InlineData("\t\t\tDefaut()", 13, 4)]
	[InlineData("  \tAaa()", 7, 4)]
	[InlineData("Dim s = \"x\" \t  & Bbb()", 21, 18)]
	[InlineData("Aaa()", 1, 1)]
	[InlineData("\tAaa", 9, 6)]
	[InlineData("", 1, 1)]
	public void PrintedColumn_BecomesTheEditorColumn(string line, int printed, int expected)
		=> Assert.Equal(expected, VisualBasicErrorColumn.FromLine(line, printed));

	[Fact]
	public void OnlyVisualBasicSourceIsCorrected()
	{
		var directory = Directory.CreateTempSubdirectory("od-vb-column").FullName;
		try {
			var vb = Path.Combine(directory, "A.vb");
			var cs = Path.Combine(directory, "A.cs");
			foreach (var file in new[] { vb, cs })
				File.WriteAllText(file, "first\n\t\tAaa()\n");
			Assert.Equal(3, VisualBasicErrorColumn.FromBuildOutput(vb, 2, 9));
			Assert.Equal(9, VisualBasicErrorColumn.FromBuildOutput(cs, 2, 9));
			Assert.Equal(9, VisualBasicErrorColumn.FromBuildOutput(vb, 5, 9));
			Assert.Equal(9, VisualBasicErrorColumn.FromBuildOutput(Path.Combine(directory, "missing.vb"), 2, 9));
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}
}
