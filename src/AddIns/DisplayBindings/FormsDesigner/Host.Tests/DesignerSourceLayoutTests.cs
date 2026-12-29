using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>
/// The designer lays out only what it owns: InitializeComponent's body and the members it
/// inserts. The rest of the designer file (Dispose and its documentation comment, #region) and
/// all of the user's primary file stay character for character, in the file's own line endings
/// and indentation. Roslyn's NormalizeWhitespace used to run over the whole file and turned
/// <c>&lt;param name="disposing"&gt;</c> into <c>&lt;param name = "disposing"&gt;</c>.
/// </summary>
public sealed class DesignerSourceLayoutTests
{
	const string CSharpDisposeAndRegion = """
		namespace Sample
		{
			partial class Form1
			{
				/// <summary>
				/// Required designer variable.
				/// </summary>
				private System.ComponentModel.IContainer components = null;

				/// <summary>
				/// Clean up any resources being used.
				/// </summary>
				/// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
				protected override void Dispose(bool disposing)
				{
					if (disposing && (components != null))
					{
						components.Dispose();
					}
					base.Dispose(disposing);
				}

				#region Windows Form Designer generated code

				/// <summary>
				/// Required method for Designer support - do not modify
				/// the contents of this method with the code editor.
				/// </summary>
				private void InitializeComponent()
				{
		""";

	const string CSharpDesigner = CSharpDisposeAndRegion + """

					this.button1 = new System.Windows.Forms.Button();
					this.SuspendLayout();
					//
					// button1
					//
					this.button1.Location = new System.Drawing.Point(12, 20);
					this.button1.Name = "button1";
					this.button1.Size = new System.Drawing.Size(90, 30);
					this.button1.Text = "button1";
					//
					// Form1
					//
					this.ClientSize = new System.Drawing.Size(300, 200);
					this.Controls.Add(this.button1);
					this.Name = "Form1";
					this.ResumeLayout(false);
				}

				#endregion

				private System.Windows.Forms.Button button1;
			}
		}

		""";

