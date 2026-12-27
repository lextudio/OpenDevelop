using System.Linq;

using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class PastePlaceTests
{
	static DesignerComponentInfo Component(string name, string type, string parent, bool container = false, bool control = true, string strip = "") => new() {
		Name = name, Type = "System.Windows.Forms." + type, Parent = parent, IsControl = control, IsContainer = container, ItemInsertionStyle = strip,
		X = 20, Y = 30, Width = 100, Height = 80
	};

	static readonly DesignerSessionState state = new() {
		Components = [
			Component("Form1", "Form", "", container: true), Component("panel1", "Panel", "Form1", container: true), Component("button1", "Button", "panel1"),
			Component("group1", "GroupBox", "Form1", container: true), Component("base1", "Panel", "Form1", container: true),
			Component("split1", "SplitContainer", "Form1"), Component("split1.Panel1", "SplitterPanel", "split1", container: true),
			Component("split1.Panel2", "SplitterPanel", "split1", container: true),
			Component("tabs1", "TabControl", "Form1"), Component("page1", "TabPage", "tabs1", container: true),
			Component("menu1", "MenuStrip", "Form1", strip: "TypeHere"), Component("file1", "ToolStripMenuItem", "menu1", control: false, strip: "TypeHere"),
			Component("open1", "ToolStripMenuItem", "file1", control: false, strip: "TypeHere"),
			Component("status1", "StatusStrip", "Form1", strip: "SplitButton"), Component("timer1", "Timer", "", control: false)
		],
		Tree = new() { Id = "Form1", Children = [new() { Id = "base1", IsDesignTimeLocked = true }] }
	};

	[Theory]
	[InlineData("button1", true)]
	[InlineData("split1", true)]
	[InlineData("split1.Panel1", false)] // came with its container
	[InlineData("page1", false)]
	[InlineData("file1", false)]
	[InlineData("contextMenu1", false)] // a control, but in no container
	[InlineData("inFlow1", false)] // its order is its place
	[InlineData("missing", false)]
	public void ACopyComesInFront_WhereTheOrderIsNotAPlace(string name, bool expected)
	{
		var pasted = new DesignerSessionState { Components = [.. state.Components, Component("contextMenu1", "ContextMenuStrip", ""),
			Component("flow1", "FlowLayoutPanel", "Form1", container: true), Component("inFlow1", "Button", "flow1")] };
		Assert.Equal(expected, PastePlace.ComesInFront(pasted, name));
	}

	static string Place(CopiedComponents copied, string selected) => PastePlace.Container(state, copied.Items[0], selected, PastePlace.Closed(state, copied));

	[Theory]
	[InlineData("group1", "group1")]
	[InlineData("button1", "panel1")] // the original itself: beside it
	[InlineData("split1", "split1.Panel1")]
	[InlineData("split1.Panel2", "split1.Panel2")]
	[InlineData("page1", "page1")]
	[InlineData("tabs1", "Form1")]
	[InlineData("base1", "Form1")] // belongs to the base form
	[InlineData("timer1", "Form1")]
	[InlineData("Form1", "Form1")]
	[InlineData("", "Form1")]
	public void AControlGoesIntoTheSelectedContainer(string selected, string expected)
		=> Assert.Equal(expected, Place(CopiedComponents.Take(state, ["button1"]), selected));

	[Fact]
	public void ACopiedContainer_GoesBesideItsOriginal_ButIntoOneOfAnotherFormWithItsName()
	{
		var copied = CopiedComponents.Take(state, ["panel1"]);
		Assert.Equal("Form1", Place(copied, "panel1"));
		Assert.Equal("Form1", Place(copied, "button1"));
		Assert.Equal("Form1", Place(CopiedComponents.Take(state, ["split1"]), "split1"));
		Assert.Equal("panel1", Place(new([copied.Items[0] with { Parent = "Form2" }]), "panel1"));
	}

	[Fact]
	public void PagesAndStripItems_GoWhereTheyFit()
	{
		var page = CopiedComponents.Take(state, ["page1"]);
		Assert.Equal("tabs1", Place(page, "page1"));
		Assert.Equal("tabs1", Place(page, "group1"));
		var item = CopiedComponents.Take(state, ["open1"]);
		Assert.Equal("file1", Place(item, "open1"));
		Assert.Equal("status1", Place(item, "status1"));
		Assert.Equal("file1", Place(item, "group1"));
		Assert.Null(Place(CopiedComponents.Take(state, ["timer1"]), "group1"));
	}

	[Fact]
	public void ThePlace_IsInsideTheContainer_AndNotOnAnotherControl()
	{
		var button = CopiedComponents.Take(state, ["button1"]).Items[0] with { Width = 40, Height = 20 };
		// Nothing lies at 20, 30 in the group; the original does in the panel.
		Assert.Equal((0, 0), PastePlace.Offset(state, [button], "group1"));
		Assert.Equal((10, 10), PastePlace.Offset(state, [button], "panel1"));
		// The group is 100 x 80. Two controls keep their distance, and one that is too large begins at the edge.
		Assert.Equal((-440, -40), PastePlace.Offset(state, [button with { X = 450, Y = 50 }, button with { X = 500, Y = 100 }], "group1"));
		Assert.Equal((-20, -30), PastePlace.Offset(state, [button with { Width = 300, Height = 300 }], "group1"));
	}

	[Fact]
	public void ATabIndexIsKeptWhenItIsFree_ElseTheNextOnesFollow()
	{
		static DesignerPropertyInfo[] Index(int index) => [new() { Name = "TabIndex", TypeName = "System.Int32", Value = index.ToString(), ShouldSerialize = true }];
		static DesignerComponentInfo Button(string name, int index) => new() { Name = name, Type = "System.Windows.Forms.Button", Parent = "Form1", IsControl = true, Properties = [.. Index(index)] };
		// The container has given the copies numbers of its own, which do not count.
		var form = new DesignerSessionState { Components = [Button("a", 0), Button("b", 1), Button("copyB", 2), Button("copyA", 3), Button("copyC", 7)] };
		static (CopiedComponent, string) Copy(string name, int index) => (new CopiedComponent(name, "System.Windows.Forms.Button", "Form1", 0, 0, 10, 10, true, [new CopiedProperty("TabIndex", index.ToString())]), name);

		Assert.Equal([("copyA", "2"), ("copyB", "3"), ("copyC", "9")], PastePlace.TabIndexes(form, [Copy("copyB", 1), Copy("copyA", 0), Copy("copyC", 9)]));
	}
}
