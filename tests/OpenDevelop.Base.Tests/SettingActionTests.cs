using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// SettingAction (VS's): buttons under a setting on its options page, run in the extension.
[Collection(ProcessWideStateCollection.Name)]
public class SettingActionTests
{
	public static readonly List<(string SettingId, string? ActiveDocument)> Runs = new();

	public static class Declarations
	{
		[Contribution]
		public static Setting<bool> Cache { get; } = Declare(Setting.Boolean("actionTests.cache", "Use the cache", true));

		static Setting<bool> Declare(Setting<bool> setting)
		{
			setting.ParentCategory = new SettingCategory("inner", "Inner", new SettingCategory("actionTests", "Action tests") {
				Actions = new[] { new SettingAction("Outer") { Execute = (id, context, ct) => { Runs.Add((id, null)); return Task.CompletedTask; } } },
			}) {
				Actions = new[] { new SettingAction("Reset all") { Execute = (id, context, ct) => { Runs.Add((id, null)); return Task.CompletedTask; } } },
			};
			setting.Actions = new[] {
				new SettingAction("%ActionTests.Clear%") {
					EnabledWhen = SettingRule.Equal("actionTests.cache", true),
					Execute = async (id, context, ct) => Runs.Add((id, await context.GetActiveDocumentPathAsync(ct))),
				},
				new SettingAction("Fail") { Execute = (id, context, ct) => throw new InvalidOperationException("It broke.") },
			};
			return setting;
		}
	}

