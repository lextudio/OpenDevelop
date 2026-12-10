using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;
using Xunit;

namespace OpenDevelop.Base.Tests;

// SettingPreview (VS's): a control shown under a category heading on its options page, created in the extension.
[Collection(ProcessWideStateCollection.Name)]
public class SettingPreviewTests
{
	public sealed class PreviewData
	{
		public string Category { get; set; } = "";
	}

	public static class Declarations
	{
		[Contribution]
		public static Setting<bool> Bold { get; } = Declare(Setting.Boolean("previewTests.bold", "Bold", true));

		static Setting<bool> Declare(Setting<bool> setting)
		{
			setting.ParentCategory = new SettingCategory("inner", "Inner", new SettingCategory("previewTests", "Preview tests")) {
				Preview = new SettingPreview {
					Factory = SettingPreviewFactory.Create((id, extensibility, ct) =>
						Task.FromResult(new RemoteUserControl(new PreviewData { Category = id }, "<TextBlock xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Text=\"{Binding Category}\"/>"))),
				},
			};
			return setting;
		}
	}

	[Fact]
	public void Generator_SaysWhereToFindThePreview()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(SettingPreviewTests).Assembly).Root!;
		var settings = addIn.Descendants("OptionPanel").Where(e => e.Attribute("extensionSettings") != null && e.Attribute("externalSettingsProvider") == null)
			.SelectMany(e => System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)e.Attribute("extensionSettings")!)!);
		var bold = Assert.Single(settings, s => s.Id == "previewTests.bold");
		Assert.Equal(typeof(Declarations).FullName + "|" + nameof(Declarations.Bold) + "|previewTests.inner", bold.CategoryPreviewSource);
		Assert.All(settings.Where(s => s.Id != bold.Id && !s.Id.StartsWith("previewTests.", StringComparison.Ordinal)), s => Assert.Null(s.CategoryPreviewSource));
	}

	[Fact]
	public async Task Host_CreatesThePreview_OfTheNamedCategoryOnly()
	{
		var extensibility = OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.CreateExtensibility(new ExtensionToolWindowTests.NullHost());
		using RemoteUserControl control = await SettingPreviewHost.CreateAsync(typeof(Declarations), nameof(Declarations.Bold), "previewTests.inner", extensibility, CancellationToken.None);
		Assert.Equal("previewTests.inner", ((PreviewData)control.DataContext).Category);
		await Assert.ThrowsAsync<InvalidOperationException>(() => SettingPreviewHost.CreateAsync(typeof(Declarations), nameof(Declarations.Bold), "previewTests", extensibility, CancellationToken.None));
		await Assert.ThrowsAsync<InvalidOperationException>(() => SettingPreviewHost.CreateAsync(typeof(Declarations), "Missing", "previewTests.inner", extensibility, CancellationToken.None));
	}

	[Fact]
	public async Task Factory_CreatesAnInProcessSession()
	{
		var factory = new ExtensionCommandFactory(new ExtensionToolWindowTests.NullHost(), _ => null!, work => Task.Run(work), _ => { });
		var session = await factory.CreateSettingPreviewAsync(typeof(Declarations), nameof(Declarations.Bold), "previewTests.inner", CancellationToken.None);
		Assert.Equal("previewTests.inner", ((PreviewData)session.DataContext).Category);
		Assert.Contains("Binding Category", session.Xaml);
	}

	[Xunit.UIFactAttribute]
	public void Page_FillsTheSlotUnderTheHeading()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("previewTests.bold", ExtensionSettingsPanel.BooleanKind, "Bold", "True") {
				Category = new[] { "Preview tests", "Inner" },
				CategoryPreviewSource = "T|P|previewTests.inner",
			},
		});
		var panel = new ExtensionSettingsPanel(json, _ => null, (_, _) => { }, _ => { });
		var (source, slot) = Assert.Single(panel.PreviewSlots);
		Assert.Equal("T|P|previewTests.inner", source);
		Assert.Null(slot.Content); // nothing to show it yet
		panel.ShowPreview = s => new System.Windows.Controls.TextBlock { Text = s };
		Assert.Equal("T|P|previewTests.inner", ((System.Windows.Controls.TextBlock)slot.Content).Text);
		Assert.True(System.Windows.Controls.Grid.GetRow(slot) < System.Windows.Controls.Grid.GetRow(panel.Editor("previewTests.bold")));
		// Leaving the page drops the preview (disposing its session); coming back shows a new one.
		var first = slot.Content;
		slot.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.UnloadedEvent));
		Assert.Null(slot.Content);
		slot.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.LoadedEvent));
		Assert.NotNull(slot.Content);
		Assert.NotSame(first, slot.Content);
	}
}
