using System.Collections.Generic;
using System.Windows.Controls;
using ICSharpCode.SharpDevelop.Extensibility;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public class ExtensionSettingsPanelTests
{
	const string Json = """
		[{"Id":"t.flag","Kind":"Boolean","DisplayName":"Flag","Default":"True"},
		 {"Id":"t.limit","Kind":"Integer","DisplayName":"Limit","Default":"7"},
		 {"Id":"t.name","Kind":"String","DisplayName":"Name","Default":"x"}]
		""";

	[Xunit.UIFactAttribute]
	public void Panel_ShowsEffectiveValues_AndWritesOnlyWhatDiffersFromTheDefaultOrIsStored()
	{
		var stored = new Dictionary<string, string> { ["t.limit"] = "not a number", ["t.name"] = "kept" };
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(Json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, warnings.Add);
		panel.LoadOptions();

		var flag = (CheckBox)panel.Editor("t.flag");
		var limit = (TextBox)panel.Editor("t.limit");
		var name = (TextBox)panel.Editor("t.name");
		Assert.Equal("Setting_t_flag", flag.Name);
		Assert.True(flag.IsChecked);           // nothing stored: the default
		Assert.Equal("7", limit.Text);         // unreadable stored text: the default, as Settings() reads it
		Assert.Equal("kept", name.Text);

		// Untouched defaults are not written; a stored value is written back as is.
		Assert.True(panel.SaveOptions());
		Assert.False(stored.ContainsKey("t.flag"));
		Assert.Equal("7", stored["t.limit"]);
		Assert.Equal("kept", stored["t.name"]);

		flag.IsChecked = false;
		limit.Text = " 12 ";
		Assert.True(panel.SaveOptions());
		Assert.Equal(("False", "12"), (stored["t.flag"], stored["t.limit"]));

		limit.Text = "twelve";
		name.Text = "changed";
		Assert.False(panel.SaveOptions());
		Assert.Single(warnings);
		Assert.Equal(("12", "kept"), (stored["t.limit"], stored["t.name"])); // nothing written
	}
}
