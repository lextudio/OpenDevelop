using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>A control that is dropped from the Toolbox goes into the container under the mouse, whatever its class.</summary>
public sealed class ContainerDropTests
{
	const string Forms = "System.Windows.Forms.";

	[Theory]
	[InlineData(Forms + "Panel", true)]
	[InlineData(Forms + "GroupBox", true)]
	[InlineData(Forms + "FlowLayoutPanel", true)]
	[InlineData(Forms + "TableLayoutPanel", true)]
	[InlineData("FormsDesigner.CustomControlFixture.HiddenPanel", true)] // a project's own class, derived from Panel
	[InlineData("FormsDesigner.CustomControlFixture.GreetingPanel", false)] // a UserControl is closed on the form that uses it
	[InlineData(Forms + "TabControl", false)]
	[InlineData(Forms + "Button", false)]
	public async Task Drop_GoesIntoWhatItsDesignerCallsAContainer(string type, bool isContainer)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		Assert.True((await client.OpenAsync(Snapshot(visualBasic: false), timeout.Token)).Accepted);
		var state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = type }, "target", 10, 10, cancellationToken: timeout.Token);
		Assert.True(state.Accepted, state.Error);

		var parent = FormsDropContainer.Find(state.Components, "target").Name;
		Assert.Equal(isContainer ? "target" : "Form1", parent);
		state = await client.AddElementAsync(1, parent, new DesignerToolboxItemInfo { TypeName = "Button" }, "dropped", 5, 5,
			new DesignerDropTarget { ConstrainToContainer = true }, timeout.Token);

		Assert.True(state.Accepted, state.Error);
		Assert.Equal(parent, state.Components.Single(component => component.Name == "dropped").Parent);
		// What lies in a container is not one itself, but its container is.
		Assert.Equal(parent, FormsDropContainer.Find(state.Components, "dropped").Name);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Drawn_ControlHasTheSizeOfTheRectangle(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		Assert.True((await client.OpenAsync(Snapshot(visualBasic), timeout.Token)).Accepted);
		var state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "Button" }, "drawn", 12, 34,
			new DesignerDropTarget { Size = [140, 52] }, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var drawn = state.Components.Single(component => component.Name == "drawn");
		Assert.Equal((12, 34, 140, 52), (drawn.X, drawn.Y, drawn.Width, drawn.Height));
		var text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text.WithoutSelf();
		Assert.Contains("drawn.Size = " + (visualBasic ? "New" : "new") + " System.Drawing.Size(140, 52)", text, StringComparison.Ordinal);
	}

	/// <summary>The border of a container is not a part of the place in which its controls lie. What is drawn stays under the mouse.</summary>
	[Theory]
	[InlineData("FixedSingle")]
	[InlineData("Fixed3D")]
	public async Task Drawn_InAContainerWithABorder_StaysWhereItIs(string border)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		Assert.True((await client.OpenAsync(Snapshot(visualBasic: false), timeout.Token)).Accepted);
		await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = Forms + "Panel" }, "panel", 40, 30, cancellationToken: timeout.Token);
		Assert.True((await client.SetPropertyAsync(1, "panel", "BorderStyle", border, timeout.Token)).Accepted);
		var state = await client.AddElementAsync(1, "panel", new DesignerToolboxItemInfo { TypeName = "Button" }, "drawn", 25, 33,
			new DesignerDropTarget { Size = [50, 20] }, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var (panel, drawn) = (state.Components.Single(item => item.Name == "panel"), state.Components.Single(item => item.Name == "drawn"));
		Assert.Equal((25, 33), (drawn.SurfaceX - panel.SurfaceX, drawn.SurfaceY - panel.SurfaceY));
		// The place of the panel is its outer edge.
		Assert.Equal((40, 30), (panel.SurfaceX, panel.SurfaceY));
		var width = border == "Fixed3D" ? 2 : 1;
		Assert.Equal((25 - width, 33 - width), (drawn.X, drawn.Y));

		// Into the form and back again.
		state = await client.MoveToContainerAsync(1, ["drawn"], "Form1", 0, 0, cancellationToken: timeout.Token);
		Assert.Equal((drawn.SurfaceX, drawn.SurfaceY), At(state));
		state = await client.MoveToContainerAsync(1, ["drawn"], "panel", 0, 0, cancellationToken: timeout.Token);
		Assert.Equal((drawn.SurfaceX, drawn.SurfaceY), At(state));
		Assert.Equal((drawn.X, drawn.Y), (state.Components.Single(item => item.Name == "drawn").X, state.Components.Single(item => item.Name == "drawn").Y));
		// A container with a border also keeps its place when it goes into another one.
		await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = Forms + "Panel" }, "inner", 60, 50, cancellationToken: timeout.Token);
		Assert.True((await client.SetPropertyAsync(1, "inner", "BorderStyle", border, timeout.Token)).Accepted);
		state = await client.MoveToContainerAsync(1, ["inner"], "panel", 0, 0, cancellationToken: timeout.Token);
		var inner = state.Components.Single(item => item.Name == "inner");
		Assert.Equal((60, 50, 20 - width, 20 - width), (inner.SurfaceX, inner.SurfaceY, inner.X, inner.Y));

		static (int, int) At(DesignerSessionState state) => state.Components.Single(item => item.Name == "drawn") is var item ? (item.SurfaceX, item.SurfaceY) : default;
	}

	[Fact]
	public void Drop_KnowsTheContainersOfAnOlderHost()
	{
		DesignerComponentInfo[] components = [
			new() { Name = "Form1", Type = Forms + "Form" },
			new() { Name = "panel1", Type = Forms + "Panel", Parent = "Form1" },
			new() { Name = "button1", Type = Forms + "Button", Parent = "panel1" },
			new() { Name = "flow1", Type = Forms + "FlowLayoutPanel", Parent = "Form1" },
		];
		Assert.Equal("panel1", FormsDropContainer.Find(components, "button1").Name);
		Assert.Equal("Form1", FormsDropContainer.Find(components, "flow1").Name);
		Assert.Equal("Form1", FormsDropContainer.Find(components, "").Name);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Drop_IntoATable_TakesTheCellUnderTheMouse(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var (me, end, create) = visualBasic ? ("Me", "", "New") : ("this", ";", "new");
		var opened = await client.OpenAsync(Snapshot(visualBasic, $"""
			{me}.table = {create} {Forms}TableLayoutPanel(){end}
			{me}.table.ColumnCount = 2{end}
			{me}.table.RowCount = 2{end}
			{me}.table.ColumnStyles.Add({create} {Forms}ColumnStyle({Forms}SizeType.Absolute, 100{(visualBasic ? "!" : "F")})){end}
			{me}.table.ColumnStyles.Add({create} {Forms}ColumnStyle({Forms}SizeType.Absolute, 100{(visualBasic ? "!" : "F")})){end}
			{me}.table.RowStyles.Add({create} {Forms}RowStyle({Forms}SizeType.Absolute, 40{(visualBasic ? "!" : "F")})){end}
			{me}.table.RowStyles.Add({create} {Forms}RowStyle({Forms}SizeType.Absolute, 40{(visualBasic ? "!" : "F")})){end}
			{me}.table.Size = {create} System.Drawing.Size(200, 80){end}
			{me}.Controls.Add({me}.table){end}
			""", "table", "TableLayoutPanel"), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		// While dragging, the free cell under the mouse is shown, and the whole table over a taken one.
		Assert.Equal((100, 0, 100, 40), Area(opened, 150, 10));
		// The second one is dropped into the same cell and takes the next free one.
		foreach (var name in new[] { "first", "second" }) {
			var state = await client.AddElementAsync(1, "table", new DesignerToolboxItemInfo { TypeName = "Button" }, name, 150, 10,
				new DesignerDropTarget { ConstrainToContainer = true }, timeout.Token);
			Assert.True(state.Accepted, state.Error);
			Assert.Equal(name == "first" ? (103, 3) : (3, 43), Position(state, name));
			Assert.Equal((0, 0, 200, 80), Area(state, 150, 10));
		}
		// One that is dragged there takes the cell under the mouse too, not that of its corner.
		Assert.True((await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "Button" }, "dragged", 0, 100, null, timeout.Token)).Accepted);
		var moved = await client.MoveToContainerAsync(1, ["dragged"], "table", 60, -95, timeout.Token, (110, 45));
		Assert.True(moved.Accepted, moved.Error);
		Assert.Equal((103, 43), Position(moved, "dragged"));

		var edits = await client.FlushAsync(1, timeout.Token);
		var text = edits.Files.Single(file => file.Kind == "Designer").Text.WithoutSelf();
		Assert.Contains($"table.Controls.Add(first, 1, 0){end}", text, StringComparison.Ordinal);
		Assert.Contains($"table.Controls.Add(second, 0, 1){end}", text, StringComparison.Ordinal);
		Assert.Contains($"first.Location = {create} System.Drawing.Point(103, 3){end}", text, StringComparison.Ordinal);

		var again = Snapshot(visualBasic);
		again.Version = 2;
		again.Files.Single(file => file.Kind == "Designer").Text = text;
		var reopened = await client.UpdateAsync(again, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal((103, 3), Position(reopened, "first"));
		Assert.Equal((3, 43), Position(reopened, "second"));
	}

	static (double, double, double, double) Area(DesignerSessionState state, double x, double y)
		=> FormsDropContainer.Area(state.Components, state.Components.Single(item => item.Name == "table"), state.Tree.Children.Single(node => node.Name == "table").GridTracks, x, y);

	static (int, int) Position(DesignerSessionState state, string name)
	{
		var component = state.Components.Single(item => item.Name == name);
		return (component.X, component.Y);
	}

	static DesignerDocumentSnapshot Snapshot(bool visualBasic, string statements = "", string field = "", string type = "")
	{
		var extension = visualBasic ? ".vb" : ".cs";
		return new() {
			Version = 1,
			Language = visualBasic ? "VisualBasic" : "CSharp",
			PrimaryFileName = "/project/Form1" + extension,
			DesignerFileName = "/project/Form1.Designer" + extension,
			ProjectAssemblyPath = FormsDesignerHostClientTests.CustomControlFixtureDll(),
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
						    {(field.Length > 0 ? $"Friend WithEvents {field} As {Forms}{type}" : "")}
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
						    {{(field.Length > 0 ? $"private {Forms}{type} {field};" : "")}}
						}
						""" }
			}
		};
	}
}
