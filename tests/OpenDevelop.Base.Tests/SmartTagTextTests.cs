using System.Linq;

using ICSharpCode.FormsDesigner.Services;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class SmartTagTextTests
{
	[Theory]
	[InlineData("&Add Column", "Add Column"), InlineData("Rows && Columns", "Rows & Columns"), InlineData("snake_case", "snake_case"), InlineData(null, "")]
	public void Shown(string? text, string expected) => Assert.Equal(expected, SmartTagText.Shown(text));

	[Fact]
	public void WithoutTasks_LeavesWhatOnlyTheVerbsHave()
	{
		var actions = new DesignerSmartTagActions { Accepted = true, Items = [new() { Kind = "Method", DisplayName = "Add Column" }, new() { Kind = "Property", DisplayName = "Dock" }] };
		DesignerVerbInfo[] verbs = [new() { Text = "&Add Column" }, new() { Text = "Dock" }, new() { Text = "Edit" }];
		Assert.Equal(["Dock", "Edit"], SmartTagText.WithoutTasks(verbs, actions).Select(verb => verb.Text));
	}

	[Theory]
	[InlineData("Nodes", "", "ItemsCollection", true, "Items"), InlineData("Images", "", "ImageListImages", true, "Images"), InlineData("Icon", "System.Drawing.Icon", "", true, "Image")]
	[InlineData("Image", "System.Drawing.Image", "ResourceImage", true, "Image"), InlineData("Mask", "System.String", "", false, "Mask"), InlineData("Mask", "System.String", "", true, "")]
	[InlineData("Columns", "", "", true, "")]
	public void EditorOf(string name, string type, string kind, bool isReadOnly, string expected)
	{
		Assert.Equal(expected, SmartTagText.EditorOf(new DesignerPropertyInfo { Name = name, TypeName = type, EditorKind = kind, IsReadOnly = isReadOnly }));
		Assert.Equal("", SmartTagText.EditorOf(null));
	}
}
