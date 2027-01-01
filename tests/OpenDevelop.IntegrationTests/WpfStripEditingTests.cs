using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

internal static class WpfDesignerFixtureCleanup
{
    internal static async Task RestoreAsync(Func<Task> closeDocuments, string xamlPath, string originalXaml,
        string codeBehindPath, byte[] originalCodeBehind)
    {
        try {
            await closeDocuments();
        } finally {
            try { await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml); }
            finally { await File.WriteAllBytesAsync(codeBehindPath, originalCodeBehind); }
        }
    }
}

/// <summary>
/// Shared by the WPF designer test bases: a subclass declares the cell it runs against (<see cref="RuntimeCell"/>),
/// which selects the sample project (the sample, never the host OS, selects the backend), and every test ends by
/// checking that the designer reported that cell's backend, so a test cannot silently run on another one.
/// </summary>
public abstract class WpfCellTestsBase(OpenDevelopAppFixture fixture) : IAsyncLifetime
{
	protected readonly OpenDevelopAppFixture app = fixture;

	/// <summary>The <see cref="RuntimeCell"/> this subclass runs against: LibreWpf or MicrosoftWpf.</summary>
	protected abstract string Cell { get; }

	// LibreWpfSampleSolutionPath is the LibreWPF sample on every OS. WpfSampleSolutionPath is the Microsoft WPF
	// sample on Windows only (off Windows it is the LibreWPF one), so it is used for the Microsoft cell alone.
	protected string SampleSolutionPath => Cell == RuntimeCell.LibreWpf ? app.LibreWpfSampleSolutionPath : app.WpfSampleSolutionPath;

	public ValueTask InitializeAsync()
	{
		if (Cell == RuntimeCell.MicrosoftWpf && !OperatingSystem.IsWindows())
			Assert.Skip("The Microsoft WPF cell exists only on Windows; select cells with -trait \"Runtime=...\".");
		return ValueTask.CompletedTask;
	}

