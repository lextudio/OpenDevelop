using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>SuspendLayout, ResumeLayout and PerformLayout of the containers in InitializeComponent, as Visual Studio writes them.</summary>
public sealed class LayoutCallTests
{
	const string Forms = "System.Windows.Forms.";

	static DesignerDocumentSnapshot Snapshot(bool vb, string body, long version = 1, params (string Name, string Type)[] fields)
	{
		var extension = vb ? ".vb" : ".cs";
		var lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		var text = vb ? "Partial Class Form1\nInherits System.Windows.Forms.Form\nPrivate Sub InitializeComponent()\n" + String.Concat(lines.Select(line => "Me." + line.Replace("new ", "New ").Replace("false", "False").Replace("(@", "(Me.") + "\n"))
				+ "End Sub\n" + String.Concat(fields.Select(field => $"Friend WithEvents {field.Name} As {Forms}{field.Type}\n")) + "End Class\n"
			: "partial class Form1 : System.Windows.Forms.Form\n{\nprivate void InitializeComponent()\n{\n" + String.Concat(lines.Select(line => "this." + line.Replace("(@", "(this.") + ";\n"))
				+ "}\n" + String.Concat(fields.Select(field => $"private {Forms}{field.Type} {field.Name};\n")) + "}\n";
		var snapshot = new DesignerDocumentSnapshot { Version = version, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension, Language = vb ? "VisualBasic" : "CSharp" };
		snapshot.Files.Add(new() { FileName = snapshot.PrimaryFileName, Kind = "Source", Text = vb ? "Public Class Form1\nEnd Class\n" : "partial class Form1 { }\n" });
		snapshot.Files.Add(new() { FileName = snapshot.DesignerFileName, Kind = "Designer", Text = text });
		return snapshot;
	}

	const string Empty = "SuspendLayout()\nName = \"Form1\"\nResumeLayout(false)";

	static async Task<FormsDesignerHostClient> OpenAsync(DesignerDocumentSnapshot snapshot, CancellationToken token)
	{
		var client = await FormsDesignerHostClient.StartAsync("", "", token, FormsDesignerHostClientTests.HostDll());
		Accepted(await client.OpenAsync(snapshot, token));
		return client;
	}

	static void Accepted(DesignerSessionState state) => Assert.True(state.Accepted, state.Error);

	static async Task AddAsync(FormsDesignerHostClient client, string parent, string type, string name, CancellationToken token)
		=> Accepted(await client.AddElementAsync(1, parent, new DesignerToolboxItemInfo { TypeName = Forms + type }, name, 5, 5, cancellationToken: token));

	static async Task<string> TextAsync(FormsDesignerHostClient client, CancellationToken token)
		=> (await client.FlushAsync(1, token)).Files.Single(file => file.Kind == "Designer").Text;

	/// <summary>The creations and the layout calls, in their order.</summary>
	static async Task<string> CallsAsync(FormsDesignerHostClient client, CancellationToken token)
		=> String.Join("\n", (await TextAsync(client, token)).Split('\n').Select(line => line.Trim().TrimEnd(';').Replace("this.", "").Replace("Me.", "").Replace("False", "false"))
			.Select(line => line.Replace("((System.ComponentModel.ISupportInitialize)(", "").Replace(")).", ".").Replace("CType(", "").Replace(", System.ComponentModel.ISupportInitialize).", "."))
			.Where(line => line.Contains("Layout(", StringComparison.Ordinal) || line.EndsWith("Init()", StringComparison.Ordinal)));

