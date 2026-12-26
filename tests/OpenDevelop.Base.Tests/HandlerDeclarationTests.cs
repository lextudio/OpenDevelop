using ICSharpCode.FormsDesigner.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Where the Forms designer goes for the handler of an event.</summary>
public sealed class HandlerDeclarationTests
{
	[Fact]
	public void CSharp_FindsTheDeclarationInTheFormsClass()
	{
		const string source = """
			class Other { void Button1_Click(object sender, System.EventArgs e) { } }
			partial class Form1 {
				// Button1_Click(
				void Start() { Button1_Click(null, null); }
				void MyButton1_Click(object sender, System.EventArgs e) { }
				void Button1_Click() { }
				void Button1_Click(object sender, System.EventArgs e) { }
			}
			""";
		Assert.Equal(7, HandlerDeclaration.FindPlace(source, "Form1", "Button1_Click", visualBasic: false).Line);
		Assert.Equal(0, HandlerDeclaration.FindPlace(source, "Form1", "button1_click", visualBasic: false).Line);
	}

	[Fact]
	public void VisualBasic_IgnoresCase()
	{
		const string source = """
			Partial Class Form1
				Sub Start()
					Button1_Click(Nothing, Nothing)
				End Sub
				Private Sub button1_click(sender As Object, e As EventArgs) Handles Button1.Click
				End Sub
			End Class
			""";
		Assert.Equal(5, HandlerDeclaration.FindPlace(source, "form1", "Button1_Click", visualBasic: true).Line);
	}

	[Fact]
	public void AFormInOneFile_HasItsHandlersThere()
	{
		const string csharp = "class Data { }\nclass Form1 {\n\tvoid InitializeComponent() { }\n\tvoid Form1_Load(object sender, System.EventArgs e) { }\n}";
		Assert.Equal(4, HandlerDeclaration.FindPlace(csharp, HandlerDeclaration.FormClass(csharp, visualBasic: false), "Form1_Load", visualBasic: false).Line);

		const string visualBasic = "Class Form1\n\tSub initializeComponent()\n\tEnd Sub\n\tSub Form1_Load(sender As Object, e As EventArgs)\n\tEnd Sub\nEnd Class";
		Assert.Equal(4, HandlerDeclaration.FindPlace(visualBasic, HandlerDeclaration.FormClass(visualBasic, visualBasic: true), "Form1_Load", visualBasic: true).Line);
	}

	[Theory]
	[InlineData(false, "class Form1 {\n\tvoid A()\n\t{\n\t\t\n\t}\n}", 4, 3)]
	[InlineData(false, "class Form1 {\n\tvoid A()\n\t{\n\t\t// note\n\t\tClose();\n\t}\n}", 5, 3)]
	[InlineData(false, "class Form1 {\n\tvoid A()\n\t{\n\t}\n}", 2, 7)]
	[InlineData(false, "class Form1 {\n\tvoid A() => Close();\n}", 2, 7)]
	[InlineData(true, "Class Form1\n    Sub A()\n        \n    End Sub\nEnd Class", 3, 9)]
	[InlineData(true, "Class Form1\n    Sub A()\n        Close()\n    End Sub\nEnd Class", 3, 9)]
	public void TheCaretGoesIntoTheMethod(bool visualBasic, string source, int line, int column)
		=> Assert.Equal((line, column), HandlerDeclaration.FindPlace(source, "Form1", "A", visualBasic));
}
