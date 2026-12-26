using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>New lines of InitializeComponent stand where Visual Studio writes them.</summary>
public sealed class StatementPlaceTests
{
	static DesignerDocumentSnapshot Snapshot(bool vb)
	{
		const string body = """
			this.components = new System.ComponentModel.Container();
			this.button1 = new System.Windows.Forms.Button();
			this.button2 = new System.Windows.Forms.Button();
			this.timer1 = new System.Windows.Forms.Timer(this.components);
			this.toolTip1 = new System.Windows.Forms.ToolTip(this.components);
			this.SuspendLayout();
			//
			// button1
			//
			this.button1.Location = new System.Drawing.Point(12, 20);
			this.button1.Name = "button1";
			this.button1.Click += new System.EventHandler(this.Pressed);
			//
			// button2
			//
			this.button2.Location = new System.Drawing.Point(12, 60);
			this.button2.Name = "button2";
			//
			// Form1
			//
			this.ClientSize = new System.Drawing.Size(300, 200);
			this.Controls.Add(this.button1);
			this.Controls.Add(this.button2);
			this.Name = "Form1";
			this.ResumeLayout(false);
			this.PerformLayout();

			""";
		var (names, extension) = (new[] { ("components", "System.ComponentModel.IContainer"), ("button1", "System.Windows.Forms.Button"), ("button2", "System.Windows.Forms.Button"),
			("timer1", "System.Windows.Forms.Timer"), ("toolTip1", "System.Windows.Forms.ToolTip") }, vb ? ".vb" : ".cs");
		var method = vb ? "Private Sub InitializeComponent()\n" + body.Replace("this.button1.Click += new System.EventHandler(this.Pressed)", "AddHandler this.button1.Click, AddressOf this.Pressed")
				.Replace("//", "'").Replace("this", "Me").Replace("new ", "New ").Replace("false", "False").Replace(";", "") + "End Sub\n"
			: "private void InitializeComponent()\n{\n" + body + "}\n";
		var fields = string.Concat(names.Select(item => vb ? $"Friend {item.Item1} As {item.Item2}\n" : $"private {item.Item2} {item.Item1};\n"));
		string Type(string content) => vb ? "Partial Class Form1\nInherits System.Windows.Forms.Form\n" + content + "End Class\n" : "partial class Form1 : System.Windows.Forms.Form\n{\n" + content + "}\n";
		var snapshot = new DesignerDocumentSnapshot { Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension };
		snapshot.Files.Add(new() { FileName = snapshot.PrimaryFileName, Kind = "Source", Text = Type(vb ? "Private Sub Pressed(sender As Object, e As System.EventArgs)\nEnd Sub\n" : "private void Pressed(object sender, System.EventArgs e)\n{\n}\n") });
		snapshot.Files.Add(new() { FileName = snapshot.DesignerFileName, Kind = "Designer", Text = Type(method + fields) });
		return snapshot;
	}

	/// <summary>The lines of InitializeComponent, without "this." and semicolons.</summary>
	static async Task<List<string>> LinesAsync(FormsDesignerHostClient client, CancellationToken cancellation)
		=> (await client.FlushAsync(1, cancellation)).Files.Single(file => file.Kind == "Designer").Text.Split('\n')
			.Select(line => line.Trim().TrimEnd(';').Replace("this.", "").Replace("Me.", "").Replace("AddHandler ", "")).ToList();

	static void AssertOrder(List<string> lines, params string[] starts)
	{
		var places = starts.Select(start => lines.FindIndex(line => line.StartsWith(start, StringComparison.Ordinal))).ToList();
		Assert.True(places[0] >= 0 && places.SequenceEqual(places.Distinct().Order()), String.Join(", ", places) + "\n" + String.Join("\n", lines));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task ANewPropertyLine_StandsWithItsComponent(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var opened = await client.OpenAsync(Snapshot(vb), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		foreach (var (element, property, value) in new[] { ("button1", "Dock", "Top"), ("button2", "Text", "Two"), ("timer1", "Interval", "250"), ("timer1", "Enabled", "True"),
			("Form1", "Text", "Title"), ("Form1", "AcceptButton", "button2"), ("button2", "ToolTip", "Tip") }) {
			var state = await client.SetPropertyAsync(1, element, property, value, timeout.Token);
			Assert.True(state.Accepted, element + "." + property + ": " + state.Error);
		}

		var lines = await LinesAsync(client, timeout.Token);
		AssertOrder(lines, "SuspendLayout", "button1.Location", "button1.Name", "button1.Dock", "button1.Click", "button2.Location", "button2.Name",
			"button2.Text", "toolTip1.SetToolTip(button2", "timer1.Interval", "timer1.Enabled", "ClientSize", "Text = ", "AcceptButton", "Controls.Add(button1", "Controls.Add(button2", "Name = ", "ResumeLayout", "PerformLayout");
		// The timer had no lines: it has a heading now, and the form keeps its own.
		foreach (var (name, next) in new[] { ("timer1", "timer1.Interval"), ("Form1", "ClientSize") }) {
			var heading = lines.FindIndex(line => line.TrimStart('/', '\'').Trim() == name);
			Assert.True(heading > 0 && lines[heading + 2].StartsWith(next, StringComparison.Ordinal), String.Join("\n", lines));
		}
	}

	[Fact]
	public async Task TheFirstControl_StandsBetweenTheLayoutCalls()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var snapshot = new DesignerDocumentSnapshot { Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.cs" };
		snapshot.Files.Add(new() { FileName = "/project/Form1.cs", Kind = "Designer",
			Text = "partial class Form1 : System.Windows.Forms.Form\n{\nprivate void InitializeComponent()\n{\nthis.SuspendLayout();\nthis.ResumeLayout(false);\nthis.PerformLayout();\n}\n}\n" });
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Label" }, "label1", 30, 70, cancellationToken: timeout.Token);
		Assert.True(added.Accepted, added.Error);

		AssertOrder(await LinesAsync(client, timeout.Token), "SuspendLayout", "label1 = ", "label1.Size", "Controls.Add(label1", "ResumeLayout", "PerformLayout");
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task ANewControl_StandsBeforeTheLayoutIsResumed(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var opened = await client.OpenAsync(Snapshot(vb), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Label" }, "label1", 30, 70, cancellationToken: timeout.Token);
		Assert.True(added.Accepted, added.Error);
		var set = await client.SetPropertyAsync(1, "label1", "Anchor", "Top, Right", timeout.Token);
		Assert.True(set.Accepted, set.Error);
		set = await client.SetPropertyAsync(1, "button1", "Tag", "x", timeout.Token);
		Assert.True(set.Accepted, set.Error);

		AssertOrder(await LinesAsync(client, timeout.Token), "button1 = ", "label1 = ", "SuspendLayout", "button1.Name", "button1.Tag", "button1.Click",
			"button2.Name", "label1.Size", "label1.Anchor", "ClientSize", "Controls.Add(label1", "Controls.Add(button1", "Name = ", "ResumeLayout");
	}
}