	[Fact]
	public void Generator_DescribesTheActions_AndWhereToFindThem()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(SettingActionTests).Assembly).Root!;
		var settings = addIn.Descendants("OptionPanel").Where(e => e.Attribute("extensionSettings") != null && e.Attribute("externalSettingsProvider") == null)
			.SelectMany(e => System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)e.Attribute("extensionSettings")!)!);
		var cache = Assert.Single(settings, s => s.Id == "actionTests.cache");
		Assert.Equal(typeof(Declarations).FullName + "|" + nameof(Declarations.Cache), cache.ActionSource);
		Assert.Equal(2, cache.Actions!.Length);
		Assert.Equal("${res:ActionTests.Clear}", cache.Actions[0].Title);
		Assert.Contains("actionTests.cache", cache.Actions[0].EnabledWhen);
		Assert.Equal(new ExtensionSettingsPanel.SettingActionDescription("Fail", null), cache.Actions[1]);
		Assert.All(settings.Where(s => s.Id != cache.Id), s => Assert.Null(s.ActionSource));
		Assert.Equal(new[] { new ExtensionSettingsPanel.SettingActionDescription("Reset all", null) }, cache.CategoryActions);
		Assert.Equal(cache.ActionSource + "|actionTests.inner", cache.CategoryActionSource);
		var outer = Assert.Single(cache.OuterCategoryActions!);
		Assert.Equal(new[] { "Action tests" }, outer.Category);
		Assert.Equal(new[] { new ExtensionSettingsPanel.SettingActionDescription("Outer", null) }, outer.Actions);
		Assert.Equal(cache.ActionSource + "|actionTests", outer.Source);
	}

	[Fact]
	public async Task Host_RunsTheAction_WithTheSettingIdAndContext()
	{
		Runs.Clear();
		await SettingActionHost.InvokeAsync(typeof(Declarations), nameof(Declarations.Cache), null, 0, new Context("/a.cs"), CancellationToken.None);
		Assert.Equal(("actionTests.cache", (string?)"/a.cs"), Assert.Single(Runs));
		// A category action gets the category's full id; a category the setting is not in is an error.
		await SettingActionHost.InvokeAsync(typeof(Declarations), nameof(Declarations.Cache), "actionTests.inner", 0, new Context(null), CancellationToken.None);
		Assert.Equal(("actionTests.inner", (string?)null), Runs[1]);
		await SettingActionHost.InvokeAsync(typeof(Declarations), nameof(Declarations.Cache), "actionTests", 0, new Context(null), CancellationToken.None);
		Assert.Equal(("actionTests", (string?)null), Runs[2]);
		await Assert.ThrowsAsync<InvalidOperationException>(() => SettingActionHost.InvokeAsync(typeof(Declarations), nameof(Declarations.Cache), "actionTests", 1, new Context(null), CancellationToken.None));
		await Assert.ThrowsAsync<InvalidOperationException>(() => SettingActionHost.InvokeAsync(typeof(Declarations), nameof(Declarations.Cache), "other", 0, new Context(null), CancellationToken.None));
		await Assert.ThrowsAsync<InvalidOperationException>(() => SettingActionHost.InvokeAsync(typeof(Declarations), nameof(Declarations.Cache), null, 2, new Context(null), CancellationToken.None));
		await Assert.ThrowsAsync<InvalidOperationException>(() => SettingActionHost.InvokeAsync(typeof(Declarations), "Missing", null, 0, new Context(null), CancellationToken.None));
	}

	[Fact]
	public async Task Factory_RunsAnInProcessAction_WithTheCapturedContext()
	{
		Runs.Clear();
		var factory = new ExtensionCommandFactory(new ExtensionToolWindowTests.NullHost(), _ => new Context("/b.cs"), work => Task.Run(work), _ => { });
		await factory.InvokeSettingActionAsync(typeof(Declarations), nameof(Declarations.Cache), null, 0, CancellationToken.None);
		Assert.Equal(("actionTests.cache", (string?)"/b.cs"), Assert.Single(Runs));
	}

	[Xunit.UIFactAttribute]
	public async Task Page_ShowsButtons_FollowingTheirRule_AndReportsAFailure()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("actionTests.cache", ExtensionSettingsPanel.BooleanKind, "Use the cache", "True") {
				ActionSource = "T|P",
				Actions = new[] { new ExtensionSettingsPanel.SettingActionDescription("Clear", SettingRule.Equal("actionTests.cache", true).ToJson()), new ExtensionSettingsPanel.SettingActionDescription("Fail", null) },
			},
		});
		var warnings = new List<string>();
		var panel = new ExtensionSettingsPanel(json, _ => null, (_, _) => { }, warnings.Add);
		panel.LoadOptions();
		var buttons = panel.ActionButtons("actionTests.cache");
		Assert.Equal(new[] { "Clear", "Fail" }, buttons.Select(b => (string)b.Content));
		Assert.All(buttons, b => Assert.False(b.IsEnabled)); // nothing to run them yet

		var ran = new List<(string, int)>();
		panel.RunAction = (source, index) => {
			ran.Add((source, index));
			return index == 1 ? Task.FromException(new InvalidOperationException("It broke.")) : Task.CompletedTask;
		};
		Assert.All(buttons, b => Assert.True(b.IsEnabled));
		((System.Windows.Controls.CheckBox)panel.Editor("actionTests.cache")).IsChecked = false;
		Assert.False(buttons[0].IsEnabled);
		Assert.True(buttons[1].IsEnabled);
		((System.Windows.Controls.CheckBox)panel.Editor("actionTests.cache")).IsChecked = true;

		buttons[0].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		buttons[1].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		await Task.Yield();
		Assert.Equal(new[] { ("T|P", 0), ("T|P", 1) }, ran);
		Assert.Equal(new[] { "It broke." }, warnings);
		Assert.True(buttons[1].IsEnabled);
	}

	[Xunit.UIFactAttribute]
	public void Page_ShowsAnOuterCategorysButtons_UnderItsOwnHeading_Once()
	{
		var outer = new ExtensionSettingsPanel.OuterCategoryActions(new[] { "Action tests" }, new[] { new ExtensionSettingsPanel.SettingActionDescription("Outer", null) }, "T|P|actionTests");
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("a", ExtensionSettingsPanel.BooleanKind, "A", "True") { Category = new[] { "Action tests", "Inner" }, OuterCategoryActions = new[] { outer } },
			new ExtensionSettingsPanel.SettingDescription("b", ExtensionSettingsPanel.BooleanKind, "B", "True") { Category = new[] { "Action tests", "Other" }, OuterCategoryActions = new[] { outer } },
		});
		var panel = new ExtensionSettingsPanel(json, _ => null, (_, _) => { }, _ => { });
		var ran = new List<(string, int)>();
		panel.RunAction = (source, index) => { ran.Add((source, index)); return Task.CompletedTask; };
		var button = Assert.Single(panel.CategoryActionButtons("Action tests"));
		Assert.Equal("Outer", button.Content);
		int Row(System.Windows.UIElement e) => System.Windows.Controls.Grid.GetRow(e);
		Assert.True(Row((System.Windows.UIElement)button.Parent) < Row(panel.Editor("a")));
		button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		Assert.Equal(new[] { ("T|P|actionTests", 0) }, ran);
	}

	[Xunit.UIFactAttribute]
	public void Page_ShowsCategoryButtons_UnderTheHeading()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("actionTests.cache", ExtensionSettingsPanel.BooleanKind, "Use the cache", "True") {
				Category = new[] { "Action tests", "Inner" },
				CategoryActionSource = "T|P|actionTests.inner",
				CategoryActions = new[] { new ExtensionSettingsPanel.SettingActionDescription("Reset all", null) },
			},
		});
		var panel = new ExtensionSettingsPanel(json, _ => null, (_, _) => { }, _ => { });
		var ran = new List<(string, int)>();
		panel.RunAction = (source, index) => { ran.Add((source, index)); return Task.CompletedTask; };
		var button = Assert.Single(panel.CategoryActionButtons("Action tests \u203A Inner"));
		Assert.Equal("Reset all", button.Content);
		Assert.Empty(panel.ActionButtons("actionTests.cache"));
		int Row(System.Windows.UIElement e) => System.Windows.Controls.Grid.GetRow(e);
		Assert.True(Row((System.Windows.UIElement)button.Parent) < Row(panel.Editor("actionTests.cache")));
		button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
		Assert.Equal(new[] { ("T|P|actionTests.inner", 0) }, ran);
	}

	[Fact]
	public async Task ActionRunner_FindsTheDeclaringType_AndCallsTheFactory()
	{
		var calls = new List<(Type, string, string?, int)>();
		var previous = ExtensionSettingsPanel.InvokeActionFactory;
		ExtensionSettingsPanel.InvokeActionFactory = (type, property, category, index) => { calls.Add((type, property, category, index)); return Task.CompletedTask; };
		try {
			var run = ExtensionSettingsPanel.ActionRunner(name => name == "A.B" ? typeof(string) : null);
			await run("A.B|Cache", 1);
			await run("A.B|Cache|outer.inner", 0);
			Assert.Equal(new[] { (typeof(string), "Cache", (string?)null, 1), (typeof(string), "Cache", (string?)"outer.inner", 0) }, calls);
			await Assert.ThrowsAsync<FormatException>(() => run("A.B|Cache|x|y", 0));
			await Assert.ThrowsAsync<InvalidOperationException>(() => run("X|Cache", 0));
			await Assert.ThrowsAsync<FormatException>(() => run("no-bar", 0));
		} finally {
			ExtensionSettingsPanel.InvokeActionFactory = previous;
		}
	}

	sealed class Context(string? active) : IClientContext
	{
		public Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(active);
		public Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult(active);
	}
}
