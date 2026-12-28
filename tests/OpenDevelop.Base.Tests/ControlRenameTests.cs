using ICSharpCode.FormsDesigner.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class ControlRenameTests
{
	const string Before = "this.button1 = new Button();\r\nthis.button1.Text = \"button1\";\r\nthis.button1.Name = \"button1\";\r\nthis.button1.Click += button1_Click;\r\n";
	static readonly string After = Before.Replace("button1", "okBtn").Replace("okBtn_Click", "button1_Click").Replace("Text = \"okBtn\"", "Text = \"button1\"");

	[Fact]
	public void ARename_IsFoundAndTakenBackAfterOtherEdits()
	{
		var rename = ControlRename.Find(Before, After);
		Assert.Equal(new ControlRename("button1", "okBtn"), rename);
		Assert.Equal(Before, rename!.Revert(After));
		Assert.Equal(Before + "this.button1.Left = 5;", rename.Revert(After + "this.okBtn.Left = 5;"));
		Assert.Equal(After, rename.Apply(Before));
		Assert.Null(rename.Revert(After + "this.button1 = null;")); // the old name went to another control
	}

	[Fact]
	public void ARenameWithResources_IsNone()
		=> Assert.Null(ControlRename.Find("this.pic.Image = Get(\"pic.Image\");", "this.photo.Image = Get(\"photo.Image\");"));

	[Theory]
	[InlineData(Before)]
	[InlineData("this.okBtn = new Button();\r\nthis.button1.Click += button1_Click;\r\n")]
	[InlineData(Before + "this.x = 1;")]
	[InlineData("this.a = new Button();\r\nthis.b.Name = \"button1\";\r\nthis.button1.Click += button1_Click;\r\n")]
	public void AnotherEdit_IsNoRename(string after) => Assert.Null(ControlRename.Find(Before, after));
}
