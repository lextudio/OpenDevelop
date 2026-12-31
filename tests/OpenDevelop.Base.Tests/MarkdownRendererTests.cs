using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class MarkdownRendererTests
{
	[UIFact]
	public void ListsWithoutTheSymbolFontHaveBulletsInTheirText()
	{
		static List Item(params Block[] blocks)
		{
			var list = new List { MarkerStyle = TextMarkerStyle.Disc };
			var item = new ListItem();
			item.Blocks.AddRange(blocks);
			list.ListItems.Add(item);
			ListBullets.Write(list);
			Assert.Equal(TextMarkerStyle.None, list.MarkerStyle);
			return list;
		}
		static string[] Text(List list) => list.ListItems.FirstListItem.Blocks.Select(b => b is Paragraph p ? string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text)).Replace("\u00a0", "") : b.GetType().Name).ToArray();

		var plain = Item(new Paragraph(new Run("One")));
		Assert.Equal(["\u2022One"], Text(plain));
		Assert.True(((Paragraph)plain.ListItems.FirstListItem.Blocks.FirstBlock).TextIndent < 0);
		Assert.Equal(["\u2022"], Text(Item()));
		Assert.Equal(["\u2022"], Text(Item(new Paragraph())));
		Assert.Equal(["\u2022", "code"], Text(Item(new Paragraph(new Run("code")) { FontFamily = new FontFamily("Consolas") })));
		Assert.Equal(["\u2022", "List"], Text(Item(plain)));

		var numbers = new List { MarkerStyle = TextMarkerStyle.Decimal };
		numbers.ListItems.Add(new ListItem(new Paragraph(new Run("One"))));
		ListBullets.Write(numbers);
		Assert.Equal(TextMarkerStyle.Decimal, numbers.MarkerStyle);
		Assert.Equal(["One"], Text(numbers));
	}

	[UITheory]
	[InlineData("Syntax: &lt;color&gt; &amp; more", "Syntax: <color> & more")]
	[InlineData("from $5 to $6$", "from $5 to $6$")]
	[InlineData("a [^1]\n\n[^1]: note", null)]
	public void ATextNeverShowsTheNameOfAType(string markdown, string? expected)
	{
		var document = ICSharpCode.SharpDevelop.MarkdownRenderer.Render(markdown);
		string text = new TextRange(document.ContentStart, document.ContentEnd).Text.Trim();
		Assert.DoesNotContain("Markdig", text);
		if (expected != null)
			Assert.Equal(expected, text);
	}

	[UIFact]
	public void ATaskListKeepsItsMarks()
	{
		var document = ICSharpCode.SharpDevelop.MarkdownRenderer.Render("- [x] done\n- [ ] open");
		string text = new TextRange(document.ContentStart, document.ContentEnd).Text;
		Assert.Contains("[x] done", text);
		Assert.Contains("[ ] open", text);
	}

	[UIFact]
	public void MarkdownRendererBuildsHeadingsCodeAndTables()
	{
		var document = ICSharpCode.SharpDevelop.MarkdownRenderer.Render("""
		# Heading

		```csharp
		var value = 1;
		```

		| Name | Value |
		| --- | --- |
		| one | 1 |
		""");

		Assert.Contains(document.Blocks, block => block is Paragraph paragraph && paragraph.FontSize > 13);
		Assert.Contains(document.Blocks, block => block is BlockUIContainer);
		Assert.Contains(document.Blocks, block => block is Table);
	}
}
