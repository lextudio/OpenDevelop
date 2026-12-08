using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// An ExternalSettingsProvider (VS's): settings whose values the extension keeps in its own store, shown on an IDE options page.
public class ExternalSettingsTests
{
	public static readonly Dictionary<string, string> Store = new();

	[Contribution]
	public sealed class FormatterSettings : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("formatter", "Formatter", new SettingCategory("tools", "Tools"), Settings());

		public static ExternalSetting[] Settings() => new ExternalSetting[] {
			new ExternalSetting.Integer("width", "Line width") {
				Minimum = 40, Maximum = 200, Order = 2,
				GetValue = (id, ct) => Task.FromResult<ExternalSettingOperationResult<int>>(int.Parse(Store.GetValueOrDefault(id, "80"))),
				SetValue = (value, id, ct) => { Store[id] = value.ToString(); return Task.FromResult(ExternalSettingOperationResult.Success()); },
				ValidateValue = (value, id, ct) => Task.FromResult<IReadOnlyList<SettingMessage>>(value % 2 == 0
					? Array.Empty<SettingMessage>() : new[] { new SettingMessage("Use an even width.") { Severity = SettingMessageSeverity.Error } }),
			},
			new ExternalSetting.Boolean("tabs", "Use tabs") {
				Order = 1,
				GetValue = (id, ct) => Task.FromResult(ExternalSettingOperationResult<bool>.Success(true, new ExternalSettingAvailability(true, false, "Set by .editorconfig"))),
				SetValue = (value, id, ct) => Task.FromResult(ExternalSettingOperationResult.Success()),
			},
			new ExternalSetting.Enum("style", "Style", new EnumSettingEntry[] { new("k", "K&R"), new("a", "Allman") }) {
				GetValue = (id, ct) => Task.FromResult(ExternalSettingOperationResult<string>.Failure("The store is offline.", isTransient: true)),
				SetValue = (value, id, ct) => Task.FromResult(ExternalSettingOperationResult.Failure("Read only today.")),
			},
		};
	}

	sealed class Provider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("formatter", "Formatter", null, FormatterSettings.Settings());
	}

	[Fact]
	public async Task Host_ReadsValuesAndAvailability_AndWritesThroughValidation()
	{
		Store.Clear();
		var host = new ExternalSettingsHost(new Provider());
		ExternalSettingValue[] values = await host.ReadAsync(CancellationToken.None);
		Assert.Equal(new[] {
			new ExternalSettingValue("width", "80", null, true, true, null),
			new ExternalSettingValue("tabs", "True", null, true, false, "Set by .editorconfig"),
			new ExternalSettingValue("style", null, "The store is offline.", true, true, null),
		}, values);

		Assert.Empty(await host.WriteAsync(new Dictionary<string, string> { ["width"] = "100" }, CancellationToken.None));
		Assert.Equal("100", Store["width"]);
		ExternalSettingWriteResult[] refused = await host.WriteAsync(new Dictionary<string, string> { ["width"] = "101", ["style"] = "a" }, CancellationToken.None);
		Assert.Equal(new[] { ("width", "Use an even width.", (string?)null), ("style", "", "Read only today.") },
			refused.Select(r => (r.Id, string.Join(" ", r.Problems), r.ErrorMessage)));
		Assert.Single(await host.WriteAsync(new Dictionary<string, string> { ["width"] = "10" }, CancellationToken.None)); // below the minimum
		Assert.Equal("100", Store["width"]);
		await Assert.ThrowsAsync<ArgumentException>(() => host.WriteAsync(new Dictionary<string, string> { ["nope"] = "1" }, CancellationToken.None));
	}

	[Fact]
	public void Configuration_RejectsBadIdsAndDuplicates()
	{
		Assert.Throws<ArgumentException>(() => new ExternalSetting.Boolean("a.b", "X"));
		Assert.Throws<ArgumentException>(() => new ExternalSettingsProviderConfiguration("p", "P", null, new ExternalSetting[] { new ExternalSetting.Boolean("a", "A"), new ExternalSetting.Boolean("a", "B") }));
		Assert.Throws<ArgumentException>(() => ExternalSettingOperationResult.Failure(""));
	}

	[Fact]
	public void Manifest_GivesEachProviderAnOptionsPage_InItsCategory()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExternalSettingsTests).Assembly).Root!;
		XElement page = Assert.Single(addIn.Descendants("OptionPanel"), p => (string?)p.Attribute("externalSettingsProvider") == typeof(FormatterSettings).FullName);
		Assert.Equal(("Formatter", "Tools"), ((string?)page.Attribute("label"), (string?)page.Parent!.Attribute("label")));
		var settings = System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)page.Attribute("extensionSettings")!)!;
		Assert.Equal(new[] { ("tabs", "Boolean"), ("width", "Integer"), ("style", "Enum") }, settings.Select(s => (s.Id, s.Kind)));
		Assert.Equal(((int?)40, (int?)200), (settings[1].Minimum, settings[1].Maximum));
	}

	[Xunit.UIFactAttribute]
	public void Page_ShowsTheProvidersValues_AndSavesOnlyChangedOnes()
	{
		Store.Clear();
		var host = new ExternalSettingsHost(new Provider());
		var written = new List<IReadOnlyDictionary<string, string>>();
		ExternalSettingsPage.ReadFactory = async (type, ct) => await host.ReadAsync(ct);
		ExternalSettingsPage.WriteFactory = async (type, values, ct) => { written.Add(values); return await host.WriteAsync(values, ct); };
		string json = System.Text.Json.JsonSerializer.Serialize(FormatterSettings.Settings().Select(s => new ExtensionSettingsPanel.SettingDescription(s.Id,
			s is ExternalSetting.Boolean ? "Boolean" : s is ExternalSetting.Integer ? "Integer" : "Enum", s.DisplayName, s is ExternalSetting.Boolean ? "False" : s is ExternalSetting.Integer ? "40" : "k",
			Choices: s is ExternalSetting.Enum ? new[] { new ExtensionSettingsPanel.SettingChoice("k", "K&R"), new ExtensionSettingsPanel.SettingChoice("a", "Allman") } : null)));
		var warnings = new List<string>();
		ExtensionSettingsPanel panel = ExternalSettingsPage.Create(json, typeof(Provider), run => run().GetAwaiter().GetResult(), warnings.Add);

		var width = (TextBox)panel.Editor("width");
		Assert.Equal("80", width.Text);
		var tabs = (CheckBox)panel.Editor("tabs");
		Assert.Equal((true, false), (tabs.IsChecked == true, tabs.IsEnabled));
		Assert.Contains("Set by .editorconfig", (string)tabs.ToolTip);
		Assert.False(panel.Editor("style").IsEnabled);
		Assert.Contains("The store is offline.", (string)panel.Editor("style").ToolTip);

		Assert.True(panel.SaveOptions());
		Assert.Empty(written); // nothing changed

		width.Text = "121";
		Assert.False(panel.SaveOptions());
		Assert.Equal("Line width: Use an even width.", Assert.Single(warnings));
		width.Text = "120";
		Assert.True(panel.SaveOptions());
		Assert.Equal("120", Store["width"]);
		Assert.Equal(new[] { "width" }, written.Last().Keys);
		Assert.True(panel.SaveOptions());
		Assert.Equal(2, written.Count); // 120 is now what the provider holds: nothing to write
	}

	[Fact]
	public async Task Factory_ReadsAndWritesAnInProcessProvider()
	{
		Store.Clear();
		var factory = new ExtensionCommandFactory(new ExtensionToolWindowTests.NullHost(), _ => null!, work => Task.Run(work), _ => { });
		IReadOnlyList<ExternalSettingValue> values = await factory.ReadExternalSettingsAsync(typeof(FormatterSettings), CancellationToken.None);
		Assert.Equal("80", values.Single(v => v.Id == "width").Value);
		Assert.Empty(await factory.WriteExternalSettingsAsync(typeof(FormatterSettings), new Dictionary<string, string> { ["width"] = "60" }, CancellationToken.None));
		Assert.Equal("60", Store["width"]);
		await Assert.ThrowsAsync<ArgumentException>(() => factory.ReadExternalSettingsAsync(typeof(string), CancellationToken.None));
	}
}
