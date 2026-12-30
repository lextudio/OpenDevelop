using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>A click takes the control that is drawn in front.</summary>
public sealed class FormsCanvasTreeTests
{
	const string Prologue = """
		namespace Demo;
		partial class Form1 {
		  private System.Windows.Forms.Button button1;
		  private System.Windows.Forms.TreeView treeView1;
		  private System.Windows.Forms.Panel panel1;
		  private System.Windows.Forms.Label label1;
		  private System.Windows.Forms.Label label2;
		  private void InitializeComponent() {
		""";

	/// <summary>From the host's real answer to the element under the pointer, as the canvas asks for it.</summary>
	[Theory]
	[InlineData("button1", "treeView1", "button1")]
	[InlineData("treeView1", "button1", "treeView1")]
	public async Task TheControlThatWasAddedFirst_IsInFront(string first, string second, string expected)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var snapshot = new DesignerDocumentSnapshot { SessionId = "order", DocumentId = "Form1", Version = 1, PrimaryFileName = "Form1.cs", DesignerFileName = "Form1.Designer.cs" };
		snapshot.Files.Add(new DesignerSourceFileSnapshot { FileName = "Form1.cs", Kind = "Source", Text = "namespace Demo; partial class Form1 : System.Windows.Forms.Form { Form1() { InitializeComponent(); } }" });
		snapshot.Files.Add(new DesignerSourceFileSnapshot { FileName = "Form1.Designer.cs", Kind = "Designer", Text = Prologue + $$"""

		    this.button1 = new System.Windows.Forms.Button();
		    this.treeView1 = new System.Windows.Forms.TreeView();
		    this.panel1 = new System.Windows.Forms.Panel();
		    this.label1 = new System.Windows.Forms.Label();
		    this.label2 = new System.Windows.Forms.Label();
		    this.button1.Location = new System.Drawing.Point(60, 50);
		    this.button1.Name = "button1";
		    this.button1.Size = new System.Drawing.Size(80, 25);
		    this.treeView1.Location = new System.Drawing.Point(20, 20);
		    this.treeView1.Name = "treeView1";
		    this.treeView1.Size = new System.Drawing.Size(200, 120);
		    this.label1.Location = new System.Drawing.Point(10, 10);
		    this.label1.Name = "label1";
		    this.label1.Size = new System.Drawing.Size(60, 20);
		    this.label2.Location = new System.Drawing.Point(10, 10);
		    this.label2.Name = "label2";
		    this.label2.Size = new System.Drawing.Size(60, 20);
		    this.panel1.Location = new System.Drawing.Point(20, 150);
		    this.panel1.Name = "panel1";
		    this.panel1.Size = new System.Drawing.Size(200, 60);
		    this.panel1.Controls.Add(this.label1);
		    this.panel1.Controls.Add(this.label2);
		    this.ClientSize = new System.Drawing.Size(300, 230);
		    this.Controls.Add(this.{{first}});
		    this.Controls.Add(this.{{second}});
		    this.Controls.Add(this.panel1);
		    this.Name = "Form1";
		  }
		}
		""" });

		var opened = await client.OpenAsync(snapshot, timeout.Token);

		Assert.True(opened.Accepted, opened.Error);
		var (tree, paths) = FormsCanvasTree.Build(opened);
		string? At(string name, double x, double y)
		{
			var component = opened.Components.Single(item => item.Name == name);
			return DesignerSnapshotHitTester.FindNodeAt(tree, component.SurfaceX + x, component.SurfaceY + y)?.Name;
		}
		Assert.Equal(expected, At("button1", 40, 12));
		Assert.Equal("treeView1", At("treeView1", 10, 100));
		// Inside another container too, whose controls come after the panel itself.
		Assert.Equal("label1", At("label1", 30, 10));
		Assert.Equal("panel1", At("panel1", 150, 50));
		Assert.Equal(["Form1", "button1", "label1", "label2", "panel1", "treeView1"], paths.Keys.Order(StringComparer.Ordinal));
	}
}