	[Theory, InlineData(false), InlineData(true)]
	public async Task AContainer_GetsItsCallsWithItsFirstControl_AndLosesThemWithItsLast(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(Snapshot(vb, Empty), timeout.Token);
		await AddAsync(client, "Form1", "Panel", "panel1", timeout.Token);
		await AddAsync(client, "Form1", "GroupBox", "group1", timeout.Token);
		Assert.Equal("SuspendLayout()\nResumeLayout(false)", await CallsAsync(client, timeout.Token));

		await AddAsync(client, "panel1", "Button", "button1", timeout.Token);
		const string one = "panel1.SuspendLayout()\nSuspendLayout()\npanel1.ResumeLayout(false)\nResumeLayout(false)";
		Assert.Equal(one, await CallsAsync(client, timeout.Token));
		await AddAsync(client, "panel1", "Button", "button2", timeout.Token);
		Assert.Equal(one, await CallsAsync(client, timeout.Token));

		// Everything about the panel stands between its two calls, and what is suspended has been created.
		var lines = (await TextAsync(client, timeout.Token)).Split('\n').Select(line => line.Trim().Replace("this.", "").Replace("Me.", "")).ToList();
		int Place(string start) => lines.FindIndex(line => line.StartsWith(start, StringComparison.Ordinal));
		Assert.True(Place("panel1 = ") < Place("panel1.SuspendLayout") && Place("button2 = ") < Place("panel1.SuspendLayout"), String.Join("\n", lines));
		Assert.True(lines.FindLastIndex(line => line.StartsWith("panel1.Controls.Add", StringComparison.Ordinal)) < Place("panel1.ResumeLayout"), String.Join("\n", lines));

		Accepted(await client.MoveToContainerAsync(1, ["button1", "button2"], "group1", 0, 0, timeout.Token));
		Assert.Equal(one.Replace("panel1", "group1"), await CallsAsync(client, timeout.Token));
		Accepted(await client.RenameAsync(1, "group1", "box", timeout.Token));
		Assert.Equal(one.Replace("panel1", "box"), await CallsAsync(client, timeout.Token));
		Accepted(await client.DeleteElementsAsync(1, ["button1", "button2"], timeout.Token));
		Assert.Equal("SuspendLayout()\nResumeLayout(false)", await CallsAsync(client, timeout.Token));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task AControlThatSizesItself_NeedsPerformLayout(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(Snapshot(vb, Empty), timeout.Token);
		await AddAsync(client, "Form1", "Panel", "panel1", timeout.Token);
		await AddAsync(client, "panel1", "Button", "button1", timeout.Token);
		Accepted(await client.SetPropertyAsync(1, "button1", "AutoSize", "True", timeout.Token));
		const string calls = "panel1.SuspendLayout()\nSuspendLayout()\npanel1.ResumeLayout(false)\npanel1.PerformLayout()\nResumeLayout(false)";
		Assert.Equal(calls, await CallsAsync(client, timeout.Token));
		await AddAsync(client, "Form1", "CheckBox", "check1", timeout.Token);
		Accepted(await client.SetPropertyAsync(1, "check1", "AutoSize", "True", timeout.Token));
		Assert.Equal(calls + "\nPerformLayout()", await CallsAsync(client, timeout.Token));
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task TheParts_OfASplitContainerAndTabControl(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(Snapshot(vb, Empty), timeout.Token);
		await AddAsync(client, "Form1", "SplitContainer", "split1", timeout.Token);
		Assert.Equal("split1.BeginInit()\nsplit1.SuspendLayout()\nSuspendLayout()\nsplit1.EndInit()\nsplit1.ResumeLayout(false)\nResumeLayout(false)", await CallsAsync(client, timeout.Token));
		await AddAsync(client, "split1.Panel2", "Button", "button1", timeout.Token);
		Assert.Equal("split1.BeginInit()\nsplit1.Panel2.SuspendLayout()\nsplit1.SuspendLayout()\nSuspendLayout()\nsplit1.Panel2.ResumeLayout(false)\nsplit1.EndInit()\nsplit1.ResumeLayout(false)\nResumeLayout(false)", await CallsAsync(client, timeout.Token));

		// The host reads its own code: the same form opens again.
		var text = await TextAsync(client, timeout.Token);
		var again = Snapshot(vb, Empty, 2);
		again.Files[1].Text = text;
		Accepted(await client.UpdateAsync(again, timeout.Token));
		Accepted(await client.DeleteElementsAsync(2, ["split1"], timeout.Token));
		Accepted(await client.AddElementAsync(2, "Form1", new DesignerToolboxItemInfo { TypeName = Forms + "TabControl" }, "tabs1", 5, 5, new DesignerDropTarget(), timeout.Token));
		var calls = (await client.FlushAsync(2, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		Assert.DoesNotContain("split1", calls);
		Assert.Contains("tabs1.SuspendLayout()", calls);
		Assert.Contains("tabs1.ResumeLayout(", calls);
		// The pages are empty.
		Assert.DoesNotContain("tabPage1.SuspendLayout()", calls, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task ToolStrip_WithItems()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(Snapshot(false, Empty), timeout.Token);
		await AddAsync(client, "Form1", "ToolStrip", "strip1", timeout.Token);
		Assert.DoesNotContain("strip1", await CallsAsync(client, timeout.Token));
		Accepted(await client.AddToolStripItemAsync(1, "strip1", Forms + "ToolStripButton", "", "item1", timeout.Token));
		var calls = await CallsAsync(client, timeout.Token);
		Assert.Contains("strip1.SuspendLayout()\nSuspendLayout()\nstrip1.ResumeLayout(false)\nstrip1.PerformLayout()\nResumeLayout(false)", calls);
	}

	/// <summary>Code of somebody's own, or of an older version, stays as it is until the edit changes what is in the container.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task AContainerThatWasThereBefore_StaysAsItIs(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(Snapshot(vb, "panel1 = new System.Windows.Forms.Panel()\nbutton1 = new System.Windows.Forms.Button()\npanel1.Name = \"panel1\"\npanel1.Controls.Add(@button1)\n"
			+ "button1.Name = \"button1\"\nControls.Add(@panel1)\nName = \"Form1\"", 1, ("panel1", "Panel"), ("button1", "Button")), timeout.Token);
		Accepted(await client.SetPropertyAsync(1, "button1", "Text", "x", timeout.Token));
		await AddAsync(client, "panel1", "Button", "button2", timeout.Token);
		await AddAsync(client, "Form1", "Button", "button3", timeout.Token);
		Assert.Equal("", await CallsAsync(client, timeout.Token));
	}

	/// <summary>Controls and components of the tray that take their values between BeginInit and EndInit.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task AComponentWithBeginInit_HasBothCalls(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(Snapshot(vb, Empty), timeout.Token);
		await AddAsync(client, "Form1", "Panel", "panel1", timeout.Token);
		await AddAsync(client, "panel1", "NumericUpDown", "number1", timeout.Token);
		await AddAsync(client, "Form1", "BindingSource", "source1", timeout.Token);
		await AddAsync(client, "Form1", "Timer", "timer1", timeout.Token);
		Accepted(await client.SetPropertyAsync(1, "number1", "Maximum", "500", timeout.Token));
		Accepted(await client.SetPropertyAsync(1, "number1", "Value", "300", timeout.Token));
		Assert.Equal("number1.BeginInit()\npanel1.SuspendLayout()\nsource1.BeginInit()\nSuspendLayout()\nnumber1.EndInit()\npanel1.ResumeLayout(false)\nsource1.EndInit()\nResumeLayout(false)",
			await CallsAsync(client, timeout.Token));

		var text = await TextAsync(client, timeout.Token);
		Assert.Contains(vb ? "CType(Me.number1, System.ComponentModel.ISupportInitialize).BeginInit()" : "((System.ComponentModel.ISupportInitialize)(this.number1)).BeginInit();", text);
		Assert.True(text.LastIndexOf("number1.Value", StringComparison.Ordinal) < text.IndexOf("EndInit", StringComparison.Ordinal), text);
		// The host reads its own code.
		var again = Snapshot(vb, Empty, 2);
		again.Files[1].Text = text;
		var state = await client.UpdateAsync(again, timeout.Token);
		Accepted(state);
		Assert.Equal("300", state.Components.Single(component => component.Name == "number1").Properties.Single(property => property.Name == "Value").Value);
		Accepted(await client.RenameAsync(2, "number1", "count", timeout.Token));
		Accepted(await client.DeleteElementsAsync(2, ["source1"], timeout.Token));
		text = (await client.FlushAsync(2, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		Assert.Equal(2, text.Split("ISupportInitialize").Length - 1);
		Assert.DoesNotContain("number1", text);
	}

	/// <summary>A form of a template has no calls: they come with the first control.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task AFormWithoutCalls_GetsThemWithItsFirstControl(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await OpenAsync(Snapshot(vb, "ClientSize = new System.Drawing.Size(300, 200)\nName = \"Form1\""), timeout.Token);
		await AddAsync(client, "Form1", "Panel", "panel1", timeout.Token);
		await AddAsync(client, "panel1", "Button", "button1", timeout.Token);
		Assert.Equal("panel1.SuspendLayout()\nSuspendLayout()\npanel1.ResumeLayout(false)\nResumeLayout(false)", await CallsAsync(client, timeout.Token));
		var lines = (await TextAsync(client, timeout.Token)).Split('\n').Select(line => line.Trim().Replace("this.", "").Replace("Me.", "")).ToList();
		Assert.True(lines.FindIndex(line => line.StartsWith("button1 = ", StringComparison.Ordinal)) < lines.FindIndex(line => line.StartsWith("panel1.SuspendLayout", StringComparison.Ordinal)), String.Join("\n", lines));
	}
}