	public async ValueTask DisposeAsync()
	{
		JsonElement status;
		try { status = await app.InvokeAsync("od.wpf-designer.status"); }
		catch (Exception) { return; }
		// No designer open (or none that reports a backend): nothing to compare.
		if (status.ValueKind == JsonValueKind.Object && status.TryGetProperty("active", out var active)
			&& active.GetBoolean() && status.TryGetProperty("backend", out _))
			RuntimeCell.AssertWpfBackend(status, Cell);
	}
    /// <summary>The menu of a Properties pad row makes the value a resource of the page, and one undo takes it back.</summary>
    protected async Task ConvertAValueToAResourceThroughPropertiesPad()
    {
        var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
        var original = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
                <Window x:Class="sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <StackPanel><Button x:Name="save" Content="{Binding Title}" Background="Red" /></StackPanel>
                </Window>
                """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.open-file", xamlPath);
            JsonElement designer = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                designer = await app.InvokeAsync("od.wpf-designer.status");
                return designer.GetProperty("active").GetBoolean() && designer.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), designer.ToString());
            await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "save")).GetProperty("success").GetBoolean());

            async Task<string[]> MenuAsync(string property)
                => (await app.InvokeAsync("od.property-pad.row-menu", property)).GetProperty("entries").EnumerateArray().Select(item => item.GetString()!).ToArray();
            var entry = Assert.Single(await MenuAsync("Background"));
            Assert.Empty(await MenuAsync("Content"));    // a binding
            Assert.Empty(await MenuAsync("Foreground")); // not set
            // A right click on the name of the row finds the property, as one on its value does.
            Assert.Equal("Background", (await app.InvokeAsync("od.property-pad.menu-at-name", "Background")).GetProperty("property").GetString());

            await app.InvokeAsync("od.test.queue-dialog-answer", "input", "[\"Accent\"]");
            Assert.True((await app.InvokeAsync("od.property-pad.row-menu", "Background", entry)).GetProperty("success").GetBoolean());
            string text = "";
            async Task<bool> SavedAsync(Func<string, bool> matches)
                => await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    await app.InvokeAsync("od.file.save", xamlPath);
                    return matches(text = await File.ReadAllTextAsync(xamlPath));
                }, TimeSpan.FromSeconds(30));
            Assert.True(await SavedAsync(saved => saved.Contains("Background=\"{StaticResource Accent}\"")), text);
            Assert.Contains("<SolidColorBrush x:Key=\"Accent\" Color=\"Red\" />", text, StringComparison.Ordinal);
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await MenuAsync("Background")) is ["Go to Definition"], TimeSpan.FromSeconds(10)));

            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            Assert.True(await SavedAsync(saved => saved.Contains("Background=\"Red\"") && !saved.Contains("Accent")), text);
            await app.InvokeAsync("od.close-active-view");
        } finally { await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, original); }
    }

    /// <summary>The Text category has one editor over the pad's whole width in place of the rows of the font.</summary>
    protected async Task ChooseTheFontInTheTextCategory()
    {
        var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
        var original = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
                <Window x:Class="sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <StackPanel><TextBlock x:Name="title" Text="Title" FontFamily="Arial" FontSize="20" FontStyle="Italic" /><Button x:Name="save" Content="Save" Background="Red" /></StackPanel>
                </Window>
                """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.open-file", xamlPath);
            JsonElement state = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                state = await app.InvokeAsync("od.wpf-designer.status");
                return state.GetProperty("active").GetBoolean() && state.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), state.ToString());
            await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");

            async Task<JsonElement> TextAsync(string expected, string part = "", string value = "")
            {
                if (part.Length > 0) {
                    state = await app.InvokeAsync("od.property-pad.text-category", part, value);
                    Assert.True(state.GetProperty("success").GetBoolean(), state.ToString());
                }
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    state = await app.InvokeAsync("od.property-pad.text-category");
                    return state.GetProperty("success").GetBoolean()
                        && $"{state.GetProperty("family").GetString()}|{state.GetProperty("size").GetString()}|{state.GetProperty("on").GetString()}" == expected;
                }, TimeSpan.FromSeconds(20)), expected + ": " + state);
                return state;
            }
            static double[] Rows(JsonElement editor) => editor.GetProperty("rowHeights").EnumerateArray().Select(row => row.GetDouble()).ToArray();

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "title")).GetProperty("success").GetBoolean());
            var editor = await TextAsync("Arial|20 px|I");
            Assert.InRange(editor.GetProperty("height").GetDouble(), 71, 75);
            Assert.True(editor.GetProperty("width").GetDouble() > editor.GetProperty("padWidth").GetDouble() * 0.8, editor.ToString());
            Assert.Equal(5, Rows(editor).Length);
            Assert.All(Rows(editor), height => Assert.Equal(0, height));

            // A length keeps its unit, until a number without one is typed.
            await TextAsync("Arial|18pt|I", "size", "18pt");
            await TextAsync("Arial|24 px|I", "size", "24");
            await TextAsync("Arial|24 px|BI", "B", "True");
            await TextAsync("Arial|24 px|B", "I", "False");
            await TextAsync("Arial|24 px|BU", "U", "True");
            var text = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                await app.InvokeAsync("od.file.save", xamlPath);
                text = await File.ReadAllTextAsync(xamlPath);
                return text.Contains("FontSize=\"24\"") && text.Contains("FontWeight=\"Bold\"") && text.Contains("TextDecorations=\"Underline\"") && !text.Contains("FontStyle=\"Italic\"");
            }, TimeSpan.FromSeconds(30)), text);

            // The rows are there when the user asks for them, and the choice outlasts another selection.
            Assert.All(Rows(await TextAsync("Arial|24 px|BU", "rows", "True")), height => Assert.True(height > 10));
            await app.InvokeAsync("od.wpf-designer.select", "save");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (state = await app.InvokeAsync("od.property-pad.text-category")).GetProperty("success").GetBoolean()
                && Rows(state).Length == 4 && Rows(state).All(height => height > 10), TimeSpan.FromSeconds(20)), state.ToString());
            Assert.True((await app.InvokeAsync("od.property-pad.text-category", "rows", "False")).GetProperty("success").GetBoolean());

            // A search shows the rows it finds instead.
            state = await app.InvokeAsync("od.property-pad.text-category", "search", "FontS");
            Assert.False(state.GetProperty("success").GetBoolean() && state.GetProperty("shown").GetBoolean(), state.ToString());
            await app.InvokeAsync("od.property-pad.text-category", "search", "");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (state = await app.InvokeAsync("od.property-pad.text-category")).GetProperty("success").GetBoolean()
                && state.GetProperty("shown").GetBoolean() && Rows(state).All(height => height == 0), TimeSpan.FromSeconds(20)), state.ToString());
            await app.InvokeAsync("od.close-active-view");
        } finally {
            await app.InvokeAsync("od.property-pad.text-category", "search", "");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, original);
        }
    }

    /// <summary>Width, height, alignments, margin and padding of an element are edited in the layout editor of the Properties pad.</summary>
    protected async Task EditTheLayoutInItsCategory()
    {
        var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
        var original = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
                <Window x:Class="sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <StackPanel><Button x:Name="save" Content="Save" Width="120" HorizontalAlignment="Left" Margin="4" Padding="8,2" /></StackPanel>
                </Window>
                """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.open-file", xamlPath);
            JsonElement state = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                state = await app.InvokeAsync("od.wpf-designer.status");
                return state.GetProperty("active").GetBoolean() && state.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), state.ToString());
            await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");

            // Width|Height|horizontal|vertical|Margin|Padding; an alignment is the index of the button that is on.
            async Task<JsonElement> LayoutAsync(string expected, string part = "", string value = "")
            {
                if (part.Length > 0) {
                    state = await app.InvokeAsync("od.property-pad.layout-category", part, value);
                    Assert.True(state.GetProperty("success").GetBoolean(), state.ToString());
                }
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    state = await app.InvokeAsync("od.property-pad.layout-category");
                    return state.GetProperty("success").GetBoolean() && state.GetProperty("state").GetString() == expected;
                }, TimeSpan.FromSeconds(20)), expected + ": " + state);
                return state;
            }
            static double[] Rows(JsonElement editor) => editor.GetProperty("rowHeights").EnumerateArray().Select(row => row.GetDouble()).ToArray();

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "save")).GetProperty("success").GetBoolean());
            var editor = await LayoutAsync("120||0|3|4,4,4,4|8,2,8,2");
            Assert.True(editor.GetProperty("right").GetDouble() <= editor.GetProperty("width").GetDouble() + 1, editor.ToString());
            Assert.Equal(6, Rows(editor).Length);
            Assert.All(Rows(editor), height => Assert.Equal(0, height));

            // A length keeps its unit, until a number without one is typed.
            await LayoutAsync("120|1in|0|3|4,4,4,4|8,2,8,2", "Height", "1in");
            await LayoutAsync("120|96|0|3|4,4,4,4|8,2,8,2", "Height", "96");
            // An empty box takes the size away, and so does a second click on the alignment that is on.
            await LayoutAsync("|96|0|3|4,4,4,4|8,2,8,2", "Width", "");
            await LayoutAsync("|96|3|3|4,4,4,4|8,2,8,2", "HorizontalAlignment", "0");
            await LayoutAsync("|96|3|1|4,4,4,4|8,2,8,2", "VerticalAlignment", "1");
            await LayoutAsync("|96|3|1|1,2,3,-4|8,2,8,2", "Margin", "1,2,3,-4");
            // What is no number is not taken.
            await LayoutAsync("|96|3|1|1,2,3,-4|8,2,8,2", "Padding", "1,x,3,4");
            var text = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                await app.InvokeAsync("od.file.save", xamlPath);
                text = await File.ReadAllTextAsync(xamlPath);
                return text.Contains("Height=\"96\"") && text.Contains("VerticalAlignment=\"Center\"") && text.Contains("Margin=\"1,2,3,-4\"") && text.Contains("Padding=\"8,2")
                    && !text.Contains(" Width=") && !text.Contains("HorizontalAlignment");
            }, TimeSpan.FromSeconds(30)), text);

            Assert.All(Rows(await LayoutAsync("|96|3|1|1,2,3,-4|8,2,8,2", "rows")), height => Assert.True(height > 10));
            Assert.All(Rows(await LayoutAsync("|96|3|1|1,2,3,-4|8,2,8,2", "rows")), height => Assert.Equal(0, height));
            await app.InvokeAsync("od.close-active-view");
        } finally {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, original);
        }
    }

    /// <summary>The menus of a Properties pad row and of the canvas go to the resource that a property uses, in the page and in App.xaml.</summary>
    protected async Task GoFromAPropertyToItsResource()
    {
        const string entry = "Go to Definition";
        var folder = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(folder, "MainWindow.xaml");
        var appPath = Path.Combine(folder, "App.xaml");
        var original = await File.ReadAllTextAsync(xamlPath);
        var originalApp = await File.ReadAllBytesAsync(appPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(appPath, """
                <Application x:Class="sample.App" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" StartupUri="MainWindow.xaml">
                  <Application.Resources>
                    <Style x:Key="SharedStyle" TargetType="Button" />
                  </Application.Resources>
                </Application>
                """);
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
                <Window x:Class="sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <Window.Resources>
                    <SolidColorBrush x:Key="Accent" Color="Red" />
                    <SolidColorBrush x:Key="Ink" Color="Navy" />
                  </Window.Resources>
                  <StackPanel><Button x:Name="save" Style="{StaticResource SharedStyle}" Background="{StaticResource Accent}">
                    <Button.Foreground><StaticResource ResourceKey="Ink" /></Button.Foreground>
                  </Button></StackPanel>
                </Window>
                """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());

            async Task GoAsync(string property, string file, string line)
            {
                await app.InvokeAsync("od.open-file", xamlPath);
                await app.InvokeAsync("od.wpf-designer.activate-design");
                JsonElement state = default;
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    state = await app.InvokeAsync("od.wpf-designer.status");
                    return state.GetProperty("active").GetBoolean() && state.GetProperty("designerLoaded").GetBoolean();
                }, TimeSpan.FromSeconds(90)), state.ToString());
                await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
                Assert.True((await app.InvokeAsync("od.wpf-designer.select", "save")).GetProperty("success").GetBoolean());
                // The style through the menu of the canvas, the other one through the row in the Properties pad.
                state = property == "Style"
                    ? await app.InvokeAsync("od.wpf-designer.context-command", "go-to-style")
                    : await app.InvokeAsync("od.property-pad.row-menu", property, entry);
                Assert.True(state.GetProperty("success").GetBoolean(), property + ": " + state);
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    state = await app.InvokeAsync("od.editor.caret");
                    return Path.GetFileName(state.GetProperty("file").GetString()) == file && state.GetProperty("text").GetString()!.Contains(line, StringComparison.Ordinal);
                }, TimeSpan.FromSeconds(60)), property + ": " + state);
            }
            await GoAsync("Background", "MainWindow.xaml", "x:Key=\"Accent\"");
            await GoAsync("Foreground", "MainWindow.xaml", "x:Key=\"Ink\"");
            await GoAsync("Style", "App.xaml", "x:Key=\"SharedStyle\"");
            await app.InvokeAsync("od.close-all-document-views");
        } finally {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, original);
            await File.WriteAllBytesAsync(appPath, originalApp);
        }
    }

    /// <summary>The designer's menu copies the template that a button has from the theme into the page, and one undo takes it back.</summary>
    protected async Task CopyTheTemplateOfAButtonThroughTheMenu()
    {
        var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
        var original = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
                <Window x:Class="sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                  <StackPanel><Button x:Name="save" Content="Save" /></StackPanel>
                </Window>
                """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.open-file", xamlPath);
            JsonElement designer = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                designer = await app.InvokeAsync("od.wpf-designer.status");
                return designer.GetProperty("active").GetBoolean() && designer.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), designer.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "save")).GetProperty("success").GetBoolean());

            var ran = await app.InvokeAsync("od.wpf-designer.context-command", "copy-template");
            Assert.True(ran.GetProperty("success").GetBoolean(), ran.ToString());
            string text = "";
            async Task<bool> SavedAsync(Func<string, bool> matches)
                => await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    await app.InvokeAsync("od.file.save", xamlPath);
                    return matches(text = await File.ReadAllTextAsync(xamlPath));
                }, TimeSpan.FromSeconds(30));
            Assert.True(await SavedAsync(saved => saved.Contains("Template=\"{StaticResource ButtonTemplate1}\"")), text);
            Assert.Contains("x:Key=\"ButtonTemplate1\"", text, StringComparison.Ordinal);
            Assert.Contains("x:Name=\"border\"", text, StringComparison.Ordinal);
            Assert.Contains("TargetName=\"border\"", text, StringComparison.Ordinal);

            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            Assert.True(await SavedAsync(saved => !saved.Contains("ButtonTemplate1") && !saved.Contains("ControlTemplate")), text);
            await app.InvokeAsync("od.close-active-view");
        } finally { await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, original); }
    }

    protected async Task EditExplicitToolBarAndStatusBarItemsThroughPropertiesPad()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml"); var original = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><DockPanel><ToolBarTray DockPanel.Dock="Top"><ToolBar x:Name="tools"><Button x:Name="save" Content="Save" Command="ApplicationCommands.Save" /><Separator /><Button x:Name="open" Content="Open" Command="ApplicationCommands.Open" /></ToolBar></ToolBarTray><StatusBar x:Name="status" DockPanel.Dock="Bottom"><StatusBarItem x:Name="ready" Content="Ready" /><StatusBarItem x:Name="line" Content="Line 1" /></StatusBar></DockPanel></Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean()); Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement designer = default; Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => { designer = await app.InvokeAsync("od.wpf-designer.status"); return designer.GetProperty("active").GetBoolean() && designer.GetProperty("designerLoaded").GetBoolean(); }, TimeSpan.FromSeconds(90)), designer.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "tools")).GetProperty("success").GetBoolean()); var toolsEdit = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-items", "Items", "up:2;rename:1:Open file"); Assert.True(toolsEdit.GetProperty("success").GetBoolean(), toolsEdit.ToString());
            await app.InvokeAsync("od.file.save", xamlPath); var tools = await File.ReadAllTextAsync(xamlPath); Assert.True(tools.IndexOf("x:Name=\"save\"", StringComparison.Ordinal) < tools.IndexOf("x:Name=\"open\"", StringComparison.Ordinal), tools); Assert.Contains("Command=\"ApplicationCommands.Open\"", tools, StringComparison.Ordinal); Assert.Contains("Content=\"Open file\"", tools, StringComparison.Ordinal);
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "status")).GetProperty("success").GetBoolean()); var statusEdit = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-items", "Items", "down:0;rename:0:Line 2;add:1:Column 1"); Assert.True(statusEdit.GetProperty("success").GetBoolean(), statusEdit.ToString());
            await app.InvokeAsync("od.file.save", xamlPath); var status = await File.ReadAllTextAsync(xamlPath); Assert.Contains("Content=\"Line 2\"", status, StringComparison.Ordinal); Assert.Contains("Content=\"Column 1\"", status, StringComparison.Ordinal); Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean()); await app.InvokeAsync("od.file.save", xamlPath); var undone = await File.ReadAllTextAsync(xamlPath); Assert.Contains("Content=\"Ready\"", undone, StringComparison.Ordinal); Assert.Contains("Content=\"Line 1\"", undone, StringComparison.Ordinal); Assert.DoesNotContain("Content=\"Column 1\"", undone, StringComparison.Ordinal); await app.InvokeAsync("od.close-active-view");
        } finally { await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, original); }
    }
}

/// <summary>
/// Menu/strip/inline-editing journeys in the WPF designer whose bodies are runtime-neutral and run in every WPF cell.
/// </summary>
public abstract class WpfStripEditingTestsBase(OpenDevelopAppFixture fixture) : WpfCellTestsBase(fixture)
{
	[Fact]
	public Task PropertiesPad_ConvertsAValueToAResource() => ConvertAValueToAResourceThroughPropertiesPad();

	[Fact]
	public Task PropertiesPad_ChoosesTheFontInTheTextCategory() => ChooseTheFontInTheTextCategory();

	[Fact]
	public Task PropertiesPad_EditsTheLayoutInItsCategory() => EditTheLayoutInItsCategory();

	[Fact]
	public Task Menus_GoToTheResourceOfAProperty() => GoFromAPropertyToItsResource();

	[Fact]
	public Task ContextMenu_CopiesTheTemplateOfAButton() => CopyTheTemplateOfAButtonThroughTheMenu();

	[Fact]
	public Task PropertiesPad_EditsExplicitToolBarAndStatusBarItems() => EditExplicitToolBarAndStatusBarItemsThroughPropertiesPad();

	/// <summary>An element renamed in the Properties pad is renamed in the bindings and in the code, where unsaved text stays, as one
	/// step of the designer's undo. The project is not built in between.</summary>
	[Fact]
	public async Task RenamedElement_IsRenamedInTheCodeOfTheWindow()
	{
		var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
		var codePath = xamlPath + ".cs";
		var originalXaml = await File.ReadAllTextAsync(xamlPath);
		var originalCode = File.Exists(codePath) ? await File.ReadAllBytesAsync(codePath) : null;
		// A raw string has the line ends of this file, which are CRLF in a Windows checkout.
		var code = """
			using System.Windows;
			namespace sample;
			public partial class MainWindow : Window
			{
				public MainWindow() { InitializeComponent(); label.Text = "label"; }
				void Hidden(string title) => label.Text = title;
				int taken;
			}
			""".Replace("\r\n", "\n", StringComparison.Ordinal);
		var unsaved = "// not saved, label\n" + code;
		try {
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(codePath, code);
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
			<Window x:Class="sample.MainWindow"
			        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			        Width="420" Height="360" Title="Rename">
			  <StackPanel>
			    <TextBlock x:Name="label" Text="Old" />
			    <TextBlock Text="{Binding Text, ElementName=label}" />
			  </StackPanel>
			</Window>
			""");
			Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
			Assert.True((await app.InvokeAsync("od.open-file", codePath)).GetProperty("opened").GetBoolean());
			var replaced = await app.InvokeAsync("od.file.replace-text", codePath, "using System.Windows;", "// not saved, label\nusing System.Windows;");
			Assert.True(replaced.GetProperty("success").GetBoolean(), replaced.ToString());
			Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
			JsonElement status = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				status = await app.InvokeAsync("od.wpf-designer.status");
				return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
			}, TimeSpan.FromSeconds(90)), status.ToString());
			async Task<string> SavedAsync(string path)
			{
				Assert.True((await app.InvokeAsync("od.file.save", path)).GetProperty("success").GetBoolean());
				return (await File.ReadAllTextAsync(path)).Replace("\r\n", "\n", StringComparison.Ordinal);
			}
			async Task<bool> RenameAsync(string from, string to)
			{
				Assert.True((await app.InvokeAsync("od.wpf-designer.select", from)).GetProperty("success").GetBoolean());
				return (await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Name", to)).GetProperty("success").GetBoolean();
			}

			Assert.False(await RenameAsync("label", "taken"));
			// Another program has a file of the project open: nothing is renamed, and the next attempt works.
			using (new FileStream(Path.Combine(Path.GetDirectoryName(xamlPath)!, "App.xaml.cs"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
				Assert.False(await RenameAsync("label", "caption"));
			Assert.True(await RenameAsync("label", "caption"));
			// The generated code, if there is any, still has the first name.
			Assert.True(await RenameAsync("caption", "title"));
			var renamed = unsaved.Replace("; label.Text", "; title.Text", StringComparison.Ordinal).Replace("=> label.Text", "=> this.title.Text", StringComparison.Ordinal);
			Assert.Equal(renamed, await SavedAsync(codePath));
			var xaml = await SavedAsync(xamlPath);
			Assert.Contains("x:Name=\"title\"", xaml, StringComparison.Ordinal);
			Assert.Contains("ElementName=title", xaml, StringComparison.Ordinal);

			foreach (var _ in new[] { 1, 2 })
				Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
			Assert.Contains("ElementName=label", await SavedAsync(xamlPath), StringComparison.Ordinal);
			Assert.Equal(unsaved, await SavedAsync(codePath));
			foreach (var _ in new[] { 1, 2 })
				Assert.True((await app.InvokeAsync("od.wpf-designer.redo")).GetProperty("success").GetBoolean());
			Assert.Equal(renamed, await SavedAsync(codePath));
		} finally {
			await app.InvokeAsync("od.close-active-view");
			await app.InvokeAsync("od.close-solution");
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
			if (originalCode != null)
				await File.WriteAllBytesAsync(codePath, originalCode);
			else
				File.Delete(codePath);
		}
	}

	/// <summary>The light bulb of the selected element edits its properties, binds them and shows sample data; a new list gets some by itself.</summary>
	[Fact]
	public async Task LightBulb_EditsBindsAndShowsSampleData()
	{
		var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
		var originalXaml = await File.ReadAllTextAsync(xamlPath);
		try {
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
			<Window x:Class="sample.MainWindow"
			        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			        Width="420" Height="360" Title="Light bulb">
			  <StackPanel x:Name="panel">
			    <TextBlock x:Name="label" Text="Old" />
			    <ListBox x:Name="list" />
			  </StackPanel>
			</Window>
			""");
			Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
			Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
			JsonElement status = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				status = await app.InvokeAsync("od.wpf-designer.status");
				return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
			}, TimeSpan.FromSeconds(90)), status.ToString());
			async Task<string[]> ActAsync(params object[] args)
			{
				var result = await app.InvokeAsync("od.wpf-designer.suggested-actions", args);
				Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
				return result.GetProperty("rows").EnumerateArray().Select(row => row.GetString()!).ToArray();
			}
			async Task<string> SavedAsync()
			{
				Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
				return await File.ReadAllTextAsync(xamlPath);
			}

			Assert.True((await app.InvokeAsync("od.wpf-designer.select", "label")).GetProperty("success").GetBoolean());
			var rows = await ActAsync();
			Assert.Equal("Text", rows[0]);
			Assert.Contains("Foreground", rows);
			Assert.DoesNotContain("ShowSampleData", rows);
			await ActAsync("Text", "New");
			Assert.Contains("Text=\"New\"", await SavedAsync(), StringComparison.Ordinal);
			await ActAsync("", "", "Text", "Customer.Name");
			Assert.Contains("Text=\"{Binding Customer.Name}\"", await SavedAsync(), StringComparison.Ordinal);
			await ActAsync("", "", "Text", "Customer.City");
			Assert.Contains("Text=\"{Binding Customer.City}\"", await SavedAsync(), StringComparison.Ordinal);
			await ActAsync("", "", "Text");
			Assert.DoesNotContain("{Binding", await SavedAsync(), StringComparison.Ordinal);

			Assert.True((await app.InvokeAsync("od.wpf-designer.select", "list")).GetProperty("success").GetBoolean());
			Assert.Contains("ShowSampleData", await ActAsync());
			var before = await SavedAsync();
			await ActAsync("ShowSampleData", "True");
			var filled = await SavedAsync();
			Assert.Contains("d:ItemsSource=\"{d:SampleData}\"", filled, StringComparison.Ordinal);
			Assert.Contains("mc:Ignorable=\"d\"", filled, StringComparison.Ordinal);
			Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
			Assert.Equal(before, await SavedAsync());

			// One step in the history adds the list with its sample data.
			var dropped = await app.InvokeAsync("od.wpf-designer.toolbox.drop", "DataGrid", "panel", "grid");
			Assert.True(dropped.GetProperty("success").GetBoolean(), dropped.ToString());
			Assert.Contains("d:ItemsSource=\"{d:SampleData}\"", await SavedAsync(), StringComparison.Ordinal);
			Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
			Assert.Equal(before, await SavedAsync());
			await app.InvokeAsync("od.close-active-view");
		} finally {
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
		}
	}

	/// <summary>A source with an error leaves the last complete design, also when the designer becomes the active view. It refuses
	/// edits, and the file keeps what was typed.</summary>
	[Fact]
	public async Task ASourceWithAnError_KeepsTheLastDesignAndRefusesEdits()
	{
		var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
		var originalXaml = await File.ReadAllTextAsync(xamlPath);
		try {
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
			<Window x:Class="sample.MainWindow"
			        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			        Width="420" Height="260" Title="Source error">
			  <Canvas x:Name="board">
			    <Button x:Name="first" Canvas.Left="20" Canvas.Top="20" Width="100" Height="32" Content="First" />
			  </Canvas>
			</Window>
			""");
			Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
			Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
			async Task ShowDesignAsync()
			{
				await app.InvokeAsync("od.wpf-designer.activate-design");
				JsonElement status = default;
				Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
					status = await app.InvokeAsync("od.wpf-designer.status");
					return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
				}, TimeSpan.FromSeconds(90)), status.ToString());
				// The button is on the canvas.
				JsonElement band = default;
				Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
					band = await app.InvokeAsync("od.design-canvas.rubber-band", 5, 5, 280, 60);
					return band.GetProperty("accepted").GetBoolean();
				}, TimeSpan.FromSeconds(20)), band.ToString());
			}
			async Task<string> SavedAfterRightAsync()
			{
				await app.InvokeAsync("od.design-canvas.press-key", "Right");
				Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
				return await File.ReadAllTextAsync(xamlPath);
			}

			await ShowDesignAsync();
			// A text that XAML can read but a Canvas cannot hold, and one that is no XML.
			foreach (var error in new[] { "AAA<Button", "<<Button" }) {
				await app.InvokeAsync("od.design-canvas.show-source", "<Button", error);
				await ShowDesignAsync();
				for (var press = 0; press < 2; press++) {
					var saved = await SavedAfterRightAsync();
					Assert.Contains(error + " x:Name=\"first\" Canvas.Left=\"20\"", saved, StringComparison.Ordinal);
				}
				await app.InvokeAsync("od.design-canvas.show-source", error, "<Button");
				await ShowDesignAsync();
			}
			Assert.Contains("<Button x:Name=\"first\" Canvas.Left=\"21\"", await SavedAfterRightAsync(), StringComparison.Ordinal);

			// The name for screen readers is no error, so the design takes it over and can be edited.
			await app.InvokeAsync("od.design-canvas.show-source", "<Button", "<Button AutomationProperties.Name=\"First button\"");
			await ShowDesignAsync();
			Assert.Contains("<Button AutomationProperties.Name=\"First button\" x:Name=\"first\" Canvas.Left=\"22\"", await SavedAfterRightAsync(), StringComparison.Ordinal);
			await app.InvokeAsync("od.close-active-view");
		} finally {
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
		}
	}

	/// <summary>An edit on the canvas is saved when the source pane was the active one, and never overwrites what was typed there.</summary>
	[Fact]
	public async Task CanvasEditWhileTheSourcePaneIsActive_IsSavedAndKeepsTypedSource()
	{
		var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
		var originalXaml = await File.ReadAllTextAsync(xamlPath);
		try {
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
			<Window x:Class="sample.MainWindow"
			        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			        Width="420" Height="260" Title="Source pane">
			  <Canvas x:Name="board">
			    <Button Canvas.Left="20" Canvas.Top="20" Width="100" Height="32" Content="First" />
			  </Canvas>
			</Window>
			""");
			Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
			Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
			async Task SelectFirstAsync()
			{
				JsonElement status = default;
				Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
					status = await app.InvokeAsync("od.wpf-designer.status");
					return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
				}, TimeSpan.FromSeconds(90)), status.ToString());
				var band = await app.InvokeAsync("od.design-canvas.rubber-band", 5, 5, 280, 60);
				Assert.True(band.GetProperty("accepted").GetBoolean(), band.ToString());
			}
			async Task ShowSourceAsync(params object[] change)
			{
				var shown = await app.InvokeAsync("od.design-canvas.show-source", change);
				Assert.NotEqual("WpfViewContent", shown.GetProperty("activeView").GetString());
			}
			async Task<string?> LeftAfterRightAsync()
			{
				await app.InvokeAsync("od.design-canvas.press-key", "Right");
				Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
				return (string?)System.Xml.Linq.XDocument.Load(xamlPath).Descendants().Single(e => e.Name.LocalName == "Button").Attribute("Canvas.Left");
			}

			await SelectFirstAsync();
			await ShowSourceAsync();
			Assert.Equal("21", await LeftAfterRightAsync());

			// Typed source the designer has not seen: the key makes the designer the active view, which loads it, and then edits it.
			await ShowSourceAsync("Canvas.Left=\"21\"", "Canvas.Left=\"60\"");
			Assert.Equal("61", await LeftAfterRightAsync());
			// The Properties pad shows the new position as well, also after Undo and Redo.
			async Task AssertLeftInPropertiesPadAsync(string expected)
			{
				var left = await app.InvokeAsync("od.wpf-designer.properties-pad.get", "Canvas.Left");
				Assert.True(left.GetProperty("success").GetBoolean() && left.GetProperty("value").GetString() == expected, left.ToString());
			}
			await AssertLeftInPropertiesPadAsync("61");
			Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
			await AssertLeftInPropertiesPadAsync("60");
			Assert.True((await app.InvokeAsync("od.wpf-designer.redo")).GetProperty("success").GetBoolean());
			await AssertLeftInPropertiesPadAsync("61");

			// The same for an edit in the Properties pad, at once and for an element without a name: the text has both changes.
			await ShowSourceAsync("Canvas.Top=\"20\"", "Canvas.Top=\"33\"");
			var edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Width", "123");
			Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
			Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
			var button = System.Xml.Linq.XDocument.Load(xamlPath).Descendants().Single(e => e.Name.LocalName == "Button");
			Assert.Equal(("33", "123"), ((string?)button.Attribute("Canvas.Top"), (string?)button.Attribute("Width")));

			// Typed back to the text the designer was first loaded with, which is not what it shows now.
			await ShowSourceAsync("Canvas.Left=\"61\"", "Canvas.Left=\"20\"");
			Assert.Equal("21", await LeftAfterRightAsync());
		} finally {
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
		}
	}

	/// <summary>A rubber band over a container that fills the window selects what it touches, and Tab and the arrow keys act on
	/// that selection. The canvas's own handling runs in process, so neither the mouse nor the keyboard focus is needed.</summary>
	[Fact]
	public async Task CanvasRubberBandAndKeys_ActOnTheElementsInAFullWindowContainer()
	{
		var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
		var originalXaml = await File.ReadAllTextAsync(xamlPath);
		try {
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
			<Window x:Class="sample.MainWindow"
			        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			        Width="420" Height="260" Title="Canvas keys">
			  <Canvas x:Name="board">
			    <Button x:Name="first" Canvas.Left="20" Canvas.Top="20" Width="100" Height="32" Content="First" />
			    <Button x:Name="second" Canvas.Left="160" Canvas.Top="20" Width="100" Height="32" Content="Second" />
			    <Button x:Name="third" Canvas.Left="20" Canvas.Top="120" Width="100" Height="32" Content="Third" />
			  </Canvas>
			</Window>
			""");
			Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
			Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
			JsonElement status = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				status = await app.InvokeAsync("od.wpf-designer.status");
				return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
			}, TimeSpan.FromSeconds(90)), status.ToString());

			async Task<string?> PressAsync(string key)
			{
				var pressed = await app.InvokeAsync("od.design-canvas.press-key", key);
				Assert.True(pressed.GetProperty("accepted").GetBoolean(), key + ": " + pressed);
				return pressed.GetProperty("selectedKey").GetString();
			}
			async Task<Dictionary<string, (string?, string?)>> SavedPositionsAsync()
			{
				Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
				return System.Xml.Linq.XDocument.Load(xamlPath).Descendants().Where(e => e.Name.LocalName == "Button").ToDictionary(
					e => (string)e.Attribute(System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))!,
					e => ((string?)e.Attribute("Canvas.Left"), (string?)e.Attribute("Canvas.Top")));
			}

			// The arrow key moves both elements of the band, but not the container or the third one.
			var band = await app.InvokeAsync("od.design-canvas.rubber-band", 5, 5, 280, 60);
			Assert.True(band.GetProperty("accepted").GetBoolean(), band.ToString());
			var firstKey = band.GetProperty("selectedKey").GetString();
			await PressAsync("Right");
			var positions = await SavedPositionsAsync();
			Assert.Equal(("21", "20"), positions["first"]);
			Assert.Equal(("161", "20"), positions["second"]);
			Assert.Equal(("20", "120"), positions["third"]);

			// Tab reduces the band to one element, the next in document order, however often it is pressed.
			var secondKey = await PressAsync("Tab");
			Assert.NotEqual(firstKey, secondKey);
			await PressAsync("Down");
			var thirdKey = await PressAsync("Tab");
			Assert.DoesNotContain(thirdKey, new[] { firstKey, secondKey });
			await PressAsync("Left");
			positions = await SavedPositionsAsync();
			Assert.Equal(("21", "20"), positions["first"]);
			Assert.Equal(("161", "21"), positions["second"]);
			Assert.Equal(("19", "120"), positions["third"]);

			// An empty band deselects.
			band = await app.InvokeAsync("od.design-canvas.rubber-band", 180, 100, 280, 160);
			Assert.True(band.GetProperty("accepted").GetBoolean(), band.ToString());
			Assert.Equal(JsonValueKind.Null, band.GetProperty("selectedKey").ValueKind);
		} finally {
			await app.InvokeAsync("od.close-all-document-views");
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
		}
	}

	[Fact]
	public async Task CtrlPointerGestures_DistinguishClickCollapseFromGroupDrag()
	{
		// The packaged native key holder currently backs keydown/keyup on macOS. Windows has
		// native mouse injection but does not yet implement the matching held-key endpoint.
		if (!OperatingSystem.IsMacOS()) return;

		// Exercise the actual native modifier state. The shared canvas defers selection until
		// mouse-up but snapshots modifiers at mouse-down: a Ctrl-click adds the unselected
		// second member even if the OS delivers Ctrl-up first, while a Ctrl-drag takes the
		// group-drag path and must keep the whole selection.
		var sample = Path.GetDirectoryName(SampleSolutionPath)!;
		var xamlPath = Path.Combine(sample, "MainWindow.xaml");
		var originalXaml = await File.ReadAllTextAsync(xamlPath);
		try {
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
			<Window x:Class="sample.MainWindow"
			        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			        Width="420" Height="220" Title="Ctrl pointer gestures">
			  <Canvas>
			    <Button x:Name="first" Canvas.Left="30" Canvas.Top="30" Width="100" Height="40" Content="First" />
			    <Button x:Name="second" Canvas.Left="220" Canvas.Top="30" Width="100" Height="40" Content="Second" />
			  </Canvas>
			</Window>
			""");
			Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
			Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
			JsonElement status = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				status = await app.InvokeAsync("od.wpf-designer.status");
				return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
			}, TimeSpan.FromSeconds(90)), status.ToString());

			// The canvas snapshots the modifiers when the press arrives. A native keydown sent
			// while the window is still becoming active can be missed before that press, turning
			// the Ctrl-click into a plain click; confirm the IDE sees Ctrl before pressing, and
			// retry the hold if not.
			async Task HoldCtrlAsync()
			{
				JsonElement modifiers = default;
				for (var attempt = 1; attempt <= 3; attempt++) {
					Assert.True((await app.KeyDownAsync("ctrl")).GetProperty("ok").GetBoolean());
					if (await OpenDevelopAppFixture.PollUntilAsync(async () => {
						modifiers = await app.InvokeAsync("od.keyboard.modifiers");
						return modifiers.GetProperty("control").GetBoolean();
					}, TimeSpan.FromSeconds(2), initialDelayMs: 50, maxDelayMs: 200))
						return;
					await app.KeyUpAsync("ctrl");
				}
				Assert.Fail("The IDE never observed the held Ctrl key: " + modifiers);
			}

			// selectedIds are index paths ("0,0"), not x:Names: learn both once, then set the
			// initial state the modifier steps need.
			var both = await app.InvokeAsync("od.wpf-designer.multi-select", "first,second");
			var ids = both.GetProperty("selectedIds").EnumerateArray().Select(id => id.GetString()).ToArray();
			Assert.Equal(2, ids.Length);
			var idFirst = ids[0];
			var idSecond = ids[1];
			var initial = await app.InvokeAsync("od.wpf-designer.multi-select", "first");
			Assert.Equal(new[] { idFirst }, initial.GetProperty("selectedIds").EnumerateArray().Select(id => id.GetString()).ToArray());
			var second = await app.InvokeAsync("od.wpf-designer.query-element-screen-bounds", "second");
			Assert.True(second.GetProperty("success").GetBoolean(), second.ToString());
			var secondX = second.GetProperty("centerX").GetDouble();
			var secondY = second.GetProperty("centerY").GetDouble();

			await HoldCtrlAsync();
			Exception? clickFailure = null;
			var ctrlReleasedBeforeMouseUp = false;
			try {
				await app.InvokeAsync("od.pointer-events", true);
				Assert.True((await app.PressPointerAsync(secondX, secondY, ensureForeground: true)).GetProperty("ok").GetBoolean());
				// The canvas snapshots the modifiers when the press is processed, so the press must
				// have reached WPF before Ctrl is released. The key helper now posts the up from the
				// app process (no helper process latency), so releasing immediately can overtake the
				// queued press and turn this into a plain click.
				JsonElement downEvents = default;
				Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
					downEvents = await app.InvokeAsync("od.pointer-events", false);
					return downEvents.GetProperty("events").GetArrayLength() > 0;
				}, TimeSpan.FromSeconds(2), initialDelayMs: 20, maxDelayMs: 100), downEvents.ToString());
				var released = await app.KeyUpAsync("ctrl");
				ctrlReleasedBeforeMouseUp = true;
				Assert.True(released.GetProperty("ok").GetBoolean(), released.ToString());
				JsonElement modifiersAfterRelease = default;
				Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
					modifiersAfterRelease = await app.InvokeAsync("od.keyboard.modifiers");
					return !modifiersAfterRelease.GetProperty("control").GetBoolean();
				}, TimeSpan.FromSeconds(2), initialDelayMs: 50, maxDelayMs: 200), modifiersAfterRelease.ToString());
				// The key helper is its own process and can leave another window in front, which
				// would deliver the release outside the design surface and drop the click. Make the
				// IDE the foreground window again immediately before the release.
				JsonElement activation = default;
				Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
					activation = await app.InvokeAsync("od.activate");
					return (activation.TryGetProperty("foregrounded", out var foreground) && foreground.ValueKind == JsonValueKind.True)
						|| (activation.TryGetProperty("nativeFocused", out var native) && native.ValueKind == JsonValueKind.True);
				}, TimeSpan.FromSeconds(5), initialDelayMs: 50, maxDelayMs: 200), activation.ToString());
				Assert.True((await app.ReleasePointerAsync(secondX, secondY)).GetProperty("ok").GetBoolean());
			}
			catch (Exception ex) {
				clickFailure = ex;
				throw;
			}
			finally {
				if (!ctrlReleasedBeforeMouseUp) {
					var released = await app.KeyUpAsync("ctrl");
					if (clickFailure is null)
						Assert.True(released.GetProperty("ok").GetBoolean(), released.ToString());
				}
			}

			// This is discriminating: the old mouse-up modifier read would produce only "second".
			// Note when the selection changes: a late one is slow, one that never comes is a lost click.
			JsonElement expanded = default;
			var expandedIds = Array.Empty<string>();
			var sinceRelease = System.Diagnostics.Stopwatch.StartNew();
			var seen = new List<string>();
			do {
				var asked = sinceRelease.ElapsedMilliseconds;
				expanded = await app.InvokeAsync("od.wpf-designer.status");
				expandedIds = expanded.GetProperty("selectedIds").EnumerateArray().Select(id => id.GetString()).ToArray();
				var now = "[" + string.Join(",", expandedIds) + "]";
				if (seen.Count == 0 || !seen[^1].EndsWith(now, StringComparison.Ordinal))
					seen.Add($"{asked}-{sinceRelease.ElapsedMilliseconds} ms {now}");
				if (expandedIds.SequenceEqual(new[] { idFirst, idSecond }))
					break;
				await Task.Delay(10);
			} while (sinceRelease.Elapsed < TimeSpan.FromSeconds(5));
			var timeline = string.Join("; ", seen);
			if (!expandedIds.SequenceEqual(new[] { idFirst, idSecond })) {
				// Seen on macOS in about one run of five: the window gets the press, but never the
				// release, so no click happened. Tell that apart from a selection that is wrong.
				var pointer = await app.InvokeAsync("od.pointer-events", false);
				Assert.True(pointer.GetProperty("releases").GetArrayLength() > 0,
					"The native mouse-up did not reach the main window, so this says nothing about the selection: " + pointer);
				var firstNow = await app.InvokeAsync("od.wpf-designer.query-element-screen-bounds", "first");
				var secondNow = await app.InvokeAsync("od.wpf-designer.query-element-screen-bounds", "second");
				Assert.Fail($"Expected [{idFirst},{idSecond}] after the Ctrl-click at ({secondX},{secondY}); seen since the release: {timeline}; "
					+ $"got [{string.Join(",", expandedIds)}]. first={firstNow} second={secondNow} status={expanded}");
			}

			// Ctrl-clicking a member of a two-element selection takes it out and keeps the other. Poll because
			// the selection owner refreshes the exposed status on the next UI dispatch turn.
			// The surface also takes two presses within the system's double-click interval (a user setting, up to
			// 5 s on macOS) for inline edit, so make this an independent Ctrl-click.
			System.Runtime.InteropServices.NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
			var notADoubleClick = ICSharpCode.SharpDevelop.Designer.Surface.SystemDoubleClickTime.Interval + TimeSpan.FromMilliseconds(100);
			await Task.Delay(notADoubleClick);
			await HoldCtrlAsync();
			Exception? collapseFailure = null;
			try {
				Assert.True((await app.PressPointerAsync(secondX, secondY, ensureForeground: true)).GetProperty("ok").GetBoolean());
				Assert.True((await app.ReleasePointerAsync(secondX, secondY)).GetProperty("ok").GetBoolean());
			}
			catch (Exception ex) {
				collapseFailure = ex;
				throw;
			}
			finally {
				var released = await app.KeyUpAsync("ctrl");
				if (collapseFailure is null)
					Assert.True(released.GetProperty("ok").GetBoolean(), released.ToString());
			}
			JsonElement collapsed = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				collapsed = await app.InvokeAsync("od.wpf-designer.status");
				return collapsed.GetProperty("selectedIds").EnumerateArray().Select(id => id.GetString()).SequenceEqual(new[] { idFirst });
			}, TimeSpan.FromSeconds(5)), collapsed.ToString());

			// So does a click on the last one, which leaves nothing selected.
			var first = await app.InvokeAsync("od.wpf-designer.query-element-screen-bounds", "first");
			Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
			var firstX = first.GetProperty("centerX").GetDouble();
			var firstY = first.GetProperty("centerY").GetDouble();
			await Task.Delay(notADoubleClick);
			await HoldCtrlAsync();
			Exception? deselectFailure = null;
			try {
				Assert.True((await app.PressPointerAsync(firstX, firstY, ensureForeground: true)).GetProperty("ok").GetBoolean());
				Assert.True((await app.ReleasePointerAsync(firstX, firstY)).GetProperty("ok").GetBoolean());
			}
			catch (Exception ex) {
				deselectFailure = ex;
				throw;
			}
			finally {
				var released = await app.KeyUpAsync("ctrl");
				if (deselectFailure is null)
					Assert.True(released.GetProperty("ok").GetBoolean(), released.ToString());
			}
			JsonElement deselected = default;
			Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
				deselected = await app.InvokeAsync("od.wpf-designer.status");
				return deselected.GetProperty("selectedIds").GetArrayLength() == 0;
			}, TimeSpan.FromSeconds(5)), deselected.ToString());

			var regrouped = await app.InvokeAsync("od.wpf-designer.multi-select", "first,second");
			Assert.Equal(2, regrouped.GetProperty("selectionCount").GetInt32());
			first = await app.InvokeAsync("od.wpf-designer.query-element-screen-bounds", "first");
			Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
			(firstX, firstY) = (first.GetProperty("centerX").GetDouble(), first.GetProperty("centerY").GetDouble());

			await HoldCtrlAsync();
			Exception? dragFailure = null;
			try {
				Assert.True((await app.PressPointerAsync(firstX, firstY, ensureForeground: true)).GetProperty("ok").GetBoolean());
				await app.DragPointerInStepsAsync(firstX, firstY, firstX + 24, firstY + 12, steps: 4);
			}
			catch (Exception ex) {
				dragFailure = ex;
				throw;
			}
			finally {
				var released = await app.KeyUpAsync("ctrl");
				if (dragFailure is null)
					Assert.True(released.GetProperty("ok").GetBoolean(), released.ToString());
			}

			var retained = await app.InvokeAsync("od.wpf-designer.status");
			Assert.Equal(new[] { idFirst, idSecond }, retained.GetProperty("selectedIds").EnumerateArray().Select(id => id.GetString()).ToArray());
		} finally {
			try {
				await app.InvokeAsync("od.close-active-view");
			}
			catch {
				// Preserve the original test failure; the source restoration below is still required.
			}
			await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
		}
	}

    [Fact]
    public async Task InlineEditor_ShiftEnterInsertsATextBlockLineBreak()
    {
        // Native held keys are implemented for macOS; the Windows strip journeys cover Enter.
        if (!OperatingSystem.IsMacOS()) return;

        // The in-process WPF InPlaceEditor contract: Enter commits, Shift+Enter inserts a newline
        // in a TextBlock's text, Escape cancels.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Inline line break">
              <Canvas><TextBlock x:Name="caption" Canvas.Left="30" Canvas.Top="30" Width="160" Height="60" Text="Line1" /></Canvas>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());

            // A view restored from an earlier journey on this file can leave the TextBlock panned
            // outside the visible canvas, where a native double-click lands on nothing. Fit first,
            // then require the target to be inside the visible viewport.
            Assert.True((await app.InvokeAsync("od.designer-canvas.fit")).GetProperty("success").GetBoolean());
            JsonElement bounds = default;
            JsonElement geometry = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                bounds = await app.InvokeAsync("od.wpf-designer.query-element-screen-bounds", "caption");
                geometry = await app.InvokeAsync("od.wpf-designer.surface-geometry");
                if (!bounds.GetProperty("success").GetBoolean() || !geometry.TryGetProperty("viewport", out var viewport) || viewport.ValueKind != JsonValueKind.Object)
                    return false;
                var cx = bounds.GetProperty("centerX").GetDouble();
                var cy = bounds.GetProperty("centerY").GetDouble();
                var vx = viewport.GetProperty("x").GetDouble();
                var vy = viewport.GetProperty("y").GetDouble();
                return cx > vx && cy > vy && cx < vx + viewport.GetProperty("width").GetDouble() && cy < vy + viewport.GetProperty("height").GetDouble();
            }, TimeSpan.FromSeconds(5)), "The TextBlock is outside the visible canvas: " + bounds + " " + geometry);
            // A native double-click can be lost while the window is still becoming active, or the
            // editor can lose focus (which commits and closes it); re-activate and retry, as the
            // other native pointer journeys do.
            JsonElement editor = default;
            var opened = false;
            for (var attempt = 1; attempt <= 3 && !opened; attempt++) {
                await app.InvokeAsync("od.activate");
                Assert.True((await app.ClickPointerAsync(bounds.GetProperty("centerX").GetDouble(), bounds.GetProperty("centerY").GetDouble(), clickCount: 2))
                    .GetProperty("ok").GetBoolean());
                opened = await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                    return editor.GetProperty("editing").GetBoolean() && editor.GetProperty("focused").GetBoolean();
                }, TimeSpan.FromSeconds(3));
                if (!opened)
                    await Task.Delay(600); // keep the next press out of the 500 ms double-click window
            }
            Assert.True(opened, editor.ToString());
            Assert.Equal("Text", editor.GetProperty("propertyName").GetString());

            // Shift+Enter through the editor's real key handler keeps the editor open with a newline.
            Assert.True((await app.KeyDownAsync("shift")).GetProperty("ok").GetBoolean());
            JsonElement shiftUp = default;
            try {
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                    (await app.InvokeAsync("od.keyboard.modifiers")).GetProperty("shift").GetBoolean(),
                    TimeSpan.FromSeconds(2), initialDelayMs: 50, maxDelayMs: 200), "The IDE never observed the held Shift key.");
                Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Line1", false)).GetProperty("success").GetBoolean());
            } finally {
                shiftUp = await app.KeyUpAsync("shift");
            }
            // The next Enter must be a plain Enter: wait until the IDE has seen the key-up.
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                !(await app.InvokeAsync("od.keyboard.modifiers")).GetProperty("shift").GetBoolean(),
                TimeSpan.FromSeconds(5), initialDelayMs: 50, maxDelayMs: 250), "The IDE still reports Shift held after its key-up: " + shiftUp);
            editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
            Assert.True(editor.GetProperty("editing").GetBoolean(), editor.ToString());
            Assert.Equal("Line1\n", editor.GetProperty("text").GetString());

            // A plain Enter then commits the multi-line text to the TextBlock.
            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Line1\nLine2", false)).GetProperty("success").GetBoolean());
            editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
            Assert.False(editor.GetProperty("editing").GetBoolean(), editor.ToString());
            var saved = await app.InvokeAsync("od.file.save", xamlPath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            Assert.Contains("Text=\"Line1&#xA;Line2\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);
        } finally {
            await app.InvokeAsync("od.close-active-view");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task ContextMenu_QuickPropertiesSetAlignmentOrientationAndDock()
    {
        // The in-process QuickOperationMenu: alignment for any element, Orientation for a StackPanel
        // and Dock for a DockPanel child, each as one property edit.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Quick properties">
              <DockPanel x:Name="dock">
                <StackPanel x:Name="stack"><TextBlock Text="Item" /></StackPanel>
              </DockPanel>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Dictionary<string, bool> Commands(JsonElement result)
                => result.GetProperty("commands").EnumerateArray().ToDictionary(c => c.GetProperty("command").GetString()!, c => c.GetProperty("enabled").GetBoolean());

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "stack")).GetProperty("success").GetBoolean());
            var commands = Commands(await app.InvokeAsync("od.wpf-designer.context-commands"));
            Assert.False(commands["set:Orientation:Vertical"]);
            Assert.False(commands["set:HorizontalAlignment:Stretch"]);
            Assert.True(commands["set:DockPanel.Dock:Top"]);
            foreach (var command in new[] { "set:Orientation:Horizontal", "set:HorizontalAlignment:Left", "set:DockPanel.Dock:Top" }) {
                var result = await app.InvokeAsync("od.wpf-designer.context-command", command);
                Assert.True(result.GetProperty("success").GetBoolean(), command + ": " + result);
            }
            Assert.False(Commands(await app.InvokeAsync("od.wpf-designer.context-commands"))["set:Orientation:Horizontal"]);

            var saved = await app.InvokeAsync("od.file.save", xamlPath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Orientation=\"Horizontal\"", text, StringComparison.Ordinal);
            Assert.Contains("HorizontalAlignment=\"Left\"", text, StringComparison.Ordinal);
            Assert.Contains("DockPanel.Dock=\"Top\"", text, StringComparison.Ordinal);

            // The DockPanel is not a StackPanel and has no DockPanel parent.
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "dock")).GetProperty("success").GetBoolean());
            commands = Commands(await app.InvokeAsync("od.wpf-designer.context-commands"));
            Assert.False(commands["set:Orientation:Horizontal"]);
            Assert.False(commands["set:DockPanel.Dock:Top"]);
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task ContextMenu_GridRowAndColumnUnitsChangeTheTrackUnderThePointer()
    {
        // The in-process Grid rail's GridUnitSelector (Fixed/Star/Auto) as context-menu commands for
        // the selected Grid's row/column under the right-click point.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Grid units">
              <Grid x:Name="layout">
                <Grid.RowDefinitions><RowDefinition Height="40" /><RowDefinition Height="*" /></Grid.RowDefinitions>
                <Grid.ColumnDefinitions><ColumnDefinition Width="100" /><ColumnDefinition Width="*" /></Grid.ColumnDefinitions>
                <TextBlock x:Name="label" Grid.Row="1" Text="Units" />
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Dictionary<string, bool> Commands(JsonElement result)
                => result.GetProperty("commands").EnumerateArray().ToDictionary(c => c.GetProperty("command").GetString()!, c => c.GetProperty("enabled").GetBoolean());

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "layout")).GetProperty("success").GetBoolean());
            // Inside row 0 (40 px, Fixed) and column 0 (100 px, Fixed): the current unit is disabled.
            Assert.True((await app.InvokeAsync("od.wpf-designer.context-menu-point", 20, 10)).GetProperty("success").GetBoolean());
            var commands = Commands(await app.InvokeAsync("od.wpf-designer.context-commands"));
            Assert.False(commands["grid-row-Pixel"]);
            Assert.True(commands["grid-row-Star"]);
            Assert.True(commands["grid-column-Auto"]);
            var row = await app.InvokeAsync("od.wpf-designer.context-command", "grid-row-Star");
            Assert.True(row.GetProperty("success").GetBoolean(), row.ToString());
            var column = await app.InvokeAsync("od.wpf-designer.context-command", "grid-column-Auto");
            Assert.True(column.GetProperty("success").GetBoolean(), column.ToString());

            var saved = await app.InvokeAsync("od.file.save", xamlPath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Height=\"40*\"", text, StringComparison.Ordinal);
            Assert.Contains("Width=\"Auto\"", text, StringComparison.Ordinal);

            // A label is not a Grid: no unit command applies.
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "label")).GetProperty("success").GetBoolean());
            Assert.False(Commands(await app.InvokeAsync("od.wpf-designer.context-commands"))["grid-row-Auto"]);
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task ContextMenu_AlignOrderAndWrapCommandsEditTheDocument()
    {
        // The in-process designer's ArrangeItems and RightClick context menus: Align needs a
        // multi-selection, Order a single element; both land as source edits.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Context commands">
              <Canvas>
                <Button x:Name="first" Canvas.Left="30" Canvas.Top="30" Width="100" Height="40" Content="First" />
                <Button x:Name="second" Canvas.Left="220" Canvas.Top="90" Width="100" Height="40" Content="Second" />
              </Canvas>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Dictionary<string, bool> Commands(JsonElement result)
                => result.GetProperty("commands").EnumerateArray().ToDictionary(c => c.GetProperty("command").GetString()!, c => c.GetProperty("enabled").GetBoolean());

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "second")).GetProperty("success").GetBoolean());
            var single = Commands(await app.InvokeAsync("od.wpf-designer.context-commands"));
            Assert.False(single["align-left"]);
            Assert.True(single["order-back"]);
            var ordered = await app.InvokeAsync("od.wpf-designer.context-command", "order-back");
            Assert.True(ordered.GetProperty("success").GetBoolean(), ordered.ToString());
            // The moved element stays selected under its new path id.
            status = await app.InvokeAsync("od.wpf-designer.status");
            Assert.Single(status.GetProperty("selectedIds").EnumerateArray());

            Assert.True((await app.InvokeAsync("od.wpf-designer.multi-select", "first,second")).GetProperty("success").GetBoolean());
            var multi = Commands(await app.InvokeAsync("od.wpf-designer.context-commands"));
            Assert.True(multi["align-left"]);
            Assert.False(multi["order-front"]);
            var aligned = await app.InvokeAsync("od.wpf-designer.context-command", "align-top");
            Assert.True(aligned.GetProperty("success").GetBoolean(), aligned.ToString());

            var saved = await app.InvokeAsync("od.file.save", xamlPath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.True(text.IndexOf("x:Name=\"second\"", StringComparison.Ordinal) < text.IndexOf("x:Name=\"first\"", StringComparison.Ordinal), text);
            Assert.DoesNotContain("Canvas.Top=\"90\"", text, StringComparison.Ordinal);

            // Wrap the pair in a Grid (the new Grid is selected, so Unwrap applies), then unwrap.
            Assert.True((await app.InvokeAsync("od.wpf-designer.multi-select", "first,second")).GetProperty("success").GetBoolean());
            Assert.False(Commands(await app.InvokeAsync("od.wpf-designer.context-commands"))["wrap-Viewbox"]);
            var wrapped = await app.InvokeAsync("od.wpf-designer.context-command", "wrap-Grid");
            Assert.True(wrapped.GetProperty("success").GetBoolean(), wrapped.ToString());
            Assert.True(Commands(await app.InvokeAsync("od.wpf-designer.context-commands"))["unwrap"]);
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.Contains("<Grid", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);
            var unwrapped = await app.InvokeAsync("od.wpf-designer.context-command", "unwrap");
            Assert.True(unwrapped.GetProperty("success").GetBoolean(), unwrapped.ToString());
            await app.InvokeAsync("od.file.save", xamlPath);
            var restored = await File.ReadAllTextAsync(xamlPath);
            Assert.DoesNotContain("<Grid", restored, StringComparison.Ordinal);
            Assert.Contains("x:Name=\"first\"", restored, StringComparison.Ordinal);

            // A single element wrapped in a Viewbox keeps its place in the child order; undo restores
            // the document exactly and redo re-applies the wrap in the same position.
            await app.InvokeAsync("od.file.save", xamlPath);
            var beforeWrap = await File.ReadAllTextAsync(xamlPath);
            // Wrap the element that comes FIRST, so a container appended at the end would show.
            var firstName = beforeWrap.IndexOf("x:Name=\"second\"", StringComparison.Ordinal) < beforeWrap.IndexOf("x:Name=\"first\"", StringComparison.Ordinal) ? "second" : "first";
            var otherName = firstName == "first" ? "second" : "first";
            bool ViewboxKeepsWrappedPosition(string text)
                => text.Contains("<Viewbox", StringComparison.Ordinal)
                    && text.IndexOf("<Viewbox", StringComparison.Ordinal) < text.IndexOf("x:Name=\"" + otherName + "\"", StringComparison.Ordinal);
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", firstName)).GetProperty("success").GetBoolean());
            var viewbox = await app.InvokeAsync("od.wpf-designer.context-command", "wrap-Viewbox");
            Assert.True(viewbox.GetProperty("success").GetBoolean(), viewbox.ToString());
            await app.InvokeAsync("od.file.save", xamlPath);
            var wrappedText = await File.ReadAllTextAsync(xamlPath);
            Assert.True(ViewboxKeepsWrappedPosition(wrappedText), wrappedText);
            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.Equal(beforeWrap, await File.ReadAllTextAsync(xamlPath));
            var redo = await app.InvokeAsync("od.wpf-designer.redo");
            Assert.True(redo.GetProperty("success").GetBoolean(), redo.ToString());
            await app.InvokeAsync("od.file.save", xamlPath);
            var redoneText = await File.ReadAllTextAsync(xamlPath);
            Assert.True(ViewboxKeepsWrappedPosition(redoneText), redoneText);
        } finally {
            await app.InvokeAsync("od.close-active-view");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_ItemsEditorEditsAListBoxsItems()
    {
        // The in-process CollectionEditor role for plain list items: the Items row's "…" button opens
        // the IDE dialog, and its result is one document edit.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Items editor">
              <Grid>
                <ListBox x:Name="list">
                  <ListBoxItem x:Name="one" Content="One" />
                  <ListBoxItem Content="Two" />
                </ListBox>
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            JsonElement selected = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                selected = await app.InvokeAsync("od.wpf-designer.select", "list");
                return selected.GetProperty("success").GetBoolean()
                    && selected.GetProperty("propertiesPadSelectedName").GetString() == "list";
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), selected.ToString());

            // Cancelling the dialog makes no document edit.
            var cancelled = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-items", "Items", "rename:0:Ignored;cancel");
            Assert.True(cancelled.GetProperty("success").GetBoolean(), cancelled.ToString());
            Assert.False(cancelled.GetProperty("committed").GetBoolean(), cancelled.ToString());
            Assert.False((await app.InvokeAsync("od.wpf-designer.status")).GetProperty("canUndo").GetBoolean());
            // Moving an item down and back up is not a change, so nothing is committed.
            var noChange = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-items", "Items", "down:0;up:1");
            Assert.True(noChange.GetProperty("success").GetBoolean(), noChange.ToString());
            Assert.False(noChange.GetProperty("committed").GetBoolean(), noChange.ToString());
            Assert.False((await app.InvokeAsync("od.wpf-designer.status")).GetProperty("canUndo").GetBoolean());

            var edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-items", "Items", "down:0;rename:1:One!;add:1:Three");
            Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
            Assert.Equal(new[] { "One", "Two" }, edited.GetProperty("before").EnumerateArray().Select(item => item.GetString()));
            Assert.Equal(new[] { "Two", "One!", "Three" }, edited.GetProperty("after").EnumerateArray().Select(item => item.GetString()));
            var saved = await app.InvokeAsync("od.file.save", xamlPath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.True(text.IndexOf("Content=\"Two\"", StringComparison.Ordinal) < text.IndexOf("x:Name=\"one\"", StringComparison.Ordinal), text);
            Assert.Contains("Content=\"One!\"", text, StringComparison.Ordinal);
            Assert.True(text.IndexOf("x:Name=\"one\"", StringComparison.Ordinal) < text.IndexOf("Three", StringComparison.Ordinal), text);
            // One dialog commit is one undo step.
            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.False(undo.GetProperty("canUndo").GetBoolean(), undo.ToString());
        } finally {
            await app.InvokeAsync("od.close-active-view");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_ItemsEditorEditsTabControlPagesKeepingTheirBodies()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Page editor">
              <Grid>
                <TabControl x:Name="tabs">
                  <TabItem Header="General"><TextBlock x:Name="generalBody" Text="General body" /></TabItem>
                  <TabItem Header="Advanced"><TextBlock x:Name="advancedBody" Text="Advanced body" /></TabItem>
                </TabControl>
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "tabs")).GetProperty("success").GetBoolean());
            var edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-items", "Items", "up:1;rename:0:Expert;rename:1:General settings;add:1:New page");
            Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
            Assert.True(edited.GetProperty("committed").GetBoolean(), edited.ToString());
            Assert.Equal(new[] { "General", "Advanced" }, edited.GetProperty("before").EnumerateArray().Select(item => item.GetString()));
            Assert.Equal(new[] { "Expert", "General settings", "New page" }, edited.GetProperty("after").EnumerateArray().Select(item => item.GetString()));
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("x:Name=\"advancedBody\" Text=\"Advanced body\"", text, StringComparison.Ordinal);
            Assert.Contains("x:Name=\"generalBody\" Text=\"General body\"", text, StringComparison.Ordinal);
            Assert.True(text.IndexOf("Header=\"Expert\"", StringComparison.Ordinal) < text.IndexOf("x:Name=\"advancedBody\"", StringComparison.Ordinal), text);
            Assert.True(text.IndexOf("x:Name=\"advancedBody\"", StringComparison.Ordinal) < text.IndexOf("Header=\"General settings\"", StringComparison.Ordinal), text);
            Assert.True(text.IndexOf("x:Name=\"generalBody\"", StringComparison.Ordinal) < text.IndexOf("Header=\"New page\"", StringComparison.Ordinal), text);
            Assert.Contains("<TabItem Header=\"New page\" />", text, StringComparison.Ordinal);
            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var undone = await File.ReadAllTextAsync(xamlPath);
            Assert.True(undone.IndexOf("Header=\"General\"", StringComparison.Ordinal) < undone.IndexOf("Header=\"Advanced\"", StringComparison.Ordinal), undone);
            Assert.DoesNotContain("Expert", undone, StringComparison.Ordinal);
            Assert.DoesNotContain("New page", undone, StringComparison.Ordinal);
        } finally {
            await app.InvokeAsync("od.close-active-view");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_TreeItemsEditorEditsATreeViewsHierarchy()
    {
        // A TreeView is structurally different from the flat Items editor: the same Properties-pad
        // gesture must preserve existing item identity while it changes both sibling order and nesting.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Tree items editor">
              <Grid>
                <TreeView x:Name="tree">
                  <TreeViewItem x:Name="root" Header="Root" IsExpanded="True">
                    <TreeViewItem x:Name="child" Header="Child" />
                  </TreeViewItem>
                  <TreeViewItem x:Name="other" Header="Other" />
                </TreeView>
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            JsonElement selected = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                selected = await app.InvokeAsync("od.wpf-designer.select", "tree");
                return selected.GetProperty("success").GetBoolean()
                    && selected.GetProperty("propertiesPadSelectedName").GetString() == "tree";
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), selected.ToString());

            // A scripted editor failure is returned by DevFlow; it must not open a modal error dialog
            // or claim that a document edit occurred.
            var rejected = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-tree-items", "Items", "rename:99:Ignored");
            Assert.False(rejected.GetProperty("success").GetBoolean(), rejected.ToString());
            Assert.False((await app.InvokeAsync("od.wpf-designer.status")).GetProperty("canUndo").GetBoolean());

            var edited = await app.InvokeAsync(
                "od.wpf-designer.properties-pad.edit-tree-items", "Items",
                "rename:0:Root renamed;add-child:0:New child;add:-1:Sibling");
            Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
            Assert.True(edited.GetProperty("committed").GetBoolean(), edited.ToString());
            var saved = await app.InvokeAsync("od.file.save", xamlPath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("x:Name=\"root\"", text, StringComparison.Ordinal);
            Assert.Contains("IsExpanded=\"True\"", text, StringComparison.Ordinal);
            Assert.Contains("x:Name=\"child\"", text, StringComparison.Ordinal);
            Assert.Contains("Header=\"Root renamed\"", text, StringComparison.Ordinal);
            Assert.Contains("Header=\"New child\"", text, StringComparison.Ordinal);
            Assert.Contains("Header=\"Sibling\"", text, StringComparison.Ordinal);
            Assert.True(text.IndexOf("New child", StringComparison.Ordinal) < text.IndexOf("Sibling", StringComparison.Ordinal), text);

            // The whole hierarchy operation must remain a single undo step.
            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.False(undo.GetProperty("canUndo").GetBoolean(), undo.ToString());
        } finally {
            await app.InvokeAsync("od.close-active-view");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    /// <summary>The design host answers a moment after the edit. What the user does in that moment must still see the edit.</summary>
    [Fact]
    public async Task UndoDeleteSaveAndClose_RightAfterAnEdit_WaitForIt()
    {
        var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        async Task<JsonElement> NudgeThenAsync(double dx, string next)
        {
            var result = await app.InvokeAsync("od.wpf-designer.nudge-then", dx, 0, next);
            Assert.True(result.GetProperty("success").GetBoolean(), next + ": " + result);
            Assert.True(result.GetProperty("pending").GetBoolean(), next + " did not come before the host's answer: " + result);
            return result;
        }
        async Task<string> SaveAndReadAsync()
        {
            await app.InvokeAsync("od.file.save-all");
            return await File.ReadAllTextAsync(xamlPath);
        }
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="420" Height="260">
              <Canvas><Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="120" Height="40" Content="OK" /><Button x:Name="other" Canvas.Left="20" Canvas.Top="100" Width="120" Height="40" Content="Other" /></Canvas>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => { status = await app.InvokeAsync("od.wpf-designer.status"); return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean(); }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "ok")).GetProperty("success").GetBoolean());

            // The very first edit: there is nothing to undo yet when Undo is asked for.
            await NudgeThenAsync(13, "undo");
            Assert.Contains("Canvas.Left=\"20\" Canvas.Top=\"20\"", await SaveAndReadAsync(), StringComparison.Ordinal);

            await NudgeThenAsync(17, "save");
            Assert.Contains("Canvas.Left=\"37\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            await app.InvokeAsync("od.test.queue-dialog-answer", "save-changes", "[\"save\"]");
            var closed = await NudgeThenAsync(5, "close");
            Assert.True(closed.GetProperty("closed").GetBoolean(), closed.ToString());
            Assert.Contains("Canvas.Left=\"42\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            // Two edits: the second runs on what the first one left, and each is an undo step of its own.
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => { status = await app.InvokeAsync("od.wpf-designer.status"); return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean(); }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "ok")).GetProperty("success").GetBoolean());
            await NudgeThenAsync(8, "delete");
            var deleted = await SaveAndReadAsync();
            Assert.DoesNotContain("x:Name=\"ok\"", deleted, StringComparison.Ordinal);
            Assert.Contains("x:Name=\"other\"", deleted, StringComparison.Ordinal);
            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            Assert.Contains("Canvas.Left=\"50\"", await SaveAndReadAsync(), StringComparison.Ordinal);
            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            Assert.Contains("Canvas.Left=\"42\"", await SaveAndReadAsync(), StringComparison.Ordinal);
        } finally { await app.InvokeAsync("od.close-active-view"); await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml); }
    }

    [Fact]
    public async Task PropertiesPad_TreeEditorEditsAMenusHierarchy()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="420" Height="220">
              <Grid><Menu x:Name="menu"><MenuItem x:Name="file" Header="File" InputGestureText="Alt+F"><MenuItem x:Name="open" Header="Open" Command="ApplicationCommands.Open" /></MenuItem></Menu></Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => { status = await app.InvokeAsync("od.wpf-designer.status"); return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean(); }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "menu")).GetProperty("success").GetBoolean());
            var edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-tree-items", "Items", "rename:0:File menu;add-child:0:Exit");
            Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Header=\"File menu\"", text, StringComparison.Ordinal);
            Assert.Contains("Header=\"Exit\"", text, StringComparison.Ordinal);
            Assert.Contains("InputGestureText=\"Alt+F\"", text, StringComparison.Ordinal);
            Assert.Contains("Command=\"ApplicationCommands.Open\"", text, StringComparison.Ordinal);
            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
        } finally { await app.InvokeAsync("od.close-active-view"); await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml); }
    }

    [Fact]
    public async Task PropertiesPad_ColumnsEditorEditsAListViewsGridViewColumns()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="420" Height="220">
              <ListView x:Name="list"><ListView.View><GridView><GridViewColumn Header="Name" Width="120" DisplayMemberBinding="{Binding Name}" /><GridViewColumn Header="Age" /></GridView></ListView.View></ListView>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => { status = await app.InvokeAsync("od.wpf-designer.status"); return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean(); }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "list")).GetProperty("success").GetBoolean());
            var edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-items", "Columns", "down:0;rename:1:Full name;add:1:New");
            Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Header=\"Full name\" Width=\"120\" DisplayMemberBinding=\"{Binding Name}\"", text, StringComparison.Ordinal);
            Assert.Contains("Header=\"New\"", text, StringComparison.Ordinal);
            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
        } finally { await app.InvokeAsync("od.close-active-view"); await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml); }
    }

    [Fact]
    public async Task PropertiesPad_ColumnsEditorEditsMixedDataGridColumns()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!; var xamlPath = Path.Combine(sample, "MainWindow.xaml"); var original = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><DataGrid x:Name="grid" AutoGenerateColumns="False"><DataGrid.Columns><DataGridTextColumn Header="Name" Binding="{Binding Name}" /><DataGridCheckBoxColumn Header="Active" Binding="{Binding Active}" /><DataGridComboBoxColumn Header="Role" SelectedItemBinding="{Binding Role}" /></DataGrid.Columns></DataGrid></Window>
            """);
            await app.InvokeAsync("od.close-all-document-views"); Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean()); Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default; Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => { status = await app.InvokeAsync("od.wpf-designer.status"); return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean(); }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "grid")).GetProperty("success").GetBoolean()); var edit = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-items", "Columns", "up:2;rename:1:Position;rename:2:Enabled;add-checkbox:2:New enabled;add-combo:3:New role"); Assert.True(edit.GetProperty("success").GetBoolean(), edit.ToString());
            await app.InvokeAsync("od.file.save", xamlPath); var text = await File.ReadAllTextAsync(xamlPath); Assert.Contains("DataGridComboBoxColumn SelectedItemBinding=\"{Binding Role}\" Header=\"Position\"", text, StringComparison.Ordinal); Assert.Contains("DataGridCheckBoxColumn Binding=\"{Binding Active}\" Header=\"Enabled\"", text, StringComparison.Ordinal); Assert.Contains("DataGridTextColumn Header=\"Name\" Binding=\"{Binding Name}\"", text, StringComparison.Ordinal); Assert.Contains("DataGridCheckBoxColumn Header=\"New enabled\"", text, StringComparison.Ordinal); Assert.Contains("DataGridComboBoxColumn Header=\"New role\"", text, StringComparison.Ordinal); Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
        } finally { await app.InvokeAsync("od.close-active-view"); await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, original); }
    }

    /// <summary>The designer's diagnostics minus the software fallback frame warning: a GPU-less runner reports that on
    /// every render, and it says how the frame was drawn, not that the XAML failed to parse or materialise.</summary>
    static IEnumerable<JsonElement> DocumentDiagnostics(JsonElement status)
        => status.GetProperty("diagnostics").EnumerateArray()
            .Where(d => !(d.GetProperty("Message").GetString() ?? "").Contains("software fallback frame", StringComparison.Ordinal));

    [Fact]
    public async Task SnapshotSelection_RemainsResponsiveWhileTheWpfHostRecovers()
    {
        // OpenDevelopAppFixture selects Microsoft WPF on Windows and LibreWPF elsewhere.
        // This journey touches only the protocol snapshot/canvas and normal process lifecycle,
        // so it is deliberately exercised by both hosts.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Snapshot selection">
              <Grid><Button x:Name="owner" Width="120" Height="40" Content="Open" /></Grid>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean()
                    && status.GetProperty("hostAlive").GetBoolean() && status.GetProperty("hostProcessId").GetInt32() > 0;
            }, TimeSpan.FromSeconds(90)), status.ToString());
            var failedProcessId = status.GetProperty("hostProcessId").GetInt32();

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "owner")).GetProperty("success").GetBoolean());
            // Selecting rebuilds the Properties pad, a CPU-bound regeneration of the Xceed PropertyGrid that takes
            // seconds on a slow machine (stack samples of the UI thread during the test showed it, not an RPC wait).
            // Time one selection with the host alive, so the budget below measures only the extra wait for a dead child.
            var healthyWatch = System.Diagnostics.Stopwatch.StartNew();
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "owner")).GetProperty("success").GetBoolean());
            var healthySelect = healthyWatch.Elapsed;
            var terminated = await app.InvokeAsync("od.wpf-designer.terminate-host");
            Assert.True(terminated.GetProperty("success").GetBoolean(), terminated.ToString());
            Assert.Equal(failedProcessId, terminated.GetProperty("oldHostProcessId").GetInt32());

            // Selection is computed from the last accepted DDP tree in the IDE, not by a blocking
            // child hit-test. It must therefore return immediately even while the shared process
            // has been killed and its automatic replacement is still starting.
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var selectedDuringRecovery = await app.InvokeAsync("od.wpf-designer.select", "owner");
            stopwatch.Stop();
            Assert.True(selectedDuringRecovery.GetProperty("success").GetBoolean(), selectedDuringRecovery.ToString());
            // 5 s of slack, not 2: with the host killed the selection can overlap the replacement host starting up (measured 2-3.5 s more
            // than the healthy selection on LibreWPF), while waiting out an RPC timeout is an order of magnitude longer.
            Assert.True(stopwatch.Elapsed < healthySelect + TimeSpan.FromSeconds(5), "Snapshot selection waited for the dead child: " + stopwatch.Elapsed + " (the same selection took " + healthySelect + " with the host alive)");

            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("designerLoaded").GetBoolean()
                    && status.GetProperty("hostAlive").GetBoolean()
                    && status.GetProperty("hostRecoveryCount").GetInt32() > 0
                    && status.GetProperty("hostProcessId").GetInt32() != failedProcessId;
            }, TimeSpan.FromSeconds(30)), status.ToString());
            var geometry = await app.InvokeAsync("od.wpf-designer.surface-geometry");
            Assert.True(geometry.GetProperty("selection").GetProperty("width").GetDouble() > 0, geometry.ToString());
            await app.InvokeAsync("od.close-active-view");
        } finally {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_BindEvent_CreatesTheCodeBehindHandler()
    {
        // The in-process designer's double-click: the XAML attribute is bound and the IDE creates
        // the method in the code-behind. TargetUpdated (an EventHandler<DataTransferEventArgs>) is
        // available through LibreWPF's design model, so this is covered on macOS as well.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var codeBehindPath = xamlPath + ".cs";
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        // Bytes, not text: a text round trip would drop the sample's UTF-8 byte order mark.
        var originalCodeBehind = await File.ReadAllBytesAsync(codeBehindPath);
        try {
            await app.InvokeAsync("od.close-all-document-views");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Event binding">
              <Grid><Button x:Name="owner" Content="Open" /></Grid>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "owner"))
                .GetProperty("success").GetBoolean());
            var binding = await app.InvokeAsync("od.wpf-designer.properties-pad.bind-event", "TargetUpdated");
            Assert.True(binding.GetProperty("success").GetBoolean(), binding.ToString());
            Assert.Equal("owner_TargetUpdated", binding.GetProperty("handler").GetString());

            await app.InvokeAsync("od.file.save", xamlPath);
            var saved = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("TargetUpdated=\"owner_TargetUpdated\"", saved, StringComparison.Ordinal);
            // The code-behind was closed: the method is an unsaved change in its editor, like the binding was.
            Assert.Equal(originalCodeBehind, await File.ReadAllBytesAsync(codeBehindPath));
            await app.InvokeAsync("od.file.save", codeBehindPath);
            var codeBehind = await File.ReadAllTextAsync(codeBehindPath);
            // Saving keeps the file's UTF-8 byte order mark.
            Assert.Equal(originalCodeBehind.Take(3), (await File.ReadAllBytesAsync(codeBehindPath)).Take(3));
            Assert.Contains("private void owner_TargetUpdated(object sender, ", codeBehind, StringComparison.Ordinal);
            Assert.DoesNotContain("global::", codeBehind, StringComparison.Ordinal);

            // Double-clicking the bound event again opens the existing handler; nothing is duplicated.
            // Navigation left the code-behind document active: bring the XAML document back, then its
            // design view.
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            var design = await app.InvokeAsync("od.wpf-designer.activate-design");
            Assert.True(design.GetProperty("success").GetBoolean(), design.ToString());
            JsonElement reselected = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                reselected = await app.InvokeAsync("od.wpf-designer.select", "owner");
                return reselected.GetProperty("success").GetBoolean()
                    && reselected.GetProperty("propertiesPadSelectedName").GetString() == "owner";
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), reselected.ToString());
            var again = await app.InvokeAsync("od.wpf-designer.properties-pad.bind-event", "TargetUpdated");
            Assert.True(again.GetProperty("success").GetBoolean(), again.ToString());
            Assert.Equal("owner_TargetUpdated", again.GetProperty("before").GetString());
            await app.InvokeAsync("od.file.save", codeBehindPath);
            var afterAgain = await File.ReadAllTextAsync(codeBehindPath);
            Assert.Equal(afterAgain.IndexOf("owner_TargetUpdated", StringComparison.Ordinal), afterAgain.LastIndexOf("owner_TargetUpdated", StringComparison.Ordinal));
        } finally {
            await WpfDesignerFixtureCleanup.RestoreAsync(async () => await app.InvokeAsync("od.close-all-document-views"),
                xamlPath, originalXaml, codeBehindPath, originalCodeBehind);
        }
    }

    [Fact]
    public async Task PropertiesPad_BindEvent_UndoAndRedoCoverTheXamlAndTheGeneratedHandler()
    {
        // One designer Undo takes back the event binding AND the empty method the double-click
        // generated, one Redo restores both. A handler the user has since written code in stays.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var codeBehindPath = xamlPath + ".cs";
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        var originalCodeBehind = await File.ReadAllBytesAsync(codeBehindPath);
        var originalCodeBehindText = await File.ReadAllTextAsync(codeBehindPath);
        const string handler = "owner_TargetUpdated";
        try {
            await app.InvokeAsync("od.close-all-document-views");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Event binding undo">
              <Grid><Button x:Name="owner" Content="Open" /></Grid>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "owner")).GetProperty("success").GetBoolean());

            // Binding navigates to the code-behind; the designer has to be brought back before Undo.
            async Task ReturnToDesignerAsync()
            {
                Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
                var design = await app.InvokeAsync("od.wpf-designer.activate-design");
                Assert.True(design.GetProperty("success").GetBoolean(), design.ToString());
            }

            async Task<(string Xaml, string CodeBehind)> SaveBothAsync()
            {
                await app.InvokeAsync("od.file.save", xamlPath);
                await app.InvokeAsync("od.file.save", codeBehindPath);
                return (await File.ReadAllTextAsync(xamlPath), await File.ReadAllTextAsync(codeBehindPath));
            }

            static int Count(string text, string value)
            {
                var count = 0;
                for (var at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + 1, StringComparison.Ordinal))
                    count++;
                return count;
            }

            var binding = await app.InvokeAsync("od.wpf-designer.properties-pad.bind-event", "TargetUpdated");
            Assert.True(binding.GetProperty("success").GetBoolean(), binding.ToString());
            Assert.Equal(handler, binding.GetProperty("handler").GetString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.status")).GetProperty("canUndo").GetBoolean(), "the binding itself must be undoable");
            var bound = await SaveBothAsync();
            Assert.Contains($"TargetUpdated=\"{handler}\"", bound.Xaml, StringComparison.Ordinal);
            Assert.Contains($"private void {handler}(", bound.CodeBehind, StringComparison.Ordinal);

            // One Undo: the attribute and the generated method both go, and the code-behind is
            // exactly what it was before the double-click.
            await ReturnToDesignerAsync();
            Assert.True((await app.InvokeAsync("od.wpf-designer.status")).GetProperty("canUndo").GetBoolean(),
                "returning to the designer from the code-behind must not discard its undo history");
            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            var undone = await SaveBothAsync();
            Assert.DoesNotContain("TargetUpdated=", undone.Xaml, StringComparison.Ordinal);
            Assert.DoesNotContain(handler, undone.CodeBehind, StringComparison.Ordinal);
            Assert.Equal(originalCodeBehindText, undone.CodeBehind);

            // One Redo: both are back, and the method exists once.
            await ReturnToDesignerAsync();
            var redo = await app.InvokeAsync("od.wpf-designer.redo");
            Assert.True(redo.GetProperty("success").GetBoolean(), redo.ToString());
            var redone = await SaveBothAsync();
            Assert.Contains($"TargetUpdated=\"{handler}\"", redone.Xaml, StringComparison.Ordinal);
            Assert.Equal(1, Count(redone.CodeBehind, $"void {handler}("));

            // The user writes in the handler; Undo then removes only the XAML binding.
            var emptyBody = System.Text.RegularExpressions.Regex.Match(redone.CodeBehind,
                @"private void " + handler + @"\([^)]*\)\s*\{\s*\}");
            Assert.True(emptyBody.Success, redone.CodeBehind);
            var replaced = await app.InvokeAsync("od.file.replace-text", codeBehindPath, emptyBody.Value,
                emptyBody.Value.Replace("{", "{ System.Console.WriteLine(\"mine\");", StringComparison.Ordinal));
            Assert.True(replaced.GetProperty("success").GetBoolean(), replaced.ToString());
            await ReturnToDesignerAsync();
            var undoAgain = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undoAgain.GetProperty("success").GetBoolean(), undoAgain.ToString());
            var kept = await SaveBothAsync();
            Assert.DoesNotContain("TargetUpdated=", kept.Xaml, StringComparison.Ordinal);
            Assert.Contains("System.Console.WriteLine(\"mine\");", kept.CodeBehind, StringComparison.Ordinal);
            Assert.Equal(1, Count(kept.CodeBehind, $"void {handler}("));
        } finally {
            await WpfDesignerFixtureCleanup.RestoreAsync(async () => await app.InvokeAsync("od.close-all-document-views"),
                xamlPath, originalXaml, codeBehindPath, originalCodeBehind);
        }
    }

    [Fact]
    public async Task PropertiesPad_ResetProperty_RemovesTheAuthoredXamlValue()
    {
        // Reset must travel through the same visible PropertyGrid descriptor that exposes the
        // user-facing reset command, rather than calling the child's reset RPC directly.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Property reset">
              <Grid><TextBlock x:Name="owner" Text="Authored text" /></Grid>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            JsonElement selected = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                selected = await app.InvokeAsync("od.wpf-designer.select", "owner");
                return selected.GetProperty("success").GetBoolean()
                    && selected.GetProperty("propertiesPadSelectedName").GetString() == "owner";
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), selected.ToString());
            var reset = await app.InvokeAsync("od.wpf-designer.properties-pad.reset", "Text");
            Assert.True(reset.GetProperty("success").GetBoolean(), reset.ToString());
            Assert.Equal("owner", reset.GetProperty("selectedName").GetString());

            var savedResult = await app.InvokeAsync("od.file.save", xamlPath);
            Assert.True(savedResult.GetProperty("success").GetBoolean(), savedResult.ToString());
            var saved = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("x:Name=\"owner\"", saved, StringComparison.Ordinal);
            Assert.DoesNotContain("Text=", saved, StringComparison.Ordinal);
            Assert.DoesNotContain("Authored text", saved, StringComparison.Ordinal);

            // Reset is a regular source-authoritative designer mutation. Undo restores the
            // authored value, and redo removes it again rather than only changing the preview.
            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.False(undo.GetProperty("canUndo").GetBoolean(), undo.ToString());
            Assert.True(undo.GetProperty("canRedo").GetBoolean(), undo.ToString());
            savedResult = await app.InvokeAsync("od.file.save", xamlPath);
            Assert.True(savedResult.GetProperty("success").GetBoolean(), savedResult.ToString());
            saved = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Text=\"Authored text\"", saved, StringComparison.Ordinal);

            var redo = await app.InvokeAsync("od.wpf-designer.redo");
            Assert.True(redo.GetProperty("success").GetBoolean(), redo.ToString());
            Assert.True(redo.GetProperty("canUndo").GetBoolean(), redo.ToString());
            Assert.False(redo.GetProperty("canRedo").GetBoolean(), redo.ToString());
            savedResult = await app.InvokeAsync("od.file.save", xamlPath);
            Assert.True(savedResult.GetProperty("success").GetBoolean(), savedResult.ToString());
            saved = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("x:Name=\"owner\"", saved, StringComparison.Ordinal);
            Assert.DoesNotContain("Text=", saved, StringComparison.Ordinal);
            Assert.DoesNotContain("Authored text", saved, StringComparison.Ordinal);
        } finally {
            await app.InvokeAsync("od.close-active-view");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_BindingOptions_EditDelayModeAndStringFormat()
    {
        // Binding.Delay is an Int32. The visible pad must expose it as an integer editor so a
        // fractional value is rejected instead of being silently rounded on its way to the child.
        // Nested Binding rows have dotted protocol names ("Text.Delay"); this journey also locks
        // that such a row actually commits through the pad's own value binding.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Binding delay">
              <Window.Resources><BooleanToVisibilityConverter x:Key="visible" /></Window.Resources>
              <Grid><TextBox x:Name="owner" Text="{Binding Path=Title}" /></Grid>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            // `designerLoaded` only proves transport acceptance. The canvas must also have no
            // parser/materialisation diagnostics, otherwise the visible design surface can show
            // an error while the edit below still appears to succeed.
            Assert.Empty(DocumentDiagnostics(status));

            JsonElement selected = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                selected = await app.InvokeAsync("od.wpf-designer.select", "owner");
                return selected.GetProperty("success").GetBoolean()
                    && selected.GetProperty("propertiesPadSelectedName").GetString() == "owner";
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), selected.ToString());

            var fractional = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.Delay", "12.5");
            Assert.False(fractional.GetProperty("success").GetBoolean(), fractional.ToString());
            var edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.Delay", "250");
            Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
            // Sibling nested-Binding rows share the dotted protocol-name shape.
            var mode = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.Mode", "OneWay");
            Assert.True(mode.GetProperty("success").GetBoolean(), mode.ToString());
            // A leading-brace format must be escaped as literal text, not emitted as a nested
            // markup extension that would make the Binding unparseable on reload.
            var format = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.StringFormat", "{0:N2}");
            Assert.True(format.GetProperty("success").GetBoolean(), format.ToString());
            // The Converter row offers the in-scope IValueConverter resource keys.
            var converter = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.Converter", "visible");
            Assert.True(converter.GetProperty("success").GetBoolean(), converter.ToString());
            // Native Binding booleans use the same descriptor route as the validation switches;
            // this proves the new safe options are not merely advertised by the child snapshot.
            var isAsync = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.IsAsync", "True");
            Assert.True(isAsync.GetProperty("success").GetBoolean(), isAsync.ToString());

            var savedResult = await app.InvokeAsync("od.file.save", xamlPath);
            Assert.True(savedResult.GetProperty("success").GetBoolean(), savedResult.ToString());
            var saved = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Delay=250", saved, StringComparison.Ordinal);
            Assert.DoesNotContain("12", saved, StringComparison.Ordinal);
            Assert.Matches(@"\{Binding (Path=)?Title\b", saved);
            Assert.Contains("Mode=OneWay", saved, StringComparison.Ordinal);
            Assert.Contains(@"StringFormat=\{0:N2\}", saved, StringComparison.Ordinal);
            Assert.Contains("Converter={StaticResource visible}", saved, StringComparison.Ordinal);
            Assert.Contains("IsAsync=True", saved, StringComparison.Ordinal);
        } finally {
            await app.InvokeAsync("od.close-active-view");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_CompositeBindingOptionsAndChildModeEditThroughTheSelectedRows()
    {
        // This must use the visible PropertyItem, not the child RPC: its protocol name is dotted
        // and indexed while Xceed receives the binding-safe descriptor name. The composite
        // itself uses the ordinary dotted row name and must not be confused with child zero.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Composite binding mode">
              <Grid><TextBlock x:Name="source" Text="source" /><TextBlock x:Name="owner"><TextBlock.Text><MultiBinding><Binding Path="First" /><Binding Path="Last" /></MultiBinding></TextBlock.Text></TextBlock></Grid>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean()
                    && !DocumentDiagnostics(status).Any();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            JsonElement selected = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                selected = await app.InvokeAsync("od.wpf-designer.select", "owner");
                return selected.GetProperty("success").GetBoolean()
                    && selected.GetProperty("propertiesPadSelectedName").GetString() == "owner";
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), selected.ToString());

            // Selection reports before the Xceed grid has necessarily regenerated all rows for
            // its new adapter. Retrying a "not found" probe is safe (no mutation occurred), and
            // keeps this a visible PropertyItem journey rather than a direct child-RPC test.
            JsonElement edited = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.Mode", "OneWay");
                return edited.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), edited.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.UpdateSourceTrigger", "PropertyChanged");
                return edited.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), edited.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.Bindings[0].Mode", "OneWay");
                return edited.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), edited.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.Bindings[0].UpdateSourceTrigger", "PropertyChanged");
                return edited.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), edited.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Text.Bindings[0].ElementName", "source");
                return edited.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), edited.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var saved = await File.ReadAllTextAsync(xamlPath);
            Assert.Matches("<MultiBinding(?=[^>]*Mode=\"OneWay\")(?=[^>]*UpdateSourceTrigger=\"PropertyChanged\")", saved);
            Assert.Matches("<Binding(?=[^>]*Path=\"First\")(?=[^>]*Mode=\"OneWay\")(?=[^>]*UpdateSourceTrigger=\"PropertyChanged\")(?=[^>]*ElementName=\"source\")", saved);
            Assert.Contains("Path=\"Last\"", saved, StringComparison.Ordinal);
        } finally {
            await app.InvokeAsync("od.close-active-view");
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task Clipboard_CopyPasteAndCutThroughTheEditCommands()
    {
        // The in-process designer's Cut/Copy/Paste: a copied Button pastes into the selected panel
        // with a unique name and is selected; Cut removes the element and undoes as one step.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Clipboard">
              <StackPanel x:Name="root">
                <Button x:Name="ok" Content="OK" />
                <StackPanel x:Name="inner"><TextBlock x:Name="label" Text="Label" /></StackPanel>
                <Border x:Name="box"><Button x:Name="boxed" Content="Boxed" /></Border>
              </StackPanel>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "ok")).GetProperty("success").GetBoolean());
            var copied = await app.InvokeAsync("od.wpf-designer.clipboard", "copy");
            Assert.True(copied.GetProperty("success").GetBoolean(), copied.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "inner")).GetProperty("success").GetBoolean());
            var pasted = await app.InvokeAsync("od.wpf-designer.clipboard", "paste");
            Assert.True(pasted.GetProperty("success").GetBoolean(), pasted.ToString());
            Assert.Single(pasted.GetProperty("selectedIds").EnumerateArray());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
			Assert.Matches("<StackPanel x:Name=\"inner\">\\s*<TextBlock x:Name=\"label\"[^>]*/>\\s*<Button x:Name=\"ok1\"", text);

            // Several elements round-trip through the clipboard as separate snippets.
            Assert.True((await app.InvokeAsync("od.wpf-designer.multi-select", "ok,ok1")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.wpf-designer.clipboard", "copy")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "inner")).GetProperty("success").GetBoolean());
            var pastedTwo = await app.InvokeAsync("od.wpf-designer.clipboard", "paste");
            Assert.True(pastedTwo.GetProperty("success").GetBoolean(), pastedTwo.ToString());
            Assert.Equal(2, pastedTwo.GetProperty("selectedIds").GetArrayLength());
            var undoTwo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undoTwo.GetProperty("success").GetBoolean(), undoTwo.ToString());

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "ok")).GetProperty("success").GetBoolean());
            var cut = await app.InvokeAsync("od.wpf-designer.clipboard", "cut");
            Assert.True(cut.GetProperty("success").GetBoolean(), cut.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.DoesNotContain("x:Name=\"ok\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);
            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Equal(text, await File.ReadAllTextAsync(xamlPath));

			// Duplicate is designer-local: it uses the same host copy/paste contract but does not
			// replace the system clipboard or place a selected container inside itself.
			Assert.True((await app.InvokeAsync("od.wpf-designer.select", "ok")).GetProperty("success").GetBoolean());
			var commands = (await app.InvokeAsync("od.wpf-designer.context-commands")).GetProperty("commands");
			Assert.True(commands.EnumerateArray().Single(command => command.GetProperty("command").GetString() == "duplicate").GetProperty("enabled").GetBoolean());
			var duplicate = await app.InvokeAsync("od.wpf-designer.clipboard", "duplicate");
			Assert.True(duplicate.GetProperty("success").GetBoolean(), duplicate.ToString());
			Assert.Single(duplicate.GetProperty("selectedIds").EnumerateArray());
			Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
			Assert.Contains("x:Name=\"ok2\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);
			var undoDuplicate = await app.InvokeAsync("od.wpf-designer.undo");
			Assert.True(undoDuplicate.GetProperty("success").GetBoolean(), undoDuplicate.ToString());
			Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
			Assert.Equal(text, await File.ReadAllTextAsync(xamlPath));

			// Duplicate is not ordinary Paste: it must neither ascend out of a full ContentControl
			// nor accept a selection which has no one common collection parent.
			Assert.True((await app.InvokeAsync("od.wpf-designer.select", "root")).GetProperty("success").GetBoolean());
			commands = (await app.InvokeAsync("od.wpf-designer.context-commands")).GetProperty("commands");
			Assert.False(commands.EnumerateArray().Single(command => command.GetProperty("command").GetString() == "duplicate").GetProperty("enabled").GetBoolean());
			Assert.True((await app.InvokeAsync("od.wpf-designer.select", "boxed")).GetProperty("success").GetBoolean());
			commands = (await app.InvokeAsync("od.wpf-designer.context-commands")).GetProperty("commands");
			Assert.False(commands.EnumerateArray().Single(command => command.GetProperty("command").GetString() == "duplicate").GetProperty("enabled").GetBoolean());
			var beforeRefusedDuplicate = await File.ReadAllTextAsync(xamlPath);
			var refusedDuplicate = await app.InvokeAsync("od.wpf-designer.clipboard", "duplicate");
			Assert.False(refusedDuplicate.GetProperty("success").GetBoolean(), refusedDuplicate.ToString());
			Assert.True((await app.InvokeAsync("od.wpf-designer.multi-select", "ok,label")).GetProperty("success").GetBoolean());
			commands = (await app.InvokeAsync("od.wpf-designer.context-commands")).GetProperty("commands");
			Assert.False(commands.EnumerateArray().Single(command => command.GetProperty("command").GetString() == "duplicate").GetProperty("enabled").GetBoolean());
			Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
			Assert.Equal(beforeRefusedDuplicate, await File.ReadAllTextAsync(xamlPath));
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task Clipboard_PasteHereAnchorsCanvasItemsAtTheContextPoint()
    {
        // Pointer Paste Here uses the real context-menu design coordinate, not the current selected
        // child: its Canvas-local anchor moves a copied group as one while retaining group offsets.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Paste Here">
              <Canvas x:Name="canvas">
                <Button x:Name="first" Canvas.Left="20" Canvas.Top="30" Width="60" Height="30" Content="First" />
                <Button x:Name="second" Canvas.Left="60" Canvas.Top="50" Width="60" Height="30" Content="Second" />
              </Canvas>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.multi-select", "first,second")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.wpf-designer.clipboard", "copy")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "canvas")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.wpf-designer.context-menu-point", 150, 90)).GetProperty("success").GetBoolean());
            var commands = (await app.InvokeAsync("od.wpf-designer.context-commands")).GetProperty("commands");
            Assert.True(commands.EnumerateArray().Single(command => command.GetProperty("command").GetString() == "paste-here").GetProperty("enabled").GetBoolean());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var before = await File.ReadAllTextAsync(xamlPath);

            var pasted = await app.InvokeAsync("od.wpf-designer.clipboard", "paste-here");
            Assert.True(pasted.GetProperty("success").GetBoolean(), pasted.ToString());
            Assert.Equal(2, pasted.GetProperty("selectedIds").GetArrayLength());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            // XamlDom is free to reorder attributes, so assert each persisted element's complete
            // coordinate set rather than serialisation order.
            Assert.Matches("<Button(?=[^>]*x:Name=\"first1\")(?=[^>]*Canvas.Left=\"150(?:\\.0)?\")(?=[^>]*Canvas.Top=\"90(?:\\.0)?\")", text);
            Assert.Matches("<Button(?=[^>]*x:Name=\"second1\")(?=[^>]*Canvas.Left=\"190(?:\\.0)?\")(?=[^>]*Canvas.Top=\"110(?:\\.0)?\")", text);

            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Equal(before, await File.ReadAllTextAsync(xamlPath));
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task Clipboard_PasteHerePlacesIntoTheGridCellUnderTheContextPoint()
    {
        // Over a Grid, Paste Here assigns the measured cell under the context-menu point.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Paste Here Grid">
              <Grid x:Name="grid" Width="300" Height="160" HorizontalAlignment="Left" VerticalAlignment="Top">
                <Grid.RowDefinitions><RowDefinition Height="60"/><RowDefinition Height="*"/></Grid.RowDefinitions>
                <Grid.ColumnDefinitions><ColumnDefinition Width="100"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                <Button x:Name="first" Content="First" />
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "first")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.wpf-designer.clipboard", "copy")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "grid")).GetProperty("success").GetBoolean());
            // Relative to the selected Grid: inside row 1, column 1.
            Assert.True((await app.InvokeAsync("od.wpf-designer.context-menu-point", 200, 100)).GetProperty("success").GetBoolean());
            var commands = (await app.InvokeAsync("od.wpf-designer.context-commands")).GetProperty("commands");
            Assert.True(commands.EnumerateArray().Single(command => command.GetProperty("command").GetString() == "paste-here").GetProperty("enabled").GetBoolean());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var before = await File.ReadAllTextAsync(xamlPath);

            var pasted = await app.InvokeAsync("od.wpf-designer.clipboard", "paste-here");
            Assert.True(pasted.GetProperty("success").GetBoolean(), pasted.ToString());
            Assert.Equal(1, pasted.GetProperty("selectedIds").GetArrayLength());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Matches("<Button(?=[^>]*x:Name=\"first1\")(?=[^>]*Grid.Row=\"1\")(?=[^>]*Grid.Column=\"1\")", text);

            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Equal(before, await File.ReadAllTextAsync(xamlPath));
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task Outline_DropMovesAnElementIntoAnotherContainer()
    {
        // The in-process Outline's drag and drop: a Button dropped into a nested StackPanel after its
        // TextBlock moves there in the source, stays selected, and undoes as one step.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Outline moves">
              <StackPanel>
                <Button x:Name="mover" Content="Mover" />
                <StackPanel x:Name="inner"><TextBlock x:Name="label" Text="Label" /></StackPanel>
              </StackPanel>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var before = await File.ReadAllTextAsync(xamlPath);

            JsonElement moved = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                moved = await app.InvokeAsync("od.wpf-designer.outline-move", "mover", "inner", "label");
                return moved.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(10), initialDelayMs: 50, maxDelayMs: 250), moved.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Matches("x:Name=\"label\"[^<]*/>\\s*<Button x:Name=\"mover\"", text);
            // The moved element stays selected under its new path, on the surface and in the Outline.
            var movedId = moved.GetProperty("movedId").GetString();
            Assert.Equal(movedId, moved.GetProperty("selectedId").GetString());
            Assert.Equal(movedId, moved.GetProperty("outlineSelectedId").GetString());

            // A move the host refuses (into the Button, whose Content is text) is reported as such.
            var refused = await app.InvokeAsync("od.wpf-designer.outline-move", "label", "mover", "");
            Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());

            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Equal(before, await File.ReadAllTextAsync(xamlPath));
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task Outline_MoveClearsStaleParentLayoutProperties()
    {
        // A row dragged out of Grid/Canvas/DockPanel must not carry source-parent layout metadata
        // into an unrelated StackPanel; all three clears and the structural move undo together.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Outline layout cleanup">
              <StackPanel>
                <Grid x:Name="grid"><Button x:Name="fromGrid" Grid.Row="1" Grid.Column="2" Grid.RowSpan="3" Content="Grid" /></Grid>
                <Canvas x:Name="canvas"><Button x:Name="fromCanvas" Canvas.Left="30" Canvas.Top="40" Canvas.Right="50" Canvas.Bottom="60" Content="Canvas" /></Canvas>
                <DockPanel x:Name="dock"><Button x:Name="fromDock" DockPanel.Dock="Right" Content="Dock" /></DockPanel>
                <StackPanel x:Name="sink" />
              </StackPanel>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var before = await File.ReadAllTextAsync(xamlPath);

            foreach (var source in new[] { "fromGrid", "fromCanvas", "fromDock" }) {
                var moved = await app.InvokeAsync("od.wpf-designer.outline-move", source, "sink", "");
                Assert.True(moved.GetProperty("success").GetBoolean(), source + ": " + moved);
            }
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.DoesNotContain("Grid.Row=", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Grid.Column=", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Grid.RowSpan=", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Canvas.Left=", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Canvas.Top=", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Canvas.Right=", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Canvas.Bottom=", text, StringComparison.Ordinal);
            Assert.DoesNotContain("DockPanel.Dock=", text, StringComparison.Ordinal);

            for (var index = 0; index < 3; index++)
                Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Equal(before, await File.ReadAllTextAsync(xamlPath));

        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task Outline_MultiRowMoveUsesOneTransaction()
    {
        // Ctrl-selected Outline rows use the same atomic host move as a canvas multi-selection:
        // their order is retained, the source collection is emptied, and one undo restores both.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Outline multi move">
              <StackPanel>
                <StackPanel x:Name="source"><Button x:Name="first" Content="First" /><Button x:Name="second" Content="Second" /></StackPanel>
                <StackPanel x:Name="sink" Height="100"><TextBlock x:Name="anchor" Text="Anchor" /></StackPanel>
              </StackPanel>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var before = await File.ReadAllTextAsync(xamlPath);

            // Select in the reverse order to prove the drop keeps document/Outline order rather
            // than the order Ctrl-clicks happened.
            var selected = await app.InvokeAsync("od.wpf-designer.multi-select", "second,first");
            Assert.Equal(2, selected.GetProperty("selectedIds").GetArrayLength());
            var moved = await app.InvokeAsync("od.wpf-designer.outline-move", "second,first", "sink", "anchor");
            Assert.True(moved.GetProperty("success").GetBoolean(), moved.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Matches("x:Name=\"anchor\"[^<]*/>\\s*<Button x:Name=\"first\"[^<]*/>\\s*<Button x:Name=\"second\"", text);

            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Equal(before, await File.ReadAllTextAsync(xamlPath));

            var nested = await app.InvokeAsync("od.wpf-designer.outline-move", "source,first", "sink", "anchor");
            Assert.True(nested.GetProperty("success").GetBoolean(), nested.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            text = await File.ReadAllTextAsync(xamlPath);
            Assert.Matches("x:Name=\"anchor\"[^<]*/>\\s*<StackPanel x:Name=\"source\"", text);
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(text, "x:Name=\"first\"").Count);
            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Equal(before, await File.ReadAllTextAsync(xamlPath));

        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task Outline_CtrlDropCopiesAnElementIntoAnotherContainer()
    {
        // Ctrl-drag keeps the source, inserts its uniquely-named clone at the exact outline rail,
        // selects that clone, and has one undo step. DevFlow uses the same Outline event route as a
        // pointer Ctrl-drop after the pointer has resolved its target geometry.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Outline copies">
              <StackPanel>
                <Button x:Name="copySource" Content="Copy source" />
                <StackPanel x:Name="inner"><TextBlock x:Name="label" Text="Label" /></StackPanel>
              </StackPanel>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var before = await File.ReadAllTextAsync(xamlPath);

            JsonElement copied = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                copied = await app.InvokeAsync("od.wpf-designer.outline-copy", "copySource", "inner", "label");
                return copied.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(10), initialDelayMs: 50, maxDelayMs: 250), copied.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("<Button x:Name=\"copySource\" Content=\"Copy source\" />", text);
            Assert.Matches("x:Name=\"label\"[^<]*/>\\s*<Button x:Name=\"copySource1\"", text);
            var createdId = copied.GetProperty("createdIds").EnumerateArray().Single().GetString();
            Assert.Equal(createdId, copied.GetProperty("selectedId").GetString());
            Assert.Equal(createdId, copied.GetProperty("outlineSelectedId").GetString());

            // Ctrl-drop refuses a non-container destination and does not create a second clone.
            var refused = await app.InvokeAsync("od.wpf-designer.outline-copy", "label", "copySource", "");
            Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());

            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Equal(before, await File.ReadAllTextAsync(xamlPath));
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task Outline_HiddenAndLockedTogglesWriteDesignTimeAttributes()
    {
        // The in-process Outline's eye and lock toggles: d:IsHidden takes the element off the
        // surface, d:IsLocked makes the surface skip it; both stay in the Outline.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Outline flags">
              <Grid><Button x:Name="flagged" Content="Flagged" /></Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());

            // The Outline is refreshed just after the designer reports loaded; a missing row is a
            // no-op failure, so retry until this document's row is there.
            JsonElement locked = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                locked = await app.InvokeAsync("od.wpf-designer.outline-toggle", "flagged", "Locked");
                return locked.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(10), initialDelayMs: 50, maxDelayMs: 250), locked.ToString());
            Assert.True(locked.GetProperty("locked").GetBoolean(), locked.ToString());
            // Each toggle follows the IDE's source update of the previous edit; the canvas waits for an
            // in-flight update before taking its next base version, so no retry is needed here.
            async Task<JsonElement> Toggle(string flag)
            {
                var result = await app.InvokeAsync("od.wpf-designer.outline-toggle", "flagged", flag);
                Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
                return result;
            }
            var hidden = await Toggle("Hidden");
            Assert.True(hidden.GetProperty("hidden").GetBoolean(), hidden.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("IsLocked=\"True\"", text, StringComparison.Ordinal);
            Assert.Contains("IsHidden=\"True\"", text, StringComparison.Ordinal);

            var unlocked = await Toggle("Locked");
            Assert.False(unlocked.GetProperty("locked").GetBoolean(), unlocked.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.DoesNotContain("IsLocked", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_BrushEditorWritesAGradientAndNoBrush()
    {
        // Visual Studio's brush editor: a solid Background becomes a linear gradient, then "No brush"
        // ({x:Null}); each commit is one undo step.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Brushes">
              <Grid>
                <Grid.Resources><SolidColorBrush x:Key="Accent" Color="Orange" /></Grid.Resources>
                <Button x:Name="painted" Background="Red" Content="Painted" />
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
            JsonElement selected = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                selected = await app.InvokeAsync("od.wpf-designer.select", "painted");
                return selected.GetProperty("success").GetBoolean()
                    && selected.GetProperty("propertiesPadSelectedName").GetString() == "painted";
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), selected.ToString());

            // The pad realizes the row's editor shortly after a selection; until then the action
            // finds no button and changes nothing, so retry until it runs.
            async Task<JsonElement> EditBrush(string script)
            {
                JsonElement result = default;
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    result = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-brush", "Background", script);
                    return result.GetProperty("success").GetBoolean();
                }, TimeSpan.FromSeconds(10), initialDelayMs: 50, maxDelayMs: 250), result.ToString());
                return result;
            }
            var gradient = await EditBrush("kind:LinearGradient;select:1;color:#FF0000FF");
            Assert.True(gradient.GetProperty("committed").GetBoolean(), gradient.ToString());
            Assert.Equal("Solid", gradient.GetProperty("before").GetProperty("Kind").GetString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var text = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("<LinearGradientBrush", text, StringComparison.Ordinal);
            Assert.Contains("Color=\"#FF0000FF\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Background=\"Red\"", text, StringComparison.Ordinal);

            // The rebuilt row now opens the editor on the gradient; cancel commits nothing.
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "painted")).GetProperty("success").GetBoolean());
            var cancelled = await EditBrush("reverse;cancel");
            Assert.True(cancelled.GetProperty("success").GetBoolean(), cancelled.ToString());
            Assert.False(cancelled.GetProperty("committed").GetBoolean());
            Assert.Equal("LinearGradient", cancelled.GetProperty("before").GetProperty("Kind").GetString());

            var none = await EditBrush("kind:Null");
            Assert.True(none.GetProperty("success").GetBoolean(), none.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Contains("Background=\"{x:Null}\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Equal(text, await File.ReadAllTextAsync(xamlPath));

            // A click on the brush of a row opens the editor below the rows, over the pad's whole width; another click closes it.
            async Task<JsonElement> AreaAsync(string property, string script, Func<JsonElement, bool> matches)
            {
                var area = await app.InvokeAsync("od.property-pad.brush-area", property, script);
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    if (matches(area)) return true;
                    area = await app.InvokeAsync("od.property-pad.brush-area");
                    return matches(area);
                }, TimeSpan.FromSeconds(15)), area.ToString());
                return area;
            }
            var opened = await AreaAsync("Background", "", area => area.GetProperty("open").GetString() == "Background" && area.GetProperty("kind").GetString() == "LinearGradient");
            Assert.True(opened.GetProperty("shown").GetBoolean() && opened.GetProperty("width").GetDouble() > opened.GetProperty("padWidth").GetDouble() * 0.8, opened.ToString());
            Assert.Equal(5, opened.GetProperty("tabs").GetArrayLength());
            // The mark of the row says that the element has a brush of its own.
            Assert.True(opened.GetProperty("isSet").GetBoolean(), opened.ToString());

            // Each change goes to the page at once. The editor stays as it is, with its stop.
            await AreaAsync("", "select:1", area => area.GetProperty("selectedStop").GetInt32() == 1);
            var changed = await AreaAsync("", "color:#FF00FF00", area => area.GetProperty("color").GetString() == "#FF00FF00");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                await app.InvokeAsync("od.file.save", xamlPath);
                return (text = await File.ReadAllTextAsync(xamlPath)).Contains("Color=\"#FF00FF00\"", StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(15)), text);
            changed = await app.InvokeAsync("od.property-pad.brush-area");
            Assert.Equal(("#FF00FF00", 1), (changed.GetProperty("color").GetString(), changed.GetProperty("selectedStop").GetInt32()));
            await AreaAsync("Background", "", area => area.GetProperty("open").ValueKind == JsonValueKind.Null);

            // The resources tab references an in-scope Brush resource.
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "painted")).GetProperty("success").GetBoolean());
            var resource = await EditBrush("resource:Accent");
            Assert.True(resource.GetProperty("success").GetBoolean(), resource.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Contains("Background=\"{StaticResource Accent}\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            // ... and a system brush, as a DynamicResource that follows the theme.
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "painted")).GetProperty("success").GetBoolean());
            var system = await EditBrush("system:HighlightBrushKey");
            Assert.True(system.GetProperty("committed").GetBoolean(), system.ToString());
            Assert.Equal("Resource", system.GetProperty("before").GetProperty("Kind").GetString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Contains("Background=\"{DynamicResource {x:Static SystemColors.HighlightBrushKey}}\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);
            // The rebuilt row describes it back as a system brush.
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "painted")).GetProperty("success").GetBoolean());
            var reopened = await EditBrush("cancel");
            Assert.Equal("System", reopened.GetProperty("before").GetProperty("Kind").GetString());
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_ImageSourcePickerOffersProjectImages()
    {
        // Visual Studio's Image.Source drop-down: the project's images, relative to the XAML file.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var imageFolder = Path.Combine(sample, "OdPickerImages");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            Directory.CreateDirectory(imageFolder);
            // A 1x1 PNG.
            await File.WriteAllBytesAsync(Path.Combine(imageFolder, "dot.png"), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Images">
              <Grid>
                <Image x:Name="picture" Width="32" Height="32" />
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            JsonElement picked = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                await app.InvokeAsync("od.wpf-designer.select", "picture");
                picked = await app.InvokeAsync("od.wpf-designer.properties-pad.pick-image", "Source", "");
                return picked.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), picked.ToString());
            Assert.Contains("OdPickerImages/dot.png", picked.GetProperty("items").EnumerateArray().Select(item => item.GetString()));

            picked = await app.InvokeAsync("od.wpf-designer.properties-pad.pick-image", "Source", "OdPickerImages/dot.png");
            Assert.True(picked.GetProperty("success").GetBoolean(), picked.ToString());
            // The pick returns only once the designer host accepted the edit; saving before that lost it on slow CI runners.
            Assert.True(picked.GetProperty("accepted").GetBoolean(), picked.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(await File.ReadAllTextAsync(xamlPath), "<Image(?=[^>]*x:Name=\"picture\")(?=[^>]*Source=\"OdPickerImages/dot.png\")"), picked.ToString());
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
            if (Directory.Exists(imageFolder))
                Directory.Delete(imageFolder, recursive: true);
        }
    }

    [Fact]
    public async Task PropertiesPad_OffersTheNamedValuesOfAFontWeightAndANullableBoolean()
    {
        var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Named values">
              <Grid>
                <CheckBox x:Name="check" Content="Check" />
                <TextBlock x:Name="text" Text="Text" VerticalAlignment="Bottom" />
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            // The rows get their editors only in a visible pad.
            await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
            foreach (var (property, value, count) in new[] { ("FontWeight", "Bold", 9), ("IsChecked", "True", 2), ("Cursor", "Hand", 20) }) {
                JsonElement picked = default;
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    await app.InvokeAsync("od.wpf-designer.select", "check");
                    picked = await app.InvokeAsync("od.wpf-designer.properties-pad.suggestions", property, "");
                    return picked.GetProperty("success").GetBoolean();
                }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), picked.ToString());
                Assert.True(picked.GetProperty("items").GetArrayLength() >= count, picked.ToString());
                picked = await app.InvokeAsync("od.wpf-designer.properties-pad.suggestions", property, value);
                Assert.True(picked.GetProperty("success").GetBoolean(), picked.ToString());
            }
            // Each font entry is written in itself: a weight in bold, a family in its own face.
            JsonElement font = default;
            async Task<JsonElement> PickAsync(string property, string value, string element = "check")
            {
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    await app.InvokeAsync("od.wpf-designer.select", element);
                    font = await app.InvokeAsync("od.wpf-designer.properties-pad.suggestions", property, value);
                    return font.GetProperty("success").GetBoolean();
                }, TimeSpan.FromSeconds(30), initialDelayMs: 50, maxDelayMs: 250), font.ToString());
                return font;
            }
            Assert.Contains("|Light|", (await PickAsync("FontWeight", "Light")).GetProperty("preview").GetString());
            Assert.Contains("|Italic|", (await PickAsync("FontStyle", "Italic")).GetProperty("preview").GetString());
            var family = (await PickAsync("FontFamily", "")).GetProperty("items")[0].GetString()!;
            Assert.StartsWith(family + "|", (await PickAsync("FontFamily", family)).GetProperty("preview").GetString());
            // A decoration is drawn on its entry, and afterwards on the closed row.
            Assert.EndsWith("|Strikethrough", (await PickAsync("TextDecorations", "Strikethrough", "text")).GetProperty("preview").GetString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                font = await PickAsync("TextDecorations", "", "text");
                return font.GetProperty("row").GetString() == "Strikethrough";
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), font.ToString());
            // Text that is not in the list is still taken.
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                await app.InvokeAsync("od.wpf-designer.select", "check");
                return (await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "FontWeight", "450")).GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250));
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var saved = await File.ReadAllTextAsync(xamlPath);
            foreach (var attribute in new[] { $"FontFamily=\"{family}\"", "FontStyle=\"Italic\"", "FontWeight=\"450\"", "IsChecked=\"True\"", "Cursor=\"Hand\"", "TextDecorations=\"Strikethrough\"" })
                Assert.Contains(attribute, saved, StringComparison.Ordinal);
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_EditsEachSideOfAMarginAndEachCornerOfABorder()
    {
        var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Boxes">
              <Grid>
                <Border x:Name="card" Margin="8,4" CornerRadius="6" />
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            // The rows get their editors only in a visible pad.
            await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");
            async Task<JsonElement> BoxesAsync(string property, string values, string wait = "True")
            {
                JsonElement result = default;
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    await app.InvokeAsync("od.wpf-designer.select", "card");
                    result = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-boxes", property, values, wait);
                    return result.GetProperty("success").GetBoolean();
                }, TimeSpan.FromSeconds(30), initialDelayMs: 50, maxDelayMs: 250), result.ToString());
                return result;
            }
            static string[] Before(JsonElement result) => result.GetProperty("before").EnumerateArray().Select(box => box.GetString()!).ToArray();
            static double[][] Bounds(JsonElement result) => result.GetProperty("bounds").EnumerateArray()
                .Select(box => box.EnumerateArray().Select(number => number.GetDouble()).ToArray()).ToArray();

            var margin = await BoxesAsync("Margin", "");
            Assert.Equal(new[] { "8", "4", "8", "4" }, Before(margin));
            // Left, top, right and bottom stand around the diagram, also below the name of the row, and wide enough for a number with a fraction.
            var sides = Bounds(margin);
            Assert.True(sides.All(box => box[2] > 40 && box[3] > 10 && box[0] + box[2] <= margin.GetProperty("width").GetDouble() + 0.5
                && box[1] + box[3] <= margin.GetProperty("height").GetDouble() + 0.5), margin.ToString());
            Assert.True(sides[0][0] + sides[0][2] <= sides[1][0] + 0.5 && sides[1][0] + sides[1][2] <= sides[2][0] + 0.5
                && sides[1][1] + sides[1][3] <= sides[0][1] && sides[0][1] + sides[0][3] <= sides[3][1], margin.ToString());
            await BoxesAsync("Margin", "1|2|3|4");
            // The commit replaces the row, which shows the new value.
            margin = await BoxesAsync("Margin", "");
            Assert.Equal(new[] { "1", "2", "3", "4" }, Before(margin));
            // A box takes the text of a whole value.
            await BoxesAsync("Margin", "5,6|2|3|4");
            Assert.Equal(new[] { "5", "6", "5", "6" }, Before(await BoxesAsync("Margin", "")));
            await BoxesAsync("Margin", "1,2,3,4|6|5|6");

            // The row shows the value sent last also while the host has not answered yet.
            foreach (var side in new[] { "11", "12", "13", "14", "1" }) {
                await BoxesAsync("Margin", side + "|2|3|4", "False");
                Assert.Equal(new[] { side, "2", "3", "4" }, Before(await BoxesAsync("Margin", "")));
            }

            Assert.Equal(new[] { "6", "6", "6", "6" }, Before(await BoxesAsync("CornerRadius", "")));
            await BoxesAsync("CornerRadius", "10|10|0|2");
            // The text of the row still works.
            Assert.True((await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Padding", "5")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var saved = await File.ReadAllTextAsync(xamlPath);
            foreach (var attribute in new[] { "Margin=\"1,2,3,4\"", "CornerRadius=\"10,10,0,2\"", "Padding=\"5" })
                Assert.Contains(attribute, saved, StringComparison.Ordinal);
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_EditsTheRowsAndColumnsOfAGrid()
    {
        var xamlPath = Path.Combine(Path.GetDirectoryName(SampleSolutionPath)!, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="260" Title="Rows">
              <Grid x:Name="layout">
                <Grid.RowDefinitions>
                  <RowDefinition Height="40" />
                  <RowDefinition MinHeight="12" />
                </Grid.RowDefinitions>
                <TextBlock x:Name="text" Grid.Row="1" Text="Text" />
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.PropertyPad");

            JsonElement row = default;
            // Waits until the row shows the text of the last edit, then makes the next one.
            async Task EditAsync(string property, string shown, string operation = "", int index = -1, string value = "")
            {
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    await app.InvokeAsync("od.wpf-designer.select", "layout");
                    row = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-grid-tracks", property);
                    return row.GetProperty("success").GetBoolean() && row.GetProperty("text").GetString() == shown;
                }, TimeSpan.FromSeconds(20), initialDelayMs: 50, maxDelayMs: 250), row.ToString());
                if (operation.Length == 0) return;
                row = await app.InvokeAsync("od.wpf-designer.properties-pad.edit-grid-tracks", property, operation, index, value);
                Assert.True(row.GetProperty("success").GetBoolean(), row.ToString());
            }

            await EditAsync("RowDefinitions", "40, *", "insert", 0);
            Assert.Equal("40", row.GetProperty("lines")[0].GetProperty("size").GetString());
            Assert.True(row.GetProperty("lines")[0].GetProperty("width").GetDouble() > 20, row.ToString());
            await EditAsync("RowDefinitions", "40, *, *", "unit", 1, "Auto");
            await EditAsync("RowDefinitions", "40, Auto, *", "number", 2, "3");
            await EditAsync("RowDefinitions", "40, Auto, 3*", "delete", 0);
            // One undo brings back the row and the cell of the text.
            await EditAsync("RowDefinitions", "Auto, 3*", "delete", 0);
            await EditAsync("RowDefinitions", "3*");
            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            await EditAsync("RowDefinitions", "Auto, 3*");
            await EditAsync("ColumnDefinitions", "", "insert");
            await EditAsync("ColumnDefinitions", "*", "text", -1, "2*, 90");
            await EditAsync("ColumnDefinitions", "2*, 90");

            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            var grid = System.Xml.Linq.XDocument.Load(xamlPath).Root!.Elements().Single();
            string[] Lengths(string definitions, string length) => grid.Elements().Single(element => element.Name.LocalName == "Grid." + definitions)
                .Elements().Select(element => (string?)element.Attribute(length) ?? "").ToArray();
            Assert.Equal(new[] { "Auto", "3*" }, Lengths("RowDefinitions", "Height"));
            // The row that stayed kept its other setting, and the text is still in it.
            Assert.Equal(new[] { "", "12" }, Lengths("RowDefinitions", "MinHeight"));
            Assert.Equal(new[] { "2*", "90" }, Lengths("ColumnDefinitions", "Width"));
            Assert.Equal("1", (string?)grid.Elements().Single(element => element.Name.LocalName == "TextBlock").Attribute("Grid.Row"));
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task PropertiesPad_EditsAndResetsTheParentGridsAttachedRow()
    {
        // The in-process Properties pad lists the parent panel's attached layout properties.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllBytesAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Attached rows">
              <Grid>
                <Grid.ColumnDefinitions><ColumnDefinition /><ColumnDefinition /></Grid.ColumnDefinitions>
                <Button x:Name="cell" Content="Cell" />
              </Grid>
            </Window>
            """);
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            JsonElement selected = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                selected = await app.InvokeAsync("od.wpf-designer.select", "cell");
                return selected.GetProperty("success").GetBoolean()
                    && selected.GetProperty("propertiesPadSelectedName").GetString() == "cell";
            }, TimeSpan.FromSeconds(15), initialDelayMs: 50, maxDelayMs: 250), selected.ToString());

            var edited = await app.InvokeAsync("od.wpf-designer.properties-pad.edit", "Grid.Column", "1");
            Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.Contains("Grid.Column=\"1\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            var reset = await app.InvokeAsync("od.wpf-designer.properties-pad.reset", "Grid.Column");
            Assert.True(reset.GetProperty("success").GetBoolean(), reset.ToString());
            Assert.True((await app.InvokeAsync("od.file.save", xamlPath)).GetProperty("success").GetBoolean());
            Assert.DoesNotContain("Grid.Column=", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);
        } finally {
            await app.InvokeAsync("od.close-all-document-views");
            await File.WriteAllBytesAsync(xamlPath, originalXaml);
        }
    }

    [Fact]
    public async Task Toolbar_SnappingControls_DriveTheDragSettingsAndPersist()
    {
        // The in-process WPF designer's zoom bar offered raster placement (with a width) and
        // snapline placement. Here both are on at first, with a raster of 8. The out-of-process
        // toolbar must expose the same controls, and they must change the drag settings the
        // canvas controller actually uses, keep the visible gridlines on the same raster, and
        // persist for the next designer.
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        async Task<JsonElement> OpenAsync()
        {
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            // The toolbar belongs to the design view; a previous journey can leave the XAML
            // source view of the same document active, and od.designer-canvas.* reads the active view.
            var design = await app.InvokeAsync("od.wpf-designer.activate-design");
            Assert.True(design.GetProperty("success").GetBoolean(), design.ToString());
            return status;
        }
        try {
            // Start from no open documents: a design view left by another journey would be
            // reported instead of ours and would keep the settings it was created with.
            await app.InvokeAsync("od.close-all-document-views");
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            var status = await OpenAsync();
            Assert.True(status.GetProperty("snapToGrid").GetBoolean(), status.ToString());
            Assert.True(status.GetProperty("snapToGuides").GetBoolean(), status.ToString());
            Assert.Equal(8, status.GetProperty("gridCellSize").GetDouble());
            var canvas = await app.InvokeAsync("od.designer-canvas.status");
            Assert.Contains("Snapping", canvas.GetProperty("toolbarItems").EnumerateArray().Select(item => item.GetString()));
            Assert.True(canvas.GetProperty("snapToGridChecked").GetBoolean(), canvas.ToString());
            Assert.True(canvas.GetProperty("snapToGuidesChecked").GetBoolean(), canvas.ToString());
            Assert.Equal(8, canvas.GetProperty("rasterWidth").GetInt32());

            var snapping = await app.InvokeAsync("od.designer-canvas.snapping", true, 10, false);
            Assert.True(snapping.GetProperty("success").GetBoolean(), snapping.ToString());
            status = await app.InvokeAsync("od.wpf-designer.status");
            Assert.True(status.GetProperty("snapToGrid").GetBoolean(), status.ToString());
            Assert.False(status.GetProperty("snapToGuides").GetBoolean(), status.ToString());
            Assert.Equal(10, status.GetProperty("gridCellSize").GetDouble());
            // The gridlines mark the positions a raster drag snaps to.
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await app.InvokeAsync("od.designer-canvas.status")).GetProperty("gridlineCellSize").GetDouble() == 10,
                TimeSpan.FromSeconds(5)));

            // A resize snaps the edges it drags, and the raster is shown until the user lets go.
            Assert.True(canvas.GetProperty("gridChecked").GetBoolean(), canvas.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "PrimaryButton")).GetProperty("success").GetBoolean());
            JsonElement held = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                held = await app.InvokeAsync("od.design-canvas.resize", "se", 13, 14, false);
                return held.GetProperty("accepted").GetBoolean();
            }, TimeSpan.FromSeconds(10)), held.ToString());
            Assert.True(held.GetProperty("rasterShown").GetBoolean(), held.ToString());
            Assert.True(held.GetProperty("right").GetDouble() % 10 < 0.01 && held.GetProperty("bottom").GetDouble() % 10 < 0.01, held.ToString());
            held = await app.InvokeAsync("od.design-canvas.resize", "se", 0, 0, true);
            Assert.False(held.GetProperty("rasterShown").GetBoolean(), held.ToString());

            // A newly opened designer starts from the persisted choice.
            await app.InvokeAsync("od.close-all-document-views");
            status = await OpenAsync();
            Assert.True(status.GetProperty("snapToGrid").GetBoolean(), status.ToString());
            Assert.False(status.GetProperty("snapToGuides").GetBoolean(), status.ToString());
            Assert.Equal(10, status.GetProperty("gridCellSize").GetDouble());
            canvas = await app.InvokeAsync("od.designer-canvas.status");
            Assert.True(canvas.GetProperty("snapToGridChecked").GetBoolean(), canvas.ToString());
            Assert.Equal(10, canvas.GetProperty("rasterWidth").GetInt32());
        } finally {
            // Restore the defaults for the journeys that follow.
            await app.InvokeAsync("od.designer-canvas.snapping", true, 8, true);
            await app.InvokeAsync("od.close-active-view");
        }
    }

}

/// <summary>
/// Inline editing through the designer's overlay affordances (the "Type Here" hotspot, the ContextMenu tray). Runs in
/// the MicrosoftWpf cell only. These six were once skipped off Windows by an early <c>return</c> (green, nothing run);
/// run for real in the LibreWpf cell on macOS they all fail: the native press is delivered (<c>od.pointer-events</c>
/// shows it at the reported point) but lands on the design <c>Image</c>, not on the overlay, so no editor opens. The
/// double-click inline edit of a menu item drawn in the frame itself works there (first stage of the first test). Not
/// investigated further: a LibreWPF hit-testing gap, to be fixed in the product and then given a LibreWpf subclass.
/// </summary>
public abstract class WpfStripOverlayEditingTestsBase(OpenDevelopAppFixture fixture) : WpfCellTestsBase(fixture)
{
    [Fact]
    public async Task MenuItem_DoubleClick_InlineEditsHeader_AndUndoRestoresIt()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Strip edit">
              <DockPanel>
                <Menu DockPanel.Dock="Top"><MenuItem x:Name="fileItem" Header="File" /></Menu>
                <Button x:Name="owner" Content="Open">
                  <Button.ContextMenu><ContextMenu x:Name="actions"><MenuItem x:Name="rename" Header="Rename" /></ContextMenu></Button.ContextMenu>
                </Button>
                <ToolBarTray DockPanel.Dock="Top"><ToolBar><Button x:Name="toolButton" Content="Run" /></ToolBar></ToolBarTray>
                <StatusBar DockPanel.Dock="Bottom"><StatusBarItem x:Name="statusItem" Content="Ready" /></StatusBar>
              </DockPanel>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());

            // A native double-click is occasionally swallowed (the other gesture tests retry for the same reason):
            // reactivate the window, re-read the item's position and try again.
            JsonElement editor = default;
            var editing = false;
            for (var attempt = 1; attempt <= 3 && !editing; attempt++) {
                var bounds = await app.InvokeAsync("od.wpf-designer.query-element-screen-bounds", "fileItem");
                Assert.True(bounds.GetProperty("success").GetBoolean(), bounds.ToString());
                var x = bounds.GetProperty("centerX").GetDouble();
                var y = bounds.GetProperty("centerY").GetDouble();
                await app.InvokeAsync("od.activate");
                Assert.True((await app.ClickPointerAsync(x, y, clickCount: 2)).GetProperty("ok").GetBoolean());
                editing = await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                    return editor.GetProperty("editing").GetBoolean()
                        && editor.GetProperty("visible").GetBoolean()
                        && editor.GetProperty("focused").GetBoolean();
                }, TimeSpan.FromSeconds(6));
            }
            Assert.True(editing, "The inline editor did not open after three double-clicks on the File menu item: " + editor);
            Assert.Equal("Header", editor.GetProperty("propertyName").GetString());
            Assert.Equal("File", editor.GetProperty("text").GetString());

            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Project", false))
                .GetProperty("success").GetBoolean());
            status = await app.InvokeAsync("od.wpf-designer.status");
            Assert.True(status.GetProperty("canUndo").GetBoolean(), status.ToString());
            Assert.False(status.GetProperty("canRedo").GetBoolean(), status.ToString());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.Contains("Header=\"Project\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            var undo = await app.InvokeAsync("od.wpf-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            status = await app.InvokeAsync("od.wpf-designer.status");
            Assert.True(status.GetProperty("canRedo").GetBoolean(), status.ToString());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.Contains("Header=\"File\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "actions"))
                .GetProperty("success").GetBoolean());
            JsonElement tray = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                tray = await app.InvokeAsync("od.wpf-designer.context-menu-tray-status");
                // 2, not 1: the real "rename" item plus the trailing "Type Here" insertion slot
                // (see MenuItem_TypeHere_ClicksAddNewSiblings_AndUndoRemovesThem below).
                return tray.GetProperty("visible").GetBoolean()
                    && tray.GetProperty("items").GetArrayLength() == 2;
            }, TimeSpan.FromSeconds(10)), tray.ToString());
            var trayItem = tray.GetProperty("items")[0];
            Assert.True((await app.ClickPointerAsync(trayItem.GetProperty("centerX").GetDouble(),
                trayItem.GetProperty("centerY").GetDouble(), clickCount: 2)).GetProperty("ok").GetBoolean());

            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                return editor.GetProperty("editing").GetBoolean()
                    && editor.GetProperty("focused").GetBoolean()
                    && editor.GetProperty("propertyName").GetString() == "Header";
            }, TimeSpan.FromSeconds(10)), editor.ToString());
            Assert.Equal("Rename", editor.GetProperty("text").GetString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Delete", false))
                .GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.Contains("Header=\"Delete\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);
            await app.InvokeAsync("od.close-active-view");
        } finally {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    /// <summary>Mirrors WinForms' own
    /// <c>FormsMenuEditingTests.PopupTypeHere_Click_CreateItem_AndUndoRemovesIt</c>: click the
    /// trailing "Type Here" insertion slot (the ContextMenu tray's own, and the top-level Menu's
    /// on-canvas hotspot), type a new sibling's Header, commit, and confirm undo removes it again.
    /// Also exercises the commit-via-Enter re-arm (typing two items back-to-back with no re-click
    /// between them) on the ContextMenu tray, matching CommitTypeHere's own re-arm behavior.</summary>
    [Fact]
    public async Task MenuItem_TypeHere_ClicksAddNewSiblings_AndUndoRemovesThem()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Type Here">
              <DockPanel>
                <Menu x:Name="mainMenu" DockPanel.Dock="Top"><MenuItem x:Name="fileItem" Header="File" /></Menu>
                <Button x:Name="owner" Content="Open">
                  <Button.ContextMenu><ContextMenu x:Name="actions"><MenuItem x:Name="rename" Header="Rename" /></ContextMenu></Button.ContextMenu>
                </Button>
              </DockPanel>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            await app.InvokeAsync("od.activate");

            // --- ContextMenu tray: add two sibling MenuItems back-to-back via commit-on-Enter re-arm ---
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "actions")).GetProperty("success").GetBoolean());
            JsonElement tray = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                tray = await app.InvokeAsync("od.wpf-designer.context-menu-tray-status");
                return tray.GetProperty("visible").GetBoolean() && tray.GetProperty("items").GetArrayLength() == 2;
            }, TimeSpan.FromSeconds(10)), tray.ToString());
            var typeHere = tray.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("elementId").GetString() == "@type-here");
            await app.InvokeAsync("od.pointer-events", true);
            Assert.True((await app.ClickPointerAsync(typeHere.GetProperty("centerX").GetDouble(),
                typeHere.GetProperty("centerY").GetDouble())).GetProperty("ok").GetBoolean());

            JsonElement editor = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                return editor.GetProperty("editing").GetBoolean() && editor.GetProperty("focused").GetBoolean();
            }, TimeSpan.FromSeconds(10)), editor + "\ntypeHere=" + typeHere + "\ntray=" + tray + "\nmouseDowns=" + await app.InvokeAsync("od.pointer-events", false));
            // The editor must open ON the "Type Here" slot it was clicked at, not jump to the
            // design surface's own origin - a real regression once caught only functionally (typed
            // text still landed correctly) while visually landing at the top of the surface.
            AssertNear(typeHere.GetProperty("centerX").GetDouble(), editor.GetProperty("screenCenterX").GetDouble());
            AssertNear(typeHere.GetProperty("centerY").GetDouble(), editor.GetProperty("screenCenterY").GetDouble());
            // Commit via Enter (cancel: false), which re-arms the same slot for another item.
            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Delete", false))
                .GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.Contains("Header=\"Delete\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                return editor.GetProperty("editing").GetBoolean() && editor.GetProperty("focused").GetBoolean();
            }, TimeSpan.FromSeconds(10)), editor.ToString());
            // Re-armed via Enter with no re-click - re-query the tray for its now-rebuilt trailing
            // slot and assert the auto-reopened editor followed it there too.
            var rearmedTray = await app.InvokeAsync("od.wpf-designer.context-menu-tray-status");
            var rearmedTypeHere = rearmedTray.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("elementId").GetString() == "@type-here");
            AssertNear(rearmedTypeHere.GetProperty("centerX").GetDouble(), editor.GetProperty("screenCenterX").GetDouble());
            AssertNear(rearmedTypeHere.GetProperty("centerY").GetDouble(), editor.GetProperty("screenCenterY").GetDouble());
            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Cut", false))
                .GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            var afterBothAdds = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Header=\"Rename\"", afterBothAdds, StringComparison.Ordinal);
            Assert.Contains("Header=\"Delete\"", afterBothAdds, StringComparison.Ordinal);
            Assert.Contains("Header=\"Cut\"", afterBothAdds, StringComparison.Ordinal);

            // Undo twice removes both newly-added items, restoring the original single "Rename".
            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            var afterUndo = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Header=\"Rename\"", afterUndo, StringComparison.Ordinal);
            Assert.DoesNotContain("Header=\"Delete\"", afterUndo, StringComparison.Ordinal);
            Assert.DoesNotContain("Header=\"Cut\"", afterUndo, StringComparison.Ordinal);

            // --- Top-level Menu: the same "Type Here" flow via its on-canvas hotspot ---
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "fileItem")).GetProperty("success").GetBoolean());
            JsonElement hotspot = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                hotspot = await app.InvokeAsync("od.wpf-designer.menu-type-here-status");
                return hotspot.GetProperty("visible").GetBoolean();
            }, TimeSpan.FromSeconds(10)), hotspot.ToString());
            // The very first synthetic click after a select immediately following two undos
            // occasionally lands with no WPF element receiving it at all (a narrower race than
            // ClickPointerAsync's own retry-activate loop covers - the window reports itself
            // foregrounded before the click is actually deliverable) - a second click at the exact
            // same position then succeeds, confirmed live. Retry once rather than treat it as the
            // hotspot-position bug this fact otherwise guards (see wpf-designer.md, Bug 3).
            var opened = false;
            for (var attempt = 0; attempt < 2 && !opened; attempt++)
            {
                Assert.True((await app.ClickPointerAsync(hotspot.GetProperty("centerX").GetDouble(),
                    hotspot.GetProperty("centerY").GetDouble())).GetProperty("ok").GetBoolean());
                opened = await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                    return editor.GetProperty("editing").GetBoolean() && editor.GetProperty("focused").GetBoolean();
                }, TimeSpan.FromSeconds(attempt == 0 ? 3 : 10));
            }
            Assert.True(opened, editor.ToString());
            AssertNear(hotspot.GetProperty("centerX").GetDouble(), editor.GetProperty("screenCenterX").GetDouble());
            AssertNear(hotspot.GetProperty("centerY").GetDouble(), editor.GetProperty("screenCenterY").GetDouble());
            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Edit", false))
                .GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.Contains("Header=\"Edit\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.DoesNotContain("Header=\"Edit\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            await app.InvokeAsync("od.close-active-view");
        } finally {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    /// <summary>The full "build a menu from scratch" journey the other two Type-Here facts each
    /// only cover one level of: create the Menu's very FIRST top-level item via its on-canvas
    /// hotspot (starting from a Menu with zero items, not one pre-seeded in the fixture XAML),
    /// then immediately use that freshly-created item's own tray to give IT a first nested child -
    /// proving an item just created via Type-Here is instantly usable as a container for further
    /// Type-Here editing, not just as a stepping stone for adding more siblings next to it.</summary>
    [Fact]
    public async Task MenuItem_CreateTopLevelThenNestChild_ViaTypeHereBothLevels_AndUndoRestoresBoth()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            // mainMenu starts genuinely empty - no MenuItems at all - unlike every other
            // Type-Here fact in this file, which all start from a Menu/ContextMenu that already
            // has at least one item.
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Build Menu From Scratch">
              <Menu x:Name="mainMenu" />
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            await app.InvokeAsync("od.activate");

            // --- Level 1: create the Menu's first top-level item via its on-canvas hotspot ---
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "mainMenu")).GetProperty("success").GetBoolean());
            JsonElement hotspot = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                hotspot = await app.InvokeAsync("od.wpf-designer.menu-type-here-status");
                return hotspot.GetProperty("visible").GetBoolean();
            }, TimeSpan.FromSeconds(10)), hotspot.ToString());
            Assert.True((await app.ClickPointerAsync(hotspot.GetProperty("centerX").GetDouble(),
                hotspot.GetProperty("centerY").GetDouble())).GetProperty("ok").GetBoolean());
            JsonElement editor = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                return editor.GetProperty("editing").GetBoolean() && editor.GetProperty("focused").GetBoolean();
            }, TimeSpan.FromSeconds(10)), editor.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "File", false))
                .GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.Contains("Header=\"File\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            // --- Level 2: select that SAME freshly-created item (Type-Here assigns no x:Name, so
            // it is the only unnamed MenuItem in the tree and resolvable by type), then use ITS
            // OWN tray to create its first nested child. ---
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "MenuItem")).GetProperty("success").GetBoolean());
            JsonElement tray = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                tray = await app.InvokeAsync("od.wpf-designer.context-menu-tray-status");
                // The item has zero children of its own yet - just the trailing "Type Here" slot.
                return tray.GetProperty("visible").GetBoolean() && tray.GetProperty("items").GetArrayLength() == 1;
            }, TimeSpan.FromSeconds(10)), tray.ToString());
            var typeHere = tray.GetProperty("items")[0];
            Assert.Equal("@type-here", typeHere.GetProperty("elementId").GetString());
            Assert.True((await app.ClickPointerAsync(typeHere.GetProperty("centerX").GetDouble(),
                typeHere.GetProperty("centerY").GetDouble())).GetProperty("ok").GetBoolean());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                return editor.GetProperty("editing").GetBoolean() && editor.GetProperty("focused").GetBoolean();
            }, TimeSpan.FromSeconds(10)), editor.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Open", false))
                .GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            var afterBothLevels = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Header=\"Open\"", afterBothLevels, StringComparison.Ordinal);
            // "Open" is nested INSIDE the "File" MenuItem, not a sibling next to it at the Menu's
            // own top level - the whole point of this fact.
            Assert.Matches(new System.Text.RegularExpressions.Regex(
                "MenuItem[^>]*Header=\"File\"[^>]*>.*Header=\"Open\"", System.Text.RegularExpressions.RegexOptions.Singleline), afterBothLevels);

            // Undo twice: first removes "Open" (level 2), then removes "File" itself (level 1),
            // restoring the Menu to its original, genuinely empty state.
            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            var afterFirstUndo = await File.ReadAllTextAsync(xamlPath);
            Assert.DoesNotContain("Header=\"Open\"", afterFirstUndo, StringComparison.Ordinal);
            Assert.Contains("Header=\"File\"", afterFirstUndo, StringComparison.Ordinal);

            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.DoesNotContain("Header=\"File\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            await app.InvokeAsync("od.close-active-view");
        } finally {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    /// <summary>Selecting a childless top-level MenuItem shows BOTH the on-canvas "Type Here"
    /// hotspot (adds a SIBLING at the Menu bar's own level) and the tray (showing that same item's
    /// own, currently-empty, submenu) at once - these are two different, simultaneously available
    /// operations on one selection. Using the tray's "Type Here" slot creates the item's first
    /// nested child, turning a plain leaf item into one with a real dropdown submenu.</summary>
    [Fact]
    public async Task MenuItem_TypeHere_InTray_CreatesFirstNestedSubmenuItem_AndUndoRemovesIt()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Nested Submenu">
              <Menu x:Name="mainMenu"><MenuItem x:Name="fileItem" Header="File" /></Menu>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            await app.InvokeAsync("od.activate");

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "fileItem")).GetProperty("success").GetBoolean());

            // Both affordances show up together for the same selection.
            JsonElement hotspot = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                hotspot = await app.InvokeAsync("od.wpf-designer.menu-type-here-status");
                return hotspot.GetProperty("visible").GetBoolean();
            }, TimeSpan.FromSeconds(10)), hotspot.ToString());
            JsonElement tray = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                tray = await app.InvokeAsync("od.wpf-designer.context-menu-tray-status");
                // fileItem currently has zero children of its own - just the trailing slot.
                return tray.GetProperty("visible").GetBoolean() && tray.GetProperty("items").GetArrayLength() == 1;
            }, TimeSpan.FromSeconds(10)), tray.ToString());

            var typeHere = tray.GetProperty("items")[0];
            Assert.Equal("@type-here", typeHere.GetProperty("elementId").GetString());
            Assert.True((await app.ClickPointerAsync(typeHere.GetProperty("centerX").GetDouble(),
                typeHere.GetProperty("centerY").GetDouble())).GetProperty("ok").GetBoolean());

            JsonElement editor = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                return editor.GetProperty("editing").GetBoolean() && editor.GetProperty("focused").GetBoolean();
            }, TimeSpan.FromSeconds(10)), editor.ToString());
            AssertNear(typeHere.GetProperty("centerX").GetDouble(), editor.GetProperty("screenCenterX").GetDouble());
            AssertNear(typeHere.GetProperty("centerY").GetDouble(), editor.GetProperty("screenCenterY").GetDouble());
            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Open", false))
                .GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            var afterAdd = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Header=\"Open\"", afterAdd, StringComparison.Ordinal);
            // The new item is nested INSIDE fileItem, not a sibling next to it.
            Assert.Matches(new System.Text.RegularExpressions.Regex(
                "MenuItem[^>]*x:Name=\"fileItem\"[^>]*>.*Header=\"Open\"", System.Text.RegularExpressions.RegexOptions.Singleline), afterAdd);

            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.DoesNotContain("Header=\"Open\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            await app.InvokeAsync("od.close-active-view");
        } finally {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    /// <summary>The tray's reorder arrows (WinForms drag-reorder parity's simpler stand-in - see
    /// design/move-element's own doc comment) and Delete-key removal of a selected MenuItem, driven
    /// through the real tray UI and the existing generic od.wpf-designer.delete action.</summary>
    [Fact]
    public async Task ContextMenuTray_ReorderArrowsAndDelete_MutateAndUndoRestore()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Reorder and delete">
              <Button x:Name="owner" Content="Open">
                <Button.ContextMenu>
                  <ContextMenu x:Name="actions">
                    <MenuItem x:Name="renameItem" Header="Rename" />
                    <MenuItem x:Name="deleteItem" Header="Delete" />
                    <MenuItem x:Name="propsItem" Header="Properties" />
                  </ContextMenu>
                </Button.ContextMenu>
              </Button>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            await app.InvokeAsync("od.activate");

            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "actions")).GetProperty("success").GetBoolean());
            JsonElement tray = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                tray = await app.InvokeAsync("od.wpf-designer.context-menu-tray-status");
                // 4: the 3 real items plus the trailing "Type Here" slot.
                return tray.GetProperty("visible").GetBoolean() && tray.GetProperty("items").GetArrayLength() == 4;
            }, TimeSpan.FromSeconds(10)), tray.ToString());

            // Move "renameItem" down one step by dragging its reorder grip onto "deleteItem"'s row:
            // Rename, Delete, Properties -> Delete, Rename, Properties.
            var rename = tray.GetProperty("items")[0];
            var deleteRowBeforeMove = tray.GetProperty("items")[1];
            await app.InvokeAsync("od.activate");
            var gripX = rename.GetProperty("reorderGripCenterX").GetDouble();
            var gripY = rename.GetProperty("reorderGripCenterY").GetDouble();
            var targetY = deleteRowBeforeMove.GetProperty("centerY").GetDouble();
            Assert.True((await app.PressPointerAsync(gripX, gripY)).GetProperty("ok").GetBoolean());
            for (int step = 1; step <= 4; step++)
            {
                var t = step / 4.0;
                Assert.True((await app.DragMovePointerAsync(gripX, gripY + (targetY - gripY) * t)).GetProperty("ok").GetBoolean());
            }
            Assert.True((await app.ReleasePointerAsync(gripX, targetY)).GetProperty("ok").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            var afterMove = await File.ReadAllTextAsync(xamlPath);
            Assert.True(afterMove.IndexOf("Header=\"Delete\"", StringComparison.Ordinal)
                < afterMove.IndexOf("Header=\"Rename\"", StringComparison.Ordinal));

            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            var afterMoveUndo = await File.ReadAllTextAsync(xamlPath);
            Assert.True(afterMoveUndo.IndexOf("Header=\"Rename\"", StringComparison.Ordinal)
                < afterMoveUndo.IndexOf("Header=\"Delete\"", StringComparison.Ordinal));

            // Delete "deleteItem" outright via the existing generic delete action, selecting it
            // through the tray first (the tray must have been rebuilt after undo, so re-fetch it).
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                tray = await app.InvokeAsync("od.wpf-designer.context-menu-tray-status");
                return tray.GetProperty("visible").GetBoolean() && tray.GetProperty("items").GetArrayLength() == 4;
            }, TimeSpan.FromSeconds(10)), tray.ToString());
            var deleteRow = tray.GetProperty("items")[1];
            Assert.True((await app.ClickPointerAsync(deleteRow.GetProperty("centerX").GetDouble(),
                deleteRow.GetProperty("centerY").GetDouble())).GetProperty("ok").GetBoolean());
            var deleteResult = await app.InvokeAsync("od.wpf-designer.delete");
            Assert.True(deleteResult.GetProperty("success").GetBoolean(), deleteResult.ToString());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.DoesNotContain("x:Name=\"deleteItem\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.Contains("x:Name=\"deleteItem\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            await app.InvokeAsync("od.close-active-view");
        } finally {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    /// <summary>The StatusBar/ToolBar equivalent of the Menu bar's own on-canvas "Type Here" hotspot
    /// (od.wpf-designer.menu-type-here-status is reused for both - see UpdateMenuTypeHereHotspot's
    /// own generalization). Both containers render their items inline (no detached popup), so one
    /// hotspot per container, positioned past its last item, is enough - no tray needed.</summary>
    [Fact]
    public async Task StatusBarAndToolBar_TypeHere_AddsAnItem_AndUndoRemovesIt()
    {
        var sample = Path.GetDirectoryName(SampleSolutionPath)!;
        var xamlPath = Path.Combine(sample, "MainWindow.xaml");
        var originalXaml = await File.ReadAllTextAsync(xamlPath);
        try {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, """
            <Window x:Class="sample.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Width="420" Height="220" Title="Strip bars">
              <DockPanel>
                <ToolBarTray DockPanel.Dock="Top"><ToolBar x:Name="mainToolBar"><Button x:Name="saveButton" Content="Save" /></ToolBar></ToolBarTray>
                <StatusBar x:Name="mainStatusBar" DockPanel.Dock="Bottom"><StatusBarItem x:Name="readyItem" Content="Ready" /></StatusBar>
              </DockPanel>
            </Window>
            """);
            Assert.True((await app.ReopenSolutionAsync(SampleSolutionPath)).GetProperty("success").GetBoolean());
            Assert.True((await app.InvokeAsync("od.open-file", xamlPath)).GetProperty("opened").GetBoolean());
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                status = await app.InvokeAsync("od.wpf-designer.status");
                return status.GetProperty("active").GetBoolean() && status.GetProperty("designerLoaded").GetBoolean();
            }, TimeSpan.FromSeconds(90)), status.ToString());
            await app.InvokeAsync("od.activate");

            // --- ToolBar: add a Button via its Type-Here hotspot ---
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "mainToolBar")).GetProperty("success").GetBoolean());
            JsonElement hotspot = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                hotspot = await app.InvokeAsync("od.wpf-designer.menu-type-here-status");
                return hotspot.GetProperty("visible").GetBoolean();
            }, TimeSpan.FromSeconds(10)), hotspot.ToString());
            Assert.True((await app.ClickPointerAsync(hotspot.GetProperty("centerX").GetDouble(),
                hotspot.GetProperty("centerY").GetDouble())).GetProperty("ok").GetBoolean());
            JsonElement editor = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                return editor.GetProperty("editing").GetBoolean() && editor.GetProperty("focused").GetBoolean();
            }, TimeSpan.FromSeconds(10)), editor.ToString());
            AssertNear(hotspot.GetProperty("centerX").GetDouble(), editor.GetProperty("screenCenterX").GetDouble());
            AssertNear(hotspot.GetProperty("centerY").GetDouble(), editor.GetProperty("screenCenterY").GetDouble());
            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Open", false))
                .GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            var afterToolBarAdd = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Content=\"Open\"", afterToolBarAdd, StringComparison.Ordinal);
            Assert.Contains("Content=\"Save\"", afterToolBarAdd, StringComparison.Ordinal);

            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.DoesNotContain("Content=\"Open\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            // --- StatusBar: same flow, a StatusBarItem instead of a Button ---
            Assert.True((await app.InvokeAsync("od.wpf-designer.select", "mainStatusBar")).GetProperty("success").GetBoolean());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                hotspot = await app.InvokeAsync("od.wpf-designer.menu-type-here-status");
                return hotspot.GetProperty("visible").GetBoolean();
            }, TimeSpan.FromSeconds(10)), hotspot.ToString());
            Assert.True((await app.ClickPointerAsync(hotspot.GetProperty("centerX").GetDouble(),
                hotspot.GetProperty("centerY").GetDouble())).GetProperty("ok").GetBoolean());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                editor = await app.InvokeAsync("od.wpf-designer.inline-editor-status");
                return editor.GetProperty("editing").GetBoolean() && editor.GetProperty("focused").GetBoolean();
            }, TimeSpan.FromSeconds(10)), editor.ToString());
            Assert.True((await app.InvokeAsync("od.wpf-designer.inline-editor-input", "Line 1, Col 1", false))
                .GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            var afterStatusBarAdd = await File.ReadAllTextAsync(xamlPath);
            Assert.Contains("Content=\"Line 1, Col 1\"", afterStatusBarAdd, StringComparison.Ordinal);
            Assert.Contains("Content=\"Ready\"", afterStatusBarAdd, StringComparison.Ordinal);

            Assert.True((await app.InvokeAsync("od.wpf-designer.undo")).GetProperty("success").GetBoolean());
            await app.InvokeAsync("od.file.save", xamlPath);
            Assert.DoesNotContain("Content=\"Line 1, Col 1\"", await File.ReadAllTextAsync(xamlPath), StringComparison.Ordinal);

            await app.InvokeAsync("od.close-active-view");
        } finally {
            await OpenDevelopAppFixture.WriteAllTextWithRetryAsync(xamlPath, originalXaml);
        }
    }

    /// <summary>The editor's reported top-left and the anchor's reported center are never expected
    /// to match exactly (the anchor's own padding/border), but a real mispositioning bug (jumping
    /// to the design surface's origin) is off by tens to hundreds of pixels - a generous tolerance
    /// still catches that class of bug without being sensitive to exact padding math.</summary>
    static void AssertNear(double expected, double actual, double tolerance = 30)
        => Assert.True(Math.Abs(expected - actual) <= tolerance,
            $"expected {expected} within {tolerance} of {actual}");
}

[Collection("30 Add-ins and specialized fixtures")]
[Trait(RuntimeCell.TraitName, RuntimeCell.LibreWpf)]
public sealed class WpfStripEditingLibreWpfTests(OpenDevelopAppFixture app) : WpfStripEditingTestsBase(app)
{
	protected override string Cell => RuntimeCell.LibreWpf;
}

[Collection("30 Add-ins and specialized fixtures")]
[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWpf)]
public sealed class WpfStripEditingMicrosoftWpfTests(OpenDevelopAppFixture app) : WpfStripEditingTestsBase(app)
{
	protected override string Cell => RuntimeCell.MicrosoftWpf;
}

[Collection("30 Add-ins and specialized fixtures")]
[Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWpf)]
public sealed class WpfStripOverlayEditingMicrosoftWpfTests(OpenDevelopAppFixture app) : WpfStripOverlayEditingTestsBase(app)
{
	protected override string Cell => RuntimeCell.MicrosoftWpf;
}
