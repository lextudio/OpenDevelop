using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// ExternalSetting.Category (VS's): an external provider's settings grouped under headings.
public class ExternalSettingCategoryTests
{
	static readonly Dictionary<string, string> Store = new();

	static ExternalSetting.String Text(string id, int? order = null) => new(id, id.ToUpperInvariant()) {
		Order = order,
		GetValue = (key, ct) => Task.FromResult<ExternalSettingOperationResult<string>>(Store.GetValueOrDefault(key, key)),
		SetValue = (value, key, ct) => { Store[key] = value; return Task.FromResult(ExternalSettingOperationResult.Success()); },
	};

	[Contribution]
	public sealed class GroupedSettings : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("grouped", "Grouped", null, new ExternalSetting[] {
			new ExternalSetting.Category("layout", "Layout", new ExternalSetting[] {
				Text("indent", order: 2),
				new ExternalSetting.Category("wrap", "%Grouped.Wrap%", new ExternalSetting[] { Text("column") }) {
					VisibleWhen = SettingRule.Equal("indent", "on"),
				},
				Text("tabs", order: 1),
			}) { Order = 2 },
			Text("name", order: 1),
		}) {
			VisibleWhen = SettingRule.NotEqual("name", "hidden"),
			EnabledWhen = SettingRule.Equal("name", "on"),
			DynamicMessages = new[] {
				new ExternalDynamicMessage("state") { GetText = ct => Task.FromResult("Read from the store.") },
				new ExternalDynamicMessage("empty") { GetText = ct => Task.FromResult("") },
				new ExternalDynamicMessage("broken") { GetText = ct => throw new InvalidOperationException("No store.") },
			},
		};
	}

	[Fact]
	public async Task Host_ReadsAndWrites_TheSettingsInsideCategories()
	{
		Store.Clear();
		var host = new ExternalSettingsHost(new GroupedSettings());
		// The host reads in declaration order; the page orders by Order.
		Assert.Equal(new[] { "indent", "column", "tabs", "name" }, (await host.ReadAsync(CancellationToken.None)).Select(v => v.Id).Where(id => !id.StartsWith(ExternalSettingValue.DynamicMessagePrefix)));
		Assert.Empty(await host.WriteAsync(new Dictionary<string, string> { ["column"] = "80" }, CancellationToken.None));
		Assert.Equal("80", Store["column"]);
		await Assert.ThrowsAsync<ArgumentException>(() => host.WriteAsync(new Dictionary<string, string> { ["wrap"] = "x" }, CancellationToken.None));
		// Dynamic messages come after the values, under ids no setting can have; an empty or failed one is not shown.
		var messages = (await host.ReadAsync(CancellationToken.None)).Where(v => v.Id.StartsWith(ExternalSettingValue.DynamicMessagePrefix)).ToArray();
		Assert.Equal(new[] { ("#state", "Read from the store.", true), ("#empty", "", false), ("#broken", (string?)null, false) }, messages.Select(m => (m.Id, m.Value, m.IsVisible)));
		Assert.Equal("No store.", messages[2].ErrorMessage);
		Assert.Throws<ArgumentException>(() => new ExternalSettingsProviderConfiguration("p", "P", null, Array.Empty<ExternalSetting>()) {
			DynamicMessages = new[] { new ExternalDynamicMessage("a"), new ExternalDynamicMessage("a") },
		});
	}

	[Fact]
	public void Configuration_RefusesAnIdUsedInsideAndOutsideACategory()
	{
		var error = Assert.Throws<ArgumentException>(() => new ExternalSettingsProviderConfiguration("p", "P", null, new ExternalSetting[] {
			Text("a"), new ExternalSetting.Category("c", "C", new ExternalSetting[] { Text("a") }),
		}));
		Assert.Contains(": a", error.Message);
	}

	[Fact]
	public void Generator_HeadsTheSettings_WithTheirCategories()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExternalSettingCategoryTests).Assembly).Root!;
		XElement page = addIn.Descendants("OptionPanel").Single(e => (string?)e.Attribute("externalSettingsProvider") == typeof(GroupedSettings).FullName);
		var settings = System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)page.Attribute("extensionSettings")!)!;
		Assert.Equal(new[] { "name", "tabs", "indent", "column" }, settings.Select(s => s.Id));
		Assert.Null(settings[0].Category);
		Assert.Equal(new[] { "Layout" }, settings[1].Category);
		Assert.Equal(new[] { "Layout", "${res:Grouped.Wrap}" }, settings[3].Category);
		// The provider's rules apply to every setting, combined with the categories' and the setting's own.
		Assert.Equal(SettingRule.NotEqual("name", "hidden").ToJson(), settings[2].VisibleWhen);
		Assert.Equal((SettingRule.NotEqual("name", "hidden") & SettingRule.Equal("indent", "on")).ToJson(), settings[3].VisibleWhen);
		Assert.All(settings, s => Assert.Equal(SettingRule.Equal("name", "on").ToJson(), s.EnabledWhen));
	}
}
