using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Hosting;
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

	[Contribution]
	public sealed class ListSettings : ExternalSettingsProvider
	{
		public static readonly Dictionary<string, object> Values = new();

		static ExternalSettingOperationResult<T> Get<T>(string id, T fallback) => Values.TryGetValue(id, out var v) ? (T)v : fallback;

		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("lists", "Lists", null, new ExternalSetting[] {
			new ExternalSetting.StringArray("names", "Names") {
				MaxArrayLength = 3, ItemsAreUnique = true, MaxStringLength = 5, AllowRemovals = false,
				GetValue = (id, ct) => Task.FromResult(Get(id, new[] { "a" })),
				SetValue = (value, id, ct) => { Values[id] = value; return Task.FromResult(ExternalSettingOperationResult.Success()); },
				ValidateItem = (item, index, items, id, ct) => Task.FromResult<IReadOnlyList<SettingMessage>>(item == "bad"
					? new[] { new SettingMessage($"Item {index} is bad.") { Severity = SettingMessageSeverity.Error } } : Array.Empty<SettingMessage>()),
			},
			new ExternalSetting.FormattedString("site", "Site", SettingStringFormat.Uri()) {
				GetValue = (id, ct) => Task.FromResult(Get(id, "https://example.org/")),
				SetValue = (value, id, ct) => { Values[id] = value; return Task.FromResult(ExternalSettingOperationResult.Success()); },
			},
			new ExternalSetting.EnumArray("langs", "Languages", new EnumSettingEntry[] { new("cs", "C#"), new("vb", "VB") }) {
				ToleratesInvalidValues = true,
				GetValue = (id, ct) => Task.FromResult(Get(id, new[] { "cs", "gone" })),
				SetValue = (value, id, ct) => { Values[id] = value; return Task.FromResult(ExternalSettingOperationResult.Success()); },
			},
			new ExternalSetting.ObjectArray("rules", "Rules", new ArraySettingItemProperty[] { new ArraySettingItemProperty.String("glob", "Glob", "*") }) {
				InitialFocusProperty = "glob", MinArrayLength = 1,
				GetValue = (id, ct) => Task.FromResult(Get(id, new[] { new ArraySettingItem(new Dictionary<string, object> { ["glob"] = "*.cs" }) })),
				SetValue = (value, id, ct) => { Values[id] = value; return Task.FromResult(ExternalSettingOperationResult.Success()); },
			},
		});
	}

	[Fact]
	public async Task Host_HandlesListAndFormattedSettings()
	{
		ListSettings.Values.Clear();
		var host = new ExternalSettingsHost(new ListSettings());
		Assert.Equal(new[] { ("names", "[\"a\"]"), ("site", "https://example.org/"), ("langs", "[\"cs\"]"), ("rules", "[{\"glob\":\"*.cs\"}]") },
			(await host.ReadAsync(CancellationToken.None)).Select(v => (v.Id, v.Value)));

		Assert.Empty(await host.WriteAsync(new Dictionary<string, string> { ["names"] = "[\"x\",\"y\"]", ["rules"] = "[{\"glob\":\"*.md\"}]" }, CancellationToken.None));
		Assert.Equal(new[] { "x", "y" }, (string[])ListSettings.Values["names"]);
		Assert.Equal("*.md", ((ArraySettingItem[])ListSettings.Values["rules"])[0].GetValue<string>("glob"));
		foreach (var (id, value) in new[] { ("names", "[\"a\",\"b\",\"c\",\"d\"]"), ("names", "[\"a\",\"a\"]"), ("names", "[\"toolong\"]"), ("names", "[\"ok\",\"bad\"]"),
			("site", "relative"), ("langs", "[\"py\"]"), ("rules", "[]") })
			Assert.Single(await host.WriteAsync(new Dictionary<string, string> { [id] = value }, CancellationToken.None));
		Assert.Equal("Item 1 is bad.", Assert.Single(Assert.Single(await host.WriteAsync(new Dictionary<string, string> { ["names"] = "[\"ok\",\"bad\"]" }, CancellationToken.None)).Problems));
	}

	[Fact]
	public void Manifest_DescribesListAndFormattedExternalSettings()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExternalSettingsTests).Assembly).Root!;
		XElement page = Assert.Single(addIn.Descendants("OptionPanel"), p => (string?)p.Attribute("externalSettingsProvider") == typeof(ListSettings).FullName);
		var s = System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)page.Attribute("extensionSettings")!)!;
		Assert.Equal(new[] { ("names", "StringArray"), ("site", "String"), ("langs", "EnumArray"), ("rules", "ObjectArray") }, s.Select(d => (d.Id, d.Kind)));
		Assert.Equal(((int?)3, (bool?)true, (int?)5, (bool?)false, (bool?)null), (s[0].MaxArrayLength, s[0].UniqueItems, s[0].MaxStringLength, s[0].AllowRemovals, s[0].AllowAdditions));
		Assert.Equal("uri", s[1].Format);
		Assert.True(s[2].ToleratesInvalidValues);
		Assert.Equal(("glob", (int?)1), (s[3].InitialFocusProperty, s[3].MinArrayLength));
		Assert.Equal("glob", Assert.Single(s[3].ItemProperties).Id);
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
	public async Task Page_ShowsTheProvidersValues_AndSavesOnlyChangedOnes()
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
		ExtensionSettingsPanel panel = ExternalSettingsPage.Create(json, typeof(Provider), warnings.Add);
		await panel.LoadOptionsAsync(CancellationToken.None);

		var width = (TextBox)panel.Editor("width");
		Assert.Equal("80", width.Text);
		var tabs = (CheckBox)panel.Editor("tabs");
		Assert.Equal((true, false), (tabs.IsChecked == true, tabs.IsEnabled));
		Assert.Contains("Set by .editorconfig", (string)tabs.ToolTip);
		Assert.False(panel.Editor("style").IsEnabled);
		Assert.Contains("The store is offline.", (string)panel.Editor("style").ToolTip);

		Assert.True(await panel.SaveOptionsAsync());
		Assert.Empty(written); // nothing changed

		width.Text = "121";
		Assert.False(await panel.SaveOptionsAsync());
		Assert.Equal("Line width: Use an even width.", Assert.Single(warnings));
		width.Text = "120";
		Assert.True(await panel.SaveOptionsAsync());
		Assert.Equal("120", Store["width"]);
		Assert.Equal(new[] { "width" }, written.Last().Keys);
		Assert.True(await panel.SaveOptionsAsync());
		Assert.Equal(2, written.Count); // 120 is now what the provider holds: nothing to write
	}

	[Xunit.UIFactAttribute]
	public async Task Page_ShowsTheProvidersDynamicMessages_AboveTheSettings()
	{
		var host = new ExternalSettingsHost(new ExternalSettingCategoryTests.GroupedSettings());
		ExternalSettingsPage.ReadFactory = async (type, ct) => await host.ReadAsync(ct);
		ExternalSettingsPage.WriteFactory = async (type, values, ct) => await host.WriteAsync(values, ct);
		string json = System.Text.Json.JsonSerializer.Serialize(new[] { new ExtensionSettingsPanel.SettingDescription("name", "String", "Name", "") });
		ExtensionSettingsPanel panel = ExternalSettingsPage.Create(json, typeof(ExternalSettingCategoryTests.GroupedSettings), _ => { });
		await panel.LoadOptionsAsync(CancellationToken.None);
		Assert.Equal(new[] { "Read from the store." }, panel.Notes);
		Assert.Equal("name", ((TextBox)panel.Editor("name")).Text);
		var root = Assert.IsType<System.Windows.Controls.DockPanel>(panel.Control);
		Assert.Equal(3, root.Children.Count); // the filter row, the notes and the settings
		Assert.Contains(panel.Notes.Single(), ((System.Windows.Controls.StackPanel)root.Children[1]).Children.OfType<TextBlock>().Select(t => t.Text));
	}

	// Entries from VS's GetEnumValues callback: asked on every read and before every write.
	[Contribution]
	public sealed class DynamicEnumProvider : ExternalSettingsProvider
	{
		public static EnumSettingEntry[] Fonts = { new("mono", "Mono") };
		public static readonly Dictionary<string, object> Values = new();

		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("fonts", "Fonts", null, new ExternalSetting[] {
			new ExternalSetting.Enum("font", "Font") {
				GetEnumValues = (id, ct) => Task.FromResult(Fonts.Length == 0
					? ExternalSettingOperationResult<EnumSettingEntry[]>.Failure("No fonts installed.")
					: ExternalSettingOperationResult<EnumSettingEntry[]>.Success(Fonts)),
				GetValue = (id, ct) => Task.FromResult<ExternalSettingOperationResult<string>>((string)Values.GetValueOrDefault(id, "mono")),
				SetValue = (value, id, ct) => { Values[id] = value; return Task.FromResult(ExternalSettingOperationResult.Success()); },
			},
			new ExternalSetting.EnumArray("fallbacks", "Fallbacks") {
				GetEnumValues = (id, ct) => Task.FromResult(ExternalSettingOperationResult<EnumSettingEntry[]>.Success(Fonts)),
				GetValue = (id, ct) => Task.FromResult<ExternalSettingOperationResult<string[]>>((string[])Values.GetValueOrDefault(id, Array.Empty<string>())),
				SetValue = (value, id, ct) => { Values[id] = value; return Task.FromResult(ExternalSettingOperationResult.Success()); },
			},
		});
	}

	[Fact]
	public async Task Host_AsksGetEnumValuesForTheEntries_OnEveryReadAndWrite()
	{
		DynamicEnumProvider.Values.Clear();
		DynamicEnumProvider.Fonts = new EnumSettingEntry[] { new("mono", "Mono") };
		var host = new ExternalSettingsHost(new DynamicEnumProvider());
		ExternalSettingValue font = (await host.ReadAsync(CancellationToken.None))[0];
		Assert.Equal("mono", font.Value);
		Assert.Equal(new[] { "mono" }, font.Choices!.Select(c => c.Id));
		Assert.Single(await host.WriteAsync(new Dictionary<string, string> { ["font"] = "serif" }, CancellationToken.None));
		Assert.Single(await host.WriteAsync(new Dictionary<string, string> { ["fallbacks"] = "[\"serif\"]" }, CancellationToken.None));

		DynamicEnumProvider.Fonts = new EnumSettingEntry[] { new("mono", "Mono"), new("serif", "Serif") };
		Assert.Empty(await host.WriteAsync(new Dictionary<string, string> { ["font"] = "serif", ["fallbacks"] = "[\"serif\"]" }, CancellationToken.None));
		Assert.Equal("serif", DynamicEnumProvider.Values["font"]);
		Assert.Equal(new[] { "mono", "serif" }, (await host.ReadAsync(CancellationToken.None))[1].Choices!.Select(c => c.Id));

		DynamicEnumProvider.Fonts = Array.Empty<EnumSettingEntry>();
		font = (await host.ReadAsync(CancellationToken.None))[0];
		Assert.Equal(("No fonts installed.", false), (font.ErrorMessage, font.IsEnabled));
		Assert.Equal("No fonts installed.", Assert.Single(await host.WriteAsync(new Dictionary<string, string> { ["font"] = "mono" }, CancellationToken.None)).ErrorMessage);
	}

	[Xunit.UIFactAttribute]
	public async Task Page_ListsTheEntriesGetEnumValuesGave()
	{
		DynamicEnumProvider.Values.Clear();
		DynamicEnumProvider.Fonts = new EnumSettingEntry[] { new("mono", "Mono"), new("serif", "Serif") };
		DynamicEnumProvider.Values["font"] = "serif";
		DynamicEnumProvider.Values["fallbacks"] = new[] { "mono" };
		var host = new ExternalSettingsHost(new DynamicEnumProvider());
		ExternalSettingsPage.ReadFactory = async (type, ct) => await host.ReadAsync(ct);
		ExternalSettingsPage.WriteFactory = async (type, values, ct) => await host.WriteAsync(values, ct);
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExternalSettingsTests).Assembly).Root!;
		XElement page = Assert.Single(addIn.Descendants("OptionPanel"), p => (string?)p.Attribute("externalSettingsProvider") == typeof(DynamicEnumProvider).FullName);
		ExtensionSettingsPanel panel = ExternalSettingsPage.Create((string)page.Attribute("extensionSettings")!, typeof(DynamicEnumProvider), _ => { });
		await panel.LoadOptionsAsync(CancellationToken.None);

		var combo = (ComboBox)panel.Editor("font");
		Assert.Equal(new[] { "mono", "serif" }, combo.Items.OfType<ComboBoxItem>().Select(i => (string)i.Tag));
		Assert.Equal("serif", (string)((ComboBoxItem)combo.SelectedItem).Tag);
		var list = (ListBox)panel.Editor("fallbacks");
		Assert.Equal(new[] { "mono", "serif" }, list.Items.OfType<ListBoxItem>().Select(i => (string)i.Tag));
		Assert.Equal(new[] { "mono" }, list.SelectedItems.OfType<ListBoxItem>().Select(i => (string)i.Tag));

		list.Items.OfType<ListBoxItem>().Last().IsSelected = true;
		Assert.True(await panel.SaveOptionsAsync());
		Assert.Equal(new[] { "mono", "serif" }, (string[])DynamicEnumProvider.Values["fallbacks"]);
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
