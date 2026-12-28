using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>What a task or a verb changes on the control itself, or on another one, is in the code afterwards.</summary>
public sealed class TaskSourceTests : IDisposable
{
	readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(90));
	FormsDesignerHostClient? client;

	public void Dispose() { client?.Dispose(); timeout.Dispose(); }

	async Task<DesignerSessionState> Open(bool vb, params string[] types)
	{
		client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var extension = vb ? ".vb" : ".cs";
		var state = await client.OpenAsync(new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1" + extension, DesignerFileName = "/project/Form1.Designer" + extension, Language = vb ? "VisualBasic" : "CSharp",
			Files = {
				new() { FileName = "/project/Form1" + extension, Kind = "Source", Text = vb ? "Partial Class Form1\n    Inherits System.Windows.Forms.Form\nEnd Class\n"
					: "partial class Form1 : System.Windows.Forms.Form { }" },
				new() { FileName = "/project/Form1.Designer" + extension, Kind = "Designer", Text = vb
					? "Partial Class Form1\n    Private Sub InitializeComponent()\n        Me.ClientSize = New System.Drawing.Size(400, 300)\n    End Sub\nEnd Class\n"
					: "partial class Form1\n{\n    void InitializeComponent()\n    {\n        this.ClientSize = new System.Drawing.Size(400, 300);\n    }\n}\n" }
			}
		}, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		foreach (var type in types) {
			state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms." + type }, "a" + type, 10, 10, cancellationToken: timeout.Token);
			Assert.True(state.Accepted, state.Error);
		}
		return state;
	}

	async Task<DesignerSmartTagActionInfo> Item(string component, Func<DesignerSmartTagActionInfo, bool> which)
		=> (await client!.ListSmartTagActionsAsync(1, component, timeout.Token)).Items.First(which);

	async Task<string> Invoke(string component, Func<DesignerSmartTagActionInfo, bool> which, string? value = null)
	{
		var item = await Item(component, which);
		var state = await client!.InvokeSmartTagMethodAsync(1, component, item.ListIndex, item.ItemIndex, timeout.Token, value);
		Assert.True(state.Accepted, state.Error);
		return await Code();
	}

	async Task<string> Code()
		=> (await client!.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;

	static int Count(string text, string part) => text.Split(part).Length - 1;

	[Theory, InlineData(false), InlineData(true)]
	public async Task SplitterOrientation_IsWrittenAndTakenOutAgain(bool vb)
	{
		await Open(vb, "SplitContainer");
		var code = await Invoke("aSplitContainer", item => item.Kind == "Method");
		Assert.Contains("aSplitContainer.Orientation = System.Windows.Forms.Orientation.Horizontal", code);
		code = await Invoke("aSplitContainer", item => item.Kind == "Method");
		Assert.DoesNotContain("Orientation.Horizontal", code);
	}

	[Theory, InlineData(false), InlineData(true)]
	public async Task AddColumnOfATable_WritesCountAndStyle(bool vb)
	{
		await Open(vb, "TableLayoutPanel");
		// The first one: a new table has none with the portable designers.
		var before = await Invoke("aTableLayoutPanel", item => item.MemberName == "AddColumn");
		var code = await Invoke("aTableLayoutPanel", item => item.MemberName == "AddColumn");
		var count = Count(before, "ColumnStyles.Add(");
		Assert.True(count > 0, before);
		Assert.Contains($"aTableLayoutPanel.ColumnCount = {count}", before);
		Assert.Contains($"aTableLayoutPanel.ColumnCount = {count + 1}", code);
		Assert.Equal(1, Count(code, "aTableLayoutPanel.ColumnCount ="));
		Assert.Equal(count + 1, Count(code, "ColumnStyles.Add("));
		Assert.Equal(Count(before, "RowStyles.Add("), Count(code, "RowStyles.Add("));
	}

	[Fact]
	public async Task EnableEditingOfAGrid_IsTheOppositeOfReadOnly()
	{
		await Open(false, "DataGridView");
		var editing = await Item("aDataGridView", item => item.MemberName == "ReadOnly");
		Assert.Equal(("True", true), (editing.Value, editing.IsSetByList));
		Assert.False((await Item("aDataGridView", item => item.MemberName == "AllowUserToAddRows")).IsSetByList);
		Assert.Contains("aDataGridView.ReadOnly = true", await Invoke("aDataGridView", item => item.MemberName == "ReadOnly", "False"));
		Assert.DoesNotContain("aDataGridView.ReadOnly = true", await Invoke("aDataGridView", item => item.MemberName == "ReadOnly", "True"));
	}

	[Fact]
	public async Task PanelsAndDockOfAToolStripContainer_AreWritten()
	{
		await Open(false, "ToolStripContainer");
		Assert.True((await Item("aToolStripContainer", item => item.MemberName == "TopVisible")).IsSetByList);
		Assert.Contains("aToolStripContainer.TopToolStripPanelVisible = false", await Invoke("aToolStripContainer", item => item.MemberName == "TopVisible", "False"));
		Assert.Contains("aToolStripContainer.Dock = System.Windows.Forms.DockStyle.Fill", await Invoke("aToolStripContainer", item => item.MemberName == "SetDockToForm"));
	}
}
