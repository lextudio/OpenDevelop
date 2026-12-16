using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// What the WPF designer does with <c>{x:Bind ...}</c> in an XSG project: the value is kept as written (the designer cannot evaluate it),
/// shown as text in the Properties pad, and survives an unrelated edit and a save.
/// </summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class XBindDesignerJourneyTests(OpenDevelopAppFixture app)
{
    const string Xaml = """
        <Window x:Class="XsgLocalFeedFixture.MainWindow"
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                xmlns:local="clr-namespace:XsgLocalFeedFixture"
                Title="x:Bind">
          <StackPanel>
            <TextBlock x:Name="Bound" Text="{x:Bind Title, Mode=OneWay}" />
            <TextBlock x:Name="Marker" Text="plain" />
          </StackPanel>
        </Window>
        """;

    [Fact]
    public async Task XsgProject_XBindValue_IsKeptAsWrittenByTheDesigner()
    {
        var fixtureDirectory = Path.Combine(RepositoryRoot(), "tests", "fixtures", "XsgLocalFeedFixture");
        var xaml = Path.Combine(fixtureDirectory, "MainWindow.xaml");
        var original = await File.ReadAllBytesAsync(xaml);
        try {
            await File.WriteAllTextAsync(xaml, Xaml);
            var opened = await app.ReopenSolutionAsync(Path.Combine(fixtureDirectory, "XsgLocalFeedFixture.slnx"));
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            Assert.True((await app.InvokeAsync("od.open-file", xaml)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.Equal(0, status.GetProperty("diagnostics").GetArrayLength());

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "Bound")).GetProperty("success").GetBoolean());
            JsonElement text = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                text = await app.InvokeAsync("od.wpf-designer.properties-pad.get", "Text");
                return text.GetProperty("success").GetBoolean() && text.GetProperty("selectedName").GetString() == "Bound";
            }, TimeSpan.FromSeconds(30)), text.ToString());
            Assert.Equal("{x:Bind Title, Mode=OneWay}", text.GetProperty("value").GetString());

            // An unrelated edit, then a save: the x:Bind attribute is still written as authored.
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "Marker")).GetProperty("success").GetBoolean());
            JsonElement edited = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text", "edited");
                return edited.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(30)), edited.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xaml)).GetProperty("success").GetBoolean());
            var saved = await File.ReadAllTextAsync(xaml);
            Assert.Contains("Text=\"{x:Bind Title, Mode=OneWay}\"", saved, StringComparison.Ordinal);
            Assert.Contains("Text=\"edited\"", saved, StringComparison.Ordinal);
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xaml, original);
        }
    }

    static string RepositoryRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (directory is not null && !Directory.Exists(Path.Combine(directory, "externals", "WpfDesigner")))
            directory = Path.GetDirectoryName(directory);
        Assert.NotNull(directory);
        return directory!;
    }
}
