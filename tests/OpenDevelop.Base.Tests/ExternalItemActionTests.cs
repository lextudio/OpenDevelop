using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// ExternalArrayItemAction (VS's): buttons under an external list that act on the selected item.
[Collection(ProcessWideStateCollection.Name)]
public class ExternalItemActionTests
{
	static readonly List<string> Runs = new();

	[Contribution]
	public sealed class Lists : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("itemActions", "Item actions", null, new ExternalSetting[] {
			new ExternalSetting.StringArray("names", "Names") {
				GetValue = (id, ct) => Task.FromResult<ExternalSettingOperationResult<string[]>>(new[] { "a", "b" }),
				SetValue = (value, id, ct) => Task.FromResult(ExternalSettingOperationResult.Success()),
				MaxStringLength = 5,
				ItemActions = new[] {
					new ExternalArrayItemAction<string>("%ItemActions.Open%") {
						Description = "Opens it",
						DefaultActionPriority = 5,
						IsEnabled = (item, id, ct) => Task.FromResult(item != "no"),
						Execute = async (item, id, context, ct) => Runs.Add(id + ":" + item + ":" + await context.GetActiveDocumentPathAsync(ct)),
					},
				},
			},
			new ExternalSetting.Boolean("flag", "Flag") {
				GetValue = (id, ct) => Task.FromResult<ExternalSettingOperationResult<bool>>(true),
				SetValue = (value, id, ct) => Task.FromResult(ExternalSettingOperationResult.Success()),
			},
		});
	}

	sealed class Context(string? active) : IClientContext
	{
		public Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(active);
		public Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
	}

	[Fact]
	public async Task Host_RunsTheAction_OnTheOneItem_AfterIsEnabled()
	{
		Runs.Clear();
		var host = new ExternalSettingsHost(new Lists());
		await host.RunItemActionAsync("names", 0, "[\"b\"]", new Context("/x.cs"), CancellationToken.None);
		Assert.Equal(new[] { "names:b:/x.cs" }, Runs);
		await Assert.ThrowsAsync<InvalidOperationException>(() => host.RunItemActionAsync("names", 0, "[\"no\"]", new Context(null), CancellationToken.None));
		await Assert.ThrowsAsync<FormatException>(() => host.RunItemActionAsync("names", 0, "[\"a\",\"b\"]", new Context(null), CancellationToken.None));
		await Assert.ThrowsAsync<FormatException>(() => host.RunItemActionAsync("names", 0, "[\"toolong\"]", new Context(null), CancellationToken.None));
		await Assert.ThrowsAsync<InvalidOperationException>(() => host.RunItemActionAsync("names", 1, "[\"b\"]", new Context(null), CancellationToken.None));
		await Assert.ThrowsAsync<InvalidOperationException>(() => host.RunItemActionAsync("flag", 0, "[\"b\"]", new Context(null), CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => host.RunItemActionAsync("missing", 0, "[\"b\"]", new Context(null), CancellationToken.None));
		Assert.Single(Runs);
	}

	[Fact]
	public async Task Host_AnswersWhetherAnItemActionIsEnabled()
	{
		var host = new ExternalSettingsHost(new Lists());
		Assert.True(await host.IsItemActionEnabledAsync("names", 0, "[\"b\"]", CancellationToken.None));
		Assert.False(await host.IsItemActionEnabledAsync("names", 0, "[\"no\"]", CancellationToken.None));
		Assert.False(await host.IsItemActionEnabledAsync("names", 0, "[\"toolong\"]", CancellationToken.None));
		Assert.False(await host.IsItemActionEnabledAsync("names", 1, "[\"b\"]", CancellationToken.None));
		Assert.False(await host.IsItemActionEnabledAsync("flag", 0, "[\"b\"]", CancellationToken.None));
		Assert.False(await host.IsItemActionEnabledAsync("missing", 0, "[\"b\"]", CancellationToken.None));
		var factory = new ExtensionCommandFactory(new ExtensionToolWindowTests.NullHost(), _ => new Context(null), work => Task.Run(work), _ => { });
		Assert.False(await factory.IsExternalItemActionEnabledAsync(typeof(Lists), "names", 0, "[\"no\"]", CancellationToken.None));
		Assert.True(await factory.IsExternalItemActionEnabledAsync(typeof(Lists), "names", 0, "[\"a\"]", CancellationToken.None));
	}

	[Xunit.UIFactAttribute]
	public async Task Page_GreysItemActionsTheSelectedItemDoesNotAllow()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("names", ExtensionSettingsPanel.StringArrayKind, "Names", "[]") {
				ItemActions = new[] { new ExtensionSettingsPanel.SettingActionDescription("Open", null) },
			},
		});
		var stored = new Dictionary<string, string> { ["names"] = "[\"a\",\"no\"]" };
		var panel = new ExtensionSettingsPanel(json, id => stored.GetValueOrDefault(id), (_, _) => { }, _ => { });
		panel.LoadOptions();
		panel.RunItemAction = (_, _, _) => Task.CompletedTask;
		panel.ItemActionEnabled = (_, _, item) => Task.FromResult(item != "[\"no\"]");
		var button = Assert.Single(panel.ItemActionButtons("names"));
		var names = (TextBox)panel.Editor("names");
		names.CaretIndex = names.Text.Length; // on "no"
		await Task.Yield();
		Assert.False(button.IsEnabled);
		names.CaretIndex = 0;
		await Task.Yield();
		Assert.True(button.IsEnabled);
	}

	[Xunit.UIFactAttribute]
	public async Task Page_RunsEnumListActionsOnTheCurrentEntry()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("langs", ExtensionSettingsPanel.EnumArrayKind, "Languages", "[]",
				Choices: new[] { new ExtensionSettingsPanel.SettingChoice("cs", "C#"), new ExtensionSettingsPanel.SettingChoice("vb", "VB") }) {
				ItemActions = new[] { new ExtensionSettingsPanel.SettingActionDescription("Open", null) },
			},
		});
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(json, _ => null, (_, _) => { }, warnings.Add);
		panel.LoadOptions();
		var ran = new List<string>();
		panel.RunItemAction = (_, _, item) => { ran.Add(item); return Task.CompletedTask; };
		panel.ItemActionEnabled = (_, _, item) => Task.FromResult(item != "[\"vb\"]");
		var button = Assert.Single(panel.ItemActionButtons("langs"));
		Assert.Null(panel.SelectedItem("langs"));
		button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		Assert.Equal(new[] { "Select an item first." }, warnings);

		var entries = ((ListBox)panel.Editor("langs")).Items.Cast<ListBoxItem>().ToArray();
		panel.SetCurrentEntry("langs", entries[1]);
		await Task.Yield();
		Assert.False(button.IsEnabled);
		panel.SetCurrentEntry("langs", entries[0]);
		await Task.Yield();
		Assert.True(button.IsEnabled);
		button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		await Task.Yield();
		Assert.Equal(new[] { "[\"cs\"]" }, ran);
	}

	[Fact]
	public async Task Factory_RunsAnInProcessItemAction()
	{
		Runs.Clear();
		var factory = new ExtensionCommandFactory(new ExtensionToolWindowTests.NullHost(), _ => new Context("/y.cs"), work => Task.Run(work), _ => { });
		await factory.RunExternalItemActionAsync(typeof(Lists), "names", 0, "[\"a\"]", CancellationToken.None);
		Assert.Equal(new[] { "names:a:/y.cs" }, Runs);
	}

	[Fact]
	public void Generator_DescribesTheItemActions()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExternalItemActionTests).Assembly).Root!;
		XElement page = addIn.Descendants("OptionPanel").Single(e => (string?)e.Attribute("externalSettingsProvider") == typeof(Lists).FullName);
		var settings = System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)page.Attribute("extensionSettings")!)!;
		var action = Assert.Single(settings.Single(s => s.Id == "names").ItemActions!);
		Assert.Equal(("${res:ItemActions.Open}", "Opens it", (int?)5), (action.Title, action.Description, action.DefaultActionPriority));
		Assert.Null(settings.Single(s => s.Id == "flag").ItemActions);
	}

	[Xunit.UIFactAttribute]
	public async Task Page_RunsTheActionOnTheSelectedItem()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("names", ExtensionSettingsPanel.StringArrayKind, "Names", "[]") {
				ItemActions = new[] { new ExtensionSettingsPanel.SettingActionDescription("Open", null) },
			},
			new ExtensionSettingsPanel.SettingDescription("rows", ExtensionSettingsPanel.ObjectArrayKind, "Rows", "[]") {
				ItemProperties = new[] {
					new ExtensionSettingsPanel.SettingDescription("name", ExtensionSettingsPanel.StringKind, "Name", ""),
					new ExtensionSettingsPanel.SettingDescription("on", ExtensionSettingsPanel.BooleanKind, "On", "False"),
				},
				ItemActions = new[] { new ExtensionSettingsPanel.SettingActionDescription("Open", null) },
			},
		});
		var stored = new Dictionary<string, string> { ["names"] = "[\"a\",\"b\"]", ["rows"] = "[{\"name\":\"x\",\"on\":true}]" };
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(json, id => stored.GetValueOrDefault(id), (_, _) => { }, warnings.Add);
		panel.LoadOptions();
		var button = Assert.Single(panel.ItemActionButtons("names"));
		Assert.False(button.IsEnabled);
		var ran = new List<(string, int, string)>();
		panel.RunItemAction = (id, index, item) => { ran.Add((id, index, item)); return Task.CompletedTask; };
		Assert.True(button.IsEnabled);

		var names = (TextBox)panel.Editor("names");
		names.CaretIndex = names.Text.Length; // on the second line
		Assert.Equal("[\"b\"]", panel.SelectedItem("names"));
		names.CaretIndex = 0;
		Assert.Equal("[\"a\"]", panel.SelectedItem("names"));
		button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		await Task.Yield();
		Assert.Equal(("names", 0, "[\"a\"]"), Assert.Single(ran));

		var rows = (DataGrid)panel.Editor("rows");
		Assert.Null(panel.SelectedItem("rows"));
		Assert.Single(panel.ItemActionButtons("rows")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		Assert.Equal(new[] { "Select an item first." }, warnings);
		rows.SelectedIndex = 0;
		var row = System.Text.Json.JsonDocument.Parse(panel.SelectedItem("rows")!).RootElement[0];
		Assert.Equal(("x", true), (row.GetProperty("name").GetString(), row.GetProperty("on").GetBoolean()));
	}

	[Fact]
	public void DefaultItemAction_PicksTheHighestPositivePriority()
	{
		static ExtensionSettingsPanel.SettingActionDescription A(int? p) => new("x", null) { DefaultActionPriority = p };
		Assert.Null(ExtensionSettingsPanel.DefaultItemAction(new[] { A(null), A(0), A(-3) }));
		Assert.Equal(1, ExtensionSettingsPanel.DefaultItemAction(new[] { A(1), A(4), A(2), A(4) }));
	}
}
