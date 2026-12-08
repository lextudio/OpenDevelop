using System.Collections.Generic;
using System.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using Xunit;

namespace OpenDevelop.Base.Tests;

// ArraySetting.ItemsAreOrdered (VS's): an ordered table offers Move up / Move down, and the new order is what gets saved.
[Collection(ProcessWideStateCollection.Name)]
public class OrderedTableTests
{
	static string Json(bool? ordered) => System.Text.Json.JsonSerializer.Serialize(new[] {
		new ExtensionSettingsPanel.SettingDescription("t.rules", ExtensionSettingsPanel.ObjectArrayKind, "Rules", "[]") {
			ItemProperties = new[] { new ExtensionSettingsPanel.SettingDescription("name", ExtensionSettingsPanel.StringKind, "Name", "") },
			ItemsAreOrdered = ordered,
		},
	});

	[Xunit.UIFactAttribute]
	public void AnOrderedTable_MovesTheSelectedRow_AndSavesTheNewOrder()
	{
		var stored = new Dictionary<string, string> { ["t.rules"] = """[{"name":"a"},{"name":"b"},{"name":"c"}]""" };
		var panel = new ExtensionSettingsPanel(Json(true), id => stored.GetValueOrDefault(id)!, (id, value) => stored[id] = value, _ => { });
		panel.LoadOptions();
		var grid = (System.Windows.Controls.DataGrid)panel.Editor("t.rules");
		var view = (System.Data.DataView)grid.ItemsSource;
		Assert.Equal(new[] { "Move up", "Move down" }, panel.MoveButtons("t.rules").Select(b => (string)b.Content));

		Assert.False(panel.MoveSelectedRow("t.rules", 1)); // nothing selected
		grid.SelectedItem = view[0];
		Assert.False(panel.MoveSelectedRow("t.rules", -1)); // already first
		Assert.True(panel.MoveSelectedRow("t.rules", 1));
		Assert.True(panel.MoveSelectedRow("t.rules", 1));
		Assert.Equal("a", ((System.Data.DataRowView)grid.SelectedItem).Row["name"]);
		Assert.False(panel.MoveSelectedRow("t.rules", 1)); // now last
		Assert.True(panel.SaveOptions());
		Assert.Equal(new[] { "b", "c", "a" }, System.Text.Json.JsonDocument.Parse(stored["t.rules"]).RootElement.EnumerateArray().Select(e => e.GetProperty("name").GetString()));
	}

	[Xunit.UIFactAttribute]
	public void AnUnorderedTable_HasNoMoveButtons()
	{
		var panel = new ExtensionSettingsPanel(Json(null), _ => null!, (_, _) => { }, _ => { });
		panel.LoadOptions();
		Assert.Empty(panel.MoveButtons("t.rules"));
	}
}

// ArraySetting.AllowItemEditing = false (VS's) with additions allowed: existing rows are fixed, a row being added is not.
[Collection(ProcessWideStateCollection.Name)]
public class LockedItemsTests
{
	[Xunit.UIFactAttribute]
	public void ExistingRows_AreLocked_WhileANewRowCanBeFilledIn()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("t.rules", ExtensionSettingsPanel.ObjectArrayKind, "Rules", "[]") {
				ItemProperties = new[] { new ExtensionSettingsPanel.SettingDescription("name", ExtensionSettingsPanel.StringKind, "Name", "") },
				AllowItemEditing = false,
			},
		});
		var stored = new Dictionary<string, string> { ["t.rules"] = """[{"name":"a"}]""" };
		var panel = new ExtensionSettingsPanel(json, id => stored.GetValueOrDefault(id)!, (id, value) => stored[id] = value, _ => { });
		panel.LoadOptions();
		var view = (System.Data.DataView)((System.Windows.Controls.DataGrid)panel.Editor("t.rules")).ItemsSource;
		Assert.False(panel.ItemPropertyEnabled("t.rules", 0, "name"));
		view.AddNew();
		Assert.True(panel.ItemPropertyEnabled("t.rules", 1, "name"));
	}
}
