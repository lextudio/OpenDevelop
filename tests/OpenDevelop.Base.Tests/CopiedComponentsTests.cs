using System.Linq;

using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class CopiedComponentsTests
{
	static DesignerComponentInfo Component(string name, string type, string parent) => new() { Name = name, Type = "System.Windows.Forms." + type, Parent = parent, Width = 40, Height = 20 };
	static DesignerElementNode Node(string id, params DesignerElementNode[] children) => new() { Id = id, Children = children.ToList() };

	// The components come in the order of their creation, the tree in that of Controls.
	static readonly DesignerSessionState state = new() {
		Components = [Component("Form1", "Form", ""), Component("inner", "Button", "box"), Component("top", "Label", "box"), Component("box", "Panel", "Form1"), Component("other", "Button", "Form1"), Component("timer", "Timer", "")],
		Tree = Node("Form1", Node("other"), Node("box", Node("top"), Node("inner")))
	};

	[Fact]
	public void AContainerTakesItsChildrenAlong_AfterIt_InTheirOrder()
	{
		Assert.Equal(["box", "top", "inner"], CopiedComponents.Take(state, ["box"]).Items.Select(item => item.Name));
		// A selected child is not copied twice, and the order of the selection does not count.
		Assert.Equal(["other", "box", "top", "inner", "timer"], CopiedComponents.Take(state, ["timer", "inner", "box", "other"]).Items.Select(item => item.Name));
	}

	[Fact]
	public void TheTextKeepsWhatTheSourceSets_AndNoOtherTextIsTaken()
	{
		var component = Component("ok", "Button", "Form1");
		component.IsControl = true;
		component.Properties = [
			new() { Name = "Text", TypeName = "System.String", Value = "Save", ShouldSerialize = true },
			new() { Name = "Font", TypeName = "System.Drawing.Font", Value = "Arial, 12, Bold", ShouldSerialize = true },
			new() { Name = "Size", TypeName = "System.Drawing.Size", Value = "40, 20", ShouldSerialize = true },
			new() { Name = "Enabled", TypeName = "System.Boolean", Value = "True" }
		];
		var copied = CopiedComponents.Parse(CopiedComponents.Take(new() { Components = [component] }, ["ok"]).ToText())!;
		var item = Assert.Single(copied.Items);
		Assert.Equal(("ok", 40, 20, true), (item.Name, item.Width, item.Height, item.IsControl));
		Assert.Equal([new("Text", "Save"), new("Font", "Arial, 12, Bold")], item.Properties);
		Assert.All(new[] { null, "", "text", "<Button/>", "{}", "[]", "null", "{\"Items\":[]}", "{\"Items\":[null]}", "{\"Items\":[{\"Name\":\"a\"}]}", "{\"Items\":[{\"Name\":\"a\",\"Type\":\"A.\",\"Parent\":\"\",\"Properties\":[]}]}" }, text => Assert.Null(CopiedComponents.Parse(text)));
	}

	[Theory, InlineData(false), InlineData(true)]
	public void ACopyKeepsItsBindings(bool vb)
	{
		var (me, end, create, yes) = vb ? ("Me.", "", "New", "True") : ("this.", ";", "new", "true");
		var further = $", {yes}, System.Windows.Forms.DataSourceUpdateMode.OnPropertyChanged, \"\", \"N2\"";
		string Code(params string[] statements) => (vb ? "Partial Class Form1\nPrivate Sub InitializeComponent()\n" : "partial class Form1 {\nvoid InitializeComponent() {\n")
			+ string.Concat(statements.Select(statement => me + statement + end + "\n")) + (vb ? "End Sub\nEnd Class\n" : "}\n}\n");
		string Bind(string name, string more) => $"{name}.DataBindings.Add({create} System.Windows.Forms.Binding(\"Text\", {me}customers, \"Name\"{more}))";
		var box = Component("box1", "TextBox", "Form1");
		box.IsControl = true;
		box.Properties = [
			new() { Name = "DataBindings_Text", TypeName = "System.String", Value = "customers - Name", ShouldSerialize = true },
			new() { Name = "DataBindings_Tag", TypeName = "System.String", Value = "App.Properties.Settings.Default - User", ShouldSerialize = true }
		];
		var list = Component("list1", "ListBox", "Form1");
		list.Properties = [new() { Name = "DataSource", TypeName = "System.Object", Value = "customers", ShouldSerialize = true }];

		var copied = CopiedComponents.Parse(CopiedComponents.Take(new() { Components = [box, list] }, ["box1", "list1"])
			.WithBindings(Code(Bind("box1", further)), vb, new System.Collections.Generic.Dictionary<(string, string), string> { [("box1", "Tag")] = "User", [("other", "Text")] = "User" }).ToText())!;
		var item = copied.Items[0];
		Assert.Equal([new("DataBindings_Text", "customers - Name", further)], item.Properties);
		Assert.Equal([new("Tag", "User")], item.Settings);
		Assert.Equal([new("DataSource", "customers")], copied.Items[1].Properties);
		Assert.Equal(["source1 - Name", "source1"], copied.Items.Select(one => CopiedComponents.Renamed(one.Properties[0], _ => "source1")));

		// The design host wrote the plain binding of the copy. Another project may not have the setting.
		var pasted = Code(Bind("box1", further), "box2.TabIndex = 1", Bind("box2", ", " + yes));
		string Write(bool language, ProjectSetting? setting) => copied.WriteBindings(pasted, language, name => name == "box1" ? "box2" : null, (_, _) => setting);
		Assert.Equal(Code(Bind("box1", further), "box2.TabIndex = 1", Bind("box2", further)), Write(vb, null));
		Assert.Equal(pasted, Write(!vb, null));
		var withSetting = Write(vb, new ProjectSetting("User", "System.String", "App.Settings.Default"));
		Assert.Contains("box2.Tag = App.Settings.Default.User", withSetting);
		Assert.Contains("box2.DataBindings.Add(" + create + " System.Windows.Forms.Binding(\"Tag\", App.Settings.Default, \"User\"", withSetting);
		Assert.DoesNotContain("box1.Tag", withSetting);
		// Only arguments are taken from the clipboard.
		Assert.Equal(pasted, SettingsBindingSource.SetFurtherArguments(pasted, vb, "box2", "Text", ", 1)); Evil((2"));
	}

	[Fact]
	public void NewNamesAreFree()
	{
		var copied = CopiedComponents.Take(state, ["box", "other"]);
		var own = copied.Items.Select(item => item.Name).ToList();
		var names = copied.NewNames(["button1", "panel1", .. own]);
		Assert.Equal(["button2", "panel2", "label1", "button3"], own.Select(name => names[name]));
	}

	[Fact]
	public void AFreeNameIsKept()
	{
		// In the order of z the last control of a form is the first. No new name takes that of another copied component.
		var form = new DesignerSessionState {
			Components = [Component("button3", "Button", "Form1"), Component("button2", "Button", "Form1"), Component("openItem", "ToolStripMenuItem", "Form1"),
				Component("button1", "Button", "Form1"), Component("Class", "Button", "Form1")],
			Tree = Node("Form1", Node("button3"), Node("button2"), Node("openItem"), Node("button1"), Node("Class"))
		};
		var copied = CopiedComponents.Take(form, form.Components.Select(component => component.Name));
		Assert.Equal(["button3", "button2", "openItem", "button1", "button4"], Names("Form2"));
		Assert.Equal(["button4", "button2", "openItem", "button1", "button5"], Names("Form2", "button3"));

		string[] Names(params string[] taken) => copied.Items.Select(item => copied.NewNames(taken)[item.Name]).ToArray();
	}

	[Fact]
	public void InVisualBasic_ANameWithOtherCaseIsTaken()
	{
		var copied = CopiedComponents.Take(new() { Components = [Component("saveButton", "Button", "Form1")] }, ["saveButton"]);
		Assert.Equal("button1", copied.NewNames(new System.Collections.Generic.HashSet<string>(["SaveButton"], System.StringComparer.OrdinalIgnoreCase))["saveButton"]);
		Assert.Equal("saveButton", copied.NewNames(["SaveButton"])["saveButton"]);
	}

	[Fact]
	public void InVisualBasic_ANewNameStartsWithACapital()
	{
		var copied = CopiedComponents.Take(new() { Components = [Component("saveButton", "Button", "Form1"), Component("box", "TextBox", "Form1")] }, ["saveButton", "box"]);
		var taken = new System.Collections.Generic.HashSet<string>(["SaveButton", "button1"], System.StringComparer.OrdinalIgnoreCase);
		var names = copied.NewNames(taken, visualBasic: true);
		// button1 differs from Button1 by its case only. A free name stays as it is.
		Assert.Equal(("Button2", "box"), (names["saveButton"], names["box"]));
	}

	[Fact]
	public void ThePanelOfACopiedSplitContainer_IsThatOfTheNewOne()
	{
		var split = new DesignerSessionState {
			Components = [Component("split", "SplitContainer", "Form1"), Component("split.Panel1", "SplitterPanel", "split"), Component("inner", "Button", "split.Panel1")],
			Tree = Node("Form1", Node("split", Node("split.Panel1", Node("inner"))))
		};
		var copied = CopiedComponents.Take(split, ["split"]);
		var names = copied.NewNames(["splitContainer1", "split"]);
		Assert.Equal(["splitContainer2", "splitContainer2.Panel1", "inner"], copied.Items.Select(item => names[item.Name]));
		names = copied.NewNames([]);
		Assert.Equal(["split", "split.Panel1", "inner"], copied.Items.Select(item => names[item.Name]));
	}
}
