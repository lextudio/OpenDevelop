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
		Assert.Equal(7, HandlerDeclaration.FindLine(source, "Form1", "Button1_Click", visualBasic: false));
		Assert.Equal(0, HandlerDeclaration.FindLine(source, "Form1", "button1_click", visualBasic: false));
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
		Assert.Equal(5, HandlerDeclaration.FindLine(source, "form1", "Button1_Click", visualBasic: true));
	}

	[Fact]
	public void AFormInOneFile_HasItsHandlersThere()
	{
		const string csharp = "class Data { }\nclass Form1 {\n\tvoid InitializeComponent() { }\n\tvoid Form1_Load(object sender, System.EventArgs e) { }\n}";
		Assert.Equal(4, HandlerDeclaration.FindLine(csharp, HandlerDeclaration.FormClass(csharp, visualBasic: false), "Form1_Load", visualBasic: false));

		const string visualBasic = "Class Form1\n\tSub initializeComponent()\n\tEnd Sub\n\tSub Form1_Load(sender As Object, e As EventArgs)\n\tEnd Sub\nEnd Class";
		Assert.Equal(4, HandlerDeclaration.FindLine(visualBasic, HandlerDeclaration.FormClass(visualBasic, visualBasic: true), "Form1_Load", visualBasic: true));
	}
}
