using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>A copy of a control has everything that the designer file says of the original, also in a form of the other language.</summary>
public sealed class CopiedCodeTests
{
	const string W = "System.Windows.Forms.", D = "System.Drawing.";

	/// <summary>One control of each kind of value, as Visual Studio writes them: locals, then the lines of the controls. "@" stands for "this.".</summary>
	static readonly (string Name, string Type, string Locals, string Lines)[] controls = [
		("menu1", "ContextMenuStrip", "", ""),
		("images1", "ImageList", "", ""),
		("combo1", "ComboBox", "", $"@combo1.Items.AddRange(new object[] {{ \"a\\r\\n\\\"b\\\"\", \"\", \"c\" }});"),
		("list1", "ListBox", "", "@list1.Items.AddRange(new object[] { \"a\", \"b\" });"),
		("checked1", "CheckedListBox", "", "@checked1.Items.AddRange(new object[] { \"a\", \"b\" });"),
		("domain1", "DomainUpDown", "", "@domain1.Items.Add(\"a\");@domain1.Items.Add(\"b\");"),
		("text1", "TextBox", "", "@text1.AutoCompleteCustomSource.AddRange(new string[] { \"x\", \"y\" });@text1.Lines = new string[] { \"one\", \"two\" };@text1.Multiline = true;"),
		("number1", "NumericUpDown", "", "@number1.Maximum = new decimal(new int[] { 5000, 0, 0, 0 });@number1.Minimum = new decimal(new int[] { 5, 0, 0, -2147483648 });"),
		("link1", "LinkLabel", "", $"@link1.Text = \"link1\";@link1.LinkArea = new {W}LinkArea(1, 3);@link1.Cursor = {W}Cursors.Help;"),
		("date1", "DateTimePicker", "", "@date1.MinDate = new System.DateTime(2001, 2, 3, 0, 0, 0, 0);"),
		("month1", "MonthCalendar", "", "@month1.BoldedDates = new System.DateTime[] { new System.DateTime(2026, 1, 2, 0, 0, 0, 0) };"),
		("button1", "Button", "", $"@button1.ContextMenuStrip = @menu1;@button1.ImageList = @images1;@button1.FlatAppearance.BorderColor = {D}Color.FromArgb(((int)(((byte)(255)))), ((int)(((byte)(1)))), ((int)(((byte)(2)))));"
			+ $"@button1.FlatAppearance.BorderSize = 3;@button1.Anchor = (({W}AnchorStyles)(({W}AnchorStyles.Bottom | {W}AnchorStyles.Right)));@button1.Font = new {D}Font(\"Arial\", 12.5F, {D}FontStyle.Bold);"),
		("table1", "TableLayoutPanel", "", $"@table1.ColumnCount = 2;@table1.ColumnStyles.Add(new {W}ColumnStyle({W}SizeType.Percent, 30F));@table1.ColumnStyles.Add(new {W}ColumnStyle({W}SizeType.Absolute, 40F));"
			+ $"@table1.RowCount = 1;@table1.RowStyles.Add(new {W}RowStyle());"),
		("tree1", "TreeView", $"{W}TreeNode treeNode1 = new {W}TreeNode(\"Leaf\");{W}TreeNode treeNode2 = new {W}TreeNode(\"Root\", new {W}TreeNode[] {{ treeNode1 }});",
			$"treeNode1.Name = \"Node1\";treeNode1.ToolTipText = \"tip\";treeNode2.Name = \"Node0\";@tree1.Nodes.AddRange(new {W}TreeNode[] {{ treeNode2 }});"),
		("view1", "ListView", $"{W}ListViewGroup listViewGroup1 = new {W}ListViewGroup(\"Group\", {W}HorizontalAlignment.Left);{W}ListViewItem listViewItem1 = new {W}ListViewItem(new string[] {{ \"a\", \"b\" }}, -1);",
			$"@view1.Columns.AddRange(new {W}ColumnHeader[] {{ @columnHeader1, @columnHeader2 }});listViewGroup1.Name = \"group\";@view1.Groups.AddRange(new {W}ListViewGroup[] {{ listViewGroup1 }});"
			+ $"listViewItem1.Group = listViewGroup1;@view1.Items.AddRange(new {W}ListViewItem[] {{ listViewItem1 }});@view1.View = {W}View.Details;@columnHeader1.Text = \"First\";@columnHeader1.Width = 90;@columnHeader2.Text = \"Second\";"),
		("grid1", "DataGridView", $"{W}DataGridViewCellStyle dataGridViewCellStyle1 = new {W}DataGridViewCellStyle();",
			$"dataGridViewCellStyle1.BackColor = {D}Color.Red;dataGridViewCellStyle1.Format = \"N2\";@grid1.AlternatingRowsDefaultCellStyle = dataGridViewCellStyle1;@grid1.Columns.AddRange(new {W}DataGridViewColumn[] {{ @nameColumn, @kindColumn }});"
			+ "@nameColumn.HeaderText = \"Name\";@nameColumn.Name = \"nameColumn\";@nameColumn.DefaultCellStyle = dataGridViewCellStyle1;@kindColumn.HeaderText = \"Kind\";@kindColumn.Items.AddRange(new object[] { \"k\" });@kindColumn.Name = \"kindColumn\";"),
	];
	static readonly (string Name, string Type, string Owner)[] columns = [("columnHeader1", "ColumnHeader", "view1"), ("columnHeader2", "ColumnHeader", "view1"), ("nameColumn", "DataGridViewTextBoxColumn", "grid1"), ("kindColumn", "DataGridViewComboBoxColumn", "grid1")];

