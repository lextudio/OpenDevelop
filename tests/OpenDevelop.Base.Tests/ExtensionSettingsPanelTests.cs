using System.Collections.Generic;
using System.Linq;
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

	const string RangeAndEnumJson = """
		[{"Id":"t.range","Kind":"Integer","DisplayName":"Range","Default":"5","Minimum":1,"Maximum":9},
		 {"Id":"t.style","Kind":"Enum","DisplayName":"Style","Default":"b","Choices":[{"Id":"a","DisplayName":"A"},{"Id":"b","DisplayName":"B"}]}]
		""";

	[Xunit.Theory]
	[Xunit.InlineData("Loading timeout", "Loading timeout:")]
	[Xunit.InlineData("Loading timeout (seconds):", "Loading timeout (seconds):")]
	[Xunit.InlineData("加载超时：", "加载超时：")]
	public void AnEditorsLabel_EndsWithOneColon(string name, string label)
		=> Xunit.Assert.Equal(label, ICSharpCode.SharpDevelop.Extensibility.ExtensionSettingsPanel.EditorLabel(name));

	[Xunit.UIFactAttribute]
	public void Panel_HeadsEachCategory_AndShowsDescriptions()
	{
		const string json = """
			[{"Id":"t.plain","Kind":"Boolean","DisplayName":"Plain","Default":"True"},
			 {"Id":"t.a","Kind":"Integer","DisplayName":"A","Default":"1","Category":["Outer","Inner"],"Description":"About A"},
			 {"Id":"t.b","Kind":"Boolean","DisplayName":"B","Default":"False","Category":["Outer","Inner"]},
			 {"Id":"t.c","Kind":"String","DisplayName":"C","Default":"x","Category":["Outer"]}]
			""";
		var panel = new ExtensionSettingsPanel(json, _ => null, (_, _) => { }, _ => { });
		Assert.Equal(new[] { "Outer \u203A Inner", "About A", "Outer" }, panel.Captions.Select(h => ((TextBlock)h).Text));
		Assert.Equal("About A", panel.Editor("t.a").ToolTip);
		// Heading, then A's editor, then its description: each its own grid row, in order.
		int Row(System.Windows.UIElement e) => System.Windows.Controls.Grid.GetRow(e);
		Assert.True(Row(panel.Captions[0]) < Row(panel.Editor("t.a")) && Row(panel.Editor("t.a")) < Row(panel.Captions[1]) && Row(panel.Captions[1]) < Row(panel.Editor("t.b")));
		Assert.True(Row(panel.Editor("t.b")) < Row(panel.Captions[2]) && Row(panel.Captions[2]) < Row(panel.Editor("t.c")));
		Assert.Equal(0, Row(panel.Editor("t.plain")));
	}

	[Xunit.UIFactAttribute]
	public void Panel_ListsEnumEntries_AndRefusesIntegersOutsideTheRange()
	{
		var stored = new Dictionary<string, string> { ["t.range"] = "42", ["t.style"] = "gone" };
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(RangeAndEnumJson, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, warnings.Add);
		panel.LoadOptions();

		var range = (TextBox)panel.Editor("t.range");
		var style = (ComboBox)panel.Editor("t.style");
		Assert.Equal("5", range.Text); // stored value out of range: the default
		Assert.Equal(new[] { "A", "B" }, style.Items.Cast<ComboBoxItem>().Select(i => (string)i.Content));
		Assert.Equal("b", ((ComboBoxItem)style.SelectedItem).Tag); // unknown stored id: the default

		style.SelectedIndex = 0;
		range.Text = "10";
		Assert.False(panel.SaveOptions());
		Assert.Single(warnings);
		Assert.Equal(("42", "gone"), (stored["t.range"], stored["t.style"]));

		range.Text = "9";
		Assert.True(panel.SaveOptions());
		Assert.Equal(("9", "a"), (stored["t.range"], stored["t.style"]));
	}

	[Xunit.UIFactAttribute]
	public void Panel_EditsDecimals_InTheirRange_AndStoresThemInvariantly()
	{
		const string json = """[{"Id":"t.ratio","Kind":"Decimal","DisplayName":"Ratio","Default":"1.5","DecimalMinimum":0.5,"DecimalMaximum":2.25}]""";
		var stored = new Dictionary<string, string> { ["t.ratio"] = "9" };
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, warnings.Add);
		panel.LoadOptions();

		var ratio = (TextBox)panel.Editor("t.ratio");
		Assert.Equal("1.5", ratio.Text); // out of range: the default

		ratio.Text = " 2.25 ";
		Assert.True(panel.SaveOptions());
		Assert.Equal("2.25", stored["t.ratio"]);

		ratio.Text = "2.5";
		Assert.False(panel.SaveOptions());
		ratio.Text = "lots";
		Assert.False(panel.SaveOptions());
		ratio.Text = "1,000,5";
		Assert.False(panel.SaveOptions()); // not 10005 through thousands separators, in any culture
		Assert.Equal(3, warnings.Count);
		Assert.Equal("2.25", stored["t.ratio"]);
	}

	[Xunit.UIFactAttribute]
	public void Panel_EditsStringArrays_OneItemPerLine()
	{
		const string json = """[{"Id":"t.paths","Kind":"StringArray","DisplayName":"Paths","Default":"[\"bin\",\"obj\"]","MinStringLength":1,"MaxStringLength":5,"UniqueItems":true}]""";
		var stored = new Dictionary<string, string> { ["t.paths"] = "[\"x\",\"x\"]" };
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, warnings.Add);
		panel.LoadOptions();

		var paths = (TextBox)panel.Editor("t.paths");
		Assert.True(paths.AcceptsReturn);
		Assert.Equal("bin" + System.Environment.NewLine + "obj", paths.Text); // stored list breaks a rule: the default

		paths.Text = "out\r\n\r\ndist\n";
		Assert.True(panel.SaveOptions());
		Assert.Equal("[\"out\",\"dist\"]", stored["t.paths"]);

		paths.Text = "a\na";
		Assert.False(panel.SaveOptions());
		paths.Text = "toolong";
		Assert.False(panel.SaveOptions());
		Assert.Equal(2, warnings.Count);
		Assert.Equal("[\"out\",\"dist\"]", stored["t.paths"]);
	}

	[Xunit.UIFactAttribute]
	public void Panel_SelectsEnumArrayEntries_InTheirDeclaredOrder()
	{
		const string json = """[{"Id":"t.langs","Kind":"EnumArray","DisplayName":"Languages","Default":"[\"cs\"]","Choices":[{"Id":"cs","DisplayName":"C#"},{"Id":"vb","DisplayName":"VB"},{"Id":"fs","DisplayName":"F#"}]}]""";
		var stored = new Dictionary<string, string> { ["t.langs"] = "[\"fs\",\"gone\"]" };
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, _ => { });
		panel.LoadOptions();

		var langs = (ListBox)panel.Editor("t.langs");
		Assert.Equal(SelectionMode.Multiple, langs.SelectionMode);
		ListBoxItem[] items = langs.Items.Cast<ListBoxItem>().ToArray();
		Assert.Equal(new[] { "C#", "VB", "F#" }, items.Select(i => (string)i.Content));
		Assert.Equal(new[] { true, false, false }, items.Select(i => i.IsSelected)); // an unknown stored id: the default

		items[0].IsSelected = false;
		items[2].IsSelected = true;
		items[1].IsSelected = true;
		Assert.True(panel.SaveOptions());
		Assert.Equal("[\"vb\",\"fs\"]", stored["t.langs"]);
	}

	[Xunit.UIFactAttribute]
	public void Panel_ShowsExamples_AndReadsTolerantEnumArraysPastUnknownIds()
	{
		const string json = """[{"Id":"t.name","Kind":"String","DisplayName":"Name","Default":"","Description":"Who","Example":"Ada"},"""
			+ """{"Id":"t.langs","Kind":"EnumArray","DisplayName":"Languages","Default":"[\"cs\"]","ToleratesInvalidValues":true,"Choices":[{"Id":"cs","DisplayName":"C#"},{"Id":"vb","DisplayName":"VB"}]},"""
			+ """{"Id":"t.rows","Kind":"ObjectArray","DisplayName":"Rows","Default":"[]","ItemProperties":[{"Id":"n","Kind":"String","DisplayName":"N","Default":"","Example":"x"}]}]""";
		var stored = new Dictionary<string, string> { ["t.langs"] = "[\"vb\",\"py\"]" };
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, _ => { });
		panel.LoadOptions();

		Assert.Equal("Who" + System.Environment.NewLine + "Example: Ada", panel.Editor("t.name").ToolTip);
		Assert.Equal(new[] { false, true }, ((ListBox)panel.Editor("t.langs")).Items.Cast<ListBoxItem>().Select(i => i.IsSelected));
		var header = Assert.IsType<TextBlock>(((DataGrid)panel.Editor("t.rows")).Columns[0].Header);
		Assert.Equal(("N", (object)"Example: x"), (header.Text, header.ToolTip));
	}

	[Xunit.UIFactAttribute]
	public void Panel_NewRowsStartFromValidEnvironmentVariableDefaults()
	{
		string name = "OD_TEST_ROW_DEFAULT_" + Guid.NewGuid().ToString("N");
		Environment.SetEnvironmentVariable(name + "_PORT", "8080");
		Environment.SetEnvironmentVariable(name + "_TLS", "true");
		Environment.SetEnvironmentVariable(name + "_BAD", "not a number");
		try {
			string json = """[{"Id":"t.rows","Kind":"ObjectArray","DisplayName":"Rows","Default":"[]","ItemProperties":["""
				+ $$"""{"Id":"port","Kind":"Integer","DisplayName":"Port","Default":"80","EnvironmentVariableDefault":"{{name}}_PORT"},"""
				+ $$"""{"Id":"tls","Kind":"Boolean","DisplayName":"TLS","Default":"False","EnvironmentVariableDefault":"{{name}}_TLS"},"""
				+ $$"""{"Id":"weight","Kind":"Integer","DisplayName":"Weight","Default":"1","EnvironmentVariableDefault":"{{name}}_BAD"},"""
				+ """{"Id":"name","Kind":"String","DisplayName":"Name","Default":"n"}]}]""";
			var panel = new ExtensionSettingsPanel(json, _ => null, (_, _) => { }, _ => { });
			panel.LoadOptions();

			System.Data.DataRowView row = ((System.Data.DataView)((DataGrid)panel.Editor("t.rows")).ItemsSource).AddNew();
			Assert.Equal("8080", row["port"]);
			Assert.Equal(true, row["tls"]);
			Assert.Equal("1", row["weight"]);
			Assert.Equal("n", row["name"]);
		} finally {
			foreach (string suffix in new[] { "_PORT", "_TLS", "_BAD" })
				Environment.SetEnvironmentVariable(name + suffix, null);
		}
	}

	[Xunit.UIFactAttribute]
	public void Panel_RefusesRowsSharingAUniqueItemProperty()
	{
		const string json = """[{"Id":"t.rows","Kind":"ObjectArray","DisplayName":"Rows","Default":"[]","InitialFocusProperty":"v","ItemProperties":[{"Id":"n","Kind":"String","DisplayName":"N","Default":"","Uniqueness":"caseInsensitive"},{"Id":"v","Kind":"String","DisplayName":"V","Default":""}]}]""";
		var stored = new Dictionary<string, string> { ["t.rows"] = """[{"n":"a","v":"1"},{"n":"A","v":"2"}]""" };
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, warnings.Add);
		panel.LoadOptions();

		var rows = (DataGrid)panel.Editor("t.rows");
		Assert.Empty(rows.Items.OfType<System.Data.DataRowView>()); // the stored list breaks the rule: the default
		var view = (System.Data.DataView)rows.ItemsSource;
		foreach (string n in new[] { "x", "X" }) {
			System.Data.DataRowView row = view.AddNew();
			row["n"] = n;
			row["v"] = "";
			row.EndEdit();
		}
		Assert.False(panel.SaveOptions());
		Assert.Single(warnings);
	}

	[Xunit.UIFactAttribute]
	public void Panel_EnforcesListLengthsAndEditingFlags()
	{
		const string json = """[{"Id":"t.paths","Kind":"StringArray","DisplayName":"Paths","Default":"[\"bin\"]","MinArrayLength":1,"MaxArrayLength":2},"""
			+ """{"Id":"t.fixed","Kind":"StringArray","DisplayName":"Fixed","Default":"[\"a\"]","AllowAdditions":false},"""
			+ """{"Id":"t.langs","Kind":"EnumArray","DisplayName":"Languages","Default":"[\"cs\"]","AllowRemovals":false,"MaxArrayLength":2,"Choices":[{"Id":"cs","DisplayName":"C#"},{"Id":"vb","DisplayName":"VB"},{"Id":"fs","DisplayName":"F#"}]},"""
			+ """{"Id":"t.rows","Kind":"ObjectArray","DisplayName":"Rows","Default":"[]","AllowAdditions":false,"AllowItemEditing":false,"ItemProperties":[{"Id":"n","Kind":"String","DisplayName":"N","Default":""}]}]""";
		var stored = new Dictionary<string, string> { ["t.paths"] = "[]" };
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, warnings.Add);
		panel.LoadOptions();

		var paths = (TextBox)panel.Editor("t.paths");
		Assert.Equal("bin", paths.Text); // an empty stored list is too short: the default
		Assert.False(paths.IsReadOnly);
		var fixedList = (TextBox)panel.Editor("t.fixed");
		Assert.False(fixedList.IsReadOnly); // items can still be removed; an added one is refused on saving
		fixedList.Text = "a\nz";
		Assert.False(panel.SaveOptions());
		Assert.Equal("Fixed: items cannot be added.", warnings[^1]);
		warnings.Clear();
		fixedList.Text = "a";

		ListBoxItem[] langs = ((ListBox)panel.Editor("t.langs")).Items.Cast<ListBoxItem>().ToArray();
		Assert.Equal(new[] { false, true, true }, langs.Select(i => i.IsEnabled)); // the selected entry cannot be removed

		var rows = (DataGrid)panel.Editor("t.rows");
		Assert.False(rows.CanUserAddRows);
		Assert.True(rows.CanUserDeleteRows);
		Assert.All(rows.Columns, c => Assert.True(c.IsReadOnly));

		paths.Text = "a\nb\nc";
		Assert.False(panel.SaveOptions());
		paths.Text = "";
		Assert.False(panel.SaveOptions());
		paths.Text = "a\nb";
		langs[1].IsSelected = true;
		langs[2].IsSelected = true;
		Assert.False(panel.SaveOptions());
		Assert.Equal(3, warnings.Count);
		langs[2].IsSelected = false;
		Assert.True(panel.SaveOptions());
		Assert.Equal("[\"a\",\"b\"]", stored["t.paths"]);
		Assert.Equal("[\"cs\",\"vb\"]", stored["t.langs"]);
	}

	[Xunit.UIFactAttribute]
	public void Panel_PicksAListsDefaultItem_AndStoresItBesideTheList()
	{
		const string json = """[{"Id":"t.paths","Kind":"StringArray","DisplayName":"Paths","Default":"[\"bin\",\"obj\"]","HasUserSelectableDefaultItem":true},"""
			+ """{"Id":"t.plain","Kind":"StringArray","DisplayName":"Plain","Default":"[]"}]""";
		var stored = new Dictionary<string, string?> { ["t.paths#defaultItem"] = "[\"bin\"]" };
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, warnings.Add);
		panel.LoadOptions();
		Assert.Equal("[\"bin\"]", panel.DefaultItem("t.paths"));
		Assert.Null(panel.DefaultItem("t.plain"));

		var paths = (TextBox)panel.Editor("t.paths");
		paths.CaretIndex = paths.Text.Length; // on "obj"
		panel.SetDefaultItem("t.paths", panel.SelectedItem("t.paths"));
		Assert.True(panel.SaveOptions());
		Assert.Equal("[\"obj\"]", stored["t.paths#defaultItem"]);
		Assert.False(stored.ContainsKey("t.plain#defaultItem"));
		panel.SetDefaultItem("t.paths", null);
		Assert.True(panel.SaveOptions());
		Assert.Null(stored["t.paths#defaultItem"]);
	}

	[Fact]
	public void ChangeProblem_FollowsTheAdditionRemovalAndEditingFlags()
	{
		static ExtensionSettingsPanel.SettingDescription L(bool? add, bool? remove, bool? edit)
			=> new("l", ExtensionSettingsPanel.StringArrayKind, "L", "[]") { AllowAdditions = add, AllowRemovals = remove, AllowItemEditing = edit };
		string[] loaded = { "a", "b", "b" };
		Assert.Null(ExtensionSettingsPanel.ChangeProblem(L(false, false, false), loaded, new[] { "b", "a", "b" }));
		Assert.Equal("items cannot be added", ExtensionSettingsPanel.ChangeProblem(L(false, null, null), loaded, new[] { "a", "b", "b", "b" }));
		Assert.Null(ExtensionSettingsPanel.ChangeProblem(L(false, null, null), loaded, new[] { "a" }));
		Assert.Equal("items cannot be removed", ExtensionSettingsPanel.ChangeProblem(L(null, false, null), loaded, new[] { "a", "b" }));
		Assert.Equal("items cannot be edited", ExtensionSettingsPanel.ChangeProblem(L(null, false, false), loaded, new[] { "a", "b", "c" }));
		Assert.Null(ExtensionSettingsPanel.ChangeProblem(L(null, null, false), loaded, new[] { "a", "b", "c" }));
	}

	[Xunit.UIFactAttribute]
	public void Panel_EditsFormattedStrings_WithTheirOwnEditorAndCheck()
	{
		const string json = """
			[{"Id":"t.token","Kind":"String","DisplayName":"Token","Default":"","Format":"secret"},
			 {"Id":"t.notes","Kind":"String","DisplayName":"Notes","Default":"","Format":"multiLine"},
			 {"Id":"t.day","Kind":"String","DisplayName":"Day","Default":"2026-01-01","Format":"date"},
			 {"Id":"t.hosts","Kind":"StringArray","DisplayName":"Hosts","Default":"[]","Format":"ipv4"}]
			""";
		var stored = new Dictionary<string, string> { ["t.token"] = "s3cret", ["t.day"] = "someday" };
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, warnings.Add);
		panel.LoadOptions();

		var token = (PasswordBox)panel.Editor("t.token");
		Assert.Equal("s3cret", token.Password);
		Assert.True(((TextBox)panel.Editor("t.notes")).AcceptsReturn);
		var day = (TextBox)panel.Editor("t.day");
		Assert.Equal("2026-01-01", day.Text); // stored text outside the format: the default
		var hosts = (TextBox)panel.Editor("t.hosts");

		token.Password = "other";
		day.Text = "2026-12-08";
		hosts.Text = "10.0.0.1";
		Assert.True(panel.SaveOptions());
		Assert.Equal(("other", "2026-12-08", "[\"10.0.0.1\"]"), (stored["t.token"], stored["t.day"], stored["t.hosts"]));

		day.Text = "08/12/2026";
		Assert.False(panel.SaveOptions());
		day.Text = "";
		hosts.Text = "10.0.0";
		Assert.False(panel.SaveOptions());
		Assert.Equal(2, warnings.Count);
		Assert.Equal("2026-12-08", stored["t.day"]);
	}

	[Xunit.UIFactAttribute]
	public void Panel_EditsObjectArraysInATable()
	{
		const string json = """
			[{"Id":"t.servers","Kind":"ObjectArray","DisplayName":"Servers","Default":"[{\"name\":\"a\",\"port\":80,\"tls\":false,\"kind\":\"web\"}]","UniqueItems":true,
			  "ItemProperties":[{"Id":"name","Kind":"String","DisplayName":"Name","Default":"x","MinStringLength":1},
			                    {"Id":"port","Kind":"Integer","DisplayName":"Port","Default":"80","Minimum":1,"Maximum":65535},
			                    {"Id":"tls","Kind":"Boolean","DisplayName":"TLS","Default":"False","ReadOnly":true},
			                    {"Id":"kind","Kind":"Enum","DisplayName":"Kind","Default":"web","Choices":[{"Id":"web","DisplayName":"Web"},{"Id":"db","DisplayName":"Database"}]}]}]
			""";
		var stored = new Dictionary<string, string> { ["t.servers"] = """[{"name":"b","port":"8080"}]""" };
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, warnings.Add);
		panel.LoadOptions();

		var grid = (DataGrid)panel.Editor("t.servers");
		Assert.Equal(new object[] { "Name", "Port", "TLS", "Kind" }, grid.Columns.Select(c => c.Header));
		Assert.IsAssignableFrom<DataGridCheckBoxColumn>(grid.Columns[2]);
		Assert.True(grid.Columns[2].IsReadOnly);
		Assert.IsType<DataGridComboBoxColumn>(grid.Columns[3]);
		var table = ((System.Data.DataView)grid.ItemsSource).Table!;
		// A port stored as text is no integer: the whole list reads as the default.
		Assert.Equal(new object[] { "a", "80", false, "web" }, table.Rows[0].ItemArray);

		table.Rows.Add("db1", " 5432 ", true, "db");
		Assert.True(panel.SaveOptions());
		Assert.Equal("""[{"name":"a","port":80,"tls":false,"kind":"web"},{"name":"db1","port":5432,"tls":true,"kind":"db"}]""", stored["t.servers"]);

		// A new row starts with the defaults.
		var added = table.NewRow();
		Assert.Equal(new object[] { "x", "80", false, "web" }, added.ItemArray);

		table.Rows[1]["port"] = "0";
		Assert.False(panel.SaveOptions());
		table.Rows[1]["port"] = "80";
		table.Rows[1]["name"] = "a";
		table.Rows[1]["tls"] = false;
		table.Rows[1]["kind"] = "web";
		Assert.False(panel.SaveOptions()); // two equal items
		Assert.Equal(2, warnings.Count);
	}

	// ArraySettingItemProperty.Enum.AllowsFreeformInput (VS's): the column takes any text; its choices are a hint.
	[Xunit.UIFactAttribute]
	public void Panel_TakesFreeformValues_ForAnOpenEnumColumn()
	{
		const string json = """
			[{"Id":"t.hosts","Kind":"ObjectArray","DisplayName":"Hosts","Default":"[]",
			  "ItemProperties":[{"Id":"shell","Kind":"Enum","DisplayName":"Shell","Default":"bash","AllowsFreeformInput":true,"Choices":[{"Id":"bash","DisplayName":"Bash"},{"Id":"zsh","DisplayName":"Zsh"}]}]}]
			""";
		var stored = new Dictionary<string, string>();
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, _ => { });
		panel.LoadOptions();
		var grid = (DataGrid)panel.Editor("t.hosts");
		Assert.IsType<DataGridTextColumn>(grid.Columns[0]);
		Assert.Equal("For example: bash, zsh", ((TextBlock)grid.Columns[0].Header).ToolTip);
		var table = ((System.Data.DataView)grid.ItemsSource).Table!;
		table.Rows.Add("fish");
		Assert.True(panel.SaveOptions());
		Assert.Equal("""[{"shell":"fish"}]""", stored["t.hosts"]);
		table.Rows[0]["shell"] = "";
		Assert.False(panel.SaveOptions());
	}

	[Xunit.UIFactAttribute]
	public void Panel_ShowsAndEnablesSettingsByTheirRules_AsTheUserEdits()
	{
		string visible = OpenDevelop.Extensibility.Settings.SettingRule.Equal("t.advanced", true).ToJson().Replace("\"", "\\\"");
		string enabled = OpenDevelop.Extensibility.Settings.SettingRule.Equal("t.mode", "on").ToJson().Replace("\"", "\\\"");
		string offPage = OpenDevelop.Extensibility.Settings.SettingRule.Equal("other.stored", "7").ToJson().Replace("\"", "\\\"");
		string json = $$"""
			[{"Id":"t.advanced","Kind":"Boolean","DisplayName":"Advanced","Default":"False"},
			 {"Id":"t.mode","Kind":"Enum","DisplayName":"Mode","Default":"off","Choices":[{"Id":"off","DisplayName":"Off"},{"Id":"on","DisplayName":"On"}]},
			 {"Id":"t.depth","Kind":"Integer","DisplayName":"Depth","Default":"1","Description":"How deep","VisibleWhen":"{{visible}}","EnabledWhen":"{{enabled}}"},
			 {"Id":"t.extra","Kind":"String","DisplayName":"Extra","Default":"","VisibleWhen":"{{offPage}}"}]
			""";
		var stored = new Dictionary<string, string> { ["other.stored"] = "7" };
		var panel = new ExtensionSettingsPanel(json, id => stored.TryGetValue(id, out var v) ? v : null, (id, v) => stored[id] = v, _ => { });
		panel.LoadOptions();

		var advanced = (CheckBox)panel.Editor("t.advanced");
		var mode = (ComboBox)panel.Editor("t.mode");
		var depth = panel.Editor("t.depth");
		var note = (TextBlock)panel.Captions.Single(c => c is TextBlock { Text: "How deep" });
		Assert.Equal((System.Windows.Visibility.Collapsed, System.Windows.Visibility.Collapsed, false), (depth.Visibility, note.Visibility, depth.IsEnabled));
		Assert.Equal(System.Windows.Visibility.Visible, panel.Editor("t.extra").Visibility); // a stored value of a setting not on the page

		advanced.IsChecked = true;
		Assert.Equal((System.Windows.Visibility.Visible, System.Windows.Visibility.Visible, false), (depth.Visibility, note.Visibility, depth.IsEnabled));
		mode.SelectedIndex = 1;
		Assert.True(depth.IsEnabled);
		advanced.IsChecked = false;
		Assert.Equal(System.Windows.Visibility.Collapsed, depth.Visibility);
		((TextBox)depth).Text = "4";
		Assert.True(panel.SaveOptions()); // a hidden setting is still saved
		Assert.Equal("4", stored["t.depth"]);
	}

	[Xunit.UIFactAttribute]
	public void Panel_ShowsSettingMessages_WhileTheirRuleAndTheirSettingAreShown()
	{
		string whenLarge = OpenDevelop.Extensibility.Settings.SettingRule.Matches("t.size", "^[0-9]{3,}$").ToJson().Replace("\"", "\\\"");
		string whenOn = OpenDevelop.Extensibility.Settings.SettingRule.Equal("t.on", true).ToJson().Replace("\"", "\\\"");
		string json = $$"""
			[{"Id":"t.on","Kind":"Boolean","DisplayName":"On","Default":"True"},
			 {"Id":"t.size","Kind":"Integer","DisplayName":"Size","Default":"10","VisibleWhen":"{{whenOn}}",
			  "Messages":[{"Text":"Sizes are in pixels.","Severity":"info"},{"Text":"Large sizes are slow.","Severity":"warning","VisibleWhen":"{{whenLarge}}"}]}]
			""";
		var panel = new ExtensionSettingsPanel(json, _ => null, (_, _) => { }, _ => { });
		panel.LoadOptions();
		TextBlock Message(string text) => (TextBlock)panel.Captions.Single(c => c is TextBlock { Text: var t } && t == text);
		var info = Message("Sizes are in pixels.");
		var warning = Message("Large sizes are slow.");
		Assert.Equal(("info", "warning"), ((string)info.Tag, (string)warning.Tag));
		Assert.Equal((System.Windows.Visibility.Visible, System.Windows.Visibility.Collapsed), (info.Visibility, warning.Visibility));

		((TextBox)panel.Editor("t.size")).Text = "500";
		Assert.Equal(System.Windows.Visibility.Visible, warning.Visibility);
		// A hidden setting hides its messages too.
		((CheckBox)panel.Editor("t.on")).IsChecked = false;
		Assert.Equal((System.Windows.Visibility.Collapsed, System.Windows.Visibility.Collapsed), (info.Visibility, warning.Visibility));
	}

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
