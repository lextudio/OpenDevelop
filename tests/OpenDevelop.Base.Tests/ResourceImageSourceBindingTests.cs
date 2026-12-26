using ICSharpCode.FormsDesigner.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class ResourceImageSourceBindingTests
{
	[Fact]
	public void CSharpBinding_AddsConventionalResourceDeclarationAndAssignmentBeforeResumeLayout()
	{
		const string source = "partial class Form1 { void InitializeComponent() { this.button1 = new Button(); this.ResumeLayout(false); } Button button1; }";

		var added = ResourceImageSourceBinding.TryAddBinding(source, false, "button1", "Image", "System.Drawing.Image", "button1.Image", out var updated, out var error);

		Assert.True(added, error);
		Assert.Contains("System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1));", updated);
		Assert.Contains("this.button1.Image = ((System.Drawing.Image)(resources.GetObject(\"button1.Image\")));", updated);
		Assert.True(updated.IndexOf("this.button1.Image", StringComparison.Ordinal) < updated.IndexOf("this.ResumeLayout", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData(false, "resources", "var resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1));")]
	[InlineData(false, "res", "System.ComponentModel.ComponentResourceManager res = new System.ComponentModel.ComponentResourceManager(typeof(Form1));")]
	[InlineData(true, "resources", "Dim resources As System.ComponentModel.ComponentResourceManager = New System.ComponentModel.ComponentResourceManager(GetType(Form1))")]
	[InlineData(true, "res", "Dim res As New System.ComponentModel.ComponentResourceManager(GetType(Form1))")]
	public void AForm_HasOneResourceManager_ForAllImages(bool vb, string name, string declaration)
	{
		var source = vb ? "Partial Class Form1\nPrivate Sub InitializeComponent()\n" + declaration + "\nMe.button1 = New Button()\nMe.ResumeLayout(False)\nEnd Sub\nEnd Class"
			: "partial class Form1 { void InitializeComponent() {\n" + declaration + "\nthis.button1 = new Button();\nthis.ResumeLayout(false); } }";
		foreach (var property in new[] { "Image", "BackgroundImage" }) {
			string error;
			Assert.True(ResourceImageSourceBinding.TryAddBinding(source, vb, "button1", property, "System.Drawing.Image", "button1." + property, out source, out error), error);
			Assert.Contains(name + ".GetObject(\"button1." + property + "\")", source);
		}
		Assert.Equal(2, source.Split(vb ? "New System.ComponentModel" : "new System.ComponentModel").Length);
	}

	[Fact]
	public void CSharpBinding_RejectsExistingAssignment()
	{
		const string source = "partial class Form1 { void InitializeComponent() { this.button1.Image = null; } Button button1; }";

		Assert.False(ResourceImageSourceBinding.TryAddBinding(source, false, "button1", "Image", "System.Drawing.Image", "button1.Image", out var updated, out var error));
		Assert.Equal(source, updated);
		Assert.Contains("already", error, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void CSharpBinding_BindsTheRootIconAndRejectsUnexpectedPropertyTypes()
	{
		const string source = "partial class Form1 { void InitializeComponent() { this.Name = \"Form1\"; } }";

		Assert.True(ResourceImageSourceBinding.TryAddBinding(source, false, "$this", "Icon", "System.Drawing.Icon", "$this.Icon", out var updated, out var error), error);
		Assert.Contains("this.Icon = ((System.Drawing.Icon)(resources.GetObject(\"$this.Icon\")));", updated);
		Assert.False(ResourceImageSourceBinding.TryAddBinding(source, false, "button1", "Image", "System.Drawing.Image); Inject()", "button1.Image", out _, out _));
	}

	[Fact]
	public void VisualBasicBinding_AddsConventionalResourceDeclarationAndAssignment()
	{
		const string source = "Partial Class Form1\nPrivate Sub InitializeComponent()\nMe.button1 = New Button()\nMe.ResumeLayout(False)\nEnd Sub\nPrivate button1 As Button\nEnd Class";

		var added = ResourceImageSourceBinding.TryAddBinding(source, true, "button1", "Image", "System.Drawing.Image", "button1.Image", out var updated, out var error);

		Assert.True(added, error);
		Assert.Contains("Dim resources As System.ComponentModel.ComponentResourceManager = New System.ComponentModel.ComponentResourceManager(GetType(Form1))\n", updated);
		Assert.Contains("Me.button1.Image = CType(resources.GetObject(\"button1.Image\"), System.Drawing.Image)\n", updated);
		Assert.True(updated.IndexOf("Me.button1.Image", StringComparison.Ordinal) < updated.IndexOf("Me.ResumeLayout", StringComparison.Ordinal));
	}
}