	static string Original()
	{
		var made = controls.Select(control => (control.Name, control.Type, Owner: control.Name)).Concat(columns).ToList();
		var create = made.Select(item => $"@{item.Name} = new {W}{item.Type}();");
		var add = controls.Where(control => control.Type is not ("ContextMenuStrip" or "ImageList")).Select(control => $"@Controls.Add(@{control.Name});");
		var body = String.Concat(controls.Select(control => control.Locals)) + String.Concat(create) + "@SuspendLayout();" + String.Concat(controls.Select(control => control.Lines))
			+ String.Concat(add) + "@Name = \"Form1\";@ResumeLayout(false);";
		return "partial class Form1\n{\n    private void InitializeComponent()\n    {\n" + String.Concat(body.Replace("@", "this.").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(line => "        " + line + ";\n"))
			+ "    }\n" + String.Concat(made.Select(item => $"    private {W}{item.Type} {item.Name};\n")) + "}\n";
	}

	static DesignerDocumentSnapshot Snapshot(bool vb, long version, string designer) => new() {
		Version = version, PrimaryFileName = "/project/Form1" + (vb ? ".vb" : ".cs"), DesignerFileName = "/project/Form1.Designer" + (vb ? ".vb" : ".cs"), Language = vb ? "VisualBasic" : "CSharp",
		Files = {
			new() { FileName = "/project/Form1" + (vb ? ".vb" : ".cs"), Kind = "Source", Text = vb ? "Public Class Form1\nEnd Class\n" : "partial class Form1 : System.Windows.Forms.Form { }\n" },
			new() { FileName = "/project/Form1.Designer" + (vb ? ".vb" : ".cs"), Kind = "Designer", Text = designer }
		}
	};

	static string Empty(bool vb) => vb ? "Partial Class Form1\n    Inherits System.Windows.Forms.Form\n    Private Sub InitializeComponent()\n        Me.SuspendLayout()\n        Me.Name = \"Form1\"\n        Me.ResumeLayout(False)\n    End Sub\nEnd Class\n"
		: "partial class Form1\n{\n    private void InitializeComponent()\n    {\n        this.SuspendLayout();\n        this.Name = \"Form1\";\n        this.ResumeLayout(false);\n    }\n}\n";

