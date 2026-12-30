using Debugger.AddIn.TreeModel;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class VisualBasicTypeNameTests
{
	[Theory]
	[InlineData("int", "Integer")]
	[InlineData("bool?", "Boolean?")]
	[InlineData("int[]", "Integer()")]
	[InlineData("float[2, 3][]", "Single(,)()")]
	[InlineData("System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<int[]>>", "System.Collections.Generic.Dictionary(Of String, System.Collections.Generic.List(Of Integer()))")]
	[InlineData("(int, string)", "(Integer, String)")]
	[InlineData("App.string.Printer", "App.string.Printer")]
	[InlineData("App.Program.<Main>d__0", "App.Program.<Main>d__0")]
	[InlineData("", "")]
	public void TheNamesOfCSharpAreWrittenAsVisualBasic(string type, string expected)
		=> Assert.Equal(expected, VisualBasicTypeName.From(type));
}