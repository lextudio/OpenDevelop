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

	const string CodeBefore = "void InitializeComponent()\r\n{\r\n    button1 = new Button();\r\n    button1.Text = \"OK\";\r\n    Controls.Add(button1);\r\n}\r\n";
	static readonly string CodeAfter = CodeBefore.Replace("    Controls", "    button1.Click += button1_Click;\r\n    Controls");

	[Fact]
	public void ANewHandlersLine_IsTakenBackAndPutBack()
	{
		var line = HandlerLine.Find(CodeBefore, CodeAfter)!;
		Assert.Equal(new HandlerLine("button1.Click += button1_Click;", "button1.Text = \"OK\";"), line);
		Assert.Equal(CodeBefore, line.Revert(CodeAfter));
		Assert.Equal(CodeAfter, line.Apply(CodeBefore));
		// The design was changed since.
		Assert.Equal(CodeBefore.Replace("OK", "Yes"), line.Revert(CodeAfter.Replace("OK", "Yes")));
		Assert.Null(line.Apply(CodeBefore.Replace("OK", "Yes")));
		Assert.Null(line.Apply(CodeAfter));
		Assert.Null(line.Revert(CodeBefore));
	}

	[Fact]
	public void ANewHandlersLine_CanBringTheHeadingOfItsControl()
	{
		var after = CodeBefore.Replace("    Controls", "    // \r\n    // button1\r\n    // \r\n    this.button1.Click += this.button1_Click;\r\n    Controls");
		Assert.Equal("this.button1.Click += this.button1_Click;", HandlerLine.Find(CodeBefore, after)?.Line);
	}

	[Theory]
	[InlineData("    button1.Left = 5;\r\n")]
	[InlineData("    button1.Click += button1_Click;\r\n    button1.Left = 5;\r\n")]
	public void AnotherChange_IsNoHandlersLine(string added)
		=> Assert.Null(HandlerLine.Find(CodeBefore, CodeBefore.Replace("    Controls", added + "    Controls")));

	[Fact]
	public void AddHandlerOfVisualBasic_IsAHandlersLine()
		=> Assert.Equal("AddHandler Me.Timer1.Tick, AddressOf Me.Timer1_Tick", HandlerLine.Find("Sub A()\n    B()\nEnd Sub", "Sub A()\n    B()\n    AddHandler Me.Timer1.Tick, AddressOf Me.Timer1_Tick\nEnd Sub")?.Line);
}
