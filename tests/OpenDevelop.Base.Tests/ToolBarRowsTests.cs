using System.Linq;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The tool bars of the main window. Each strip is 100 wide here.</summary>
public sealed class ToolBarRowsTests
{
	static readonly string[] Ids = ["A", "B", "C", "D"];

	static string Show(ToolBarRows rows, double width) => string.Join("|", rows.Wrap(width, _ => 100).Select(row => string.Concat(row)));

	static void Drag(ToolBarRows rows, string id, string result) => rows.Moved(id, result.Split('|').Select(row => row.Select(c => c.ToString())));

	static ToolBarRows Restart(ToolBarRows rows) => new(Ids, XElement.Parse(rows.SaveRows(null).ToString()));

	[Fact]
	public void WrapsOnlyWhatDoesNotFit()
	{
		var rows = new ToolBarRows(Ids, null);
		Assert.Equal("AB|CD", Show(rows, 250));
		Assert.Equal("A|B|C|D", Show(rows, 50));
		Assert.Equal("ABCD", Show(rows, 400));
	}

	[Theory]
	[InlineData(1000, "C", "CABD", "CABD", "CA|BD")] // in its row
	[InlineData(1000, "D", "ABC|D", "ABC|D", "AB|C|D")] // to a new row below
	[InlineData(1000, "D", "D|ABC", "D|ABC", "D|AB|C")] // to a new row above
	[InlineData(250, "D", "AB|DC", "ABDC", "AB|DC")] // in a wrapped row, which stays only wrapped
	[InlineData(250, "B", "A|CBD", "A|CBD", "A|CB|D")] // to a wrapped row
	[InlineData(250, "C", "ACB|D", "ACBD", "AC|BD")] // out of a wrapped row
	[InlineData(250, "A", "AB|CD", "ABCD", "AB|CD")] // a click on the grip
	public void ADraggedStripKeepsItsPlace(double width, string dragged, string result, string wide, string narrow)
	{
		var rows = new ToolBarRows(Ids, null);
		Show(rows, width);
		Drag(rows, dragged, result);

		foreach (var after in new[] { Restart(rows), rows }) {
			Assert.Equal(narrow, Show(after, 250));
			Assert.Equal(wide, Show(after, 1000));
		}
	}

	[Fact]
	public void TheRowsOfTheUserStayWhenTheirFirstStripLeaves()
	{
		var rows = new ToolBarRows(Ids, null);
		Show(rows, 1000);
		Drag(rows, "C", "ABD|C");
		Drag(rows, "D", "AB|CD");
		Drag(rows, "C", "ACB|D");
		Assert.Equal("ACB|D", Show(rows, 1000));
		Drag(rows, "D", "ACBD");
		Assert.Equal("ACBD", Show(rows, 1000));
	}

	[Fact]
	public void AHiddenStripStaysHiddenAndTakesNoRoom()
	{
		var rows = new ToolBarRows(Ids, null);
		rows.SetVisible("B", false);
		Assert.Equal("ABC|D", Show(rows, 200));

		// Also when its add-in is disabled for a while.
		var saved = rows.SaveRows(null);
		var without = new ToolBarRows(["A", "C", "D"], saved);
		Show(without, 1000);
		Assert.True(without.Moved("D", [["D", "A", "C"]]));
		saved = without.SaveRows(saved);
		rows = new ToolBarRows(Ids, saved);
		Assert.Equal([true, false, true, true], Ids.Select(rows.IsVisible));
		Assert.Equal("DACB", Show(rows, 1000));
		rows.SetVisible("B", true);
		Assert.True(new ToolBarRows(Ids, rows.SaveVisible(saved, "B")).IsVisible("B"));
	}

	[Fact]
	public void AnotherWindowsChangeStays()
	{
		var saved = XElement.Parse("<Strips><Strip id='A'/><Strip id='user:1' name='Mine'/><Strip id='B'/></Strips>");
		string[] ids = ["A", "B", "C", "user:1"];
		var rows = new ToolBarRows(ids, saved);
		Assert.Equal("Mine", rows.NameOf("user:1"));
		// Another window hides A, deletes the strip of the user and makes a new one.
		saved = XElement.Parse("<Strips><Strip id='A' visible='false'/><Strip id='B' future='x'/><Strip id='user:2' name='Other'/></Strips>");
		Show(rows, 1000);
		Assert.False(rows.Moved("B", [["A", "user:1", "B", "C"]]));
		Assert.True(rows.Moved("B", [["B", "A", "user:1", "C"]]));
		string Text(XElement strips) => string.Concat(strips.Elements()).Replace("\"", "'");
		Assert.Equal("<Strip id='B' future='x' /><Strip id='A' visible='false' /><Strip id='C' /><Strip id='user:2' name='Other' />", Text(rows.SaveRows(saved)));
		rows.SetVisible("C", false);
		Assert.Equal("<Strip id='A' visible='false' /><Strip id='B' future='x' /><Strip id='user:2' name='Other' /><Strip id='C' visible='false' />", Text(rows.SaveVisible(saved, "C")));
	}

	[Theory]
	[InlineData("BACD", "B", 30, "BACD")] // the tray swapped them already
	[InlineData("ABCD", "B", 30, "BACD")] // A was narrowed to its arrow
	[InlineData("ABCD", "B", 80, "ABCD")] // only a little to the left
	[InlineData("ABCD", "D", 60, "ADBC")]
	[InlineData("BCAD", "A", 200, "BCAD")]
	[InlineData("ABCD", "C", 0, "CABD")]
	public void AStripTakesThePlaceItWasDroppedAt(string row, string dragged, double place, string expected)
	{
		Assert.Equal(expected, string.Concat(ToolBarRows.Drop(row.Select(c => c.ToString()), dragged, place, _ => 100)));
	}

	[Fact]
	public void ReadsTheLayoutOf600()
	{
		var rows = new ToolBarRows(Ids, XElement.Parse("<ToolBarLayout><Strip id=\"C\" /><Strip id=\"gone\" /><Strip id=\"a\" /></ToolBarLayout>"));
		Assert.Equal("CaBD", Show(rows, 1000));
		Assert.All(Ids, id => Assert.True(rows.IsVisible(id)));
	}
}