	[Theory]
	[InlineData("\n")]
	[InlineData("\r\n")]
	public async Task AddingAndDeletingAControlKeepsEverythingOutsideInitializeComponent(string eol)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var designer = WithEol(CSharpDesigner, eol);
		var opened = await client.OpenAsync(CSharpSnapshot(designer, "namespace Sample { partial class Form1 { } }"), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Label" },
			"label1", 30, 70, cancellationToken: timeout.Token);
		Assert.True(added.Accepted, added.Error);
		var deleted = await client.DeleteElementsAsync(1, new[] { "button1" }, timeout.Token);
		Assert.True(deleted.Accepted, deleted.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));

		// Dispose, its <param name="disposing"> comment and the #region line are untouched.
		Assert.StartsWith(WithEol(CSharpDisposeAndRegion, eol), text, StringComparison.Ordinal);
		AssertLineEndings(text, eol);
		// The body is laid out with the file's tabs, one level inside the method.
		Assert.Contains(eol + "\t\t\tthis.label1 = new System.Windows.Forms.Label();" + eol, text, StringComparison.Ordinal);
		Assert.DoesNotContain(text.Split(eol), line => line.StartsWith(' '));
		// Deleting button1 removed the first field after #endregion without losing the directive,
		// and the new field sits after #endregion with its siblings' indentation.
		Assert.DoesNotContain("button1", text, StringComparison.Ordinal);
		Assert.Contains(WithEol("""
					}

					#endregion

					private System.Windows.Forms.Label label1;
				}
			}

			""", eol), text, StringComparison.Ordinal);
	}

	/// <summary>Only the size changes, also where no other edit lays out the method again.</summary>
	[Fact]
	public async Task ResizingTheFormKeepsTheRestOfTheLine()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var designer = WithEol(CSharpDesigner, "\n");
		var opened = await client.OpenAsync(CSharpSnapshot(designer, "namespace Sample { partial class Form1 { } }"), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var resized = await client.SetBoundsAsync(1, "Form1", 0, 0, 420, 260, timeout.Token);
		Assert.True(resized.Accepted, resized.Error);

		Assert.Equal(designer.Replace("Size(300, 200)", "Size(420, 260)", StringComparison.Ordinal),
			DesignerText(await client.FlushAsync(1, timeout.Token)));
	}

	[Fact]
	public async Task GeneratingAnEventHandlerChangesNothingElseInThePrimaryFile()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		const string primaryHead = """
			using System;
			using System.Windows.Forms;

			namespace Sample
			{
			  /// <summary>Hand-written, with the author's own spacing.</summary>
			  /// <param name="x">kept as written</param>
			  public partial class Form1 : Form
			  {
			    public Form1()
			    {
			      InitializeComponent();
			      int  x=1;
			    }
			""";
		const string primaryTail = """
			  }
			}

			""";
		var primary = WithEol(primaryHead + "\n" + primaryTail, "\n");
		var opened = await client.OpenAsync(CSharpSnapshot(WithEol(CSharpDesigner, "\n"), primary), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var bound = await client.SetEventAsync(1, "button1", "Click", "button1_Click", timeout.Token);
		Assert.True(bound.Accepted, bound.Error);
		var edits = await client.FlushAsync(1, timeout.Token);
		var source = edits.Files.Single(item => item.Kind == "Source").Text;

		// The user's code is kept as written; the handler follows the last member after a blank
		// line, in the two-space indentation the file uses, and the class closes as before.
		Assert.Equal(WithEol(primaryHead + """


			    private void button1_Click(object sender, EventArgs e)
			    {
			      ~
			    }

			""" + primaryTail, "\n").Replace("~", ""), source);
		var designer = DesignerText(edits);
		Assert.StartsWith(WithEol(CSharpDisposeAndRegion, "\n"), designer, StringComparison.Ordinal);
		Assert.Contains("\t\t\tthis.button1.Click += this.button1_Click;\n", designer, StringComparison.Ordinal);
	}

	const string VisualBasicHead = """
		<Global.Microsoft.VisualBasic.CompilerServices.DesignerGenerated()>
		Partial Class Form1
		    Inherits System.Windows.Forms.Form

		    'Form overrides dispose to clean up the component list.
		    <System.Diagnostics.DebuggerNonUserCode()>
		    Protected Overrides Sub Dispose(ByVal disposing As Boolean)
		        Try
		            If disposing AndAlso components IsNot Nothing Then
		                components.Dispose()
		            End If
		        Finally
		            MyBase.Dispose(disposing)
		        End Try
		    End Sub

		    'Required by the Windows Form Designer
		    Private components As System.ComponentModel.IContainer

		    'NOTE: The following procedure is required by the Windows Form Designer
		    <System.Diagnostics.DebuggerStepThrough()>
		    Private Sub InitializeComponent()
		""";

	[Fact]
	public async Task VisualBasicEditsKeepEverythingOutsideInitializeComponent()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var designer = WithEol(VisualBasicHead + """

			        Me.Button1 = New System.Windows.Forms.Button()
			        Me.Button1.Location = New System.Drawing.Point(12, 20)
			        Me.Button1.Name = "Button1"
			        Me.Button1.Size = New System.Drawing.Size(90, 30)
			        Me.Controls.Add(Me.Button1)
			    End Sub

			    Friend WithEvents Button1 As System.Windows.Forms.Button
			End Class

			""", "\n");
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.vb",
			DesignerFileName = "/project/Form1.Designer.vb",
			Language = "VisualBasic",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.vb", Kind = "Source", Text = "Public Class Form1\nEnd Class\n" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.vb", Kind = "Designer", Text = designer }
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Label" },
			"Label1", 30, 70, cancellationToken: timeout.Token);
		Assert.True(added.Accepted, added.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));

		Assert.StartsWith(WithEol(VisualBasicHead, "\n"), text, StringComparison.Ordinal);
		AssertLineEndings(text, "\n");
		Assert.Contains("\n        Me.Label1 = New System.Windows.Forms.Label()\n", text, StringComparison.Ordinal);
		Assert.EndsWith(WithEol("""
			    End Sub

			    Friend WithEvents Button1 As System.Windows.Forms.Button
			    Friend WithEvents Label1 As System.Windows.Forms.Label
			End Class

			""", "\n"), text, StringComparison.Ordinal);
	}

	static DesignerDocumentSnapshot CSharpSnapshot(string designer, string primary) => new() {
		Version = 1,
		PrimaryFileName = "/project/Form1.cs",
		DesignerFileName = "/project/Form1.Designer.cs",
		Files = {
			new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = primary },
			new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = designer }
		}
	};

	static string DesignerText(DesignerEditSet edits) => edits.Files.Single(item => item.Kind == "Designer").Text;

	/// <summary>Raw string literals take the line endings of this source file; pin them.</summary>
	static string WithEol(string text, string eol) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", eol, StringComparison.Ordinal);

	static void AssertLineEndings(string text, string eol)
	{
		if (eol == "\n")
			Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
		else
			Assert.Equal(text.Split('\n').Length - 1, text.Split("\r\n").Length - 1);
	}
}