	/// <summary>Copies all controls of one form into another, under the same names, by their code alone.</summary>
	static async Task<(string Code, DesignerSessionState State)> CopyAsync(string source, DesignerSessionState from, bool sourceVb, bool vb, CancellationToken token)
	{
		var copies = controls.ToDictionary(control => control.Name, control => CopiedCode.Read(source, sourceVb, control.Name, "Form1", from.Components.Select(component => component.Name).ToList(),
			name => columns.Any(column => W + column.Type == from.Components.Single(component => component.Name == name).Type), member => member is "TabIndex", name => controls.Any(other => other.Name == name), _ => null, _ => []));
		Assert.All(copies, copy => { Assert.Empty(copy.Value.Unknown); Assert.True(copy.Value.IsValid, copy.Key); });
		using var client = await FormsDesignerHostClient.StartAsync("", "", token, FormsDesignerHostClientTests.HostDll());
		await client.OpenAsync(Snapshot(vb, 1, Empty(vb)), token);
		foreach (var control in controls)
			Assert.True((await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = W + control.Type }, control.Name, 0, 0, cancellationToken: token)).Accepted);
		var code = (await client.FlushAsync(1, token)).Files.Single(file => file.Kind == "Designer").Text;
		var left = new List<string>();
		var used = controls.Select(control => control.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
		foreach (var control in controls)
			code = copies[control.Name].Write(code, vb, control.Name, name => controls.Any(other => other.Name == name) ? name : null, used, left);
		Assert.Empty(left);
		var state = await client.UpdateAsync(Snapshot(vb, 2, code), token);
		Assert.True(state.Accepted, state.Error);
		return (code, state);
	}

	/// <summary>What the state shows of a control and of the columns that only it has.</summary>
	static string[] Shown(DesignerSessionState state, string name) => state.Components.Single(component => component.Name == name).Properties
		.Where(property => property.Name is not ("Location" or "Size" or "TabIndex" or "Text" or "Width" or "Height") && (name, property.Name) != ("date1", "Value"))
		.Select(property => $"{name}.{property.Name} = {property.Value} {String.Join("|", property.CollectionItems ?? [])}").ToArray();

	[Fact]
	public async Task EachKindOfControl_KeepsWhatItHas_ThroughBothLanguages()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(170));
		var original = Original();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var first = await client.OpenAsync(Snapshot(false, 1, original), timeout.Token);
		Assert.True(first.Accepted, first.Error);
		var basic = await CopyAsync(original, first, false, true, timeout.Token);
		var again = await CopyAsync(basic.Code, basic.State, true, false, timeout.Token);
		foreach (var control in controls) {
			Assert.Equal(Shown(first, control.Name), Shown(basic.State, control.Name));
			Assert.Equal(Shown(first, control.Name), Shown(again.State, control.Name));
		}
		// The columns are new components of the form.
		foreach (var state in new[] { basic.State, again.State }) {
			Assert.Equal(["90", "60"], new[] { "olumnHeader1", "olumnHeader2" }.Select(name => (state == basic.State ? "C" : "c") + name).Select(name => state.Components.Single(component => component.Name == name).Properties.Single(property => property.Name == "Width").Value));
			Assert.Equal("Kind", state.Components.Single(component => component.Name == "kindColumn1").Properties.Single(property => property.Name == "HeaderText").Value);
		}
		Assert.Contains("treeNode1.ToolTipText = \"tip\";", again.Code);
		Assert.Contains("this.combo1.Items.AddRange(new object[] { \"a\\r\\n\\\"b\\\"\", \"\", \"c\" });", again.Code);
	}

	/// <summary>The paste sets these with the other values, before the code brings the image list.</summary>
	[Fact]
	public async Task CellsAndImageIndexes_AreValuesThatThePasteSets()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var source = Empty(false).Replace("        this.SuspendLayout();\n", $"        this.table1 = new {W}TableLayoutPanel();\n        this.button1 = new {W}Button();\n        this.SuspendLayout();\n        this.table1.ColumnCount = 2;\n"
			+ "        this.table1.RowCount = 2;\n        this.table1.Controls.Add(this.button1, 1, 1);\n        this.table1.SetColumnSpan(this.button1, 1);\n        this.Controls.Add(this.table1);\n")
			.Replace("    }\n}", $"    }}\n    private {W}TableLayoutPanel table1;\n    private {W}Button button1;\n}}");
		var state = await client.OpenAsync(Snapshot(false, 1, source), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(["System.Int32 1", "System.Int32 1", "System.Windows.Forms.TableLayoutPanelCellPosition 1,1"], new[] { "Column", "Row", "CellPosition" }
			.Select(name => state.Components.Single(component => component.Name == "button1").Properties.Single(property => property.Name == name)).Select(property => property.TypeName + " " + property.Value));
		await client.AddElementAsync(1, "table1", new DesignerToolboxItemInfo { TypeName = W + "Button" }, "button2", 3, 3, cancellationToken: timeout.Token);
		await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = W + "TreeView" }, "tree1", 0, 0, cancellationToken: timeout.Token);
		foreach (var (name, property, value) in new[] { ("button2", "Column", "1"), ("button2", "Row", "0"), ("button2", "ImageIndex", "2"), ("tree1", "ImageIndex", "2") }) {
			var set = await client.SetPropertyAsync(1, name, property, value, timeout.Token);
			Assert.True(set.Accepted, set.Error);
		}
		var code = (await client.FlushAsync(1, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		Assert.Contains("this.button2.ImageIndex = 2;", code);
		Assert.Contains("this.tree1.ImageIndex = 2;", code);
		state = await client.UpdateAsync(Snapshot(false, 2, code), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.True("1,0" == state.Components.Single(component => component.Name == "button2").Properties.Single(property => property.Name == "CellPosition").Value, code);
	}

	/// <summary>.NET's serialization of components fails for a text over 200 characters. Undo is the earlier code and a copy is the values
	/// as text here, so neither meets it.</summary>
	[Theory, InlineData(false), InlineData(true)]
	public async Task ATextOver200Characters_ComesBackWithUndo_AndIsPasted(bool vb)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var text = String.Concat(Enumerable.Repeat("0123456789", 15)) + "\r\n" + String.Concat(Enumerable.Repeat("abcdefghij", 15));
		await client.OpenAsync(Snapshot(vb, 1, Empty(vb)), timeout.Token);
		await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = W + "Label" }, "label1", 10, 10, cancellationToken: timeout.Token);
		var state = await client.SetPropertyAsync(1, "label1", "Text", text, timeout.Token);
		Assert.Equal(text, TextOf(state, "label1"));
		var before = await CodeAsync();

		state = await client.DeleteElementsAsync(1, ["label1"], timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.DoesNotContain("label1", await CodeAsync());
		state = await client.UpdateAsync(Snapshot(vb, 2, before), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(text, TextOf(state, "label1"));

		var copied = TextOf(state, "label1");
		await client.AddElementAsync(2, "Form1", new DesignerToolboxItemInfo { TypeName = W + "Label" }, "label2", 10, 60, cancellationToken: timeout.Token);
		state = await client.SetPropertyAsync(2, "label2", "Text", copied, timeout.Token);
		Assert.Equal(text, TextOf(state, "label2"));
		state = await client.UpdateAsync(Snapshot(vb, 3, await CodeAsync(2)), timeout.Token);
		Assert.Equal([text, text], new[] { TextOf(state, "label1"), TextOf(state, "label2") });

		async Task<string> CodeAsync(long version = 1) => (await client.FlushAsync(version, timeout.Token)).Files.Single(file => file.Kind == "Designer").Text;
		static string TextOf(DesignerSessionState state, string name)
			=> state.Components.Single(component => component.Name == name).Properties.Single(property => property.Name == "Text").Value;
	}
}
