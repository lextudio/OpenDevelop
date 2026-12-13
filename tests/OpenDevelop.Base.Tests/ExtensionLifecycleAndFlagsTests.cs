using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Controls;
using Nerdbank.Streams;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Build;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Remoting;
using OpenDevelop.Extensibility.Settings;
using Xunit;
using ClientContext = OpenDevelop.Extensibility.Commands.ClientContext;

namespace OpenDevelop.Base.Tests;

// The extension's own life (OnInitializedAsync, ShutdownToken, Dispose), feature flags with the defaults and constraints
// they switch, and what an extension's metadata says about where it installs.
[Collection(ProcessWideStateCollection.Name)]
public class ExtensionLifecycleAndFlagsTests
{
	/// <summary>Hands the running extension of its host to the test that executed it.</summary>
	public sealed class LifeCommand : Command
	{
		public static TestExtension? Running;
		public static bool SameExtensibility;
		readonly TestExtension extension;

		public LifeCommand(TestExtension extension) => this.extension = extension;

		public override CommandConfiguration CommandConfiguration => new("Life");

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			Running = extension;
			SameExtensibility = ReferenceEquals(context.Extensibility, Extensibility);
			return Task.CompletedTask;
		}
	}

	static readonly string[] wholeLife = { "initialized hello", "shutdown", "disposed True" };

	static async Task Eventually(Func<bool> condition)
	{
		for (int i = 0; i < 500 && !condition(); i++)
			await Task.Delay(20);
		Assert.True(condition());
	}

	[Fact]
	public async Task InProcess_TheExtensionIsInitializedOnce_AndShutDownWithTheIde()
	{
		var errors = new List<Exception>();
		var host = new ExtensionToolWindowTests.NullHost();
		var factory = new ExtensionCommandFactory(host, _ => new ClientContext("/a.cs", null, ExtensibilityHosting.CreateExtensibility(host)), work => Task.Run(work), errors.Add);
		LifeCommand.Running = null;
		await factory.Create(typeof(LifeCommand)).ExecuteAsync(null);
		TestExtension extension = LifeCommand.Running!;
		Assert.Empty(errors);
		await Eventually(() => extension.Life.Count == 1);
		factory.ShutDown();
		factory.ShutDown();
		Assert.Equal(wholeLife, extension.Life);
	}

	[Fact]
	public async Task InItsOwnProcess_TheExtensionEnds_WhenTheIdeDisconnects()
	{
		var ct = TestContext.Current.CancellationToken;
		var (ide, extension) = FullDuplexStream.CreatePair();
		Task served = ExtensionProcess.RunAsync(extension, typeof(LifeCommand).Assembly);
		var rpc = StreamJsonRpc.JsonRpc.Attach(ide);
		LifeCommand.Running = null;
		await rpc.Attach<IExtensionProcessRpc>().ExecuteCommandAsync(typeof(LifeCommand).FullName!, "/a.cs", null, ct);
		TestExtension running = LifeCommand.Running!;
		Assert.True(LifeCommand.SameExtensibility);
		await Eventually(() => running.Life.Count == 1);
		rpc.Dispose();
		ide.Dispose();
		await served.WaitAsync(TimeSpan.FromSeconds(10), ct);
		await Eventually(() => running.Life.Count == 3);
		Assert.Equal(wholeLife, running.Life);
	}

	/// <summary>Stores settings and tells subscribers, as the IDE does; everything else is NullHost's.</summary>
	public class SettingsHost : DispatchProxy
	{
		public readonly Dictionary<string, string> Stored = new();
		Action<string>? sink;

		protected override object? Invoke(MethodInfo? method, object?[]? args)
		{
			switch (method!.Name) {
				case nameof(IExtensibilityHost.ReadSettingAsync):
					return Task.FromResult(Stored.GetValueOrDefault((string)args![0]!));
				case nameof(IExtensibilityHost.SubscribeSettingChangesAsync):
					sink += (Action<string>)args![0]!;
					return Task.FromResult<IDisposable>(new System.IO.MemoryStream());
				default:
					throw new NotSupportedException(method.Name);
			}
		}

		public void Store(string id, string value)
		{
			Stored[id] = value;
			sink?.Invoke(id);
		}
	}

	static readonly Setting<int> limit = WithAlternate(Setting.Integer("flagTests.limit", "Limit", 5), new("flagTests.preview", 50));

	static Setting<T> WithAlternate<T>(Setting<T> setting, SettingAlternateDefault<T> alternate)
	{
		setting.AlternateDefault = alternate;
		return setting;
	}

	[Fact]
	public async Task AFlag_SwitchesTheDefault_ForReadersAndSubscribers_ButNotAStoredValue()
	{
		var ct = TestContext.Current.CancellationToken;
		var host = (SettingsHost)(object)DispatchProxy.Create<IExtensibilityHost, SettingsHost>();
		SettingsExtensibility settings = ExtensibilityHosting.CreateExtensibility((IExtensibilityHost)(object)host).Settings();
		Assert.False(await settings.IsFeatureFlagEnabledAsync("flagTests.preview", ct));
		Assert.Equal(5, await settings.ReadEffectiveValueAsync(limit, ct));
		var seen = new System.Collections.Concurrent.ConcurrentQueue<int>();
		using var subscription = await settings.SubscribeAsync(limit, ct, seen.Enqueue);
		await Eventually(() => seen.SequenceEqual(new[] { 5 }));

		host.Store("flagTests.preview", "True");
		await Eventually(() => seen.SequenceEqual(new[] { 5, 50 }));
		Assert.True(await settings.IsFeatureFlagEnabledAsync("flagTests.preview", ct));
		Assert.Equal(50, await settings.ReadEffectiveValueAsync(limit, ct));
		host.Store("flagTests.limit", "7");
		await Eventually(() => seen.SequenceEqual(new[] { 5, 50, 7 }));
		Assert.Equal(7, (await settings.ReadValueAsync(limit, ct)).Value);
	}

	[Theory]
	// The value the constraint asks for, what is stored, the flag, and whether the constraint holds.
	[InlineData(5, null, null, true)]
	[InlineData(5, null, "True", false)]
	[InlineData(50, null, null, false)]
	[InlineData(50, null, "True", true)]
	[InlineData(50, "50", null, true)]
	[InlineData(5, "5", "True", true)]
	[InlineData(7, null, "True", false)]
	[InlineData(7, "7", "False", true)]
	public void ASettingConstraint_FollowsTheFlag(int value, string? stored, string? flag, bool expected)
	{
		bool Holds(ActivationConstraint c) => c.Key != null
			? ExtensionClientContextConditionEvaluator.Matches(c.Key, c.Pattern!, key => key == "Setting.flagTests.limit" ? stored ?? "" : key == "Setting.flagTests.preview" ? flag ?? "" : null)
			: c.Kind switch {
				ActivationConstraintKind.And => c.Operands.All(Holds),
				ActivationConstraintKind.Or => c.Operands.Any(Holds),
				_ => !Holds(c.Operands.Single()),
			};
		Assert.Equal(expected, Holds(ActivationConstraint.Setting(limit, value)));
		Assert.Equal(flag == "True", Holds(ActivationConstraint.FeatureFlag("flagTests.preview")));
	}

	[Xunit.UIFactAttribute]
	public void ThePreviewFeaturesPage_StoresAFlagOnlyWhenItIsSwitchedOn_AndTheSettingsPageUsesItsDefault()
	{
		var stored = new Dictionary<string, string>();
		Codon Flag(string id, string text)
		{
			var properties = new ICSharpCode.Core.Properties();
			properties.Set("id", id);
			properties.Set("text", text);
			return new Codon(null, "String", properties, Array.Empty<ICondition>());
		}
		ExtensionSettingsPanel? page = null;
		var flags = new FeatureFlagsPanel(FeatureFlagsPanel.Describe(new[] { Flag("flagTests.zoom", "Zoom"), Flag("flagTests.preview", "A preview"), Flag("flagTests.zoom", "Again") }),
			json => page = new ExtensionSettingsPanel(json, id => stored.GetValueOrDefault(id), (id, v) => stored[id] = v, _ => { }));
		flags.LoadOptions();
		Assert.True(flags.SaveOptions());
		Assert.Empty(stored);
		((CheckBox)page!.Editor("flagTests.preview")).IsChecked = true;
		Assert.True(flags.SaveOptions());
		Assert.Equal("flagTests.preview", Assert.Single(stored).Key);

		const string json = """[{"Id":"flagTests.limit","Kind":"Integer","DisplayName":"Limit","Default":"5","AlternateDefaultFlag":"flagTests.preview","AlternateDefault":"50"}]""";
		string Shown()
		{
			var settings = new ExtensionSettingsPanel(json, id => stored.GetValueOrDefault(id), (id, v) => stored[id] = v, _ => { });
			settings.LoadOptions();
			Assert.True(settings.SaveOptions());
			return ((TextBox)settings.Editor("flagTests.limit")).Text;
		}
		Assert.Equal("50", Shown());
		Assert.False(stored.ContainsKey("flagTests.limit")); // an untouched default keeps following its flag
		stored["flagTests.preview"] = "False";
		Assert.Equal("5", Shown());
	}

	[Theory]
	[InlineData("6.1", "6.1 6.1.5 9.0", "6.0 5.9.8")]
	[InlineData("[6.1,7.0)", "6.1 6.9.3", "6.0 7.0 7.0.1")]
	[InlineData("[6.1, 6.4.2]", "6.1 6.4.2", "6.4.3 7.0")]
	[InlineData("[6.1,6.4.2)", "6.4.1", "6.4.2")]
	[InlineData("[6.1,)", "6.1 8.0", "6.0")]
	[InlineData("(,6.4)", "5.0 6.3.9", "6.4")]
	public void InstallationTargetVersion_BecomesARangeOfTheIde(string range, string allowed, string refused)
	{
		var properties = new ICSharpCode.Core.Properties();
		properties.Set("addin", "SharpDevelop");
		properties.Set("version", AddInManifestGenerator.IdeVersionRange(range));
		var reference = AddInReference.Create(properties, System.IO.Path.GetTempPath());
		bool Runs(string ide) => reference.Check(new Dictionary<string, Version> { ["SharpDevelop"] = Version.Parse(ide) }, out _);
		Assert.All(allowed.Split(' '), v => Assert.True(Runs(v), v));
		Assert.All(refused.Split(' '), v => Assert.False(Runs(v), v));
	}

	[Theory]
	[InlineData("")]
	[InlineData("6")]
	[InlineData("(6.1,7.0)")]
	[InlineData("[7.0,6.1]")]
	[InlineData("[6.1,6.1)")]
	[InlineData("[6.1")]
	[InlineData("latest")]
	public void InstallationTargetVersion_ThatIsNoRange_IsABuildError(string range)
		=> Assert.Throws<InvalidOperationException>(() => AddInManifestGenerator.IdeVersionRange(range));

	[Fact]
	public void ExtensionKind_DefaultsFromHosting_AndADeclarationWins()
	{
		Assert.Equal(ExtensionKind.Workspace, new ExtensionConfiguration().EffectiveKind);
		Assert.Equal(ExtensionKind.UI, new ExtensionConfiguration { RequiresInProcessHosting = true }.EffectiveKind);
		Assert.Equal(ExtensionKind.UI, new ExtensionConfiguration { Kind = ExtensionKind.UI }.EffectiveKind);
		Assert.Null(new ExtensionConfiguration().Kind);
	}

	[Fact]
	public void Metadata_BecomesRootAttributes_AndMistakesAreBuildErrors()
	{
		var attributes = AddInManifestGenerator.PresentationAttributes(new ExtensionMetadata("Vendor.Sample", new Version(1, 0), "Vendor", "Sample", "x") {
			License = "docs\\LICENSE.txt", MoreInfo = "https://example.com", ReleaseNotes = "https://example.com/notes",
			Icon = "icon.png", PreviewImage = "docs/shot.jpg", Tags = new[] { "sql", " grid ", "SQL", "" }, Preview = true,
		}).ToDictionary(a => a.Name.LocalName, a => a.Value);
		Assert.Equal(new Dictionary<string, string> {
			["license"] = "docs/LICENSE.txt", ["url"] = "https://example.com/", ["releaseNotes"] = "https://example.com/notes",
			["icon"] = "icon.png", ["previewImage"] = "docs/shot.jpg", ["tags"] = "sql;grid", ["preview"] = "true",
		}, attributes);
		Assert.Empty(AddInManifestGenerator.PresentationAttributes(new ExtensionMetadata("Vendor.Sample", new Version(1, 0), "Vendor", "Sample", "x")));
		foreach (ExtensionMetadata wrong in new[] {
			new ExtensionMetadata("Vendor.Sample", new Version(1, 0), "Vendor", "Sample", "x") { License = "../LICENSE.txt" }, new ExtensionMetadata("Vendor.Sample", new Version(1, 0), "Vendor", "Sample", "x") { License = "/LICENSE.txt" }, new ExtensionMetadata("Vendor.Sample", new Version(1, 0), "Vendor", "Sample", "x") { License = "run.sh" },
			new ExtensionMetadata("Vendor.Sample", new Version(1, 0), "Vendor", "Sample", "x") { MoreInfo = "example.com" }, new ExtensionMetadata("Vendor.Sample", new Version(1, 0), "Vendor", "Sample", "x") { Icon = "https://example.com/icon.png" }, new ExtensionMetadata("Vendor.Sample", new Version(1, 0), "Vendor", "Sample", "x") { Tags = new[] { "a;b" } },
		})
			Assert.Throws<InvalidOperationException>(() => AddInManifestGenerator.PresentationAttributes(wrong).ToArray());

		Assert.Null(AddInManifestGenerator.SupportedArchitecturesValue(null));
		Assert.Equal("x64 arm64", AddInManifestGenerator.SupportedArchitecturesValue(ProcessorArchitectures.Arm64 | ProcessorArchitectures.X64));
		Assert.Throws<InvalidOperationException>(() => AddInManifestGenerator.SupportedArchitecturesValue(ProcessorArchitectures.None));
		Assert.Equal(AddIn.SupportedArchitecturesAttribute, AddInManifestGenerator.SupportedArchitecturesAttribute);
		Assert.Contains(AddIn.CurrentArchitecture, new[] { "x64", "arm64" });
	}

	[Fact]
	public void TextRange_SearchesItsOwnText()
	{
		var document = new TextDocumentSnapshot("/a.cs", "xx Hello hello yy");
		TextRange range = new(document, 3, 11);
		Assert.True(range.StartsWith("Hello") && !range.StartsWith("hello") && range.StartsWith("hello", ignoreCase: true));
		Assert.True(range.EndsWith("hello") && !range.EndsWith("yy"));
		Assert.Equal((6, 0, 6, -1), (range.IndexOf("hello"), range.IndexOf("hello", true), range.LastIndexOf("HELLO", true), range.IndexOf("yy")));
		Assert.Throws<InvalidOperationException>(() => new TextRange(0, 1).StartsWith("x"));
	}
}
