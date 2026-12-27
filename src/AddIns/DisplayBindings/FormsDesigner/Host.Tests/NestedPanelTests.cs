using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>The panels of a SplitContainer and of a ToolStripContainer: they are no fields of the form, and the code names them through
/// their owner. And controls that are dragged from one container into another.</summary>
public sealed class NestedPanelTests
{
	const string Forms = "System.Windows.Forms.";

	/// <summary>As Paste does: the control comes first, then its bounds.</summary>
	[Fact]
	public async Task APastedControl_HasItsPlaceAndSizeInThePanel()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(Snapshot(false, $"""
			this.outer = new {Forms}SplitContainer();
			this.outer.Size = new System.Drawing.Size(300, 200);
			this.Controls.Add(this.outer);
			""", ("outer", "SplitContainer")), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.True((await client.AddElementAsync(1, "outer.Panel1", new DesignerToolboxItemInfo { TypeName = Forms + "Button" }, "pasted", 12, 14, null, timeout.Token)).Accepted);
		state = await client.SetBoundsAsync(1, "pasted", 12, 14, 50, 30, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var pasted = Component(state, "pasted");
		Assert.Equal(("outer.Panel1", 12, 14, 50, 30), (pasted.Parent, pasted.X, pasted.Y, pasted.Width, pasted.Height));
	}

	[Theory]
	[InlineData("SplitContainer", "Panel1", false)]
	[InlineData("SplitContainer", "Panel2", true)]
	[InlineData("ToolStripContainer", "ContentPanel", false)]
	[InlineData("ToolStripContainer", "ContentPanel", true)]
	public async Task ThePanel_TakesAndGivesControls_AndTheSourceNamesItThroughItsOwner(string type, string panelName, bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var (me, end, create) = visualBasic ? ("Me", "", "New") : ("this", ";", "new");
		var panel = "outer." + panelName;
		var state = await client.OpenAsync(Snapshot(visualBasic, $"""
			{me}.outer = {create} {Forms}{type}(){end}
			{me}.loose = {create} {Forms}Button(){end}
			{me}.outer.{panelName}.BackColor = System.Drawing.Color.Red{end}
			{me}.outer.Location = {create} System.Drawing.Point(20, 30){end}
			{me}.outer.Size = {create} System.Drawing.Size(300, 200){end}
			{me}.loose.Location = {create} System.Drawing.Point(5, 5){end}
			{me}.loose.Size = {create} System.Drawing.Size(60, 20){end}
			{me}.Controls.Add({me}.loose){end}
			{me}.Controls.Add({me}.outer){end}
			""", ("outer", type), ("loose", "Button")), timeout.Token);
		Assert.True(state.Accepted, state.Error);

		var shown = Component(state, panel);
		Assert.Equal("outer", shown.Parent);
		Assert.True(shown.IsContainer);
		Assert.Equal("Red", shown.Properties.Single(property => property.Name == "BackColor").Value);
		Assert.False(Component(state, "outer").IsContainer);
		Assert.Equal((true, false, false), (FormsDropContainer.IsPart(shown), FormsDropContainer.IsPart(Component(state, "outer")), FormsDropContainer.IsPart(Component(state, "loose"))));
		var hit = await client.HitTestAsync(1, shown.SurfaceX + shown.Width / 2, shown.SurfaceY + shown.Height / 2, timeout.Token);
		Assert.Equal(panel, hit.ComponentName);
		Assert.Equal(panel, FormsDropContainer.Find(state.Components, panel).Name);
		Assert.True((await client.SetSelectionAsync(1, [panel], timeout.Token)).Accepted);

		// Dropped from the Toolbox, dragged there from the form, and a property and an event of the panel itself.
		state = await client.AddElementAsync(1, panel, new DesignerToolboxItemInfo { TypeName = "Button" }, "dropped", 12, 14,
			new DesignerDropTarget { ConstrainToContainer = true }, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var loose = Component(state, "loose");
		state = await client.MoveToContainerAsync(1, ["loose"], panel, shown.SurfaceX + 7 - loose.SurfaceX, shown.SurfaceY + 60 - loose.SurfaceY, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.True((await client.SetPropertyAsync(1, panel, "BackColor", "Blue", timeout.Token)).Accepted);
		state = await client.ActivateDefaultEventAsync(1, panel, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.StartsWith($"outer_{panelName}_", Component(state, panel).Events.Single(item => !string.IsNullOrEmpty(item.Handler)).Handler, StringComparison.Ordinal);

		var text = await SourceAsync(client, 1, timeout.Token);
		Assert.Contains($"{panel}.Controls.Add(dropped){end}", text, StringComparison.Ordinal);
		Assert.Contains($"{panel}.Controls.Add(loose){end}", text, StringComparison.Ordinal);
		Assert.DoesNotContain($"{me}.Controls.Add({me}.loose)", text, StringComparison.Ordinal);
		Assert.DoesNotContain("\nControls.Add(loose)", text.Replace("\t", "").Replace(" ", ""), StringComparison.Ordinal);
		Assert.Contains("loose.Location = " + create + " System.Drawing.Point(7, 60)", text, StringComparison.Ordinal);
		Assert.Contains($"{panel}.BackColor = System.Drawing.Color.Blue{end}", text, StringComparison.Ordinal);
		// Visual Basic names the event at the method, in the user's file.
		if (visualBasic) Assert.DoesNotContain("AddHandler", text, StringComparison.Ordinal);
		else Assert.Contains($"outer_{panelName}_", text, StringComparison.Ordinal);

		var again = Snapshot(visualBasic);
		again.Version = 2;
		again.Files.Single(file => file.Kind == "Designer").Text = text;
		state = await client.UpdateAsync(again, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal((panel, 12, 14), Place(state, "dropped"));
		Assert.Equal((panel, 7, 60), Place(state, "loose"));
		Assert.Equal("Blue", Component(state, panel).Properties.Single(property => property.Name == "BackColor").Value);

		// Out again, and then the container goes with what is left in it.
		loose = Component(state, "loose");
		state = await client.MoveToContainerAsync(2, ["loose"], "Form1", 1 - loose.SurfaceX, 2 - loose.SurfaceY, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(("Form1", 1, 2), Place(state, "loose"));
		state = await client.DeleteElementsAsync(2, ["outer"], timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(["Form1", "loose"], state.Components.Select(component => component.Name).Order());
		text = await SourceAsync(client, 2, timeout.Token);
		Assert.DoesNotContain("dropped", text, StringComparison.Ordinal);
		Assert.DoesNotContain("outer.", text, StringComparison.Ordinal);
		Assert.Contains($"Controls.Add(loose){end}", text, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData(false, "new System.Windows.Forms.Control[] { this.first, this.second }")]
	[InlineData(false, "new System.Windows.Forms.Control[2] { this.first, this.second }")]
	[InlineData(false, "new[] { first, second }")]
	[InlineData(false, "[first, second]")]
	[InlineData(false, "second, first")]
	[InlineData(true, "New System.Windows.Forms.Control() {Me.first, Me.second}")]
	[InlineData(true, "{Me.second, me.First}")]
	public async Task ADraggedControl_LeavesTheCallsOfItsOldContainer_AndNoOtherControlDoes(bool visualBasic, string array)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var (me, end, create) = visualBasic ? ("Me", "", "New") : ("this", ";", "new");
		var state = await client.OpenAsync(Snapshot(visualBasic, $"""
			{me}.table = {create} {Forms}TableLayoutPanel(){end}
			{me}.box = {create} {Forms}GroupBox(){end}
			{me}.first = {create} {Forms}Button(){end}
			{me}.second = {create} {Forms}Button(){end}
			{me}.spanning = {create} {Forms}Button(){end}
			{me}.table.ColumnCount = 2{end}
			{me}.table.RowCount = 1{end}
			{me}.table.SetColumnSpan({me}.spanning, 2){end}
			{me}.table.Controls.Add({me}.spanning, 0, 0){end}
			{me}.table.Size = {create} System.Drawing.Size(200, 60){end}
			{me}.box.Location = {create} System.Drawing.Point(0, 100){end}
			{me}.box.Size = {create} System.Drawing.Size(200, 100){end}
			{me}.box.Controls.AddRange({array}){end}
			{me}.Controls.Add({me}.table){end}
			{me}.Controls.Add({me}.box){end}
			""", ("table", "TableLayoutPanel"), ("box", "GroupBox"), ("first", "Button"), ("second", "Button"), ("spanning", "Button")), timeout.Token);
		Assert.True(state.Accepted, state.Error);

		state = await client.MoveToContainerAsync(1, ["first", "spanning"], "Form1", 200, 0, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("Form1", Component(state, "first").Parent);
		Assert.Equal("Form1", Component(state, "spanning").Parent);
		Assert.Equal("box", Component(state, "second").Parent);
		// A container cannot go into itself, and what is moved is no target.
		await Assert.ThrowsAnyAsync<Exception>(() => client.MoveToContainerAsync(1, ["box"], "box", 5, 5, timeout.Token));
		Assert.Equal("Form1", FormsDropContainer.Find(state.Components, "second", ["box"]).Name);

		var text = await SourceAsync(client, 1, timeout.Token);
		Assert.DoesNotContain("SetColumnSpan", text, StringComparison.Ordinal);
		Assert.DoesNotContain("table.Controls.Add", text, StringComparison.Ordinal);
		Assert.Contains("second", text.Split('\n').Single(line => line.Contains("box.Controls.AddRange(", StringComparison.Ordinal)), StringComparison.Ordinal);
		Assert.DoesNotContain("first", text.Split('\n').Single(line => line.Contains("AddRange", StringComparison.Ordinal)), StringComparison.OrdinalIgnoreCase);
		var again = Snapshot(visualBasic);
		again.Version = 2;
		again.Files.Single(file => file.Kind == "Designer").Text = text;
		var reopened = await client.UpdateAsync(again, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		foreach (var name in new[] { "first", "second", "spanning" })
			Assert.Equal(Place(state, name), Place(reopened, name));
	}

	static async Task<string> SourceAsync(FormsDesignerHostClient client, long version, CancellationToken cancellationToken)
		=> (await client.FlushAsync(version, cancellationToken)).Files.Single(file => file.Kind == "Designer").Text.WithoutSelf();

	static DesignerComponentInfo Component(DesignerSessionState state, string name) => state.Components.Single(item => item.Name == name);

	static (string, int, int) Place(DesignerSessionState state, string name)
		=> Component(state, name) is var component ? (component.Parent, component.X, component.Y) : default;

	static DesignerDocumentSnapshot Snapshot(bool visualBasic, string statements = "", params (string Name, string Type)[] fields)
	{
		var extension = visualBasic ? ".vb" : ".cs";
		return new() {
			Version = 1,
			Language = visualBasic ? "VisualBasic" : "CSharp",
			PrimaryFileName = "/project/Form1" + extension,
			DesignerFileName = "/project/Form1.Designer" + extension,
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1" + extension, Kind = "Source",
					Text = visualBasic ? "Public Class Form1\nEnd Class\n" : "namespace Sample; partial class Form1 { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer" + extension, Kind = "Designer",
					Text = visualBasic ? $"""
						Partial Class Form1
						    Inherits System.Windows.Forms.Form
						    Private Sub InitializeComponent()
						{statements}
						        Me.ClientSize = New System.Drawing.Size(400, 300)
						    End Sub
						{string.Join("\n", fields.Select(field => $"    Friend WithEvents {field.Name} As {Forms}{field.Type}"))}
						End Class
						""" : $$"""
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						{{statements}}
						        this.ClientSize = new System.Drawing.Size(400, 300);
						    }
						{{string.Join("\n", fields.Select(field => $"    private {Forms}{field.Type} {field.Name};"))}}
						}
						""" }
			}
		};
	}
}
