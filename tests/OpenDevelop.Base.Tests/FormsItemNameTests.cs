using ICSharpCode.FormsDesigner.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A menu item that is typed into "Type Here" is named after its text, as in Visual Studio.</summary>
public sealed class FormsItemNameTests
{
	const string MenuItem = "System.Windows.Forms.ToolStripMenuItem";

	[Theory]
	[InlineData("File", false, "fileToolStripMenuItem")]
	[InlineData("File", true, "FileToolStripMenuItem")]
	[InlineData("&Save as...", false, "saveAsToolStripMenuItem")]
	[InlineData("save &As...", true, "SaveAsToolStripMenuItem")]
	[InlineData("3D View", false, "dViewToolStripMenuItem")]
	[InlineData("Zoom 100%", false, "zoom100ToolStripMenuItem")]
	[InlineData("文件", false, "文件ToolStripMenuItem")]
	[InlineData("Open", false, "openToolStripMenuItem2")]
	[InlineData("-", false, null)]
	[InlineData("42", false, null)]
	[InlineData("", true, null)]
	public void FromText(string text, bool visualBasic, string? expected)
		=> Assert.Equal(expected, NewComponentName.FromText(text, MenuItem, visualBasic,
			new HashSet<string> { "openToolStripMenuItem", "openToolStripMenuItem1" }));

	[Fact]
	public void FromText_InVisualBasic_CaseMakesNoOtherName()
		=> Assert.Equal("FileToolStripMenuItem1", NewComponentName.FromText("File", MenuItem, true,
			new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "fileToolStripMenuItem" }));
}
