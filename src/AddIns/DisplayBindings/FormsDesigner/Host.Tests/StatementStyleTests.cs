using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

static class SourceTextExtensions
{
	/// <summary>The text without "this." and "Me.", for tests that are about something else.</summary>
	public static string WithoutSelf(this string source) => source.Replace("this.", "", StringComparison.Ordinal).Replace("Me.", "", StringComparison.Ordinal);
}

/// <summary>An edit changes only its own statements in a file from Visual Studio. All others keep their "this.", blank lines, comments and
/// line breaks.</summary>
public sealed class StatementStyleTests
{
	const string CSharp = """
		namespace Sample
		{
			partial class Form1
			{
				private void InitializeComponent()
				{
					this.components = new System.ComponentModel.Container();

					this.button1 = new System.Windows.Forms.Button();
					this.listBox1 = new System.Windows.Forms.ListBox();
					this.SuspendLayout();
					//
					// button1
					//
					this.button1.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left)));
					this.button1.Location = new System.Drawing.Point(12, 20); // by hand
					this.button1.Name = "button1";
					this.button1.Text = "one";
					this.button1.Click += new System.EventHandler(this.button1_Click);
					//
					// listBox1
					//
					this.listBox1.Items.AddRange(new object[] {
					"a",
					"b"});
					this.listBox1.Location = new System.Drawing.Point(12, 60);
					this.listBox1.Name = "listBox1";
					//
					// Form1
					//
					this.ClientSize = new System.Drawing.Size(300, 200);
					this.Controls.Add(this.listBox1);
					this.Controls.Add(this.button1);
					this.Name = "Form1";
					this.ResumeLayout(false);

				}

				private System.ComponentModel.IContainer components;
				private System.Windows.Forms.Button button1;
				private System.Windows.Forms.ListBox listBox1;
			}
		}

		""";

	const string VisualBasic = """
		Partial Class Form1
		    Inherits System.Windows.Forms.Form

		    Private Sub InitializeComponent()
		        Me.button1 = New System.Windows.Forms.Button()

		        Me.SuspendLayout()
		        '
		        'Button1
		        '
		        Me.Button1.Location = New System.Drawing.Point(12, 20) ' by hand
		        Me.Button1.Name = "Button1"
		        Me.Button1.Text = "one"
		        '
		        'Form1
		        '
		        Me.ClientSize = New System.Drawing.Size(300, 200)
		        Me.Controls.Add(Me.Button1)
		        Me.Name = "Form1"
		        Me.ResumeLayout(False)

		    End Sub

		    Friend WithEvents Button1 As System.Windows.Forms.Button
		End Class

		""";

	[Theory]
	[InlineData(false, true, "\r\n")]
	[InlineData(false, false, "\n")]
	[InlineData(true, true, "\r\n")]
	[InlineData(true, false, "\n")]
	public async Task AnEditChangesOnlyItsOwnStatements(bool vb, bool withSelf, string eol)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var self = vb ? "Me." : "this.";
		var button = vb ? "Button1" : "button1";
		var end = vb ? "" : ";";
		// Visual Studio puts a space at the end of these lines.
		var source = (vb ? VisualBasic : CSharp).ReplaceLineEndings("\n").Replace("//\n", "// \n").ReplaceLineEndings(eol);
		if (!withSelf) source = source.Replace(self, "");
		var own = withSelf ? self : "";
		var extension = vb ? "vb" : "cs";
		var opened = await client.OpenAsync(new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1." + extension, DesignerFileName = "/project/Form1.Designer." + extension,
			Language = vb ? "VisualBasic" : "CSharp",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1." + extension, Kind = "Source", Text = vb ? "Public Class Form1\nEnd Class\n"
					: "namespace Sample { partial class Form1 : System.Windows.Forms.Form { void button1_Click(object sender, System.EventArgs e) { } } }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer." + extension, Kind = "Designer", Text = source }
			}
		}, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		// One value.
		Assert.True((await client.SetPropertyAsync(1, button, "Text", "two", timeout.Token)).Accepted);
		var expected = source.Replace("\"one\"", "\"two\"");
		Assert.Equal(expected, await Text());

		// A new line, also after the first flush.
		Assert.True((await client.SetPropertyAsync(1, "Form1", "AcceptButton", button, timeout.Token)).Accepted);
		var added = Assert.Single((await Text()).Split(eol).Except(expected.Split(eol)));
		Assert.Equal($"{own}AcceptButton = {own}{button}{end}", added.Trim());
		Assert.Equal(expected, (await Text()).Replace(added + eol, ""));

		// Back again.
		Assert.True((await client.ResetPropertyAsync(1, "Form1", "AcceptButton", timeout.Token)).Accepted);
		Assert.Equal(expected, await Text());

		// A control: nothing that was there changes.
		var label = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Label" }, "label1", 30, 70,
			cancellationToken: timeout.Token);
		Assert.True(label.Accepted, label.Error);
		var lines = (await Text()).Split(eol);
		var rest = new Queue<string>(expected.Split(eol));
		var fresh = new List<string>();
		foreach (var line in lines)
			if (rest.TryPeek(out var next) && next == line) rest.Dequeue(); else fresh.Add(line.Trim());
		Assert.Empty(rest);
		Assert.Contains($"{own}Controls.Add({own}label1){end}", fresh);
		Assert.Contains(fresh, line => line.StartsWith($"{own}label1.Location = ", StringComparison.Ordinal));
		Assert.All(fresh.Where(line => line.Contains(" = ") || line.Contains(".Add(")), line => Assert.Equal(withSelf, line.StartsWith(self, StringComparison.Ordinal)));

		async Task<string> Text() => (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
	}
}
