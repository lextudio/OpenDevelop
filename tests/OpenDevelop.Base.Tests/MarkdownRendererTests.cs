using System.Windows.Documents;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class MarkdownRendererTests
{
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
