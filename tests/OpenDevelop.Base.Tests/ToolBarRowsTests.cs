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

	static ToolBarRows Restart(ToolBarRows rows, params string[] ids) => new(ids.Length == 0 ? Ids : ids, XElement.Parse(rows.Save().ToString()));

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
		rows = Restart(Restart(rows, "A", "C", "D"));
		Assert.Equal([true, false, true, true], Ids.Select(rows.IsVisible));
		rows.SetVisible("B", true);
		Assert.True(Restart(rows).IsVisible("B"));
	}

	[Fact]
	public void ReadsTheLayoutOf600()
	{
		var rows = new ToolBarRows(Ids, XElement.Parse("<ToolBarLayout><Strip id=\"C\" /><Strip id=\"gone\" /><Strip id=\"a\" /></ToolBarLayout>"));
		Assert.Equal("CaBD", Show(rows, 1000));
		Assert.All(Ids, id => Assert.True(rows.IsVisible(id)));
	}
}
