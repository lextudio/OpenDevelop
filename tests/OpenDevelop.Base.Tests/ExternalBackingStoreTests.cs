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

// ExternalSettingsProvider.OpenBackingStoreAsync (VS's): an "Open" button on the provider's page when it can open its store.
[Collection(ProcessWideStateCollection.Name)]
public class ExternalBackingStoreTests
{
	static readonly List<string?> Opened = new();

	static ExternalSettingsProviderConfiguration Configuration(string id) => new(id, "Store " + id, null, Array.Empty<ExternalSetting>()) { BackingStoreDescription = id == "file" ? "%Store.File%" : null };

	[Contribution]
	public sealed class FileStore : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => Configuration("file");

		public override async Task OpenBackingStoreAsync(IClientContext clientContext, CancellationToken cancellationToken)
			=> Opened.Add(await clientContext.GetActiveDocumentPathAsync(cancellationToken));
	}

	[Contribution]
	public sealed class HiddenStore : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => Configuration("hidden");
	}

	sealed class Context(string? active) : IClientContext
	{
		public Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(active);
		public Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
	}

	[Fact]
	public async Task OnlyAnOverridingProvider_CanOpen_AndTheHostOpensIt()
	{
		Assert.True(ExternalSettingsProvider.CanOpenBackingStore(typeof(FileStore)));
		Assert.False(ExternalSettingsProvider.CanOpenBackingStore(typeof(HiddenStore)));
		Assert.False(ExternalSettingsProvider.CanOpenBackingStore(typeof(string)));
		Opened.Clear();
		await new ExternalSettingsHost(new FileStore()).OpenBackingStoreAsync(new Context("/a"), CancellationToken.None);
		var factory = new ExtensionCommandFactory(new ExtensionToolWindowTests.NullHost(), _ => new Context("/b"), work => Task.Run(work), _ => { });
		await factory.OpenExternalBackingStoreAsync(typeof(FileStore), CancellationToken.None);
		Assert.Equal(new[] { "/a", "/b" }, Opened);
	}

	[Fact]
	public void Generator_NamesTheStore_OnlyForAProviderThatCanOpenIt()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExternalBackingStoreTests).Assembly).Root!;
		string? Store(Type type) => (string?)addIn.Descendants("OptionPanel").Single(e => (string?)e.Attribute("externalSettingsProvider") == type.FullName).Attribute("backingStore");
		Assert.Equal("${res:Store.File}", Store(typeof(FileStore)));
		Assert.Null(Store(typeof(HiddenStore)));
	}

	[Xunit.UIFactAttribute]
	public async Task Page_OffersTheOpenButton_AndReportsAFailure()
	{
		var panel = new ExtensionSettingsPanel("[]", _ => null, (_, _) => { }, _ => { });
		var previous = ExternalSettingsPage.OpenBackingStoreFactory;
		var opened = new List<Type>();
		var warnings = new List<string>();
		try {
			ExternalSettingsPage.OpenBackingStoreFactory = type => { opened.Add(type); return opened.Count == 2 ? Task.FromException(new InvalidOperationException("Locked.")) : Task.CompletedTask; };
			ExternalSettingsPage.OfferBackingStore(panel, typeof(FileStore), null, warnings.Add);
			Assert.Empty(panel.PageButtons);
			ExternalSettingsPage.OfferBackingStore(panel, typeof(FileStore), ".editorconfig", warnings.Add);
			panel.ShowNotes(new[] { "A note." });
			var button = Assert.Single(panel.PageButtons);
			Assert.Equal("Open .editorconfig", button.Content);
			Assert.Equal(new[] { "A note." }, panel.Notes);
			button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
			button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
			await Task.Yield();
			Assert.Equal(new[] { typeof(FileStore), typeof(FileStore) }, opened);
			Assert.Equal(new[] { "Locked." }, warnings);
			Assert.True(button.IsEnabled);
		} finally {
			ExternalSettingsPage.OpenBackingStoreFactory = previous;
		}
	}
}
