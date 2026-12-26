using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What a copy takes from the code of the designer file, and what it finds on the form that takes it.</summary>
public sealed class CopiedCodeTests
{
	const string File = "/project/Form1.Designer.cs";

	static string Code(bool vb, string[] lines, params string[] fields) => (vb ? "Partial Class Form1\n    Private Sub InitializeComponent()\n" : "partial class Form1\n{\n    void InitializeComponent()\n    {\n")
		+ String.Concat(lines.Select(line => "        " + (vb ? line.Replace("this.", "Me.").Replace("new ", "New ") : line + ";") + "\n")) + (vb ? "    End Sub\n" : "    }\n")
		+ String.Concat(fields.Select(field => field.Split(' ')).Select(field => vb ? $"    Friend WithEvents {field[1]} As {field[0]}\n" : $"    private {field[0]} {field[1]};\n")) + (vb ? "End Class\n" : "}\n");

	static DesignerComponentInfo Component(string name, string type, string parent = "Form1", bool isControl = true, bool isTray = false) => new() { Name = name, Type = "System.Windows.Forms." + type, Parent = parent, IsControl = isControl, IsTrayComponent = isTray };

	static CopiedComponents Copy(bool vb, string code, string[] selected, DesignerComponentInfo[] components, params byte[][] resx)
	{
		var state = new DesignerSessionState { Components = [Component("Form1", "Form", ""), .. components] };
		return CopiedComponents.Parse(CopiedComponents.Take(state, selected).WithBindings(code, vb, new Dictionary<(string, string), string>()).WithCode(state, code, "Form1", File, resx).ToText())!;
	}

	[Theory, InlineData(false), InlineData(true)]
	public void AnotherComponent_IsTheCopiedOne_OrTheOneOfThatForm_OrLeftOut(bool vb)
	{
		string[] create = ["this.ok = new Button()", "this.images = new ImageList()", "this.ok.ImageList = this.images"];
		DesignerComponentInfo[] components = [Component("ok", "Button"), Component("images", "ImageList", "", false, true)];
		var source = Code(vb, create);
		string[] target = [.. create, "this.button1 = new Button()", "this.button1.TabIndex = 1"];
		string Paste(string[] selected, string file, Func<string, string?> newName, out List<string> left)
		{
			left = [];
			return Copy(vb, source, selected, components).WriteCode(Code(vb, target), vb, file, newName, ["ok", "images", "button1"], new HashSet<string>(), left);
		}

		Assert.Equal(Code(vb, [.. target, "this.button1.ImageList = this.images"]), Paste(["ok"], File, name => name == "ok" ? "button1" : null, out var left));
		Assert.Empty(left);
		Assert.Equal(Code(vb, [.. target, "this.button1.ImageList = this.images2"]), Paste(["ok", "images"], "/other/Form1.Designer.cs", name => name == "ok" ? "button1" : "images2", out left));
		Assert.Empty(left);
		// Another form has an "images" too, but not this one.
		Assert.Equal(Code(vb, target), Paste(["ok"], "/other/Form1.Designer.cs", name => name == "ok" ? "button1" : null, out left));
		Assert.Equal(["button1.ImageList"], left);
	}

	[Theory, InlineData(false), InlineData(true)]
	public void Columns_AreNewComponents_WithTheirTextsFromTheResx(bool vb)
	{
		var type = vb ? "ColumnHeader() {" : "ColumnHeader[] { ";
		var close = vb ? "})" : " })";
		var source = Code(vb, ["this.view = new ListView()", "this.name1 = new ColumnHeader()", "this.view.Columns.AddRange(new " + type + "this.name1" + close, "resources.ApplyResources(this.name1, \"name1\")"]);
		var resx = Encoding.UTF8.GetBytes("<root><data name=\"name1.Text\" xml:space=\"preserve\"><value>First</value></data><data name=\"name1.Width\" type=\"System.Int32, mscorlib\"><value>90</value></data></root>");
		var copied = Copy(vb, source, ["view"], [Component("view", "ListView"), Component("name1", "ColumnHeader", "", false)], resx);
		var left = new List<string>();
		var result = copied.WriteCode(Code(vb, ["this.view2 = new ListView()", "this.view2.TabIndex = 1"], "ListView view2"), vb, File, _ => "view2", [], new HashSet<string> { "name1" }, left);
		Assert.Empty(left);
		var full = "System.Windows.Forms.ColumnHeader";
		Assert.Equal(Code(vb, ["this.view2 = new ListView()", $"this.name2 = new {full}()", "this.view2.TabIndex = 1", $"this.view2.Columns.AddRange(new System.Windows.Forms.{type}this.name2{close}", "this.name2.Text = \"First\"", "this.name2.Width = 90"],
			"ListView view2", full + " name2"), result);
	}

	[Fact]
	public void WhatDesignersDoNotWrite_IsLeftOut_AndSaid()
	{
		var copied = Copy(false, Code(false, ["this.ok = new Button()", "this.ok.Tag = Compute(1)", "this.ok.Cursor = System.Windows.Forms.Cursors.Hand"]), ["ok"], [Component("ok", "Button")]);
		var left = new List<string>();
		var target = new[] { "this.button1 = new Button()" };
		Assert.Equal(Code(false, [.. target, "this.button1.Cursor = System.Windows.Forms.Cursors.Hand"]), copied.WriteCode(Code(false, target), false, File, _ => "button1", [], new HashSet<string>(), left));
		Assert.Equal(["button1.Tag"], left);
		// The clipboard may have the text of another program.
		Assert.NotNull(CopiedComponents.Parse(copied.ToText()));
		Assert.Null(CopiedComponents.Parse(copied.ToText().Replace("\"Hand\"", "\"Hand; Evil()\"")));
		Assert.False(new CopiedValue("call", "Start", "System.Diagnostics.Process", []).IsValid);
		Assert.False(new CopiedValue("number", "1); Evil(", "int").IsValid);
	}

	[Fact]
	public void AControlInACopiedTable_KeepsItsCell()
	{
		DesignerPropertyInfo Property(string name, string type, string value) => new() { Name = name, TypeName = type, Value = value };
		var button = Component("ok", "Button", "table");
		button.Properties = [Property("Column", "System.Int32", "1"), Property("Row", "System.Int32", "2"), Property("CellPosition", "System.Windows.Forms.TableLayoutPanelCellPosition", "1,2")];
		var state = new DesignerSessionState { Components = [Component("Form1", "Form", ""), Component("table", "TableLayoutPanel"), button] };
		Assert.Equal(["Column 1", "Row 2"], CopiedComponents.Take(state, ["table"]).Items.Single(item => item.Name == "ok").Properties.Select(property => property.Name + " " + property.Value));
		// Alone it goes to a free cell.
		Assert.Empty(CopiedComponents.Take(state, ["ok"]).Items[0].Properties);
	}
}
