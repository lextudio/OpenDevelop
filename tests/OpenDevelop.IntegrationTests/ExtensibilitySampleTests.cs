using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The shared IDE, started again with the sample extension and, after these tests, without it. The sample adds a tool window,
/// margins, markers and commands, so no other test loads it.
/// </summary>
public sealed class ExtensibilitySampleFixture(OpenDevelopAppFixture app) : IAsyncLifetime
{
    public ValueTask InitializeAsync() => new(app.RestartAsync(withExtensibilitySample: true));

    public ValueTask DisposeAsync() => new(app.RestartAsync(withExtensibilitySample: false));
}

/// <summary>What an extension written against the OpenDevelop.Extensibility API (tests/OpenDevelop.ExtensibilitySample.AddIn) can do in the IDE.</summary>
[Collection("25 Extensibility sample")]
public sealed class ExtensibilitySampleTests(OpenDevelopAppFixture _app) : IClassFixture<ExtensibilitySampleFixture>
{
    const string ProjectName = "SampleApp";

    // A command written against the OpenDevelop.Extensibility API (tests/OpenDevelop.ExtensibilitySample.AddIn)
    // runs from its .addin MenuItem through the menu's own command creation: CommandWrapper hands the non-ICommand
    // class to ExtensionCommandFactory, which injects the extension's services, captures the active document on the
    // UI thread and runs ExecuteCommandAsync off it; its Shell().ShowPromptAsync calls reach the IDE's message service
    // (suppressed and recorded in test mode, where an OK/Cancel prompt answers Cancel).
    [Fact]
    public async Task ExtensionCommand_RunsFromTheMenuThroughTheNewApi()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName, "Program.cs");
        var opened = await _app.InvokeAsync("od.open-file", file);
        Assert.True(opened.GetProperty("opened").GetBoolean(), "Program.cs did not open: " + opened);
        await _app.InvokeAsync("od.test.suppressed-dialogs", true);

        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleCommand"); // the id generated from [Contribution]
        Assert.True(ran.GetProperty("success").GetBoolean(), "The sample command did not run: " + ran);
        Assert.Equal("extension", ran.GetProperty("kind").GetString());
        Assert.Equal("OpenDevelop.ExtensibilitySample.SampleCommand", ran.GetProperty("type").GetString());
        // The sample does not ask for in-process hosting, so it ran in the add-in host process (phase 3).
        Assert.Equal("out-of-process", ran.GetProperty("hosting").GetString());

        var dialogs = (await _app.InvokeAsync("od.test.suppressed-dialogs", true)).GetProperty("dialogs")
            .EnumerateArray().Select(d => d.GetString()!).ToArray();
        Assert.True(dialogs.Length == 2, "Expected the sample's two prompts, got: " + string.Join(" | ", dialogs));
        Assert.Equal("Hello from an OpenDevelop.Extensibility command; active document: " + file, dialogs[0]);
        // InformationConfirm shows the information icon (recorded as "[icon] text" in test mode).
        Assert.Equal("[Icons.16x16.Information] Sample prompt accepted: False", dialogs[1]);
    }

    // KnownPlacements.StandardToolBar makes the command a Standard toolbar button (icon, display name as tooltip),
    // and clicking it runs the extension command out of process.
    [Fact]
    public async Task ExtensionCommand_RunsFromItsToolbarButton()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName, "Program.cs");
        var opened = await _app.InvokeAsync("od.open-file", file);
        Assert.True(opened.GetProperty("opened").GetBoolean(), "Program.cs did not open: " + opened);
        await _app.InvokeAsync("od.test.suppressed-dialogs", true);

        var clicked = await _app.InvokeAsync("od.toolbar.click", "OpenDevelop.ExtensibilitySample.SampleCommand");
        Assert.True(clicked.GetProperty("found").GetBoolean() && clicked.GetProperty("clicked").GetBoolean(), "The toolbar button did not run: " + clicked);
        Assert.StartsWith("Extensibility sample", clicked.GetProperty("tooltip").GetString());
        string[] dialogs = [];
        for (int i = 0; i < 100 && dialogs.Length < 2; i++) {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            dialogs = dialogs.Concat((await _app.InvokeAsync("od.test.suppressed-dialogs", true)).GetProperty("dialogs")
                .EnumerateArray().Select(d => d.GetString()!)).ToArray();
        }
        Assert.True(dialogs.Length == 2, "Expected the sample's two prompts, got: " + string.Join(" | ", dialogs));
        Assert.Equal("Hello from an OpenDevelop.Extensibility command; active document: " + file, dialogs[0]);
    }

    // CommandConfiguration.Shortcuts become the menu item's shortcuts (one ';'-separated attribute), so the main
    // window has an input binding for each, and each runs the extension command (out of process) as a key press would.
    [Theory]
    [InlineData("Ctrl+Alt+Shift+F11")]
    [InlineData("Ctrl+Alt+Shift+F10")]
    public async Task ExtensionCommand_RunsFromEachOfItsKeyboardShortcuts(string gesture)
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName, "Program.cs");
        var opened = await _app.InvokeAsync("od.open-file", file);
        Assert.True(opened.GetProperty("opened").GetBoolean(), "Program.cs did not open: " + opened);
        await _app.InvokeAsync("od.test.suppressed-dialogs", true);

        var pressed = await _app.InvokeAsync("od.keybindings.invoke", gesture);
        Assert.True(pressed.GetProperty("executed").GetBoolean(), "The shortcut did not run a command: " + pressed);
        string[] dialogs = [];
        for (int i = 0; i < 100 && dialogs.Length < 2; i++) {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            dialogs = dialogs.Concat((await _app.InvokeAsync("od.test.suppressed-dialogs", true)).GetProperty("dialogs")
                .EnumerateArray().Select(d => d.GetString()!)).ToArray();
        }
        Assert.True(dialogs.Length == 2, "Expected the sample's two prompts, got: " + string.Join(" | ", dialogs));
        Assert.Equal("Hello from an OpenDevelop.Extensibility command; active document: " + file, dialogs[0]);
    }

    // A MenuConfiguration contribution becomes a submenu of its placement whose children are the listed commands: running
    // one from it reaches the out-of-process extension like its own placement does.
    [Fact]
    public async Task ExtensionMenu_RunsACommandItLists()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName, "Program.cs");
        var opened = await _app.InvokeAsync("od.open-file", file);
        Assert.True(opened.GetProperty("opened").GetBoolean(), "Program.cs did not open: " + opened);

        // The menu's "%Key%" text reads from the sample's .vsextension/string-resources.json.
        var tools = await _app.InvokeAsync("od.menu.describe-path", "/SharpDevelop/Workbench/MainMenu/Tools");
        Assert.True(tools.GetProperty("success").GetBoolean(), tools.ToString());
        var headers = tools.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("header").GetString()).ToList();
        Assert.Contains("Extensibility sample menu", headers);

        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools/OpenDevelop.ExtensibilitySample.SampleMenus.Menu",
            "OpenDevelop.ExtensibilitySample.SampleDocumentsCommand");
        Assert.True(ran.GetProperty("success").GetBoolean() && ran.GetProperty("ran").GetBoolean(), "The listed command did not run: " + ran);
        Assert.Equal("extension", ran.GetProperty("kind").GetString());
        string output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
        Assert.Contains($"active: {file}; open: True", output);
    }

    // A tagger (TextViewTaggerProvider): the sample's provider runs in its add-in host and marks each "TODO" of a C#
    // file as a suggestion when the editor opens, and again after an edit.
    [Fact]
    public async Task ExtensionTagger_MarksTodosInACSharpEditor()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-extensibility-tags-" + Guid.NewGuid().ToString("N") + ".cs");
        System.IO.File.WriteAllText(file, "// TODO first\nclass Tagged {}\n");
        try {
            var opened = await _app.InvokeAsync("od.open-file", file);
            Assert.True(opened.GetProperty("opened").GetBoolean(), "The scratch file did not open: " + opened);

            async Task<int[]> OffsetsAsync(int count)
            {
                int[] offsets = Array.Empty<int>();
                await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    var tags = await _app.InvokeAsync("od.editor.extension-tags");
                    Assert.True(tags.GetProperty("success").GetBoolean(), tags.ToString());
                    offsets = tags.GetProperty("tags").EnumerateArray()
                        .Where(t => t.GetProperty("provider").GetString() == "OpenDevelop.ExtensibilitySample.SampleTodoTagger")
                        .Select(t => {
                            Assert.Equal(4, t.GetProperty("length").GetInt32());
                            Assert.Equal("Sample: something to do", t.GetProperty("toolTip").GetString());
                            return t.GetProperty("offset").GetInt32();
                        }).OrderBy(o => o).ToArray();
                    return offsets.Length == count;
                }, TimeSpan.FromSeconds(20), initialDelayMs: 100, maxDelayMs: 500);
                return offsets;
            }

            Assert.Equal(new[] { 3 }, await OffsetsAsync(1));
            // An edit shifts the first TODO and adds a second: the tags follow after the update delay.
            var typed = await _app.InvokeAsync("od.editor.type-text", "// TODO 2\n", 0);
            Assert.True(typed.GetProperty("success").GetBoolean(), "Typing failed: " + typed);
            Assert.Equal(new[] { 3, 13 }, await OffsetsAsync(2));
            await _app.InvokeAsync("od.test.suppressed-dialogs", true);
            await _app.InvokeAsync("od.close-active-view");
        } finally {
            System.IO.File.Delete(file);
        }
    }

    // A tagger that lives with its editor (TextViewTagger): the sample's, in its add-in host, is told each edit and looks
    // again only at the edited line, so a tag of another line keeps the tooltip of the first look and follows the text.
    [Fact]
    public async Task IncrementalTagger_LooksOnlyAtTheEditedLine()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-extensibility-fixme-" + Guid.NewGuid().ToString("N") + ".cs");
        System.IO.File.WriteAllText(file, "class Tagged {}\n// FIXME second\n");
        try {
            var opened = await _app.InvokeAsync("od.open-file", file);
            Assert.True(opened.GetProperty("opened").GetBoolean(), "The scratch file did not open: " + opened);

            async Task ExpectAsync(params (int Offset, string ToolTip)[] expected)
            {
                string last = "";
                string wanted = string.Join(" ", expected);
                await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    var tags = await _app.InvokeAsync("od.editor.extension-tags");
                    Assert.True(tags.GetProperty("success").GetBoolean(), tags.ToString());
                    last = string.Join(" ", tags.GetProperty("tags").EnumerateArray()
                        .Where(t => t.GetProperty("provider").GetString() == "OpenDevelop.ExtensibilitySample.SampleFixmeTagger")
                        .Select(t => (t.GetProperty("offset").GetInt32(), t.GetProperty("toolTip").GetString())).OrderBy(t => t));
                    return last == wanted;
                }, TimeSpan.FromSeconds(20), initialDelayMs: 100, maxDelayMs: 500);
                Assert.Equal(wanted, last);
            }

            await ExpectAsync((19, "Sample: fix this (look 1)"));
            var typed = await _app.InvokeAsync("od.editor.type-text", "/*FIXME*/ ", 0);
            Assert.True(typed.GetProperty("success").GetBoolean(), "Typing failed: " + typed);
            await ExpectAsync((2, "Sample: fix this (look 2)"), (29, "Sample: fix this (look 1)"));
            await _app.InvokeAsync("od.test.suppressed-dialogs", true);
            await _app.InvokeAsync("od.close-active-view");
        } finally {
            System.IO.File.Delete(file);
        }
    }

    // A service shared between processes (BrokeredServiceConfiguration with a name): the sample asks the IDE for its own,
    // as another extension would; the IDE finds it in the manifest by name and version and connects the two.
    [Fact]
    public async Task SharedService_IsFoundThroughTheIde()
    {
        await _app.InvokeAsync("od.test.suppressed-dialogs", true);
        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleServiceCommand");
        Assert.True(ran.GetProperty("success").GetBoolean(), "The command did not run: " + ran);
        var dialogs = (await _app.InvokeAsync("od.test.suppressed-dialogs", true)).GetProperty("dialogs").EnumerateArray().Select(d => d.GetString()!).ToArray();
        Assert.Contains("Hello from an OpenDevelop.Extensibility command to a client; version 2: none; all: 1", Assert.Single(dialogs));
    }

    // A contributed text view listener (ITextViewOpenClosedListener and ITextViewChangedListener): the IDE activates the
    // sample's at startup in its add-in host, and it writes what it is told about Markdown views to its output channel.
    [Fact]
    public async Task ExtensionTextViewListener_IsToldWhenAMarkdownViewOpensChangesAndCloses()
    {
        string name = "od-extensibility-listener-" + Guid.NewGuid().ToString("N");
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), name + ".md");
        System.IO.File.WriteAllText(file, "# Title\n");
        async Task WaitForLineAsync(string line) => Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
            var output = await _app.InvokeAsync("od.output-text", "Extensibility Sample");
            return output.GetProperty("text").GetString()?.Contains(line, StringComparison.Ordinal) == true;
        }, TimeSpan.FromSeconds(20), initialDelayMs: 100, maxDelayMs: 500), "The listener never wrote '" + line + "'");
        try {
            var opened = await _app.InvokeAsync("od.open-file", file);
            Assert.True(opened.GetProperty("opened").GetBoolean(), "The scratch file did not open: " + opened);
            await WaitForLineAsync("view opened: " + name + ".md");
            var typed = await _app.InvokeAsync("od.editor.type-text", "x", 0);
            Assert.True(typed.GetProperty("success").GetBoolean(), "Typing failed: " + typed);
            await WaitForLineAsync("view changed: " + name + ".md (9 chars)");
            await _app.InvokeAsync("od.test.suppressed-dialogs", true);
            await _app.InvokeAsync("od.close-active-view");
            await WaitForLineAsync("view closed: " + name + ".md");
        } finally {
            System.IO.File.Delete(file);
        }
    }

    // A DiagnosticsReporter (VS's MarkdownLinter shape): the sample's linter reports each "TODO" of a Markdown view as a
    // warning, which reaches the Error List at its line and column; typing another one replaces the set and closing the
    // view removes them.
    [Fact]
    public async Task ExtensionDiagnosticsReporter_ListsAMarkdownViewsTodosInTheErrorList()
    {
        string name = "od-extensibility-lint-" + Guid.NewGuid().ToString("N");
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), name + ".md");
        System.IO.File.WriteAllText(file, "# Title\nsee TODO\n");
        // The sample's HelpLink reaches the task, and the Error List's Open Help Link item is enabled for it.
        const string Link = "https://example.com/sample-linter/SAMPLE001 True ";
        async Task<string[]> WaitForAsync(int count)
        {
            string[] found = Array.Empty<string>();
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                var list = await _app.InvokeAsync("od.error-list");
                found = list.GetProperty("tasks").EnumerateArray()
                    .Where(t => t.GetProperty("file").GetString() == file)
                    .Select(t => $"{t.GetProperty("helpLink").GetString()} {t.GetProperty("canOpenHelpLink").GetBoolean()} {t.GetProperty("type").GetString()} {t.GetProperty("line").GetInt32()}:{t.GetProperty("column").GetInt32()} {t.GetProperty("description").GetString()}")
                    .ToArray();
                return found.Length == count;
            }, TimeSpan.FromSeconds(20), initialDelayMs: 100, maxDelayMs: 500), $"Expected {count} diagnostics, got: " + string.Join(" | ", found));
            return found;
        }
        try {
            var opened = await _app.InvokeAsync("od.open-file", file);
            Assert.True(opened.GetProperty("opened").GetBoolean(), "The scratch file did not open: " + opened);
            Assert.Equal(new[] { Link + "Warning 2:5 SAMPLE001: Resolve this TODO (sample-linter)" }, await WaitForAsync(1));
            var typed = await _app.InvokeAsync("od.editor.type-text", "TODO ", 0);
            Assert.True(typed.GetProperty("success").GetBoolean(), "Typing failed: " + typed);
            Assert.Equal(new[] { Link + "Warning 1:1 SAMPLE001: Resolve this TODO (sample-linter)", Link + "Warning 2:5 SAMPLE001: Resolve this TODO (sample-linter)" },
                (await WaitForAsync(2)).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            await _app.InvokeAsync("od.test.suppressed-dialogs", true);
            await _app.InvokeAsync("od.close-active-view");
            await WaitForAsync(0);
        } finally {
            System.IO.File.Delete(file);
        }
    }

    // A text view margin (TextViewMarginProvider): the sample's provider runs in its add-in host, and its content
    // shows in the C# editor's left margin, naming the file and counting its lines as they change.
    [Fact]
    public async Task ExtensionMargin_ShowsInACSharpEditor()
    {
        string name = "od-extensibility-margin-" + Guid.NewGuid().ToString("N") + ".cs";
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), name);
        System.IO.File.WriteAllText(file, "class Margin {}\n");
        try {
            var opened = await _app.InvokeAsync("od.open-file", file);
            Assert.True(opened.GetProperty("opened").GetBoolean(), "The scratch file did not open: " + opened);

            async Task WaitForAsync(string label)
            {
                string tree = "";
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                    tree = (await _app.GetUITreeAsync()).ToString();
                    return tree.Contains(label, StringComparison.Ordinal);
                }, TimeSpan.FromSeconds(20), initialDelayMs: 100, maxDelayMs: 500), "The margin never showed '" + label + "'");
            }

            await WaitForAsync("sample: " + name + " (2 lines)");
            // A second provider's margin sits in the bottom-right corner container.
            await WaitForAsync("corner: " + name);
            // Two Bottom margins sit side by side (VS's grid cells), not stacked: the fixed one first, the star one after it.
            await WaitForAsync("bottom-star: " + name);
            (double X, double Y) BoundsOf(System.Text.Json.JsonElement tree, string text)
            {
                foreach (var e in Flatten(tree))
                    if (e.TryGetProperty("text", out var t) && t.GetString() == text && e.TryGetProperty("bounds", out var b))
                        return (b.GetProperty("x").GetDouble(), b.GetProperty("y").GetDouble());
                throw new Xunit.Sdk.XunitException("No element shows '" + text + "'");
            }
            static System.Collections.Generic.IEnumerable<System.Text.Json.JsonElement> Flatten(System.Text.Json.JsonElement e)
            {
                if (e.ValueKind == System.Text.Json.JsonValueKind.Array) {
                    foreach (var item in e.EnumerateArray())
                        foreach (var d in Flatten(item))
                            yield return d;
                } else if (e.ValueKind == System.Text.Json.JsonValueKind.Object) {
                    yield return e;
                    foreach (var p in e.EnumerateObject())
                        if (p.Value.ValueKind is System.Text.Json.JsonValueKind.Array or System.Text.Json.JsonValueKind.Object)
                            foreach (var d in Flatten(p.Value))
                                yield return d;
                }
            }
            var ui = await _app.GetUITreeAsync();
            var fixedCell = BoundsOf(ui, "bottom-fixed: " + name);
            var starCell = BoundsOf(ui, "bottom-star: " + name);
            Assert.True(Math.Abs(fixedCell.Y - starCell.Y) < 1, $"Bottom margins are stacked: fixed {fixedCell}, star {starCell}");
            Assert.True(starCell.X >= fixedCell.X + 159, $"The star margin does not follow the 160 px one: fixed {fixedCell}, star {starCell}");
            // The same provider instance is the view's text change listener: a new line updates its margin.
            var typed = await _app.InvokeAsync("od.editor.type-text", "\n", 0);
            Assert.True(typed.GetProperty("success").GetBoolean(), "Typing failed: " + typed);
            await WaitForAsync("sample: " + name + " (3 lines)");
            await _app.InvokeAsync("od.test.suppressed-dialogs", true);
            await _app.InvokeAsync("od.close-active-view");
        } finally {
            System.IO.File.Delete(file);
        }
    }

    // The Documents() and Views().Output areas of the same API: the sample's second command opens the active
    // document, lists the open documents, reads the editor text snapshot and writes the result to its own Output
    // pad category, read back through od.output-text.
    [Fact]
    public async Task ExtensionCommand_ReadsDocumentsAndWritesToTheOutputPad()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName, "Program.cs");
        var opened = await _app.InvokeAsync("od.open-file", file);
        Assert.True(opened.GetProperty("opened").GetBoolean(), "Program.cs did not open: " + opened);

        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleDocumentsCommand");
        Assert.True(ran.GetProperty("success").GetBoolean(), "The sample command did not run: " + ran);
        Assert.Equal("extension", ran.GetProperty("kind").GetString());

        string output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
        int lines = System.IO.File.ReadAllText(file).Split('\n').Length;
        Assert.Contains($"active: {file}; open: True; lines: {lines}", output);

        // The same command is also placed in the text editor's context menu (CommandPlacement.KnownPlacements.EditorContextMenu).
        var fromContextMenu = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/ViewContent/AvalonEdit/ContextMenu", "OpenDevelop.ExtensibilitySample.SampleDocumentsCommand");
        Assert.True(fromContextMenu.GetProperty("ran").GetBoolean(), "Not run from the editor context menu: " + fromContextMenu);
        Assert.Equal("OpenDevelop.ExtensibilitySample.SampleDocumentsCommand", fromContextMenu.GetProperty("type").GetString());
    }

    // EnabledWhen of the same API: the build turns it into a native AddInTree condition (ExtensionClientContext),
    // so with Program.cs active the C#-only command runs and the Visual Basic-only one is disabled and never runs.
    [Fact]
    public async Task ExtensionCommand_EnabledWhenDecidesFromTheActiveEditor()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName, "Program.cs");
        var opened = await _app.InvokeAsync("od.open-file", file);
        Assert.True(opened.GetProperty("opened").GetBoolean(), "Program.cs did not open: " + opened);
        await _app.InvokeAsync("od.test.suppressed-dialogs", true);

        var disabled = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleVisualBasicCommand");
        Assert.True(disabled.GetProperty("success").GetBoolean(), disabled.ToString());
        Assert.False(disabled.GetProperty("ran").GetBoolean(), disabled.ToString());
        Assert.Equal("Disable", disabled.GetProperty("failedAction").GetString());

        var enabled = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleDocumentsCommand");
        Assert.True(enabled.GetProperty("ran").GetBoolean(), enabled.ToString());

        var dialogs = (await _app.InvokeAsync("od.test.suppressed-dialogs", true)).GetProperty("dialogs");
        Assert.DoesNotContain(dialogs.EnumerateArray(), d => d.GetString() == "The Visual Basic command ran");
    }

    // Editor() of the same API, phase 2 of the design: the sample edits a scratch C# file through a snapshot and an
    // edit batch, checks that a batch against the stale snapshot throws DocumentChangedException without applying,
    // and removes its edit again. The file on disk is never saved.
    [Fact]
    public async Task ExtensionCommand_EditsThroughSnapshotsAndBatches()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-extensibility-edit-" + Guid.NewGuid().ToString("N") + ".cs");
        const string content = "class Scratch\n{\n}\n";
        System.IO.File.WriteAllText(file, content);
        try {
            var opened = await _app.InvokeAsync("od.open-file", file);
            Assert.True(opened.GetProperty("opened").GetBoolean(), "The scratch file did not open: " + opened);

            var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleEditCommand");
            Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);

            string output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
            Assert.Contains("edit: inserted: True; stale rejected: True; restored: True", output);
            Assert.Equal(content, System.IO.File.ReadAllText(file));
        } finally {
            System.IO.File.Delete(file);
        }
    }

    // IClientContext.GetSelectedPathAsync: the sample's selection command, placed by CommandPlacement.KnownPlacements
    // .SolutionExplorerFileContextMenu, is clicked in the real Solution Explorer context menu of Program.cs (with a
    // different document active) and reports the node's path, which the menu passes as the caller.
    [Fact]
    public async Task ExtensionCommand_SeesTheSolutionExplorerNodeItWasInvokedOn()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string projectDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName);
        string program = System.IO.Path.Combine(projectDir, "Program.cs");
        string scratch = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-extensibility-selection-" + Guid.NewGuid().ToString("N") + ".cs");
        System.IO.File.WriteAllText(scratch, "class Other {}\n");
        try {
            var opened = await _app.InvokeAsync("od.open-file", scratch);
            Assert.True(opened.GetProperty("opened").GetBoolean(), "The scratch file did not open: " + opened);

            var started = await _app.InvokeAsync("od.project-browser.invoke-context-menu", "File", "OpenDevelop.ExtensibilitySample.SampleSelectionCommand", "Program.cs");
            Assert.True(started.GetProperty("started").GetBoolean(), "The context-menu item did not start: " + started);

            string expected = "selected: " + program;
            string output = "";
            for (int i = 0; i < 100 && !output.Contains(expected); i++) {
                await Task.Delay(200, TestContext.Current.CancellationToken);
                output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
            }
            Assert.Contains(expected, output);
        } finally {
            System.IO.File.Delete(scratch);
        }
    }

    // Settings() of the same API: the sample counts its runs in an Integer setting stored in the IDE's
    // PropertyService, so two runs report consecutive counts (whatever the starting value in this profile).
    [Fact]
    public async Task ExtensionCommand_ReadsAndWritesItsSettings()
    {
        async Task<int> RunAsync()
        {
            var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleSettingsCommand");
            Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);
            string output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
            var match = System.Text.RegularExpressions.Regex.Matches(output, @"run count: (\d+); stored: (\d+)").Last();
            Assert.Equal(match.Groups[1].Value, match.Groups[2].Value);
            return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        int first = await RunAsync();
        int second = await RunAsync();
        Assert.True(first >= 1, "first count " + first);
        Assert.Equal(first + 1, second);

        // The [Contribution] settings get a generated Tools > Options page that the IDE renders from the manifest; it
        // shows what the extension stored, and what it saves is what the extension reads next.
        const string page = "OpenDevelop.ExtensibilitySample.Settings";
        var shown = await _app.InvokeAsync("od.options.extension-page", page);
        Assert.True(shown.GetProperty("success").GetBoolean(), "The settings page did not load: " + shown);
        var values = shown.GetProperty("values");
        Assert.Equal(second.ToString(System.Globalization.CultureInfo.InvariantCulture), values.GetProperty("extensibilitySample.runCount").GetString());
        Assert.Equal("Hello", values.GetProperty("extensibilitySample.greeting").GetString());
        Assert.Equal("False", values.GetProperty("extensibilitySample.verbose").GetString());
        // The categorized settings come after the uncategorized one, in their Order, under one heading, each with its description.
        Assert.Equal(new[] { "extensibilitySample.runCount", "extensibilitySample.greeting", "extensibilitySample.verbose" },
            shown.GetProperty("settings").EnumerateArray().Select(s => s.GetProperty("Id").GetString()).ToArray());
        Assert.Equal(new[] { "Extensibility sample \u203A Sample output", "Shown by the greeting command.", "Writes more lines to the sample's output." },
            shown.GetProperty("captions").EnumerateArray().Select(c => c.GetString()).ToArray());

        var saved = await _app.InvokeAsync("od.options.extension-page-save", page, "extensibilitySample.runCount", "40");
        Assert.True(saved.GetProperty("success").GetBoolean() && saved.GetProperty("saved").GetBoolean(), "The settings page did not save: " + saved);
        Assert.Equal(41, await RunAsync());
        await _app.InvokeAsync("od.test.suppressed-dialogs", true);
        var refused = await _app.InvokeAsync("od.options.extension-page-save", page, "extensibilitySample.runCount", "many");
        Assert.False(refused.GetProperty("saved").GetBoolean(), "A non-number was saved: " + refused);
        Assert.Equal("41", refused.GetProperty("values").GetProperty("extensibilitySample.runCount").GetString());
        string warnings = (await _app.InvokeAsync("od.test.suppressed-dialogs", true)).GetProperty("dialogs").ToString();
        Assert.Contains("is not a whole number", warnings);
    }

    // Run-time command states: ToggleCommand.IsChecked and SetEnabledState, set in the sample's add-in host, reach the
    // IDE (SetCommandStateAsync) and show in the Tools menu: the toggle's check box follows each run, and the run-once
    // command is disabled after its run although it has no EnabledWhen.
    [Fact]
    public async Task ExtensionCommandStates_ShowInTheMenu()
    {
        const string tools = "/SharpDevelop/Workbench/MainMenu/Tools";
        async Task<JsonElement> Entry(string header)
        {
            var menu = await _app.InvokeAsync("od.menu.describe-path", tools);
            Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
            return menu.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("header").GetString() == header);
        }
        async Task<JsonElement> WaitFor(string header, Func<JsonElement, bool> state)
        {
            JsonElement entry = default;
            for (int i = 0; i < 100; i++) {
                entry = await Entry(header);
                if (state(entry))
                    return entry;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.Fail(header + " never reached the expected state: " + entry);
            return entry;
        }

        const string toggle = "Extensibility sample: toggle", runOnce = "Extensibility sample: run once";
        bool initiallyChecked = (await Entry(toggle)).GetProperty("isChecked").GetBoolean();
        for (int run = 1; run <= 2; run++) {
            var ran = await _app.InvokeAsync("od.menu.invoke-path", tools, "OpenDevelop.ExtensibilitySample.SampleToggleCommand");
            Assert.True(ran.GetProperty("ran").GetBoolean(), "The toggle did not run: " + ran);
            bool expected = initiallyChecked ^ (run % 2 == 1);
            await WaitFor(toggle, e => e.GetProperty("isChecked").GetBoolean() == expected);
        }

        if ((await Entry(runOnce)).GetProperty("enabled").GetBoolean()) {
            var ran = await _app.InvokeAsync("od.menu.invoke-path", tools, "OpenDevelop.ExtensibilitySample.SampleRunOnceCommand");
            Assert.True(ran.GetProperty("ran").GetBoolean(), "The run-once command did not run: " + ran);
        }
        await WaitFor(runOnce, e => !e.GetProperty("enabled").GetBoolean());
        var again = await _app.InvokeAsync("od.menu.invoke-path", tools, "OpenDevelop.ExtensibilitySample.SampleRunOnceCommand");
        Assert.False(again.GetProperty("ran").GetBoolean(), "A disabled command ran: " + again);
    }

    // DynamicCommandAnchor: a declared command (in the sample's add-in host) adds a command at the anchor in the Tools
    // menu; the menu then shows it, clicking it runs its callback over RPC, which checks it the first time and removes it
    // the second.
    [Fact]
    public async Task ExtensionDynamicCommands_AreAddedRunAndRemoved()
    {
        const string tools = "/SharpDevelop/Workbench/MainMenu/Tools";
        async Task<string[]> Headers()
        {
            var menu = await _app.InvokeAsync("od.menu.describe-path", tools);
            Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
            return menu.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("header").GetString() ?? "").ToArray();
        }
        async Task Until(Func<Task<bool>> condition, string what)
        {
            for (int i = 0; i < 100; i++) {
                if (await condition())
                    return;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.Fail(what + "; Tools menu: " + string.Join(" | ", await Headers()));
        }
        string Output() => _app.InvokeAsync("od.output-text", "Extensibility Sample").GetAwaiter().GetResult().GetProperty("text").GetString() ?? "";

        int before = (await Headers()).Count(h => h.StartsWith("Sample recent ", StringComparison.Ordinal));
        var ran = await _app.InvokeAsync("od.menu.invoke-path", tools, "OpenDevelop.ExtensibilitySample.SampleAddRecentCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The add command did not run: " + ran);
        string item = null!;
        await Until(async () => {
            var added = (await Headers()).Where(h => h.StartsWith("Sample recent ", StringComparison.Ordinal)).ToArray();
            item = added.LastOrDefault()!;
            return added.Length == before + 1;
        }, "The added command never appeared");
        string id = "recent" + item.Substring("Sample recent ".Length);

        var click = await _app.InvokeAsync("od.menu.click-built-item", tools, item);
        Assert.True(click.GetProperty("clicked").GetBoolean(), click.ToString());
        await Until(() => Task.FromResult(Output().Contains($"dynamic {id} ran; checked: False")), "The first run never reported");
        await Until(async () => {
            var menu = await _app.InvokeAsync("od.menu.describe-path", tools);
            return menu.GetProperty("items").EnumerateArray().Any(i => i.GetProperty("header").GetString() == item && i.GetProperty("isChecked").GetBoolean());
        }, item + " was never checked");

        click = await _app.InvokeAsync("od.menu.click-built-item", tools, item);
        Assert.True(click.GetProperty("clicked").GetBoolean(), click.ToString());
        await Until(async () => !(await Headers()).Contains(item), item + " was never removed");
        Assert.Contains($"dynamic {id} ran; checked: True", Output());
    }

    // Workspaces() of the same API (phase 2): the sample lists the open solution's projects from a snapshot; its
    // EnabledWhen is SolutionState.Exists, generated as the existing SolutionOpen condition.
    [Fact]
    public async Task ExtensionCommand_ReadsTheSolutionSnapshot()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string projectFile = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName, ProjectName + ".csproj");

        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleWorkspaceCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);

        string output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
        string line = output.Split('\n').LastOrDefault(l => l.StartsWith("workspace: " + ProjectName + " ", StringComparison.Ordinal)) ?? "";
        Assert.True(line.Length > 0, "No workspace line for " + ProjectName + " in: " + output);
        Assert.Contains("[C#] " + projectFile + ";", line);
        Assert.Contains("Program.cs", line);
        // The project query sees the target framework the IDE evaluated.
        string frameworks = output.Split('\n').LastOrDefault(l => l.StartsWith("workspace frameworks: ", StringComparison.Ordinal)) ?? "";
        Assert.Contains(ProjectName + "=net10.0", frameworks);
        // The IDE fills in each project's capabilities and GUID, which the capability and GUID lookups use.
        string lookups = output.Split('\n').LastOrDefault(l => l.StartsWith("workspace csharp: ", StringComparison.Ordinal)) ?? "";
        Assert.Matches(@"^workspace csharp: .*\b" + ProjectName + @"\b.*; by guid: .*\b" + ProjectName + @"\b", lookups.TrimEnd('\r'));
    }

    // Update batches (phase 2): on an isolated copy of the sample app, the sample adds a file outside the SDK-style
    // project's directory, removes it again on the second run, and excludes a glob-included file with a Remove item.
    [Fact]
    public async Task ExtensionCommand_UpdatesTheWorkspaceThroughBatches()
    {
        var sample = await WorkbenchTests.OpenIsolatedSampleAppCopyAsync(_app);
        try {
            string linked = Path.Combine(Path.GetDirectoryName(sample.SolutionPath)!, "ExtensibilityLinked.cs");
            File.WriteAllText(linked, "class Linked {}\n");

            async Task<string> RunAsync()
            {
                var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleWorkspaceUpdateCommand");
                Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);
                return (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
            }

            string output = await RunAsync();
            Assert.Contains("workspace update: added " + linked, output);
            Assert.Contains("ExtensibilityLinked.cs", File.ReadAllText(sample.ProjectFilePath));
            // A glob-included file is removed with a Remove item, as VS's project system does; the file stays on disk.
            Assert.DoesNotContain("workspace update: rejected globbed ", output);
            string globbed = output.Split('\n').Last(l => l.StartsWith("workspace update: removed globbed ", StringComparison.Ordinal))
                .Substring("workspace update: removed globbed ".Length).TrimEnd('\r');
            Assert.Contains("Remove=\"" + Path.GetRelativePath(Path.GetDirectoryName(sample.ProjectFilePath)!, globbed) + "\"", File.ReadAllText(sample.ProjectFilePath));
            Assert.True(File.Exists(globbed), "Excluding a globbed file must keep it on disk.");

            output = await RunAsync();
            Assert.Contains("workspace update: removed " + linked, output);
            Assert.DoesNotContain("ExtensibilityLinked.cs", File.ReadAllText(sample.ProjectFilePath));
            Assert.True(File.Exists(linked), "Removing the item must keep the file on disk.");
        } finally {
            WorkbenchTests.DeleteIsolatedSampleApp(sample);
        }
    }

    [Fact]
    public async Task ExtensionToolWindow_ShowsTheToolbarItsConfigurationNames()
    {
        // SampleLifecycleToolWindow's ToolWindowConfiguration.Toolbar lists SampleCommand; describing the pad's toolbar
        // creates the pad if needed.
        var described = await _app.InvokeAsync("od.pad-toolbar.describe", "OpenDevelop.ExtensibilitySample.SampleLifecycleToolWindow");
        Assert.True(described.GetProperty("success").GetBoolean(), "No toolbar on the tool window: " + described);
        var items = described.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("Button", items[0].GetProperty("kind").GetString());
        // The tooltip is the command's, followed by its shortcut.
        Assert.StartsWith("Extensibility sample", items[0].GetProperty("toolTip").GetString());
        // Its Placement puts it on the left edge, in a vertical tray.
        Assert.Equal("Left", described.GetProperty("edge").GetString());
        Assert.Equal("Vertical", described.GetProperty("orientation").GetString());
    }

    // Remote UI (phase 4): the sample's command shows its tool window, which the IDE renders from XAML in a floating
    // pad and binds to a copy of the data context living in the add-in host process. A button runs the extension's
    // command (the count, a nested object's text and a list come back), and typing in a TextBox reaches the extension
    // (its greeting comes back).
    [Fact]
    public async Task ExtensionCommand_ShowsARemoteUiToolWindow()
    {
        const string window = "OpenDevelop.ExtensibilitySample.SampleToolWindow";
        // Nothing opens it by itself: a floating window lies over the editors that pointer tests click in.
        var pane = await _app.InvokeAsync("od.layout.pane-position", window);
        Assert.True(!pane.GetProperty("found").GetBoolean() || pane.GetProperty("isHidden").GetBoolean(), "The tool window opened by itself: " + pane);
        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleShowToolWindowCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);

        async Task<System.Text.Json.JsonElement> ReadUntilAsync(string element, string expected)
        {
            System.Text.Json.JsonElement read = default;
            for (int i = 0; i < 100; i++) {
                read = await _app.InvokeAsync("od.extension-tool-window.read", window, element);
                if (read.GetProperty("success").GetBoolean() && read.GetProperty("text").GetString() == expected)
                    return read;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.Fail($"{element} never showed '{expected}': {read}");
            return read;
        }

        var initial = await ReadUntilAsync("CountText", "Count: 0");
        // AvalonDock creates the floating window asynchronously after the pad is docked.
        for (int i = 0; i < 50 && !initial.GetProperty("floating").GetBoolean(); i++) {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            initial = await _app.InvokeAsync("od.extension-tool-window.read", window, "CountText");
        }
        Assert.True(initial.GetProperty("floating").GetBoolean(), "The tool window should open floating: " + initial);
        // Its window is laid out after that, large enough to show the content.
        for (int i = 0; i < 50 && initial.GetProperty("floatingWidth").GetDouble() < 200; i++) {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            initial = await _app.InvokeAsync("od.extension-tool-window.read", window, "CountText");
        }
        Assert.True(initial.GetProperty("floatingWidth").GetDouble() >= 200 && initial.GetProperty("floatingHeight").GetDouble() >= 200,
            "The floating tool window should open with a usable size: " + initial);

        var clicked = await _app.InvokeAsync("od.extension-tool-window.click", window, "IncrementButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), "Increment did not execute: " + clicked);
        await ReadUntilAsync("CountText", "Count: 1");
        // A nested object's property and a collection follow the extension too.
        await ReadUntilAsync("LastText", "Last: 1");
        await ReadUntilAsync("HistoryList", "Count: 1");
        // The first execution may still be finishing (CanExecute is false until its call returns).
        for (int i = 0; i < 50; i++) {
            clicked = await _app.InvokeAsync("od.extension-tool-window.click", window, "IncrementButton");
            if (clicked.GetProperty("executed").GetBoolean())
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(clicked.GetProperty("executed").GetBoolean(), "Increment did not execute again: " + clicked);
        await ReadUntilAsync("HistoryList", "Count: 2|Count: 1");

        var typed = await _app.InvokeAsync("od.extension-tool-window.set-text", window, "NameBox", "Ada");
        Assert.True(typed.GetProperty("success").GetBoolean(), "Typing failed: " + typed);
        await ReadUntilAsync("GreetingText", "Hello, Ada");

        // Reset is enabled by the extension only while Count is not 0 (AsyncCommand.CanExecute crosses the process).
        clicked = await _app.InvokeAsync("od.extension-tool-window.click", window, "ResetButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), "Reset should be enabled at Count 2: " + clicked);
        await ReadUntilAsync("CountText", "Count: 0");
        for (int i = 0; i < 50; i++) {
            clicked = await _app.InvokeAsync("od.extension-tool-window.click", window, "ResetButton");
            if (!clicked.GetProperty("executed").GetBoolean())
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.False(clicked.GetProperty("executed").GetBoolean(), "Reset should be disabled at Count 0: " + clicked);

        // A command parameter bound to an object of the data context reaches the extension as its own instance.
        clicked = await _app.InvokeAsync("od.extension-tool-window.click", window, "DescribeButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), "Describe did not execute: " + clicked);
        await ReadUntilAsync("LastText", "Described: own details");

        // A list's SelectedItem binding sets the extension's property to its own object, and back to none.
        var selected = await _app.InvokeAsync("od.extension-tool-window.select", window, "ChoiceList", 1);
        Assert.True(selected.GetProperty("success").GetBoolean() && selected.GetProperty("selected").GetInt32() == 1, "Selecting failed: " + selected);
        await ReadUntilAsync("SelectionText", "Selected: Beta (own)");
        selected = await _app.InvokeAsync("od.extension-tool-window.select", window, "ChoiceList", -1);
        Assert.True(selected.GetProperty("success").GetBoolean(), "Clearing the selection failed: " + selected);
        await ReadUntilAsync("SelectionText", "Selected: none");

        // The add-in host process ends: the pad starts it again and shows a fresh tool window.
        clicked = await _app.InvokeAsync("od.extension-tool-window.click", window, "ExitButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), "ExitHost did not execute: " + clicked);
        System.Text.Json.JsonElement restarted = default;
        for (int i = 0; i < 300; i++) {
            restarted = await _app.InvokeAsync("od.extension-tool-window.read", window, "GreetingText");
            if (restarted.GetProperty("success").GetBoolean() && restarted.GetProperty("restarts").GetInt32() == 1
                && restarted.GetProperty("text").GetString() == "Hello, nobody")
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(restarted.GetProperty("success").GetBoolean() && restarted.GetProperty("restarts").GetInt32() == 1
            && restarted.GetProperty("text").GetString() == "Hello, nobody", "The tool window was not recreated: " + restarted);
        await ReadUntilAsync("CountText", "Count: 0");
        clicked = await _app.InvokeAsync("od.extension-tool-window.click", window, "IncrementButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), "Increment did not execute after the restart: " + clicked);
        await ReadUntilAsync("CountText", "Count: 1");
        Assert.True((await _app.InvokeAsync("od.hide-pad", window)).GetProperty("hidden").GetBoolean(), "Could not hide the tool window.");
    }

    // Shell().ShowDialogAsync: the sample's dialog shows the extension's XAML bound to a data context that stays in the
    // add-in host; typing, a command of the data context and the dialog's OK button all reach the extension.
    [Fact]
    public async Task ExtensionCommand_ShowsADialog()
    {
        var started = await _app.InvokeAsync("od.menu.start-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleDialogCommand");
        Assert.True(started.GetProperty("success").GetBoolean() && started.GetProperty("started").GetBoolean(), "The sample command did not start: " + started);

        System.Text.Json.JsonElement read = default;
        for (int i = 0; i < 300; i++) {
            read = await _app.InvokeAsync("od.extension-dialog.read", "PromptText");
            if (read.GetProperty("success").GetBoolean() && read.GetProperty("shown").GetBoolean())
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(read.GetProperty("shown").GetBoolean(), "The dialog never showed: " + read);
        Assert.Equal("Extensibility sample dialog", read.GetProperty("title").GetString());

        var typed = await _app.InvokeAsync("od.extension-dialog.set-text", "DialogNameBox", "ada");
        if (!typed.GetProperty("success").GetBoolean())
            Assert.Fail("Typing failed: " + typed + Environment.NewLine + "Output of the sample (it names the result of a dialog that closed): "
                + (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString());
        var clicked = await _app.InvokeAsync("od.extension-dialog.click", "UpperButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), "Upper did not execute: " + clicked);
        for (int i = 0; i < 100; i++) {
            read = await _app.InvokeAsync("od.extension-dialog.read", "DialogNameBox");
            if (read.GetProperty("text").GetString() == "ADA")
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Equal("ADA", read.GetProperty("text").GetString());

        clicked = await _app.InvokeAsync("od.extension-dialog.click", "OKButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), "OK did not execute: " + clicked);
        string output = "";
        for (int i = 0; i < 100 && !output.Contains("dialog: OK; name: ADA"); i++) {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString() ?? "";
        }
        Assert.Contains("dialog: OK; name: ADA", output);
        read = await _app.InvokeAsync("od.extension-dialog.read", "PromptText");
        Assert.False(read.GetProperty("shown").GetBoolean(), "The dialog is still shown: " + read);
    }

    // Change subscriptions (phase 2): the sample subscribes to document events, then a scratch C# file is opened,
    // saved and closed through the IDE, and the listener reports the three events in that order.
    [Fact]
    public async Task ExtensionCommand_ReceivesDocumentEvents()
    {
        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleWatchDocumentsCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);

        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-extensibility-events-" + Guid.NewGuid().ToString("N") + ".cs");
        System.IO.File.WriteAllText(file, "class Watched {}\n");
        try {
            var opened = await _app.InvokeAsync("od.open-file", file);
            Assert.True(opened.GetProperty("opened").GetBoolean(), "The scratch file did not open: " + opened);
            var saved = await _app.InvokeAsync("od.file.save", file);
            Assert.True(saved.GetProperty("success").GetBoolean(), "Save failed: " + saved);
            var closed = await _app.InvokeAsync("od.close-active-view");
            Assert.True(closed.GetProperty("success").GetBoolean(), "Close failed: " + closed);

            string[] expected = { "event: Opened " + file, "event: Saving " + file, "event: Saved " + file, "event: Closed " + file };
            string output = "";
            for (int i = 0; i < 100; i++) {
                output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
                if (output.Contains(expected[3]) && output.Contains("event: Hidden " + file))
                    break;
                await Task.Delay(200, TestContext.Current.CancellationToken);
            }
            int[] positions = expected.Select(line => output.IndexOf(line, StringComparison.Ordinal)).ToArray();
            Assert.True(positions.All(p => p >= 0) && positions.Zip(positions.Skip(1)).All(p => p.First < p.Second),
                "Expected opened, saving, saved, closed in order; output:\n" + output);
            // Shown when it came to the front, hidden when it was closed.
            int shown = output.IndexOf("event: Shown " + file, StringComparison.Ordinal);
            int hidden = output.IndexOf("event: Hidden " + file, StringComparison.Ordinal);
            Assert.True(shown >= 0 && hidden > shown, "Expected shown, then hidden; output:\n" + output);
        } finally {
            System.IO.File.Delete(file);
        }
    }

    // ToolWindowPlacement.DocumentWell: the tool window opens as a view in the document area (not a pad), renders the same
    // Remote UI, runs its commands out of process, and is selected again rather than opened twice.
    [Fact]
    public async Task ExtensionCommand_ShowsADocumentWindow()
    {
        const string window = "OpenDevelop.ExtensibilitySample.SampleDocumentWindow";
        async Task<System.Text.Json.JsonElement> ReadUntilAsync(string expected)
        {
            System.Text.Json.JsonElement read = default;
            for (int i = 0; i < 100; i++) {
                read = await _app.InvokeAsync("od.extension-tool-window.read", window, "CountText");
                if (read.GetProperty("success").GetBoolean() && read.GetProperty("text").GetString() == expected)
                    return read;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.Fail($"CountText never showed '{expected}': {read}");
            return read;
        }
        for (int run = 0; run < 2; run++) {
            var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleShowDocumentWindowCommand");
            Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);
        }
        var read = await ReadUntilAsync("Count: 0");
        Assert.True(read.GetProperty("document").GetBoolean(), "Expected a document-area view: " + read);
        var clicked = await _app.InvokeAsync("od.extension-tool-window.click", window, "IncrementButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), "Increment did not execute: " + clicked);
        await ReadUntilAsync("Count: 1"); // one view: the second show selected the first
    }

    // DocumentEditor: opening a .odsample file shows the sample's custom editor with the file's text; typing in it
    // makes the file dirty, and saving writes the edited text.
    [Fact]
    public async Task ExtensionDocumentEditor_OpensEditsAndSavesAFile()
    {
        const string editor = "OpenDevelop.ExtensibilitySample.SampleDocumentEditor";
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-extensibility-editor-" + Guid.NewGuid().ToString("N") + ".odsample");
        await System.IO.File.WriteAllTextAsync(file, "first", TestContext.Current.CancellationToken);
        try {
            var opened = await _app.InvokeAsync("od.open-file", file);
            Assert.Equal("ICSharpCode.SharpDevelop.Extensibility.ExtensionEditorView", opened.GetProperty("viewContentType").GetString());
            async Task ReadUntilAsync(string element, string expected)
            {
                System.Text.Json.JsonElement read = default;
                for (int i = 0; i < 100; i++) {
                    read = await _app.InvokeAsync("od.extension-tool-window.read", editor, element);
                    if (read.GetProperty("success").GetBoolean() && read.GetProperty("text").GetString() == expected)
                        return;
                    await Task.Delay(100, TestContext.Current.CancellationToken);
                }
                Assert.Fail($"{element} never showed '{expected}': {read}");
            }
            await ReadUntilAsync("EditorBox", "first");
            await ReadUntilAsync("PathText", file);
            Assert.False((await _app.InvokeAsync("od.file.is-dirty", file)).GetProperty("isDirty").GetBoolean());

            var typed = await _app.InvokeAsync("od.extension-tool-window.set-text", editor, "EditorBox", "second");
            Assert.True(typed.GetProperty("success").GetBoolean(), "set-text failed: " + typed);
            bool dirty = false;
            for (int i = 0; i < 100 && !dirty; i++) {
                dirty = (await _app.InvokeAsync("od.file.is-dirty", file)).GetProperty("isDirty").GetBoolean();
                if (!dirty)
                    await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.True(dirty, "Typing in the custom editor did not make the file dirty.");

            var saved = await _app.InvokeAsync("od.file.save", file);
            Assert.True(saved.GetProperty("success").GetBoolean() && !saved.GetProperty("isDirty").GetBoolean(), "Save failed: " + saved);
            Assert.Equal("second", await System.IO.File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
            // The editor's model hears about the save (TextDocumentModel.Saved).
            await ReadUntilAsync("SavedText", "Saved: second");
        } finally {
            await _app.InvokeAsync("od.close-all-document-views");
            System.IO.File.Delete(file);
        }
    }

    // CustomTool: saving a project item whose Generator metadata names the sample's tool writes its output beside it
    // and adds it to the project as a dependent item; the tool runs in the sample's add-in host process.
    [Fact]
    public async Task ExtensionCustomTool_GeneratesCodeWhenTheItemIsSaved()
    {
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-extensibility-customtool-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        string project = System.IO.Path.Combine(folder, "P.csproj");
        string input = System.IO.Path.Combine(folder, "Notes.odsample");
        string output = System.IO.Path.Combine(folder, "Notes.Designer.cs");
        var ct = TestContext.Current.CancellationToken;
        await System.IO.File.WriteAllTextAsync(project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <RootNamespace>P.Root</RootNamespace>
              </PropertyGroup>
              <ItemGroup>
                <None Include="Notes.odsample" Generator="OdSampleGenerator" />
              </ItemGroup>
            </Project>
            """, ct);
        await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(folder, "P.slnx"), "<Solution>\n  <Project Path=\"P.csproj\" />\n</Solution>\n", ct);
        await System.IO.File.WriteAllTextAsync(input, "first", ct);
        try {
            Assert.True((await _app.InvokeAsync("od.open-solution", System.IO.Path.Combine(folder, "P.slnx"))).GetProperty("success").GetBoolean());
            await _app.InvokeAsync("od.open-file", input);
            // The box exists before the add-in host's text reaches it, and that text would replace what is typed until then.
            System.Text.Json.JsonElement shown = default;
            for (int i = 0; i < 100; i++) {
                shown = await _app.InvokeAsync("od.extension-tool-window.read", "OpenDevelop.ExtensibilitySample.SampleDocumentEditor", "EditorBox");
                if (shown.GetProperty("success").GetBoolean() && shown.GetProperty("text").GetString() == "first")
                    break;
                await Task.Delay(100, ct);
            }
            Assert.True(shown.GetProperty("success").GetBoolean() && shown.GetProperty("text").GetString() == "first", "the editor does not show the file: " + shown);
            System.Text.Json.JsonElement typed = default;
            for (int i = 0; i < 100; i++) {
                typed = await _app.InvokeAsync("od.extension-tool-window.set-text", "OpenDevelop.ExtensibilitySample.SampleDocumentEditor", "EditorBox", "say \"hi\"");
                if (typed.GetProperty("success").GetBoolean())
                    break;
                await Task.Delay(100, ct);
            }
            Assert.True(typed.GetProperty("success").GetBoolean(), "set-text failed: " + typed);
            for (int i = 0; i < 100 && !(await _app.InvokeAsync("od.file.is-dirty", input)).GetProperty("isDirty").GetBoolean(); i++)
                await Task.Delay(100, ct);
            Assert.True((await _app.InvokeAsync("od.file.is-dirty", input)).GetProperty("isDirty").GetBoolean(), "typing did not change the document");
            Assert.True((await _app.InvokeAsync("od.file.save", input)).GetProperty("success").GetBoolean());

            // The file may exist before the tool has written all of it, so poll for the content.
            const string Expected = "public const string Value = \"say \\\"hi\\\"\";";
            string generated = "(no file)";
            for (int i = 0; i < 300 && !generated.Contains(Expected); i++) {
                await Task.Delay(100, ct);
                try {
                    if (System.IO.File.Exists(output))
                        generated = await System.IO.File.ReadAllTextAsync(output, ct);
                } catch (System.IO.IOException) { } // being written
            }
            Assert.True(generated.Contains(Expected), "The custom tool did not generate " + Expected + " from " + await System.IO.File.ReadAllTextAsync(input, ct)
                + Environment.NewLine + output + ":" + Environment.NewLine + generated);
            Assert.Contains("namespace P.Root", generated);
            string saved = "";
            for (int i = 0; i < 100 && !(saved.Contains("<LastGenOutput>") && saved.Contains("<DependentUpon>")); i++) {
                await Task.Delay(100, ct);
                saved = await System.IO.File.ReadAllTextAsync(project, ct);
            }
            // The SDK's wildcard includes the file already, so the project only updates it.
            Assert.Contains("<Compile Update=\"Notes.Designer.cs\"", saved);
            Assert.DoesNotContain("Include=\"Notes.Designer.cs\"", saved);
            Assert.Contains("<DependentUpon>Notes.odsample</DependentUpon>", saved);
            Assert.Contains("<LastGenOutput>Notes.Designer.cs</LastGenOutput>", saved);
        } finally {
            await _app.InvokeAsync("od.close-all-document-views");
            await _app.InvokeAsync("od.close-solution");
            try { System.IO.Directory.Delete(folder, true); } catch (System.IO.IOException) { }
        }
    }

    // Shell().OpenTerminalAsync: the sample starts a titled program in the integrated terminal (after asking
    // Workspaces().IsTrustedForAsync, which it reports).
    [Fact]
    public async Task ExtensionCommand_OpensATerminal()
    {
        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleTerminalCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);
        string sessions = "";
        for (int i = 0; i < 100 && !sessions.Contains("Extensibility Sample Terminal"); i++) {
            sessions = (await _app.InvokeAsync("od.terminal.list")).ToString();
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Contains("Extensibility Sample Terminal", sessions);
        string output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
        Assert.Contains("terminal trusted: True", output);
    }

    // CommandConfiguration.RunAtStartup: the IDE ran the sample's startup command once, when its main window rendered.
    // The line that command wrote cannot be the evidence: the Output pad clears every category when the solution
    // changes, which an earlier test of this fixture usually caused. The sample counts its runs and reports them.
    [Fact]
    public async Task ExtensionCommand_RunsAtStartup()
    {
        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleStartupReportCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);
        string output = "";
        for (int i = 0; i < 100 && !output.Contains("startup activations: "); i++) {
            var read = await _app.InvokeAsync("od.output-text", "Extensibility Sample");
            output = read.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "";
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Matches(@"startup activations: 1(\r|\n|$)", output);
    }

    // Workspaces().GetRecentSolutionsAsync / OpenSolutionAsync: after the solution is closed, the sample reopens the most
    // recent one, which is the fixture solution it just closed.
    [Fact]
    public async Task ExtensionCommand_OpensTheMostRecentSolution()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        var closed = await _app.InvokeAsync("od.close-solution");
        Assert.True(closed.GetProperty("success").GetBoolean(), "Close failed: " + closed);

        // Started, not run: the solution load posts its own main-thread work, which od.menu.invoke-path (blocking the main
        // thread in JoinableTaskFactory.Run) would never let run. A menu click does not block.
        var started = await _app.InvokeAsync("od.menu.start-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleOpenRecentCommand");
        Assert.True(started.GetProperty("success").GetBoolean() && started.GetProperty("started").GetBoolean(), "The sample command did not start: " + started);
        string solution = System.Text.RegularExpressions.Regex.Escape(System.IO.Path.ChangeExtension(System.IO.Path.GetFullPath(_app.SolutionExplorerFixturePath), null)) + @"\.slnx?";
        var expected = new System.Text.RegularExpressions.Regex("recent: " + solution + " opened: True");
        string output = "";
        for (int i = 0; i < 100 && !expected.IsMatch(output); i++) {
            output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.True(expected.IsMatch(output), "Expected the fixture to be reopened; output:\n" + output);
    }

    // Unloading a project replaces it in the solution with a placeholder, and reloading puts the project back: the
    // listener sees it removed, then added (the solution's Projects collection), with the project's file.
    [Fact]
    public async Task ExtensionCommand_ReceivesProjectRemovedAndAdded()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string project = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName, ProjectName + ".csproj");
        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleWatchSolutionCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);
        try {
            var unloaded = await _app.InvokeAsync("od.project.unload", project);
            Assert.True(unloaded.GetProperty("success").GetBoolean(), "Unload failed: " + unloaded);
        } finally {
            var reloaded = await _app.InvokeAsync("od.project.reload", project);
            Assert.True(reloaded.GetProperty("success").GetBoolean(), "Reload failed: " + reloaded);
        }
        string expected = "ProjectRemoved " + project + " | ProjectAdded " + project;
        string output = "";
        for (int i = 0; i < 100 && !output.Contains(expected); i++) {
            output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.True(output.Contains(expected), "Expected removed, then added; output:\n" + output);
    }

    // Editor().SubscribeAsync: typing into an open editor reaches the out-of-process listener with a fresh snapshot.
    [Fact]
    public async Task ExtensionCommand_ReceivesTextChanges()
    {
        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleWatchTextCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);

        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-extensibility-text-" + Guid.NewGuid().ToString("N") + ".cs");
        System.IO.File.WriteAllText(file, "class Typed {}\n");
        try {
            var opened = await _app.InvokeAsync("od.open-file", file);
            Assert.True(opened.GetProperty("opened").GetBoolean(), "The scratch file did not open: " + opened);
            var typed = await _app.InvokeAsync("od.editor.type-text", "// hi\n", 0);
            Assert.True(typed.GetProperty("success").GetBoolean(), "Typing failed: " + typed);

            string expected = "text changed: " + file + " now starts with // hi";
            string output = "";
            for (int i = 0; i < 100 && !output.Contains(expected); i++) {
                output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
                await Task.Delay(200, TestContext.Current.CancellationToken);
            }
            Assert.True(output.Contains(expected), "Expected the typed line in a snapshot; output:\n" + output);
            await _app.InvokeAsync("od.test.suppressed-dialogs", true);
            await _app.InvokeAsync("od.close-active-view");
        } finally {
            System.IO.File.Delete(file);
        }
    }

    // Workspaces().SubscribeAsync: closing and opening a solution in the IDE reaches the out-of-process listener in order.
    [Fact]
    public async Task ExtensionCommand_ReceivesSolutionEvents()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "OpenDevelop.ExtensibilitySample.SampleWatchSolutionCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The sample command did not run: " + ran);

        var closed = await _app.InvokeAsync("od.close-solution");
        Assert.True(closed.GetProperty("success").GetBoolean(), "Close failed: " + closed);
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);

        // The IDE opens the fixture's .slnx next to the .sln the fixture names, and reports the file it opened.
        string solution = System.Text.RegularExpressions.Regex.Escape(System.IO.Path.ChangeExtension(System.IO.Path.GetFullPath(_app.SolutionExplorerFixturePath), null)) + @"\.slnx?";
        // The listener's lines carry its whole history: the pad loses the text written before the close.
        var expected = new System.Text.RegularExpressions.Regex("solution events: Closed " + solution + @" \| Opened " + solution);
        string output = "";
        for (int i = 0; i < 100 && !expected.IsMatch(output); i++) {
            output = (await _app.InvokeAsync("od.output-text", "Extensibility Sample")).GetProperty("text").GetString()!;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.True(expected.IsMatch(output), "Expected closed, then opened; output:\n" + output);
    }

    // A [Contribution] Templates property of an OpenDevelop.Extensibility extension (the sample): the IDE installs its
    // dotnet new item template from the add-in folder and the New File dialog lists it.
    [Fact]
    public async Task NewFileDialog_ListsAnExtensionsTemplate()
    {
        var targetDirectory = Path.Combine(Path.GetTempPath(), "opendevelop-new-file-" + Guid.NewGuid().ToString("N"));
        const string itemName = "FromExtension";
        try
        {
            Directory.CreateDirectory(targetDirectory);
            Assert.True((await _app.InvokeAsync("od.new-item-dialog", targetDirectory)).GetProperty("started").GetBoolean());
            await NewProjectDialogIntegrationTests.WaitForWindowAsync(_app, "NewItemWindow");
            await NewProjectDialogIntegrationTests.WaitForTemplatesAsync(_app, "item");
            var submitted = await _app.InvokeAsync("od.new-item-dialog.create", "Extensibility Sample File", itemName);
            Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());

            var output = Path.Combine(targetDirectory, itemName + ".odsample");
            await NewProjectDialogIntegrationTests.WaitForFileAsync(output);
            Assert.StartsWith("Created from the extensibility sample template: ", await File.ReadAllTextAsync(output));
        }
        finally
        {
            await _app.InvokeAsync("od.new-item-dialog.close");
            await _app.InvokeAsync("od.close-all-document-views");
            if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, recursive: true);
        }
    }

    // The sample's sources run in the add-in host process.
    [Fact]
    public Task CompletionSource_OutOfProcess_ShowsItsList_AndItsToolTip() => ExtensionCompletionTests.WithFileAsync(_app, ".sample", "to ", async file =>
    {
        await _app.InvokeAsync("od.editor.type-text", "@", 3);
        var status = await ExtensionCompletionTests.CompletionAsync(_app, "ada");
        Assert.Equal(2, status.GetProperty("totalCount").GetInt32());
        await _app.InvokeAsync("od.editor.type-text", "some");
        await ExtensionCompletionTests.CompletionAsync(_app, "someone");

        // Ctrl+Space asks anew, for the name typed so far.
        Assert.True((await _app.InvokeAsync("od.editor.complete")).GetProperty("success").GetBoolean());
        Assert.Equal("some", (await ExtensionCompletionTests.CompletionAsync(_app, "someone")).GetProperty("typed").GetString());

        // ';' chooses the item, whose text the source gives only now, and is typed behind it.
        string line = null!;
        await _app.InvokeAsync("od.editor.type-text", ";");
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            line = (await _app.InvokeAsync("od.editor.type-text", "")).GetProperty("lineText").GetString()!;
            return line == "to @someone-resolved;";
        }, TimeSpan.FromSeconds(30)), "the chosen item's text is missing: " + line);

        var toolTip = await _app.InvokeAsync("od.editor.tooltip", 3);
        Assert.Equal("Sample: a name follows", toolTip.GetProperty("text").GetString());
        Assert.False((await _app.InvokeAsync("od.editor.tooltip", 0)).GetProperty("handled").GetBoolean());
    });
}
