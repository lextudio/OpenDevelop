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

	[Fact]
	public void NewNamesAreFree()
	{
		var copied = CopiedComponents.Take(state, ["box", "other"]);
		var names = copied.NewNames(["button1", "panel1"]);
		Assert.Equal(["button2", "panel2", "label1", "button3"], copied.Items.Select(item => names[item.Name]));
	}
}
