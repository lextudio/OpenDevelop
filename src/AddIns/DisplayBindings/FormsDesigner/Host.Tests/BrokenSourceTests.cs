using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>Code with a syntax error, as another program can leave it: the design refuses it instead of showing a part of the form.</summary>
public sealed class BrokenSourceTests
{
	const string CSharp = "partial class Form1 : System.Windows.Forms.Form\n{\n    void InitializeComponent()\n    {\n        this.ok = new System.Windows.Forms.Button();\n        this.Controls.Add(this.ok);\n    }\n    System.Windows.Forms.Button ok;\n}\n";
	const string Basic = "Partial Class Form1\n    Inherits System.Windows.Forms.Form\n    Private Sub InitializeComponent()\n        Me.ok = New System.Windows.Forms.Button()\n        Me.Controls.Add(Me.ok)\n    End Sub\n    Friend WithEvents ok As System.Windows.Forms.Button\nEnd Class\n";

	static DesignerDocumentSnapshot Snapshot(long version, bool vb, string text, bool oneFile = false)
	{
		var extension = vb ? ".vb" : ".cs";
		var designer = oneFile ? "/project/Form1" + extension : "/project/Form1.Designer" + extension;
		return new() {
			Version = version, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = designer,
			Files = { new DesignerSourceFileSnapshot { FileName = designer, Kind = "Designer", Text = text } }
		};
	}

	static async Task<FormsDesignerHostClient> StartAsync(CancellationToken cancellation)
		=> await FormsDesignerHostClient.StartAsync("", "", cancellation, FormsDesignerHostClientTests.HostDll());

	[Theory]
	[InlineData(false, "Button();", "Button(;", 5)]
	[InlineData(false, "        this.Controls", "<<<<<<< HEAD\n        this.Controls", 6)]
	[InlineData(false, "    }\n    System.Windows.Forms.Button ok;\n}\n", "", 6)]
	[InlineData(true, "Button()", "Button(", 5)] // the line below may go on with it
	[InlineData(true, "    End Sub\n", "", 3)]
	public async Task BrokenCode_IsRefusedWithItsLine_AndTheRepairedCodeIsShown(bool vb, string good, string bad, int line)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var text = vb ? Basic : CSharp;
		var refused = await client.OpenAsync(Snapshot(1, vb, text.Replace(good, bad)), timeout.Token);
		Assert.False(refused.Accepted);
		Assert.Contains($"Form1.Designer{(vb ? ".vb" : ".cs")}({line}): ", refused.Error);

		var opened = await client.OpenAsync(Snapshot(2, vb, text), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Contains(opened.Components, component => component.Name == "ok");

		var update = await client.UpdateAsync(Snapshot(3, vb, text.Replace(good, bad)), timeout.Token);
		Assert.False(update.Accepted);
		// What the design had is still whole.
		Assert.Equal(text, (await client.FlushAsync(2, timeout.Token)).Files.SingleOrDefault(file => file.Kind == "Designer")?.Text ?? text);
	}

	/// <summary>An old form has everything in one file, where the user is typing.</summary>
	[Fact]
	public async Task HalfTypedCodeOfTheUser_InTheSameFile_DoesNotMatter()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var opened = await client.OpenAsync(Snapshot(1, false, CSharp.Replace("    System.Windows.Forms.Button ok;\n", "    System.Windows.Forms.Button ok;\n    void Typed() { var x = ; }\n"), oneFile: true), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Contains(opened.Components, component => component.Name == "ok");

		var refused = await client.UpdateAsync(Snapshot(2, false, CSharp.Replace("Button();", "Button(;"), oneFile: true), timeout.Token);
		Assert.False(refused.Accepted);
	}
}
