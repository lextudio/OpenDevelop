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
}
