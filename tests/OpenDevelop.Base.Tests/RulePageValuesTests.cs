using System.Linq;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using OpenDevelop.Extensibility.Workspaces;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A Project Options page drawn from an MSBuild rule writes only what changed; an emptied value removes the property.</summary>
public sealed class RulePageValuesTests
{
	static PropertyPageSnapshot Page() => new("Python", "Python") {
		Categories = [new PropertyCategorySnapshot("Run", "Run") { Order = 1 }, new PropertyCategorySnapshot("General", "General") { Order = 0 }],
		Properties = [
			new UIPropertySnapshot("StartupFile", "Startup file") { Category = "Run", Order = 0 },
			new UIPropertySnapshot("Hidden", "Hidden") { Category = "General", Order = 1, IsVisible = false },
			new UIPropertySnapshot("Locked", "Locked") { Category = "General", Order = 2, IsReadOnly = true },
			new UIPropertySnapshot("SearchPath", "Search paths") { Category = "General", Order = 3, Storage = ProjectPropertyStorage.UserFile },
		],
	};

	[Fact]
	public void Properties_AreVisibleOnesByCategoryOrder()
		=> Assert.Equal(["Locked", "SearchPath", "StartupFile"], new RulePageValues(Page()).Properties.Select(p => p.Name));

	[Fact]
	public void Changes_AreOnlyEditedWritableValues()
	{
		var values = new RulePageValues(Page());
		values.Load(p => p.Name == "StartupFile" ? "main.py" : p.Name == "SearchPath" ? "lib" : null);
		Assert.False(values.IsDirty);
		Assert.Empty(values.GetChanges());

		values["StartupFile"] = "app.py";
		values["SearchPath"] = "";
		values["Locked"] = "x";
		Assert.True(values.IsDirty);
		var changes = values.GetChanges().ToDictionary(c => c.Property.Name, c => c.Value);
		Assert.Equal(2, changes.Count);
		Assert.Equal("app.py", changes["StartupFile"]);
		Assert.Null(changes["SearchPath"]);

		values.Accept();
		Assert.False(values.IsDirty);
		Assert.Empty(values.GetChanges());
	}
}
