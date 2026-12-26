using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>The place of a control from the Toolbox.</summary>
partial class ControlOrderTests
{
	static async Task<DesignerSessionState> AddAsync(FormsDesignerHostClient client, string parent, string type, string name, CancellationToken token)
	{
		var state = await client.AddElementAsync(1, parent, new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms." + type }, name, 10, 10, cancellationToken: token);
		Assert.True(state.Accepted, state.Error);
		return state;
	}

	/// <summary>As ParentControlDesigner does it: in front, also of a control that fills the form.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task ANewControl_ComesInFront(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, Lines("panel1", "button1"), Plain + "this.panel1.Dock = System.Windows.Forms.DockStyle.Fill;\n");
		using var client = await OpenAsync(snapshot, timeout.Token);
		await AddAsync(client, "Form1", "Label", "label1", timeout.Token);
		await AddAsync(client, "panel1", "Label", "label2", timeout.Token);
		// A tool bar comes in front, a menu bar next to it, and without one last, where it is docked first.
		await AddAsync(client, "panel1", "MenuStrip", "menu2", timeout.Token);
		await AddAsync(client, "Form1", "ToolStrip", "bar1", timeout.Token);
		var state = await AddAsync(client, "Form1", "MenuStrip", "menu1", timeout.Token);
		Assert.Equal(["bar1", "menu1", "label1", "panel1", "button1"], Children(state));
		Assert.Equal(["label2", "inner1", "inner2", "menu2"], Children(state, "panel1"));
		var text = await TextAsync(client, 1, timeout.Token);
		Assert.Equal(["Add(bar1)", "Add(menu1)", "Add(label1)", "Add(panel1)", "Add(button1)"], Adds(text));
		Assert.Equal(["Add(label2)", "Add(inner1)", "Add(inner2)", "Add(menu2)"], Adds(text, "panel1."));
		await AssertLoadsAsync(client, snapshot, state, "Form1", timeout.Token);
	}

	/// <summary>As FlowPanelDesigner does it: a panel that arranges its controls takes a new one at the end.</summary>
	[Theory, InlineData(false, "FlowLayoutPanel"), InlineData(true, "FlowLayoutPanel"), InlineData(false, "TableLayoutPanel"), InlineData(true, "TableLayoutPanel")]
	public async Task InAPanelThatArranges_ANewControlComesLast(bool vb, string type)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, Lines("button1"));
		using var client = await OpenAsync(snapshot, timeout.Token);
		await AddAsync(client, "Form1", type, "arranger", timeout.Token);
		foreach (var name in new[] { "one", "two", "three" })
			await AddAsync(client, "arranger", "Button", name, timeout.Token);
		var text = await TextAsync(client, 1, timeout.Token);
		Assert.Equal(["one", "two", "three"], Adds(text, "arranger.").Select(line => line["Add(".Length..].TrimEnd(')').Split(',')[0]));
	}

	[Theory]
	[InlineData(false, "this.Controls.AddRange(new System.Windows.Forms.Control[] { this.button1, this.button2 });\n")]
	[InlineData(true, "this.Controls.AddRange(New System.Windows.Forms.Control() { this.button1, this.button2 });\n")]
	public async Task BesideAddRange_ANewControlHasALineAboveIt(bool vb, string lines)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var snapshot = Snapshot(vb, lines);
		using var client = await OpenAsync(snapshot, timeout.Token);
		var state = await AddAsync(client, "Form1", "Label", "label1", timeout.Token);
		var adds = Adds(await TextAsync(client, 1, timeout.Token));
		Assert.Equal(2, adds.Length);
		Assert.Equal("Add(label1)", adds[0]);
		Assert.Equal(["label1", "button1", "button2"], Children(state));
		await AssertLoadsAsync(client, snapshot, state, "Form1", timeout.Token);
	}
}
