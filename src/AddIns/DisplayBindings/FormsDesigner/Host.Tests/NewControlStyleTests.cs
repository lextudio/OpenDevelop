using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>The lines of a new control are those that Visual Studio writes.</summary>
public sealed class NewControlStyleTests
{
	static DesignerDocumentSnapshot Snapshot(bool vb, bool withComments, string comment)
	{
		string Heading(string name) => withComments ? $"        {comment}\n        {comment}{name}\n        {comment}\n" : "";
		var text = "namespace Sample\n{\npartial class Form1\n{\n    private void InitializeComponent()\n    {\n"
			+ "        this.ok = new System.Windows.Forms.Button();\n        this.SuspendLayout();\n"
			+ Heading("ok") + "        this.ok.Location = new System.Drawing.Point(5, 6);\n        this.ok.Name = \"ok\";\n        this.ok.Size = new System.Drawing.Size(75, 23);\n        this.ok.TabIndex = 4;\n"
			+ Heading("Form1") + "        this.AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);\n        this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;\n"
			+ "        this.ClientSize = new System.Drawing.Size(400, 300);\n        this.Controls.Add(this.ok);\n        this.Name = \"Form1\";\n        this.Text = \"Form1\";\n"
			+ "        this.ResumeLayout(false);\n    }\n    private System.Windows.Forms.Button ok;\n}\n}\n";
		if (vb)
			text = text.Replace("namespace Sample\n{\n", "").Replace("partial class Form1\n{\n", "Partial Class Form1\n    Inherits System.Windows.Forms.Form\n").Replace("private void InitializeComponent()\n    {\n", "Private Sub InitializeComponent()\n")
				.Replace("    }\n    private System.Windows.Forms.Button ok;\n}\n}\n", "    End Sub\n    Friend WithEvents ok As System.Windows.Forms.Button\nEnd Class\n").Replace(";\n", "\n").Replace("this.", "Me.").Replace("new ", "New ").Replace("(false)", "(False)").Replace("7F, 15F", "7.0!, 15.0!");
		var end = vb ? ".vb" : ".cs";
		return new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1" + end, DesignerFileName = "/project/Form1.Designer" + end, Language = vb ? "VisualBasic" : "CSharp",
			Files = {
				new() { FileName = "/project/Form1" + end, Kind = "Source", Text = vb ? "Public Class Form1\nEnd Class\n" : "namespace Sample\n{\n    public partial class Form1 : System.Windows.Forms.Form\n    {\n    }\n}\n" },
				new() { FileName = "/project/Form1.Designer" + end, Kind = "Designer", Text = text }
			}
		};
	}

	[Theory]
	[InlineData(false, true, "// "), InlineData(false, true, "//"), InlineData(false, false, ""), InlineData(true, true, "'"), InlineData(true, false, "")]
	public async Task ANewControl_HasATabIndex_AndAHeadingWhereTheOthersHaveOne(bool vb, bool withComments, string comment)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, withComments, comment);
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Label" }, "label1", 10, 40, cancellationToken: timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var lines = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text.Split('\n').Select(line => line.TrimStart()).ToArray();
		var first = Array.FindIndex(lines, line => line.Contains("label1.Location"));
		Assert.EndsWith(vb ? "label1.TabIndex = 5" : "label1.TabIndex = 5;", lines[first + 3]);
		Assert.Contains("label1.Text", lines[first + 4]);
		if (withComments) Assert.Equal([comment, comment + "label1", comment], lines[(first - 3)..first]);
		else Assert.Contains("ok.TabIndex", lines[first - 1]);
		Assert.Equal(withComments, lines.Contains(comment + "Form1"));
	}

	[Theory]
	[InlineData(false, "", "", "object sender, System.EventArgs e", "object sender, System.Windows.Forms.MouseEventArgs e")]
	[InlineData(false, "using System;\n", "", "object sender, EventArgs e", "object sender, System.Windows.Forms.MouseEventArgs e")]
	[InlineData(false, "using System; using System.Windows.Forms;\n", "", "object sender, EventArgs e", "object sender, MouseEventArgs e")]
	[InlineData(false, "using S = System; using static System.Math;\n", "System.Windows.Forms", "object sender, System.EventArgs e", "object sender, MouseEventArgs e")]
	[InlineData(false, "", "System|System.Windows.Forms", "object sender, EventArgs e", "object sender, MouseEventArgs e")]
	[InlineData(true, "", "", "sender As Object, e As System.EventArgs", "sender As Object, e As System.Windows.Forms.MouseEventArgs")]
	[InlineData(true, "Imports system\n", "", "sender As Object, e As EventArgs", "sender As Object, e As System.Windows.Forms.MouseEventArgs")]
	[InlineData(true, "", "System|System.Windows.Forms", "sender As Object, e As EventArgs", "sender As Object, e As MouseEventArgs")]
	public async Task ANewHandler_NamesItsTypesAsTheFileCan(bool vb, string usings, string ofProject, string click, string mouse)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, false, "");
		snapshot.Files[0].Text = usings + snapshot.Files[0].Text;
		snapshot.GlobalUsingNamespaces.AddRange(ofProject.Split('|', StringSplitOptions.RemoveEmptyEntries));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		await client.OpenAsync(snapshot, timeout.Token);
		await client.SetEventAsync(1, "ok", "Click", "ok_Click", timeout.Token);
		await client.SetEventAsync(1, "ok", "MouseDown", "ok_MouseDown", timeout.Token);
		var text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Source").Text;
		Assert.Contains("ok_Click(" + click + ")", text);
		Assert.Contains("ok_MouseDown(" + mouse + ")", text);
	}
}
