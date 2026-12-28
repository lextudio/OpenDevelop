using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>A component from the Toolbox gets the values and parts that its designer gives it, as in Visual Studio, and the source has them.</summary>
public sealed class NewControlDefaultsTests
{
	static DesignerDocumentSnapshot Snapshot(bool visualBasic, string? designer = null)
	{
		var end = visualBasic ? ".vb" : ".cs";
		return new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1" + end, DesignerFileName = "/project/Form1.Designer" + end, Language = visualBasic ? "VisualBasic" : "CSharp",
			Files = {
				new() { FileName = "/project/Form1" + end, Kind = "Source",
					Text = visualBasic ? "Public Class Form1\n    Private tabPage1 As Integer\nEnd Class\n" : "public partial class Form1 : System.Windows.Forms.Form\n{\n    int tabPage1;\n}\n" },
				new() { FileName = "/project/Form1.Designer" + end, Kind = "Designer", Text = designer ?? (visualBasic
					? "Partial Class Form1\n    Inherits System.Windows.Forms.Form\n    Private Sub InitializeComponent()\n        Me.ClientSize = New System.Drawing.Size(400, 300)\n    End Sub\nEnd Class\n"
					: "partial class Form1\n{\n    void InitializeComponent()\n    {\n        this.ClientSize = new System.Drawing.Size(400, 300);\n    }\n}\n") }
			}
		};
	}

	static async Task<(DesignerSessionState State, string[] Lines, string Text)> Drop(bool visualBasic, string type, string name, bool isCopy = false)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var opened = await client.OpenAsync(Snapshot(visualBasic), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms." + type }, name, 10, 10,
			isCopy ? null : new DesignerDropTarget { ConstrainToContainer = true }, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var text = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		// The form that this source makes is the same.
		var again = await client.OpenAsync(Snapshot(visualBasic, text), timeout.Token);
		Assert.True(again.Accepted, again.Error + "\n" + text);
		Assert.Equal(state.Components.Select(component => component.Name).Order(), again.Components.Select(component => component.Name).Order());
		return (state, text.Split('\n').Select(line => line.Trim().TrimEnd(';').Replace("this.", "").Replace("Me.", "")).ToArray(), text);
	}

	/// <summary>As in a program that starts with ApplicationConfiguration.Initialize: the size of a control that takes that of its text depends on it.</summary>
	[Theory, InlineData("Label"), InlineData("CheckBox"), InlineData("RadioButton")]
	public async Task Dropped_DrawsItsTextAsTheProgram(string type)
	{
		var (state, _, _) = await Drop(false, type, "x");
		Assert.Equal("False", state.Components.Single(component => component.Name == "x").Properties.Single(property => property.Name == "UseCompatibleTextRendering").Value);
	}

	[Theory]
	[InlineData("Button", "x.UseVisualStyleBackColor = true")]
	[InlineData("CheckBox", "x.UseVisualStyleBackColor = true", "x.AutoSize = true")]
	[InlineData("RadioButton", "x.UseVisualStyleBackColor = true", "x.AutoSize = true", "x.TabStop = true")]
	[InlineData("Label", "x.AutoSize = true")]
	[InlineData("LinkLabel", "x.AutoSize = true")]
	[InlineData("ComboBox", "x.FormattingEnabled = true")]
	[InlineData("ListBox", "x.FormattingEnabled = true")]
	[InlineData("CheckedListBox", "x.FormattingEnabled = true")]
	[InlineData("DataGridView", "x.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.AutoSize")]
	[InlineData("NotifyIcon", "x.Visible = true")]
	[InlineData("PrintDialog", "x.UseEXDialog = true")]
	[InlineData("Panel")]
	[InlineData("TextBox")]
	[InlineData("RichTextBox")]
	[InlineData("NumericUpDown")]
	[InlineData("PictureBox")]
	[InlineData("GroupBox")]
	[InlineData("TreeView")]
	[InlineData("ListView")]
	[InlineData("DateTimePicker")]
	[InlineData("ProgressBar")]
	[InlineData("SplitContainer", "x.SuspendLayout()", "x.ResumeLayout(false)")]
	[InlineData("FlowLayoutPanel")]
	[InlineData("MenuStrip")]
	[InlineData("Timer")]
	public async Task Dropped_HasTheValuesOfItsDesigner(string type, params string[] expected)
	{
		var (state, lines, text) = await Drop(false, type, "x");
		string[] always = ["x.Location", "x.Name", "x.Size", "x.TabIndex", "x.Text", "x.Dock"];
		var written = lines.Where(line => line.StartsWith("x.") && !always.Contains(line.Split(' ')[0]));
		Assert.True(expected.Order().SequenceEqual(written.Order()), text);
		// What takes the size of its text has no handles for another one.
		if (state.Components.Single(component => component.Name == "x") is { IsTrayComponent: false } dropped)
			Assert.Equal(!expected.Contains("x.AutoSize = true") && !lines.Contains("x.Dock = System.Windows.Forms.DockStyle.Fill"), dropped.CanResize);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task DroppedTabControl_HasTwoPages(bool visualBasic)
	{
		var (state, lines, text) = await Drop(visualBasic, "TabControl", "tabs");
		// The user's code has a member called tabPage1.
		var (first, second) = visualBasic ? ("TabPage2", "TabPage3") : ("tabPage2", "tabPage3");
		var pages = state.Components.Where(component => component.Type.EndsWith("TabPage")).ToList();
		Assert.Equal([first, second], pages.Select(page => page.Name));
		Assert.All(pages, page => Assert.Equal("tabs", page.Parent));
		var isTrue = visualBasic ? "True" : "true";
		foreach (var page in new[] { first, second })
			foreach (var line in new[] { $"tabs.Controls.Add({page})", $"{page}.Text = \"{page}\"", $"{page}.UseVisualStyleBackColor = {isTrue}",
				$"{page}.Padding = {(visualBasic ? "New" : "new")} System.Windows.Forms.Padding(3, 3, 3, 3)" })
				Assert.True(lines.Contains(line), line + "\n" + text);
		Assert.Single(lines, "tabs.SelectedIndex = 0");
		Assert.True(Array.IndexOf(lines, $"tabs.Controls.Add({first})") < Array.IndexOf(lines, $"tabs.Controls.Add({second})"), text);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task DroppedTable_HasTwoRowsAndColumns(bool visualBasic)
	{
		var (_, lines, text) = await Drop(visualBasic, "TableLayoutPanel", "table");
		Assert.True(lines.Contains("table.ColumnCount = 2") && lines.Contains("table.RowCount = 2"), text);
		foreach (var kind in new[] { "Column", "Row" })
			Assert.True(lines.Count(line => line.Contains($"table.{kind}Styles.Add(") && line.Contains("Percent, 50F")) == 2, text);
	}

	/// <summary>The clipboard brings the values and the parts of the original.</summary>
	[Theory]
	[InlineData("TabControl"), InlineData("TableLayoutPanel"), InlineData("Label")]
	public async Task ACopy_GetsNone(string type)
	{
		var (state, lines, text) = await Drop(false, type, "x", isCopy: true);
		Assert.Equal(2, state.Components.Count);
		Assert.True(!lines.Any(line => line.Contains("Styles") || line.Contains("AutoSize") || line.Contains("SelectedIndex")), text);
	}
}
