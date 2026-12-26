using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What a copied component has in a .resx file goes along with it.</summary>
public sealed class CopiedResourcesTests
{
	const string Bytes = ResxImageResourceEditor.ByteArrayMimeType, Binary = ResxImageResourceEditor.BinaryObjectMimeType;

	static string Code(bool vb, params string[] lines) => (vb ? "Partial Class Form1\n    Private Sub InitializeComponent()\n" : "partial class Form1\n{\n    void InitializeComponent()\n    {\n")
		+ String.Concat(lines.Select(line => "        " + line + (vb || line.StartsWith("//") ? "\n" : ";\n"))) + (vb ? "    End Sub\nEnd Class\n" : "    }\n}\n");
	static string Get(bool vb, string key, string type, string manager = "resources") => vb ? $"CType({manager}.GetObject(\"{key}\"), {type})" : $"(({type})({manager}.GetObject(\"{key}\")))";
	static string Manager(bool vb) => vb ? "Dim resources As System.ComponentModel.ComponentResourceManager = New System.ComponentModel.ComponentResourceManager(GetType(Form1))"
		: "System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1))";
	static byte[] Resx(params string[] entries) => Encoding.UTF8.GetBytes("<root>\n" + String.Concat(entries.Select(entry => "  " + entry + "\n")) + "</root>");
	static string Data(string key, string type, string mime, string value) => $"<data name=\"{key}\"{(type.Length == 0 ? "" : $" type=\"{type}\"")} mimetype=\"{mime}\"><value>{value}</value></data>";

	static DesignerComponentInfo Component(string name, string type, params (string Name, string Type)[] properties) => new() {
		Name = name, Type = "System.Windows.Forms." + type, Parent = "Form1", IsControl = true,
		Properties = properties.Select(property => new DesignerPropertyInfo { Name = property.Name, TypeName = property.Type, Value = "[binary]", ShouldSerialize = true, IsReadOnly = true }).ToList()
	};

	static CopiedComponents Copy(bool vb, string code, byte[][] resx, params DesignerComponentInfo[] components)
	{
		var state = new DesignerSessionState { Components = components.ToList() };
		return CopiedComponents.Parse(CopiedComponents.Take(state, components.Select(component => component.Name)).WithBindings(code, vb, new Dictionary<(string, string), string>())
			.WithResources(state, code, resx, expression => expression.EndsWith("Resources.logo")).ToText())!;
	}

	static readonly Func<string, string?> second = name => name[..^1] + "2";

	[Theory, InlineData(false), InlineData(true)]
	public void AnImage_GoesAlong_WithAnEntryOfItsOwn_IntoTheSameFormAndAnother(bool vb)
	{
		var me = vb ? "Me." : "this.";
		var create = me + "box1 = " + (vb ? "New" : "new") + " System.Windows.Forms.PictureBox()";
		var code = Code(vb, Manager(vb), create, me + "box1.Image = " + Get(vb, "box1.Image", "System.Drawing.Image"));
		var resx = Resx("<assembly alias=\"Drawing\" name=\"System.Drawing, Version=4.0.0.0\" />", Data("box1.Image", "System.Drawing.Bitmap, Drawing", Bytes, "\n  AAAA\n  BBBB\n  "));
		var copied = Copy(vb, code, [resx], Component("box1", "PictureBox", ("Image", "System.Drawing.Image")));
		Assert.True(copied.HasResources);

		var left = new List<string>();
		var changed = resx;
		var same = Code(vb, Manager(vb), create, me + "box1.Image = " + Get(vb, "box1.Image", "System.Drawing.Image"), me + "box2.TabIndex = 1");
		Assert.Equal(Code(vb, Manager(vb), create, me + "box1.Image = " + Get(vb, "box1.Image", "System.Drawing.Image"), me + "box2.TabIndex = 1", me + "box2.Image = " + Get(vb, "box2.Image", "System.Drawing.Image")),
			copied.WriteResources(same, vb, second, ref changed, _ => false, left));
		Assert.Equal(new ResxEntry("System.Drawing.Bitmap, System.Drawing, Version=4.0.0.0", Bytes, "\n  AAAA\n  BBBB\n  "), ResxImageResourceEditor.EntryOf(changed, "box2.Image"));
		Assert.Equal(ResxImageResourceEditor.EntryOf(resx, "box1.Image"), ResxImageResourceEditor.EntryOf(changed, "box1.Image"));

		// Another form has no resource manager yet, and may be written in the other language.
		foreach (var other in new[] { vb, !vb }) {
			var empty = Resx();
			var line = (other ? "Me." : "this.") + "box2.TabIndex = 1";
			Assert.Equal(Code(other, Manager(other), line, (other ? "Me." : "this.") + "box2.Image = " + Get(other, "box2.Image", "System.Drawing.Image")),
				copied.WriteResources(Code(other, line), other, second, ref empty, _ => false, left));
			Assert.NotNull(ResxImageResourceEditor.EntryOf(empty, "box2.Image"));
		}
		Assert.Empty(left);
	}

	[Theory, InlineData(false), InlineData(true)]
	public void AnImageList_KeepsItsImagesAndTheirNames(bool vb)
	{
		var me = vb ? "Me." : "this.";
		string[] List(string name) => [me + name + ".ImageStream = " + Get(vb, name + ".ImageStream", "System.Windows.Forms.ImageListStreamer"),
			me + name + ".Images.SetKeyName(0, \"a.png\")", me + name + ".Images.SetKeyName(2, \"c.png\")"];
		var resx = Resx(Data("list1.ImageStream", "", Binary, "AAEAAAD"));
		var copied = Copy(vb, Code(vb, [Manager(vb), .. List("list1")]), [resx], Component("list1", "ImageList", ("Images", "System.Windows.Forms.ImageList+ImageCollection")));
		Assert.Equal(Code(vb, [Manager(vb), .. List("list1"), me + "list2.TransparentColor = Red", .. List("list2")]),
			copied.WriteResources(Code(vb, [Manager(vb), .. List("list1"), me + "list2.TransparentColor = Red"]), vb, second, ref resx, _ => false, []));
		Assert.Equal(new ResxEntry("", Binary, "AAEAAAD"), ResxImageResourceEditor.EntryOf(resx, "list2.ImageStream"));
	}

	[Theory, InlineData(false), InlineData(true)]
	public void InALocalizableForm_TheEntryIsEnough_AndTheEditedLanguageCounts(bool vb)
	{
		var me = vb ? "Me." : "this.";
		var code = Code(vb, Manager(vb), "resources.ApplyResources(" + me + "box1, \"key1\")");
		var neutral = Resx(Data("key1.Image", "System.Drawing.Bitmap, System.Drawing", Bytes, "AAAA"), "<data name=\"key1.Text\" xml:space=\"preserve\"><value>a</value></data>");
		var french = Resx(Data("key1.Image", "System.Drawing.Bitmap, System.Drawing", Bytes, "FFFF"));
		var copied = Copy(vb, code, [neutral, french], Component("box1", "PictureBox", ("Image", "System.Drawing.Image")));
		var target = Code(vb, Manager(vb), "resources.ApplyResources(" + me + "box2, \"box2_1\")");
		var changed = neutral;
		Assert.Equal(target, copied.WriteResources(target, vb, second, ref changed, _ => false, []));
		Assert.Equal("FFFF", ResxImageResourceEditor.EntryOf(changed, "box2_1.Image")!.Value);
		// A form that is not localizable needs the assignment.
		var plain = Resx();
		Assert.Contains(me + "box2.Image = " + Get(vb, "box2.Image", "System.Drawing.Image"), copied.WriteResources(Code(vb, me + "box2.TabIndex = 1"), vb, second, ref plain, _ => false, []));
	}

	[Fact]
	public void AnImageOfTheProject_StaysOne_AndAnotherProjectSaysWhatItCannotTake()
	{
		var copied = Copy(false, Code(false, "this.split1.Panel1.BackgroundImage = global::App.Properties.Resources.logo"), [], Component("split1.Panel1", "SplitterPanel", ("BackgroundImage", "System.Drawing.Image")));
		Assert.False(copied.HasResources);
		var code = Code(false, "this.split2.TabIndex = 1");
		byte[] none = [];
		var left = new List<string>();
		Assert.Equal(Code(false, "this.split2.TabIndex = 1", "this.split2.Panel1.BackgroundImage = global::App.Properties.Resources.logo"),
			copied.WriteResources(code, false, _ => "split2.Panel1", ref none, _ => true, left));
		Assert.Empty(left);
		Assert.Equal(code, copied.WriteResources(code, false, _ => "split2.Panel1", ref none, _ => false, left));
		Assert.Equal(["split2.Panel1.BackgroundImage"], left);
	}

	[Fact]
	public void NothingButNamesGetsIntoTheCode()
	{
		var entry = new ResxEntry("System.Drawing.Bitmap, System.Drawing", Bytes, "AAAA");
		Assert.True(new CopiedResource("Image", "System.Drawing.Image", entry).IsValid);
		Assert.False(new CopiedResource("Image = null; Evil(); this.x", "System.Drawing.Image", entry).IsValid);
		Assert.False(new CopiedResource("Image", "Image)Evil(", entry).IsValid);
		Assert.False(new CopiedResource("Image", "System.Drawing.Image", null, "Evil().Resources.logo").IsValid);
		Assert.False(new CopiedResource("Image", "System.Drawing.Image", entry with { MimeType = "other" }).IsValid);
		var copy = new CopiedComponents([new CopiedComponent("a", "A", "", 0, 0, 0, 0, true, []) { Resources = [new CopiedResource("Image;", "Image", entry)] }]);
		Assert.Null(CopiedComponents.Parse(copy.ToText()));
	}
}
