using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>The warning about an InitializeComponent that somebody edited by hand.</summary>
public sealed class HandEditTests
{
	static string Form(bool vb, string line) => vb
		? $"Partial Class Form1\n#Region \"Designer\"\nPrivate Sub InitializeComponent()\nMe.a = New System.Windows.Forms.Button()\n{line}\nEnd Sub\n#End Region\nFriend WithEvents a As System.Windows.Forms.Button\nPrivate s As String\nEnd Class\n"
		: $"partial class Form1\n{{\n#region Designer\nprivate void InitializeComponent()\n{{\nthis.a = new System.Windows.Forms.Button();\n{line}\n}}\n#endregion\nprivate System.Windows.Forms.Button a;\nprivate string s;\n}}\n";

	[Theory]
	[InlineData(false, "#if DEBUG\na.Text = \"\";\n#endif", "#if")]
	[InlineData(false, "a.Text = \"\";\n#region Mine\n#endregion", "#region", 1)]
	[InlineData(false, "if (a != null) { }", "if")]
	[InlineData(false, "for (int i = 0; i < 2; i++) { }", "for")]
	[InlineData(false, "foreach (var c in Controls) { }", "foreach")]
	[InlineData(false, "while (false) { }", "while")]
	[InlineData(false, "using (a) { }", "using")]
	[InlineData(false, "using var g = CreateGraphics();", "using")]
	[InlineData(false, "try { } finally { }", "try")]
	[InlineData(false, "switch (1) { }", "switch")]
	[InlineData(false, "a.Click += (sender, e) => Close();", "=>")]
	[InlineData(false, "a.Click += delegate { };", "delegate")]
	[InlineData(false, "void Local() { }", "Local()")]
	[InlineData(false, "a.Items.AddRange(new[] { s });\nthis.a.Items.Add(\"One\", true);", "Items.Add", 1)]
	[InlineData(false, "a.Items.Add(s, System.Windows.Forms.CheckState.Indeterminate);", "Items.Add")]
	[InlineData(true, "Me.a.items.add(\"One\", True)", "Items.Add")]
	[InlineData(true, "a.Items.Add(s, CheckState.Checked)", "Items.Add")]
	[InlineData(true, "#If DEBUG Then\na.Text = \"\"\n#End If", "#If")]
	[InlineData(true, "#Region \"Mine\"\n#End Region", "#Region")]
	[InlineData(true, "If a Is Nothing Then a.Text = \"\"", "If")]
	[InlineData(true, "If a Is Nothing Then\nEnd If", "If")]
	[InlineData(true, "For i = 0 To 1\nNext", "For")]
	[InlineData(true, "For Each c In Controls\nNext", "For")]
	[InlineData(true, "While False\nEnd While", "While")]
	[InlineData(true, "Using a\nEnd Using", "Using")]
	[InlineData(true, "Try\nFinally\nEnd Try", "Try")]
	[InlineData(true, "Select Case 1\nEnd Select", "Select")]
	[InlineData(true, "AddHandler a.Click, Sub() Close()", "Sub")]
	public void CodeThatNoDesignerWrites_IsFound(bool vb, string line, string code, int further = 0)
		=> Assert.Equal(((vb ? 5 : 7) + further, code), HandEdit.Find(Form(vb, line), vb));

	[Theory]
	[InlineData(false, "var resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1));")]
	[InlineData(false, "System.Windows.Forms.TreeNode n = new System.Windows.Forms.TreeNode(\"n\", new System.Windows.Forms.TreeNode[] { m });")]
	[InlineData(false, "this.SuspendLayout();\n((System.ComponentModel.ISupportInitialize)(this.a)).BeginInit();")]
	[InlineData(false, "this.Controls.AddRange(new System.Windows.Forms.Control[] { this.a });\nthis.Controls.AddRange(new[] { this.a });\nControls.AddRange([a]);")]
	[InlineData(false, "this.a.Items.AddRange(new[] { \"\", s });\nthis.a.Items.AddRange([\"\", this.s]);")]
	[InlineData(false, "this.a.Items.Add(\"One\");\nthis.a.Items.Add(\"One\", 0);\nthis.a.Items.Add(s, this.a.Image);")]
	[InlineData(false, "// for\n#pragma warning disable CS0618\n#nullable disable\na.Text = @\"x\nfor (;;)\n#if y\";")]
	[InlineData(true, "Dim resources = New System.ComponentModel.ComponentResourceManager(GetType(Form1))")]
	[InlineData(true, "CType(Me.a, System.ComponentModel.ISupportInitialize).BeginInit()\nAddHandler a.Click, AddressOf Me.Pressed")]
	[InlineData(true, "Me.Controls.AddRange(New System.Windows.Forms.Control() {Me.a})\nMe.Controls.AddRange({a})\nMe.a.Items.AddRange({\"\", s})")]
	[InlineData(true, "' For\n#Disable Warning BC40000\na.Text = \"If\"")]
	public void CodeOfADesigner_IsNoHandEdit(bool vb, string line) => Assert.Null(HandEdit.Find(Form(vb, line), vb));

	static string Root([CallerFilePath] string file = "")
	{
		while (!File.Exists(Path.Combine(file, "OpenDevelop.Mvp.slnx"))) file = Path.GetDirectoryName(file)!;
		return file;
	}

	/// <summary>The fixtures, samples and templates of this repository: forms that only a designer wrote.</summary>
	[Fact]
	public void FormsOfFixturesAndTemplates_GiveNoWarning()
	{
		var texts = new List<(string File, string Text)>();
		foreach (var folder in new[] { "tests/fixtures", "src/Samples", "data/templates" })
			foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), folder), "*", SearchOption.AllDirectories)) {
				if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)) continue;
				if (Path.GetExtension(file) is ".cs" or ".vb") texts.Add((file, File.ReadAllText(file)));
				else if (Path.GetExtension(file) is ".xft" or ".xpt")
					texts.AddRange(XDocument.Load(file).DescendantNodes().OfType<XText>().Select(text => (file, Regex.Replace(text.Value, @"\$\{[^}]*\}", "X"))));
			}
		texts.RemoveAll(item => !Regex.IsMatch(item.Text, @"(void|Sub) InitializeComponent"));
		Assert.True(texts.Count >= 6, $"{texts.Count} forms");
		foreach (var (file, text) in texts)
			Assert.True(HandEdit.Find(text, text.Contains("Sub InitializeComponent")) is null, file + ": " + HandEdit.Find(text, text.Contains("Sub InitializeComponent")));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task TheHost_SendsOneWarningWithItsLine(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var extension = vb ? ".vb" : ".cs";
		var state = await client.OpenAsync(new() {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension,
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source",
					Text = vb ? "Public Class Form1\nInherits System.Windows.Forms.Form\nEnd Class\n" : "partial class Form1 : System.Windows.Forms.Form { }\n" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer",
					Text = Form(vb, vb ? "If True Then\nEnd If\nTry\nFinally\nEnd Try" : "if (true) { }\ntry { } finally { }") }
			}
		}, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var warning = Assert.Single(state.Diagnostics, item => item.FileName != "");
		Assert.Equal(("Warning", vb ? 5 : 7, vb ? "If" : "if"), (warning.Severity, warning.Line, warning.Message));
	}
}
