// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

// Consolidated workbench-level integration tests (editor, solutions, projects, search,
// error list, XML editing, SDK/slnx handling, startup). Originally split across BuildTests,
// SdkTests, SlnxLoadingTests, SolutionExplorerAndEditorTests, SolutionExplorerCrudTests,
// SearchAndReplaceTests, SaveAndDirtyStateTests, XmlEditorTests, ErrorListTests,
// ProjectBrowserTests and StartupTests.

using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace OpenDevelop.IntegrationTests;

[Collection("20 General workbench fixture")]
public sealed class WorkbenchTests
{
    readonly OpenDevelopAppFixture _app;

    const string ProjectName = "SampleApp";
    public WorkbenchTests(OpenDevelopAppFixture app)
    {
        _app = app;
    }

    // The main window remembers the focused element of a floating pad. Where all windows share one surface (Android, a
    // browser page), that element got its own commands back from there until the stack overflowed (fixed by OpenAvalon 205);
    // the desktop never looped. A command that nobody handles must reach the pad's list once.
    [Fact]
    public async Task FloatingPad_IsAskedOnceForACommandNobodyHandles()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        await _app.InvokeAsync("od.show-pad", "ErrorListPad");
        try
        {
            var floated = await _app.InvokeAsync("od.layout.float", "ErrorList", true);
            Assert.True(floated.GetProperty("success").GetBoolean() && floated.GetProperty("floating").GetBoolean(), "The Error List did not float: " + floated);

            // The window of the floated pad is shown asynchronously, and the pad has no list before that.
            JsonElement answer = default;
            for (int i = 0; i < 50; i++)
            {
                answer = await _app.InvokeAsync("od.layout.query-command", "ErrorList");
                if (answer.GetProperty("success").GetBoolean())
                    break;
                await Task.Delay(100);
            }
            Assert.True(answer.GetProperty("success").GetBoolean(), "The pad was not asked: " + answer);
            Assert.True(answer.GetProperty("asked").GetInt32() == 1, "The list should be asked once: " + answer);
        }
        finally
        {
            await _app.InvokeAsync("od.layout.float", "ErrorList", false);
        }
        var position = await _app.InvokeAsync("od.layout.pane-position", "ErrorList");
        Assert.False(position.GetProperty("isFloating").GetBoolean(), "The Error List did not dock again: " + position);
    }

    // The pane of the right side goes with its last pad, so that a floating pad has none to go back to: docking it threw
    // "Operation is not valid due to the current state of the object". Another floating pad's window is no place for it either.
    [Fact]
    public async Task FloatingPad_DocksAgain_WhenItsPaneIsGone()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        await _app.InvokeAsync("od.show-pad", "PropertyPad");
        var pads = await _app.InvokeAsync("od.layout.anchorables");
        var onTheRight = pads.GetProperty("items").EnumerateArray()
            .Where(pad => pad.GetProperty("visible").GetBoolean() && !pad.GetProperty("floating").GetBoolean() && pad.GetProperty("side").GetString() == "Right")
            .Select(pad => pad.GetProperty("ContentId").GetString()!).ToList();
        Assert.Contains("PropertyPad", onTheRight);
        // The first floating window would be found first: the pad docks while the Error List floats.
        var others = onTheRight.Where(id => id != "PropertyPad").Append("ErrorList").ToList();
        await _app.InvokeAsync("od.show-pad", "ErrorListPad");
        try
        {
            foreach (string id in others.Append("PropertyPad"))
            {
                var floated = await _app.InvokeAsync("od.layout.float", id, true);
                Assert.True(floated.GetProperty("success").GetBoolean() && floated.GetProperty("floating").GetBoolean(), id + " did not float: " + floated);
            }

            var docked = await _app.InvokeAsync("od.layout.float", "PropertyPad", false);
            Assert.True(docked.GetProperty("success").GetBoolean() && !docked.GetProperty("floating").GetBoolean(), "The pad did not dock: " + docked);
            var position = await _app.InvokeAsync("od.layout.pane-position", "PropertyPad");
            Assert.False(position.GetProperty("isFloating").GetBoolean(), "The pad still floats: " + position);
            Assert.Equal("Right", position.GetProperty("side").GetString());
        }
        finally
        {
            foreach (string id in others.Append("PropertyPad"))
                await _app.InvokeAsync("od.layout.float", id, false);
        }
        pads = await _app.InvokeAsync("od.layout.anchorables");
        Assert.DoesNotContain(pads.GetProperty("items").EnumerateArray(), pad => pad.GetProperty("floating").GetBoolean()
            && others.Append("PropertyPad").Contains(pad.GetProperty("ContentId").GetString()));
    }

    // The restore that starts by itself after a solution was opened may end while the user debugs or reads the build's output:
    // each of its lines selected its own category in the Output pad. The host of a designer writes its log in the same way.
    [Fact]
    public async Task OutputPad_KeepsWhatTheUserReads_WhenARestoreOrADesignerWrites()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        await _app.InvokeAsync("od.show-pad", "CompilerMessageView");
        Assert.Equal("Debug", await AppendAsync("Debug", "from the program"));
        Assert.Equal("Debug", await AppendAsync("Restore", "a late line"));
        Assert.Contains("a late line", (await _app.InvokeAsync("od.output-text", "Restore")).GetProperty("text").GetString());
        Assert.Equal("Debug", await AppendAsync("WinForms", "Design host opened"));
        // What the user started still shows itself.
        Assert.Equal("Build", await AppendAsync("Build", "a line of the build"));

        async Task<string?> AppendAsync(string category, string text)
            => (await _app.InvokeAsync("od.output-append", category, text)).GetProperty("selectedCategory").GetString();
    }

    // The host's JoinableTaskContext (doc/technotes/extensibility-v2-design.md, phase 0): on the real WPF
    // dispatcher, a synchronous JoinableTaskFactory.Run on the UI thread waits for work that goes to the thread
    // pool and back to the UI thread through SD.MainThread.InvokeAsync and SD.FileService.GetFileContentAsync.
    // Before phase 0 those were plain dispatcher operations and this wait deadlocked the IDE, which the timeout
    // below turns into a failure instead of a hung run.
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
        var sample = await OpenIsolatedSampleAppCopyAsync();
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
            DeleteIsolatedSampleApp(sample);
        }
    }

    // Remote UI (phase 4): the sample's command shows its tool window, which the IDE renders from XAML in a floating
    // pad and binds to a copy of the data context living in the add-in host process. A button runs the extension's
    // command (the count, a nested object's text and a list come back), and typing in a TextBox reaches the extension
    // (its greeting comes back).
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

    [Fact]
    public async Task AddInPads_ShowTheControlsTheirToolWindowsWrap()
    {
        foreach (var (pad, content) in new[] {
            ("ICSharpCode.SharpDevelop.Gui.Pads.BreakPointsPad", "BookmarkPadContent"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.CallStackPad", "ListView"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.LoadedModulesPad", "ListView"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.ThreadsPad", "DockPanel"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.ProcessesPad", "ListView"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.TasksPad", "ListView"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.LiveVisualTreePad", "DockPanel"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.LivePropertyExplorerPad", "DockPanel"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.ParallelStacksPad", "DockPanel"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.ParallelWatchPad", "DockPanel"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.MemoryPad", "DockPanel"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.RegistersPad", "ListView"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.SnapshotsPad", "Grid"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.DisassemblyPad", "ListBox"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.LocalVarPad", "DockPanel"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.WatchPad", "Grid"),
            ("ICSharpCode.SharpDevelop.Gui.Pads.ConsolePad", "Grid"),
            ("ICSharpCode.UnitTesting.UnitTestsPad", "UnitTestsPadView"),
            ("ICSharpCode.XmlEditor.XPathQueryPad", "XPathQueryPadContent"),
            ("ICSharpCode.WpfDesign.AddIn.ThumbnailViewPad", "TextBlock"),
            ("FSharpBinding.FSharpInteractive", "Grid"),
        })
        {
            var shown = await _app.InvokeAsync("od.show-pad", pad);
            Assert.True(shown.GetProperty("found").GetBoolean(), $"No {pad}: {shown}");
            Assert.Equal((pad, content), (shown.GetProperty("className").GetString(), shown.GetProperty("content").GetString()));
            Assert.True((await _app.InvokeAsync("od.hide-pad", pad)).GetProperty("hidden").GetBoolean(), "Could not hide " + pad);
        }
    }

    [Fact]
    public async Task ExtensionCommand_ShowsARemoteUiToolWindow()
    {
        const string window = "OpenDevelop.ExtensibilitySample.SampleToolWindow";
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

    // Project Browser's Exclude From Project on a file an SDK-style project's default globs include writes a Remove
    // item (the glob cannot drop one file), as VS's project system does, and keeps the file on disk.
    [Fact]
    public async Task ExcludeFromProject_WritesARemoveItemForAGlobbedFile()
    {
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-exclude-glob-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        var ct = TestContext.Current.CancellationToken;
        string projectFile = System.IO.Path.Combine(folder, "Globs.csproj");
        await System.IO.File.WriteAllTextAsync(projectFile, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """, ct);
        await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(folder, "Keep.cs"), "class Keep {}\n", ct);
        await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(folder, "Drop.cs"), "class Drop {}\n", ct);
        await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(folder, "Globs.slnx"), "<Solution>\n  <Project Path=\"Globs.csproj\" />\n</Solution>\n", ct);
        try {
            Assert.True((await _app.InvokeAsync("od.open-solution", System.IO.Path.Combine(folder, "Globs.slnx"))).GetProperty("success").GetBoolean());
            System.Text.Json.JsonElement started = default;
            for (int i = 0; i < 100; i++) {
                started = await _app.InvokeAsync("od.project-browser.invoke-context-menu", "File", "ExcludeFromProject", "Drop.cs");
                if (started.TryGetProperty("started", out var ok) && ok.GetBoolean())
                    break;
                await Task.Delay(100, ct);
            }
            Assert.True(started.GetProperty("started").GetBoolean(), "Exclude From Project did not run: " + started);
            string text = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                text = await System.IO.File.ReadAllTextAsync(projectFile, ct);
                return text.Contains("Remove=\"Drop.cs\"", StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(20), initialDelayMs: 100, maxDelayMs: 500), "No Remove item was written: " + text);
            Assert.DoesNotContain("Keep.cs", text);
            Assert.True(System.IO.File.Exists(System.IO.Path.Combine(folder, "Drop.cs")), "Excluding must keep the file on disk.");
        } finally {
            try { System.IO.Directory.Delete(folder, true); } catch (System.IO.IOException) { }
        }
    }

    // The capabilities the IDE reports for a loaded project, which extensions' ActiveProjectCapability constraints match.
    [Fact]
    public async Task ProjectCapabilities_ReportWhatTheProjectFileAndFolderShow()
    {
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-capabilities-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(folder, "Properties"));
        var ct = TestContext.Current.CancellationToken;
        await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(folder, "Caps.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
              </PropertyGroup>
            </Project>
            """, ct);
        await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(folder, "Properties", "launchSettings.json"), "{}", ct);
        await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(folder, "Caps.slnx"), "<Solution>\n  <Project Path=\"Caps.csproj\" />\n</Solution>\n", ct);
        try {
            Assert.True((await _app.InvokeAsync("od.open-solution", System.IO.Path.Combine(folder, "Caps.slnx"))).GetProperty("success").GetBoolean());
            var result = await _app.InvokeAsync("od.project.capabilities");
            Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
            var capabilities = result.GetProperty("projects").GetProperty("Caps").EnumerateArray().Select(c => c.GetString()).ToList();
            foreach (var expected in new[] { "CSharp", "Managed", "CPS", "OpenProjectFile", "PackageReferences", "DependenciesTree", "MultiTarget", "LaunchProfiles", "EditAndContinue" })
                Assert.Contains(expected, capabilities);
            Assert.DoesNotContain("FolderPublish", capabilities);
        } finally {
            try { System.IO.Directory.Delete(folder, true); } catch (System.IO.IOException) { }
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
            for (int i = 0; i < 100 && !saved.Contains("Notes.Designer.cs"); i++) {
                await Task.Delay(100, ct);
                saved = await System.IO.File.ReadAllTextAsync(project, ct);
            }
            Assert.Contains("<Compile Include=\"Notes.Designer.cs\"", saved);
            Assert.Contains("<DependentUpon>Notes.odsample</DependentUpon>", saved);
            Assert.Contains("<LastGenOutput>Notes.Designer.cs</LastGenOutput>", saved);
        } finally {
            await _app.InvokeAsync("od.close-all-document-views");
            await _app.InvokeAsync("od.close-solution");
            try { System.IO.Directory.Delete(folder, true); } catch (System.IO.IOException) { }
        }
    }

    // The Settings editor (an in-process extension): opening a project's .settings file shows its settings; a setting
    // added and filled in there is saved to the file, its SettingsSingleFileGenerator writes Settings.Designer.cs and
    // the project gets an App.config with the setting's value.
    [Fact]
    public async Task SettingsEditor_AddsASetting_AndGeneratesTheClassAndAppConfig()
    {
        const string editor = "ICSharpCode.SettingsEditor.SettingsDocumentEditor";
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-settings-editor-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        string project = System.IO.Path.Combine(folder, "P.csproj");
        string input = System.IO.Path.Combine(folder, "Settings.settings");
        string output = System.IO.Path.Combine(folder, "Settings.Designer.cs");
        string appConfig = System.IO.Path.Combine(folder, "App.config");
        var ct = TestContext.Current.CancellationToken;
        await System.IO.File.WriteAllTextAsync(project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <RootNamespace>P.Root</RootNamespace>
              </PropertyGroup>
              <ItemGroup>
                <None Include="Settings.settings" Generator="SettingsSingleFileGenerator" />
              </ItemGroup>
            </Project>
            """, ct);
        await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(folder, "P.slnx"), "<Solution>\n  <Project Path=\"P.csproj\" />\n</Solution>\n", ct);
        await System.IO.File.WriteAllTextAsync(input, """
            <?xml version="1.0" encoding="utf-8"?>
            <SettingsFile xmlns="http://schemas.microsoft.com/VisualStudio/2004/01/settings" CurrentProfile="(Default)" GeneratedClassNamespace="P.Root" GeneratedClassName="Settings">
              <Profiles />
              <Settings />
            </SettingsFile>
            """, ct);
        async Task<System.Text.Json.JsonElement> RetryAsync(string action, params string[] args)
        {
            System.Text.Json.JsonElement result = default;
            for (int i = 0; i < 100; i++) {
                result = await _app.InvokeAsync(action, args);
                if (result.GetProperty("success").GetBoolean())
                    return result;
                await Task.Delay(100, ct);
            }
            Assert.Fail(action + " failed: " + result);
            return result;
        }
        try {
            Assert.True((await _app.InvokeAsync("od.open-solution", System.IO.Path.Combine(folder, "P.slnx"))).GetProperty("success").GetBoolean());
            var opened = await _app.InvokeAsync("od.open-file", input);
            Assert.Equal("ICSharpCode.SharpDevelop.Extensibility.ExtensionEditorView", opened.GetProperty("viewContentType").GetString());
            // The button's command is bound a moment after the content is there; until then a click does nothing.
            JsonElement click = default;
            for (int i = 0; i < 100; i++) {
                click = await RetryAsync("od.extension-tool-window.click", editor, "AddButton");
                if (click.GetProperty("executed").GetBoolean())
                    break;
                await Task.Delay(100, ct);
            }
            string name = "";
            for (int i = 0; i < 100 && name != "Setting1"; i++) {
                name = (await _app.InvokeAsync("od.extension-tool-window.read", editor, "NameBox")).GetProperty("text").GetString() ?? "";
                if (name != "Setting1")
                    await Task.Delay(100, ct);
            }
            Assert.True(name == "Setting1", $"The name box holds \"{name}\". Click: {click}; the editor's error: "
                + await _app.InvokeAsync("od.extension-tool-window.read", editor, "ErrorText") + "; its list: "
                + await _app.InvokeAsync("od.extension-tool-window.read", editor, "SettingsGrid") + "; the file: "
                + await _app.InvokeAsync("od.file.is-dirty", input));
            await RetryAsync("od.extension-tool-window.set-text", editor, "NameBox", "Greeting");
            await RetryAsync("od.extension-tool-window.set-text", editor, "ValueBox", "hello");
            for (int i = 0; i < 100 && !(await _app.InvokeAsync("od.file.is-dirty", input)).GetProperty("isDirty").GetBoolean(); i++)
                await Task.Delay(100, ct);
            Assert.True((await _app.InvokeAsync("od.file.save", input)).GetProperty("success").GetBoolean());

            string settings = await System.IO.File.ReadAllTextAsync(input, ct);
            Assert.Contains("Name=\"Greeting\"", settings);
            Assert.Contains("<Value Profile=\"(Default)\">hello</Value>", settings);
            for (int i = 0; i < 300 && !(System.IO.File.Exists(output) && System.IO.File.Exists(appConfig)); i++)
                await Task.Delay(100, ct);
            Assert.True(System.IO.File.Exists(output), "The settings generator wrote no " + output);
            string generated = await System.IO.File.ReadAllTextAsync(output, ct);
            Assert.Contains("namespace P.Root", generated);
            Assert.Contains("public string Greeting", generated);
            Assert.True(System.IO.File.Exists(appConfig), "No App.config was written");
            string config = "";
            for (int i = 0; i < 100 && !config.Contains("<value>hello</value>"); i++) {
                config = await System.IO.File.ReadAllTextAsync(appConfig, ct);
                if (!config.Contains("<value>hello</value>"))
                    await Task.Delay(100, ct);
            }
            Assert.Contains("<P.Root.Settings>", config);
            Assert.Contains("<setting name=\"Greeting\" serializeAs=\"String\">", config);
            Assert.Contains("<value>hello</value>", config);
            // The project file names the generator's output. App.config is not required there: the SDK project's default
            // None glob already contains it, and WorkspaceUpdateBatch.AddFile leaves a file the project contains as it is.
            string saved = "";
            for (int i = 0; i < 100 && !saved.Contains("Settings.Designer.cs"); i++) {
                await Task.Delay(100, ct);
                saved = await System.IO.File.ReadAllTextAsync(project, ct);
            }
            Assert.Contains("<LastGenOutput>Settings.Designer.cs</LastGenOutput>", saved);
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

    // The Start Page, ported to OpenDevelop.Extensibility: View > Start Page shows it in the document area with the
    // product version and its banner, and opening a solution closes it (its solution listener calls Shell().CloseToolWindowAsync).
    [Fact]
    public async Task StartPage_ShowsTheVersion_AndClosesWhenASolutionOpens()
    {
        const string window = "ICSharpCode.StartPage.StartPageToolWindow";
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        var closed = await _app.InvokeAsync("od.close-solution");
        Assert.True(closed.GetProperty("success").GetBoolean(), "Close failed: " + closed);
        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/View", "ICSharpCode.StartPage.ShowStartPageCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The Start Page command did not run: " + ran);
        System.Text.Json.JsonElement read = default;
        for (int i = 0; i < 100; i++) {
            read = await _app.InvokeAsync("od.extension-tool-window.read", window, "VersionText");
            if (read.GetProperty("success").GetBoolean() && (read.GetProperty("text").GetString() ?? "").StartsWith("OpenDevelop ", StringComparison.Ordinal))
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(read.GetProperty("success").GetBoolean() && read.GetProperty("document").GetBoolean(), "Expected the Start Page in the document area: " + read);
        Assert.StartsWith("OpenDevelop ", read.GetProperty("text").GetString());
        // The banner image ships beside the add-in and the IDE loads it from its full path.
        var banner = await _app.InvokeAsync("od.extension-tool-window.read", window, "BannerLeftImage");
        Assert.Matches(@"^\d+x\d+$", banner.GetProperty("text").GetString() ?? "(no image) " + banner);

        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        for (int i = 0; i < 100; i++) {
            read = await _app.InvokeAsync("od.extension-tool-window.read", window, "VersionText");
            if (!read.GetProperty("success").GetBoolean())
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.False(read.GetProperty("success").GetBoolean(), "The Start Page stayed open after the solution opened: " + read);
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

    [Fact]
    public async Task MainThread_JoinableTaskFactoryRunWaitsForMainThreadWorkWithoutDeadlock()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName, "Program.cs");
        var opened = await _app.InvokeAsync("od.open-file", file);
        Assert.True(opened.GetProperty("opened").GetBoolean(), "Program.cs did not open: " + opened);

        Task<JsonElement> probe = _app.InvokeAsync("od.threading.jtf-run-probe", file);
        Task finished = await Task.WhenAny(probe, Task.Delay(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
        Assert.True(finished == probe, "od.threading.jtf-run-probe did not return within 60 s: JoinableTaskFactory.Run on the UI thread deadlocked.");

        JsonElement result = await probe;
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.True(result.GetProperty("startedOnMainThread").GetBoolean(), result.ToString());
        Assert.True(result.GetProperty("leftMainThread").GetBoolean(), result.ToString());
        Assert.True(result.GetProperty("invokeAsyncRanOnMainThread").GetBoolean(), result.ToString());
        Assert.True(result.GetProperty("invokeAsyncNormalRanOnMainThread").GetBoolean(), result.ToString());
        Assert.True(result.GetProperty("invokeAsyncNormalTokenRanOnMainThread").GetBoolean(), result.ToString());
        Assert.Equal(System.IO.File.ReadAllText(file).Length, result.GetProperty("fileContentLength").GetInt32());
    }

    // Merged: BuildSolution_FixtureProjectBuildsSuccessfully, BuildSolution_OutputPadCapturesRealBuildLog,
    // BuildSolution_OutputPadIsActuallyShownNotJustPopulated, BuildSolution_UnknownProjectNameReturnsError
    // and ErrorList_IsEmptyAfterCleanBuild all open the same SolutionExplorerFixturePath and only read
    // back build/output/error-list state - no project or file mutation - so they share a single open
    // and a single clean build instead of five.
    [Fact]
    public async Task BuildSolution_ChecksResultOutputPadErrorListAndUnknownProject()
    {
        // Project CRUD scenarios may have just completed while their project-system refresh is
        // still draining. A clean-build assertion needs a genuine clean load; reusing that live
        // solution can cause BuildService to observe the previous refresh cancellation token.
        var reopened = await _app.ReopenSolutionAsync(_app.SolutionExplorerFixturePath);
        Assert.True(reopened.GetProperty("success").GetBoolean(), "The fixture solution did not reopen: " + reopened);
        await _app.InvokeAsync("od.error-list.clear");

        // --- was: BuildSolution_FixtureProjectBuildsSuccessfully ---
        // A rebuild: the assertions below read MSBuild's own log, and a plain build of an unchanged
        // fixture is skipped by the fast up-to-date check without running MSBuild at all.
        var result = await _app.InvokeAsync("od.build-solution", "", "rebuild");
        // An infrastructure failure ({"success":false,"error":"No solution is open."} and the like) carries no
        // "result"; reading it unguarded threw KeyNotFoundException and hid the error. Report the response instead.
        static string? BuildOutcome(JsonElement response)
            => response.TryGetProperty("result", out var value) ? value.GetString() : null;
        for (var attempt = 1;
             attempt < 3 && BuildOutcome(result) == "Cancelled";
             attempt++)
        {
            // Project reload completion and BuildService readiness are signaled on different UI
            // turns. A cancellation here means no compilation ran; wait for the reload queue and
            // retry the same clean build rather than treating that transient as a compiler result.
            await Task.Delay(500);
            result = await _app.InvokeAsync("od.build-solution", "", "rebuild");
        }

        Assert.True(result.TryGetProperty("success", out var buildSucceeded) && buildSucceeded.GetBoolean(),
            "od.build-solution reported an infrastructure failure, not a build failure: " + result);
        // Report the compiler's own output rather than just "Success vs Error" - see DescribeBuildAsync.
        if (BuildOutcome(result) != "Success"
            || result.GetProperty("errorCount").GetInt32() != 0
            || result.GetProperty("warningCount").GetInt32() != 0)
        {
            Assert.Fail(await _app.DescribeBuildAsync(result));
        }
        Assert.Empty(result.GetProperty("diagnostics").EnumerateArray());

        // --- was: BuildSolution_OutputPadCapturesRealBuildLog ---
        var output = await _app.InvokeAsync("od.output-text");

        Assert.Equal("Build", output.GetProperty("category").GetString());
        string text = output.GetProperty("text").GetString()!;
        Assert.Contains("Build started.", text);
        Assert.Contains("Build succeeded.", text);
        Assert.Contains("SampleApp", text);

        // --- was: BuildSolution_OutputPadIsActuallyShownNotJustPopulated ---
        // Regression test for the Output pad being tab-docked behind an unrelated pane on its first
        // show: this fixture uses a new private configuration directory for each launch, so the Output
        // pad is never part of a persisted layout - exactly the "never shown before" scenario
        // DockWorkspace.BeforeInsertAnchorable's ToolPaneModel.PreferredDockSide handling exists for.
        // Without that handling, AvalonDock's own AttachAnchorablesSource import falls back to
        // whatever pane hosts the active content (or the first pane it finds), so the Output pad ends
        // up as a background tab: od.output-text still returns the right build log (a different code
        // path - MessageViewCategory.Text), but the user never actually sees the pad pop up. isVisible
        // alone can't catch that regression (AvalonDock sets it even for a background tab); isSelected
        // is the front-most-tab-in-its-group flag that BuildService.BuildAsync's
        // SD.OutputPad.BuildCategory.Activate(bringPadToFront: true) call is supposed to guarantee.
        var status = await _app.InvokeAsync("od.output-pad.status");

        Assert.True(status.GetProperty("isVisible").GetBoolean(),
            "Output pad should be docked into the layout after a build");
        Assert.True(status.GetProperty("isSelected").GetBoolean(),
            "Output pad should be the front-most tab in its dock group after a build - if this is " +
            "false, the pad exists but is hidden behind another tab (the bug this test guards against)");

        // --- was: ErrorList_IsEmptyAfterCleanBuild ---
        var errorList = await _app.InvokeAsync("od.error-list");
        if (errorList.GetProperty("errorCount").GetInt32() != 0)
            Assert.Fail("Error List was not empty after a clean build. " + errorList + Environment.NewLine
                + await _app.DescribeBuildAsync(result));

        // --- was: BuildSolution_UnknownProjectNameReturnsError ---
        var unknownProjectResult = await _app.InvokeAsync("od.build-solution", "NoSuchProject");

        Assert.False(unknownProjectResult.GetProperty("success").GetBoolean());
        Assert.Contains("NoSuchProject", unknownProjectResult.GetProperty("error").GetString());
    }

    [Fact]
    public async Task SdkList_ReturnsDiscoveredSdksAndEffectiveSdk()
    {
        var result = await _app.InvokeAsync("od.sdk.list");

        // The DevFlow action serializes the anonymous type with its implicit PascalCase member
        // names (Label/RootPath/HighestSdkVersion), only "origin" and "selectedRootPath" are
        // explicitly cased.
        var effective = result.GetProperty("effective");
        Assert.True(effective.ValueKind == JsonValueKind.Object,
            "Expected an effective SDK; null means no .NET SDK 10 or newer is installed on this machine.");
        Assert.False(string.IsNullOrEmpty(effective.GetProperty("Label").GetString()),
            "Expected an effective SDK label to be resolved");
        Assert.False(string.IsNullOrEmpty(effective.GetProperty("RootPath").GetString()),
            "Expected the effective SDK to have a root path");
        Assert.False(string.IsNullOrEmpty(effective.GetProperty("HighestSdkVersion").GetString()),
            "Expected the effective SDK to report its highest version");
        Assert.True(SdkMajorVersion(effective.GetProperty("HighestSdkVersion").GetString()) >= 10,
            "OpenDevelop supports only .NET SDK 10 or newer; the effective SDK must never fall back to an older SDK.");

        var sdks = result.GetProperty("sdks").EnumerateArray().ToList();
        Assert.True(sdks.Count > 0, "Expected at least one discovered .NET SDK");
        Assert.Contains(sdks, s => s.GetProperty("RootPath").GetString() == effective.GetProperty("RootPath").GetString());
    }

    [Fact]
    public async Task SdkSelect_RoundTripsBetweenExplicitSdkAndSystemDefault()
    {
        var list = await _app.InvokeAsync("od.sdk.list");
        var sdks = list.GetProperty("sdks").EnumerateArray().ToList();
        Assert.True(sdks.Count > 0, "Expected at least one discovered .NET SDK");
        var target = sdks.First(s => SdkMajorVersion(s.GetProperty("HighestSdkVersion").GetString()) >= 10)
            .GetProperty("RootPath").GetString()!;

        try
        {
            var selected = await _app.InvokeAsync("od.sdk.select", target);
            Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());
            Assert.Equal(target, selected.GetProperty("effective").GetProperty("RootPath").GetString());
        }
        finally
        {
            // Restore the system default so the shared app instance keeps behaving normally
            // for every later test in this collection.
            var restored = await _app.InvokeAsync("od.sdk.select", "");
            Assert.True(restored.GetProperty("success").GetBoolean(), restored.ToString());

            var after = await _app.InvokeAsync("od.sdk.list");
            var effectiveRoot = after.GetProperty("effective").GetProperty("RootPath").GetString();
            Assert.False(string.IsNullOrEmpty(effectiveRoot));
        }
    }

    static int SdkMajorVersion(string? version)
    {
        return int.TryParse(version?.Split('.')[0], out var major) ? major : -1;
    }

    [Fact]
    public async Task OpenSlnx_LoadsSolutionExplorerFixture()
    {
        var result = await _app.ReopenSolutionAsync(_app.SlnxFixturePath);

        Assert.True(result.GetProperty("success").GetBoolean());
        Assert.Equal(_app.SlnxFixturePath, result.GetProperty("currentSolution").GetString());
    }

    [Fact]
    public async Task OpenSlnx_WithEmptyFolderElement_DoesNotHang()
    {
        // Regression test for a hang reported when opening JexusManager's .slnx: it declares an
        // empty placeholder folder (<Folder Name="/.nuget/" />, self-closing, no children), a
        // common convention for a "Solution Items"-style folder. SlnxSolutionLoader.ReadFolderContents
        // only advanced the XmlReader past a <Folder> when it had children; for a self-closing one it
        // returned without moving the reader, so the caller's while loop kept re-reading the exact
        // same node forever - allocating a brand new SolutionFolder on every iteration, on the UI
        // thread, until the process ran out of memory. Worked on a copy since this rewrites the .slnx.
        var workingDir = Path.Combine(Path.GetTempPath(), "SlnxEmptyFolderTests-" + Guid.NewGuid().ToString("N"));
        CopyFixtureDirectory(Path.GetDirectoryName(_app.SlnxFixturePath)!, workingDir);
        var slnxPath = Path.Combine(workingDir, Path.GetFileName(_app.SlnxFixturePath));

        try
        {
            var original = File.ReadAllText(slnxPath);
            var withEmptyFolder = original.Replace("<Solution>", "<Solution>\n  <Folder Name=\"/.nuget/\" />");
            Assert.Contains("<Folder Name=\"/.nuget/\" />", withEmptyFolder);
            File.WriteAllText(slnxPath, withEmptyFolder);

            var result = await _app.ReopenSolutionAsync(slnxPath);

            Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
            Assert.Equal(slnxPath, result.GetProperty("currentSolution").GetString());

            // The loader must have kept going past the empty folder and loaded the real project(s),
            // not bailed out into an empty shell.
            var tree = await _app.InvokeAsync("od.solution-tree");
            Assert.Equal(slnxPath, tree.GetProperty("solutionFile").GetString());
            Assert.NotEmpty(tree.GetProperty("projects").EnumerateArray().ToList());
        }
        finally
        {
            try { Directory.Delete(workingDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task OpenSln_MigratesToSlnxAndOpensTheSlnx()
    {
        // Opening a classic .sln converts it to the XML .slnx format first and opens that, so the
        // solution the workbench ends up holding is the .slnx sitting next to the original.
        // Worked on a copy: migration writes a new file next to the solution, and this repo's
        // fixture is tracked.
        var workingDir = Path.Combine(Path.GetTempPath(), "SlnMigrateTests-" + Guid.NewGuid().ToString("N"));
        CopyFixtureDirectory(Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, workingDir);
        var slnPath = Path.Combine(workingDir, Path.GetFileName(_app.SolutionExplorerFixturePath));
        var slnxPath = Path.ChangeExtension(slnPath, ".slnx");

        try
        {
            // The fixture ships a .slnx beside its .sln (the app's steady state after a first
            // open), so strip it from the copy to test the genuine migrate-from-scratch path.
            if (File.Exists(slnxPath))
                File.Delete(slnxPath);
            Assert.True(File.Exists(slnPath), "Expected the copied fixture to still be a .sln.");
            Assert.False(File.Exists(slnxPath), "The copied fixture should not start with a .slnx.");

            var result = await _app.ReopenSolutionAsync(slnPath);

            Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
            Assert.True(File.Exists(slnxPath), "Expected opening the .sln to produce a .slnx beside it.");
            Assert.Equal(slnxPath, result.GetProperty("currentSolution").GetString());

            // The migrated solution still describes the same projects, not an empty shell.
            var tree = await _app.InvokeAsync("od.solution-tree");
            Assert.Equal(slnxPath, tree.GetProperty("solutionFile").GetString());
        }
        finally
        {
            try { Directory.Delete(workingDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task OpenSln_WhenSlnxAlreadyExists_AdoptsItWithoutRegenerating()
    {
        // A .slnx beside the .sln is opened as-is: regenerating it would discard whatever the user
        // (or an earlier migration) put there.
        var workingDir = Path.Combine(Path.GetTempPath(), "SlnMigrateTests-" + Guid.NewGuid().ToString("N"));
        CopyFixtureDirectory(Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, workingDir);
        var slnPath = Path.Combine(workingDir, Path.GetFileName(_app.SolutionExplorerFixturePath));
        var slnxPath = Path.ChangeExtension(slnPath, ".slnx");

        try
        {
            await _app.ReopenSolutionAsync(slnPath);
            Assert.True(File.Exists(slnxPath));
            var generated = File.ReadAllText(slnxPath);

            // Mark the file, reopen the .sln, and check the marker survived.
            var marked = generated.Replace("</Solution>", "  <!-- hand edited -->\n</Solution>");
            File.WriteAllText(slnxPath, marked);

            var result = await _app.ReopenSolutionAsync(slnPath);

            Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
            Assert.Equal(slnxPath, result.GetProperty("currentSolution").GetString());
            Assert.Contains("hand edited", File.ReadAllText(slnxPath));
        }
        finally
        {
            try { Directory.Delete(workingDir, recursive: true); } catch { }
        }
    }

    static void CopyFixtureDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            if (dir.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) ||
                dir.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                continue;
            Directory.CreateDirectory(dir.Replace(sourceDir, destDir));
        }
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) ||
                file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                continue;
            File.Copy(file, file.Replace(sourceDir, destDir), overwrite: true);
        }
    }

    /// <summary>
    /// Another type brings other folding: the XML editor installs its own manager while the file name changes, which threw when
    /// the one of the old type was still there, and then nothing was written.
    /// </summary>
    [Fact]
    public async Task SaveAs_WithAnotherFileType_WritesTheFileAndChangesItsFoldings()
    {
        var directory = Path.Combine(Path.GetTempPath(), "WorkbenchTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var paths = new[] { "outside.md", "Copy.xml", "Copy.cs", "Again.xml" }.Select(name => Path.Combine(directory, name)).ToArray();
        const string text = "<a>\n  <b>\n  </b>\n</a>\n";
        await File.WriteAllTextAsync(paths[0], text);
        var current = paths[0];
        try
        {
            Assert.True((await _app.InvokeAsync("od.open-file", current)).GetProperty("opened").GetBoolean());
            // Its foldings come after the first parse; the error needed them.
            await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await _app.InvokeAsync("od.file.foldings", current)).GetProperty("foldingManagerInstalled").GetBoolean(), TimeSpan.FromSeconds(30));

            foreach (var target in paths.Skip(1))
            {
                var saved = await _app.InvokeAsync("od.file.save-as", current, target);
                Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
                current = target;

                Assert.Equal(text, (await File.ReadAllTextAsync(target)).TrimStart('\uFEFF'));
                Assert.EndsWith(Path.GetFileName(target), (await _app.InvokeAsync("od.active-view")).GetProperty("fileName").GetString());
                var foldings = await _app.InvokeAsync("od.file.foldings", target);
                Assert.True(foldings.GetProperty("foldingManagerInstalled").GetBoolean(), foldings.ToString());
                if (target.EndsWith(".xml", StringComparison.Ordinal))
                    Assert.Equal(2, foldings.GetProperty("foldingCount").GetInt32());
            }
        }
        finally
        {
            await _app.InvokeAsync("od.close-active-view");
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Copy-on-write isolation for every scenario that MUTATES the SampleApp fixture: writes a
    /// scratch file into the shared tracked directory, edits SampleApp.csproj, renames/moves
    /// files, or builds with an intentionally broken file. Mutating in place leaked across runs
    /// AND across concurrently-executing collections sharing this one app instance - e.g. a
    /// leftover ScratchBroken.cs turned the next clean-build assertion into CS0246 noise about
    /// missing types, and a search's matchCount shifted under another test's scratch files.
    /// Operate on the returned copy instead; delete <see cref="IsolatedSampleApp.WorkingRoot"/>
    /// in a finally.
    /// </summary>
    /// <summary>The margin compares a file with its committed version, which git provides in the background; a file git does
    /// not know opens as well and has no marker.</summary>
    [Fact]
    public async Task ChangeMarkers_ShowWhatDiffersFromTheCommittedVersion()
    {
        var directory = Directory.CreateTempSubdirectory("od-change-markers-").FullName;
        try
        {
            var tracked = Path.Combine(directory, "tracked.txt");
            var untracked = Path.Combine(directory, "untracked.txt");
            await File.WriteAllTextAsync(tracked, "one\ntwo\nthree\n", TestContext.Current.CancellationToken);
            RunGit(directory, "init", "--quiet");
            RunGit(directory, "add", "tracked.txt");
            RunGit(directory, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--quiet", "-m", "Initial");
            await File.WriteAllTextAsync(tracked, "one\nchanged\nthree\nadded\n", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(untracked, "one\n", TestContext.Current.CancellationToken);

            Assert.True((await _app.InvokeAsync("od.open-file", untracked)).GetProperty("opened").GetBoolean());
            var none = await _app.InvokeAsync("od.editor.change-markers");
            Assert.True(none.GetProperty("success").GetBoolean(), none.ToString());
            Assert.Equal(0, none.GetProperty("markers").GetArrayLength());

            Assert.True((await _app.InvokeAsync("od.open-file", tracked)).GetProperty("opened").GetBoolean());
            string markers = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                var result = await _app.InvokeAsync("od.editor.change-markers");
                markers = string.Join(" ", result.GetProperty("markers").EnumerateArray()
                    .Select(marker => marker.GetProperty("line").GetInt32() + ":" + marker.GetProperty("change").GetString()));
                return markers == "2:Modified 4:Added";
            }, TimeSpan.FromSeconds(30)), markers);
        }
        finally
        {
            await _app.InvokeAsync("od.close-active-view");
            await _app.InvokeAsync("od.close-active-view");
            try { Directory.Delete(directory, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static void RunGit(string directory, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    /// <summary>The Visual Basic compiler counts a tab as four columns; the Error List names the editor's column.</summary>
    [Fact]
    public async Task VisualBasicBuildError_OnATabbedLine_HasTheEditorColumn()
    {
        var directory = Directory.CreateTempSubdirectory("od-vb-column-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "VbColumn.vbproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>",
                TestContext.Current.CancellationToken);
            var solution = Path.Combine(directory, "VbColumn.slnx");
            await File.WriteAllTextAsync(solution, "<Solution><Project Path=\"VbColumn.vbproj\" /></Solution>", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(directory, "Broken.vb"),
                "Public Class Broken\n\tPublic Sub M()\n\t\tMissingMethod()\n\tEnd Sub\nEnd Class\n", TestContext.Current.CancellationToken);

            await _app.ReopenSolutionAsync(solution);
            var built = await _app.InvokeAsync("od.build-solution");
            // A project's build prints the error again in its summary.
            var errors = built.GetProperty("diagnostics").EnumerateArray().Where(d => d.GetProperty("errorCode").GetString() == "BC30451").ToList();
            Assert.NotEmpty(errors);
            Assert.All(errors, error => Assert.Equal((3, 3), (error.GetProperty("line").GetInt32(), error.GetProperty("column").GetInt32())));
        }
        finally
        {
            await _app.InvokeAsync("od.close-solution");
            try { Directory.Delete(directory, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    async Task<IsolatedSampleApp> OpenIsolatedSampleAppCopyAsync()
    {
        var workingRoot = Path.Combine(Path.GetTempPath(), "WorkbenchTests-" + Guid.NewGuid().ToString("N"));
        CopyFixtureDirectory(Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, workingRoot);
        var solutionPath = Path.Combine(workingRoot, Path.GetFileName(_app.SolutionExplorerFixturePath));
        await _app.ReopenSolutionAsync(solutionPath);
        return new IsolatedSampleApp(workingRoot, solutionPath);
    }

    static void DeleteIsolatedSampleApp(IsolatedSampleApp app)
    {
        try { Directory.Delete(app.WorkingRoot, recursive: true); } catch { }
    }

    sealed record IsolatedSampleApp(string WorkingRoot, string SolutionPath)
    {
        public string SampleAppDirectory => Path.Combine(WorkingRoot, "SampleApp");
        public string ProjectFilePath => Path.Combine(SampleAppDirectory, "SampleApp.csproj");
        public string SharedDirectory => WorkingRoot;
    }

    [Fact]
    public async Task SolutionTree_ListsAllProjects()
    {
        await _app.EnsureSolutionOpenAsync(_app.SlnxFixturePath);

        var tree = await _app.InvokeAsync("od.solution-tree");

        Assert.Equal(_app.SlnxFixturePath, tree.GetProperty("solutionFile").GetString());

        var projects = tree.GetProperty("projects").EnumerateArray().ToList();
        Assert.Equal(2, projects.Count);

        var lib = projects.Single(p => p.GetProperty("name").GetString() == "Lib");
        var appProj = projects.Single(p => p.GetProperty("name").GetString() == "App");

        var libFiles = lib.GetProperty("files").EnumerateArray().Select(f => f.GetString()!.Replace('\\', '/')).ToList();
        Assert.Contains(libFiles, f => f.EndsWith("Class1.cs"));

        var appFiles = appProj.GetProperty("files").EnumerateArray().Select(f => f.GetString()!.Replace('\\', '/')).ToList();
        Assert.Contains(appFiles, f => f.EndsWith("Program.cs"));
        Assert.Contains(appFiles, f => f.EndsWith("Utils/Helper.cs"));
    }

    [Fact]
    public async Task OpenSlnxFile_DisplaysInAvalonEdit()
    {
        await _app.EnsureSolutionOpenAsync(_app.SlnxFixturePath);

        var programPath = Path.Combine(Path.GetDirectoryName(_app.SlnxFixturePath)!, "App", "Program.cs");
        var openResult = await _app.InvokeAsync("od.open-file", programPath);
        Assert.True(openResult.GetProperty("opened").GetBoolean());

        var activeView = await _app.InvokeAsync("od.active-view");
        Assert.True(activeView.GetProperty("active").GetBoolean());
        Assert.True(activeView.GetProperty("isAvalonEdit").GetBoolean());

        var textPreview = activeView.GetProperty("textPreview").GetString();
        Assert.Contains("class Program", textPreview);
    }

    [Fact]
    public async Task OpenSolution_LoadsSolutionExplorerFixture()
    {
        var result = await _app.ReopenSolutionAsync(_app.SolutionExplorerFixturePath);

        Assert.True(result.GetProperty("success").GetBoolean(), $"OpenSolutionOrProject returned false for {_app.SolutionExplorerFixturePath}");
        // The fixture ships a .slnx beside its .sln, and the app adopts an existing .slnx without
        // regenerating it, so opening the .sln lands on the .slnx.
        Assert.Equal(Path.ChangeExtension(_app.SolutionExplorerFixturePath, ".slnx"), result.GetProperty("currentSolution").GetString());
    }

    // Merged: SolutionTree_MatchesFixtureProjectStructure, OpenFile_DisplaysInAvalonEdit,
    // OpenCSharpFile_ShowsFoldingIndicators and OpenSolution_ProjectBrowserPadRendersRealNodes all open
    // the same SolutionExplorerFixturePath and only read back tree/editor/pad state - no mutation - so
    // they share a single open instead of four.
    [Fact]
    public async Task SolutionExplorerFixture_TreeFileAndProjectBrowserChecks()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);

        // --- was: SolutionTree_MatchesFixtureProjectStructure ---
        var tree = await _app.InvokeAsync("od.solution-tree");

        Assert.Equal(Path.ChangeExtension(_app.SolutionExplorerFixturePath, ".slnx"), tree.GetProperty("solutionFile").GetString());

        var projects = tree.GetProperty("projects").EnumerateArray().ToList();
        Assert.Single(projects);

        var sampleApp = projects[0];
        Assert.Equal("SampleApp", sampleApp.GetProperty("name").GetString());

        var files = sampleApp.GetProperty("files").EnumerateArray()
            .Select(f => f.GetString())
            .Select(f => f!.Replace('\\', '/'))
            .ToList();

        Assert.Contains(files, f => f.EndsWith("Program.cs"));
        Assert.Contains(files, f => f.EndsWith("Models/Widget.cs"));
        Assert.Contains(files, f => f.EndsWith("Services/WidgetService.cs"));

        // --- was: OpenFile_DisplaysInAvalonEdit ---
        var widgetPath = Path.Combine(Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, "SampleApp", "Models", "Widget.cs");

        var openResult = await _app.InvokeAsync("od.open-file", widgetPath);
        Assert.True(openResult.GetProperty("opened").GetBoolean(), $"Failed to open {widgetPath}");

        var activeView = await _app.InvokeAsync("od.active-view");

        Assert.True(activeView.GetProperty("active").GetBoolean());
        Assert.True(activeView.GetProperty("isAvalonEdit").GetBoolean(),
            $"Expected AvalonEditViewContent, got {activeView.GetProperty("typeName").GetString()}");

        var fileName = activeView.GetProperty("fileName").GetString()!.Replace('\\', '/');
        Assert.EndsWith("Models/Widget.cs", fileName);

        // Confirm AvalonEdit actually loaded the real file content, not a blank/error view
        // (this is exactly the crash this session's fixes were about: AutoDetectDisplayBinding
        // throwing when no display binding was found, and the null FormattingStrategy crash).
        var textPreview = activeView.GetProperty("textPreview").GetString();
        Assert.Contains("class Widget", textPreview);
        Assert.Contains("namespace SampleApp.Models", textPreview);

        // --- was: OpenCSharpFile_ShowsFoldingIndicators ---
        // Folding indicators depend on a real Roslyn parse completing after the file opens
        // (CodeEditor.ParseInformationUpdated -> CodeEditorView.UpdateParseInformationForFolding ->
        // ParserFoldingStrategy.UpdateFoldings), which is async - so this polls od.file.foldings
        // instead of asserting immediately after od.open-file returns.
        var programPath = Path.Combine(Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, "SampleApp", "Program.cs");

        var openProgramResult = await _app.InvokeAsync("od.open-file", programPath);
        Assert.True(openProgramResult.GetProperty("opened").GetBoolean(), $"Failed to open {programPath}");

        JsonElement foldings = default;
        await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            foldings = await _app.InvokeAsync("od.file.foldings", programPath);
            return foldings.GetProperty("success").GetBoolean() && foldings.GetProperty("foldingCount").GetInt32() > 0;
        }, TimeSpan.FromSeconds(30));

        Assert.True(foldings.GetProperty("success").GetBoolean());
        Assert.True(foldings.GetProperty("hasFoldingMargin").GetBoolean(),
            "The FoldingMargin (the gutter's +/- indicator strip) should be installed in the editor's left margins");
        Assert.True(foldings.GetProperty("foldingManagerInstalled").GetBoolean(),
            "A FoldingManager should be registered on the editor's TextView");
        Assert.True(foldings.GetProperty("foldingCount").GetInt32() > 0,
            "Program.cs has a namespace, a class and a method body - expected at least one foldable region");

        // --- was: OpenSolution_ProjectBrowserPadRendersRealNodes ---
        // The Project Browser pad renders its own tree in the real WPF visual tree (ProjectBrowserView.xaml's
        // HierarchicalDataTemplate -> TextBlock per node). od.solution-tree covers the backing model; this
        // locks in that opening a plain (non-git) solution actually displays the project, root file and
        // folder nodes as visible UI. Folder nodes render even when collapsed; files nested under a folder
        // (Widget.cs under Models/) are only realized once the folder is expanded, which has no DevFlow hook.
        //
        // The pad's TreeView content is only realized by AvalonDock once the pad is shown/activated
        // (same pattern as GitAddInTests).
        var showPadResult = await _app.InvokeAsync("od.show-pad", "ProjectBrowserPad");
        Assert.True(showPadResult.GetProperty("found").GetBoolean(), "Could not find the ProjectBrowser pad");

        var uiTree = await _app.GetUITreeAsync();
        var texts = FlattenElements(uiTree)
            .Where(e => e.TryGetProperty("type", out var t) && t.GetString() == "TextBlock"
                && e.TryGetProperty("text", out var txt) && !string.IsNullOrEmpty(txt.GetString()))
            .Select(e => e.GetProperty("text").GetString())
            .ToList();

        Assert.Contains("SampleApp", texts);
        Assert.Contains("Program.cs", texts);
        Assert.Contains("Models", texts);
        Assert.Contains("Services", texts);
    }

    // Regression coverage for the incremental layout-switch semantics (doc/technotes/ilspy.md
    // "Legacy pad migration", 2026-08-09): switching layouts must open and surface the panes the
    // target layout names, but must NOT close panes the user had open. The debugger's automatic
    // switch to the "Debug" layout used to evict every pad not named in Debug.xml (ErrorList,
    // UnitTestsPad, TaskList, ...) from ToolPanes - that's the "pads vanish during debugging"
    // bug. Directly driving LayoutConfiguration.CurrentLayoutName exercises the same
    // Store/LoadConfiguration path the debugger uses, without needing a full debug session.
    // A project the IDE cannot load is shown like Visual Studio's unavailable projects: the node
    // stays in Solution Explorer, its caption gets "(unavailable)", it is dimmed and it carries the
    // reason (VS puts the reason on the unavailable item). Broken.csproj fails to evaluate; the
    // Missing.csproj file does not exist.
    [Fact]
    public async Task UnavailableProjects_AreListedAsInVisualStudio()
    {
        var work = Path.Combine(Path.GetTempPath(), "od-unavailable-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            File.WriteAllText(Path.Combine(work, "Broken.csproj"), "<Project><PropertyGroup>");
            File.WriteAllText(Path.Combine(work, "Unavailable.slnx"),
                "<Solution>\n  <Project Path=\"Broken.csproj\" />\n  <Project Path=\"Missing.csproj\" />\n</Solution>\n");

            var open = await _app.InvokeAsync("od.open-solution", Path.Combine(work, "Unavailable.slnx"));
            Assert.True(open.GetProperty("success").GetBoolean(), "The solution with unavailable projects did not open.");
            await _app.InvokeAsync("od.show-pad", "ProjectBrowserPad");

            JsonElement broken = default, missing = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                broken = await _app.InvokeAsync("od.project-browser.node", "Project", "Broken");
                missing = await _app.InvokeAsync("od.project-browser.node", "Project", "Missing");
                return broken.GetProperty("found").GetBoolean() && missing.GetProperty("found").GetBoolean();
            }, TimeSpan.FromSeconds(30)), "The Project Browser never listed the unavailable projects.");

            Assert.True(broken.GetProperty("isUnavailable").GetBoolean());
            Assert.True(missing.GetProperty("isUnavailable").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(broken.GetProperty("unavailableReason").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(missing.GetProperty("unavailableReason").GetString()));
            Assert.Equal(0, broken.GetProperty("children").GetInt32());
            Assert.Equal(0, missing.GetProperty("children").GetInt32());

            // VS appends "(unavailable)" to the caption; the test does not assume one locale.
            Assert.StartsWith("Broken", broken.GetProperty("name").GetString());
            Assert.NotEqual("Broken", broken.GetProperty("name").GetString());
            Assert.StartsWith("Missing", missing.GetProperty("name").GetString());
            Assert.NotEqual("Missing", missing.GetProperty("name").GetString());

            var texts = FlattenElements(await _app.GetUITreeAsync())
                .Where(e => e.TryGetProperty("type", out var t) && t.GetString() == "TextBlock"
                    && e.TryGetProperty("text", out var txt) && !string.IsNullOrEmpty(txt.GetString()))
                .Select(e => e.GetProperty("text").GetString()!)
                .ToList();
            Assert.Contains(texts, text => text.StartsWith("Broken"));
            Assert.Contains(texts, text => text.StartsWith("Missing"));

            // The same row in the realized visual tree is dimmed and carries the reason as its tooltip.
            var brokenRow = await _app.InvokeAsync("od.project-browser.row-state", "Broken");
            Assert.True(brokenRow.GetProperty("found").GetBoolean());
            Assert.Equal(0.55, brokenRow.GetProperty("opacity").GetDouble(), 2);
            Assert.False(string.IsNullOrWhiteSpace(brokenRow.GetProperty("toolTip").GetString()));

            // Fixing the project files and reloading recovers ErrorProject/MissingProject in place.
            // A plain (non-SDK) project loads without a NuGet restore, which keeps this recovery
            // check cheap on CI; an SDK project would go looking for project.assets.json.
            const string validProject = "<Project></Project>";
            File.WriteAllText(Path.Combine(work, "Broken.csproj"), validProject);
            File.WriteAllText(Path.Combine(work, "Missing.csproj"), validProject);
            Assert.True((await _app.InvokeAsync("od.project.reload", Path.Combine(work, "Broken.csproj"))).GetProperty("success").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.project.reload", Path.Combine(work, "Missing.csproj"))).GetProperty("success").GetBoolean());
            var repaired = await _app.InvokeAsync("od.solution-tree");
            Assert.Equal(2, repaired.GetProperty("projects").EnumerateArray()
                .Count(p => p.GetProperty("type").GetString() == "CSharpProject"));
        }
        finally
        {
            await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // Unloading is per user and per solution: it lives in the solution preferences (the .suo
    // equivalent), never in the .sln/.slnx, and is restored when the solution is reopened.
    [Fact]
    public async Task UnloadedProjects_PersistAcrossReopen_AndReloadClearsTheState()
    {
        var sample = await OpenIsolatedSampleAppCopyAsync();
        try
        {
            var before = File.ReadAllText(sample.SolutionPath);
            var state = await _app.InvokeAsync("od.project.load-state", sample.ProjectFilePath);
            Assert.False(state.GetProperty("isUnloaded").GetBoolean());

            // The real context menu offers Unload Project on a loaded project and Reload Project only
            // as a disabled entry.
            await _app.InvokeAsync("od.show-pad", "ProjectBrowserPad");
            Dictionary<string, JsonElement> MenuEntries(JsonElement menu) => menu.GetProperty("items").EnumerateArray()
                .SelectMany(Flatten)
                .Where(entry => entry.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                .ToDictionary(entry => entry.GetProperty("id").GetString()!, entry => entry);
            var loadedMenu = MenuEntries(await _app.InvokeAsync("od.project-browser.context-menu", "Project", "SampleApp"));
            Assert.True(loadedMenu["UnloadProject"].GetProperty("enabled").GetBoolean());
            Assert.False(loadedMenu["ReloadProject"].GetProperty("enabled").GetBoolean());

            // The context menu selected the project; the current/startup pointers must survive the swap.
            var selected = await _app.InvokeAsync("od.solution.status");
            Assert.Equal("SampleApp", selected.GetProperty("currentProject").GetString());
            Assert.Equal("CSharpProject", selected.GetProperty("currentProjectType").GetString());

            Assert.True((await _app.InvokeAsync("od.project.unload", sample.ProjectFilePath)).GetProperty("success").GetBoolean());
            state = await _app.InvokeAsync("od.project.load-state", sample.ProjectFilePath);
            Assert.True(state.GetProperty("isUnloaded").GetBoolean());
            Assert.True(state.GetProperty("recordedAsUnloaded").GetBoolean());
            var afterUnload = await _app.InvokeAsync("od.solution.status");
            Assert.Equal("UnloadedProject", afterUnload.GetProperty("currentProjectType").GetString());
            Assert.Equal(JsonValueKind.Null, afterUnload.GetProperty("startupProject").ValueKind);

            // A build of a solution whose only project is unloaded is a successful no-op: the
            // placeholder must not be compiled or warn that it cannot be built.
            var build = await _app.InvokeAsync("od.build-solution");
            Assert.True(build.GetProperty("success").GetBoolean());
            Assert.Equal("Success", build.GetProperty("result").GetString());
            Assert.Equal(0, build.GetProperty("warningCount").GetInt32());

            // The placeholder renders exactly like Visual Studio's unavailable project.
            await _app.InvokeAsync("od.show-pad", "ProjectBrowserPad");
            var node = await _app.InvokeAsync("od.project-browser.node", "Project", "SampleApp");
            Assert.True(node.GetProperty("isUnavailable").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(node.GetProperty("unavailableReason").GetString()));

            // Saving while unloaded must keep the solution's project entry and configurations.
            Assert.True((await _app.InvokeAsync("od.solution.save")).GetProperty("success").GetBoolean());
            Assert.Equal(before, File.ReadAllText(sample.SolutionPath));

            // The state survives closing and reopening the solution in the same user profile.
            await _app.ReopenSolutionAsync(sample.SolutionPath);
            state = await _app.InvokeAsync("od.project.load-state", sample.ProjectFilePath);
            Assert.True(state.GetProperty("isUnloaded").GetBoolean());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                var current = await _app.InvokeAsync("od.project-browser.node", "Project", "SampleApp");
                return current.GetProperty("found").GetBoolean();
            }, TimeSpan.FromSeconds(30)), "The Project Browser did not list the unloaded project after reopening.");

            // The caption carries the suffix now, and the menu actions match names exactly.
            var unloadedName = (await _app.InvokeAsync("od.project-browser.node", "Project", "SampleApp")).GetProperty("name").GetString()!;
            var unloadedMenuResponse = await _app.InvokeAsync("od.project-browser.context-menu", "Project", unloadedName);
            Assert.True(unloadedMenuResponse.GetProperty("success").GetBoolean(), unloadedMenuResponse.ToString());
            var unloadedMenu = MenuEntries(unloadedMenuResponse);
            Assert.False(unloadedMenu["UnloadProject"].GetProperty("enabled").GetBoolean());
            Assert.True(unloadedMenu["ReloadProject"].GetProperty("enabled").GetBoolean());

            // Reload through the real context menu command, which is what a user clicks.
            var started = await _app.InvokeAsync("od.project-browser.invoke-context-menu", "Project", "ReloadProject", unloadedName);
            Assert.True(started.GetProperty("started").GetBoolean(), started.ToString());
            await OpenDevelopAppFixture.PollUntilAsync(async () => {
                var current = await _app.InvokeAsync("od.project.load-state", sample.ProjectFilePath);
                return !current.GetProperty("isUnloaded").GetBoolean();
            }, TimeSpan.FromSeconds(30));
            state = await _app.InvokeAsync("od.project.load-state", sample.ProjectFilePath);
            Assert.False(state.GetProperty("isUnloaded").GetBoolean());
            Assert.False(state.GetProperty("recordedAsUnloaded").GetBoolean());
            var afterReload = await _app.InvokeAsync("od.solution.status");
            Assert.Equal("CSharpProject", afterReload.GetProperty("currentProjectType").GetString());

            // And the cleared state is persisted too.
            await _app.ReopenSolutionAsync(sample.SolutionPath);
            state = await _app.InvokeAsync("od.project.load-state", sample.ProjectFilePath);
            Assert.False(state.GetProperty("isUnloaded").GetBoolean());
        }
        finally
        {
            DeleteIsolatedSampleApp(sample);
            await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        }
    }

    // Unloading closes the project's clean documents; a dirty document blocks it rather than being
    // discarded, because the menu command has no save prompt of its own.
    [Fact]
    public async Task UnloadingAProject_ClosesItsDocuments_AndRefusesDirtyOnes()
    {
        var sample = await OpenIsolatedSampleAppCopyAsync();
        try
        {
            var program = Path.Combine(sample.SampleAppDirectory, "Program.cs");
            Assert.True((await _app.InvokeAsync("od.open-file", program)).GetProperty("opened").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.project.unload", sample.ProjectFilePath)).GetProperty("success").GetBoolean());
            var files = await _app.InvokeAsync("od.open-files");
            Assert.DoesNotContain(files.GetProperty("files").EnumerateArray(), f =>
                (f.GetProperty("file").GetString() ?? "").Replace('\\', '/').EndsWith("SampleApp/Program.cs"));

            // Reload, dirty the document, and the unload is refused instead of losing the edit.
            Assert.True((await _app.InvokeAsync("od.project.reload", sample.ProjectFilePath)).GetProperty("success").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.open-file", program)).GetProperty("opened").GetBoolean());
            await _app.InvokeAsync("od.file.edit-text", program, "// dirty before unload" + Environment.NewLine);
            Assert.False((await _app.InvokeAsync("od.project.unload", sample.ProjectFilePath)).GetProperty("success").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.file.is-dirty", program)).GetProperty("isDirty").GetBoolean());

            // The explicit Save policy (the menu's Yes answer) saves the edit and unloads anyway.
            Assert.True((await _app.InvokeAsync("od.project.unload", sample.ProjectFilePath, "save")).GetProperty("success").GetBoolean());
            Assert.Contains("// dirty before unload", File.ReadAllText(program));
            Assert.False((await _app.InvokeAsync("od.file.is-dirty", program)).GetProperty("isDirty").GetBoolean());
            files = await _app.InvokeAsync("od.open-files");
            Assert.DoesNotContain(files.GetProperty("files").EnumerateArray(), f =>
                (f.GetProperty("file").GetString() ?? "").Replace('\\', '/').EndsWith("SampleApp/Program.cs"));

            // Drag-point markers (breakpoints) in the project's files go away with the project.
            Assert.True((await _app.InvokeAsync("od.project.reload", sample.ProjectFilePath)).GetProperty("success").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.debug.set-breakpoint", program, 10)).GetProperty("success").GetBoolean());
            Assert.Contains((await _app.InvokeAsync("od.debug.breakpoints")).GetProperty("breakpoints").EnumerateArray(),
                breakpoint => (breakpoint.GetProperty("file").GetString() ?? "").Replace('\\', '/').EndsWith("SampleApp/Program.cs"));
            Assert.True((await _app.InvokeAsync("od.project.unload", sample.ProjectFilePath)).GetProperty("success").GetBoolean());
            Assert.DoesNotContain((await _app.InvokeAsync("od.debug.breakpoints")).GetProperty("breakpoints").EnumerateArray(),
                breakpoint => (breakpoint.GetProperty("file").GetString() ?? "").Replace('\\', '/').EndsWith("SampleApp/Program.cs"));
        }
        finally
        {
            DeleteIsolatedSampleApp(sample);
            await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        }
    }

    // Removing a project from the solution must also forget its unloaded state: a later re-add would
    // otherwise bring it back as an unavailable placeholder.
    [Fact]
    public async Task RemovingAnUnloadedProject_ClearsItsRecordedState()
    {
        var sample = await OpenIsolatedSampleAppCopyAsync();
        try
        {
            Assert.True((await _app.InvokeAsync("od.project.unload", sample.ProjectFilePath)).GetProperty("success").GetBoolean());
            var recorded = await _app.InvokeAsync("od.solution.unloaded-projects");
            Assert.Contains(recorded.GetProperty("projects").EnumerateArray(),
                project => (project.GetString() ?? "").EndsWith("SampleApp/SampleApp.csproj"));

            await _app.InvokeAsync("od.show-pad", "ProjectBrowserPad");
            var name = (await _app.InvokeAsync("od.project-browser.node", "Project", "SampleApp")).GetProperty("name").GetString()!;
            var started = await _app.InvokeAsync("od.project-browser.invoke-context-menu", "Project", "RemoveFromSolution", name);
            Assert.True(started.GetProperty("started").GetBoolean(), started.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                var tree = await _app.InvokeAsync("od.solution-tree");
                return tree.GetProperty("projects").GetArrayLength() == 0;
            }, TimeSpan.FromSeconds(30)), "The project was not removed from the solution.");

            recorded = await _app.InvokeAsync("od.solution.unloaded-projects");
            Assert.Empty(recorded.GetProperty("projects").EnumerateArray());
        }
        finally
        {
            DeleteIsolatedSampleApp(sample);
            await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        }
    }

    // A .slnf is Visual Studio's shareable project-load filter: the solution opens with only the
    // listed projects loaded, the rest stay as unavailable placeholders, and Save As Filter writes
    // the currently loaded subset back out.
    [Fact]
    public async Task SolutionFilters_OpenOnlyListedProjects_AndSaveTheLoadedSubset()
    {
        var work = Path.Combine(Path.GetTempPath(), "WorkbenchTests-slnf-" + Guid.NewGuid().ToString("N"));
        CopyFixtureDirectory(Path.GetDirectoryName(_app.SlnxFixturePath)!, work);
        var solution = Path.Combine(work, Path.GetFileName(_app.SlnxFixturePath));
        var lib = Path.Combine(work, "Lib", "Lib.csproj");
        var app = Path.Combine(work, "App", "App.csproj");
        // Author filters the way Visual Studio writes them: in a subdirectory, with a relative
        // solution path and project paths using backslashes.
        var filtersDirectory = Path.Combine(work, "filters");
        Directory.CreateDirectory(filtersDirectory);
        var onlyApp = Path.Combine(filtersDirectory, "OnlyApp.slnf");
        try
        {
            // A filter that names a project the solution does not contain fails to open (MSBuild does
            // the same), naming the stale entry.
            File.WriteAllText(onlyApp, JsonSerializer.Serialize(new {
                solution = new { path = "..\\" + Path.GetFileName(solution), projects = new[] { "App\\App.csproj", "Ghost\\Ghost.csproj" } }
            }));
            var rejected = await _app.InvokeAsync("od.open-solution", onlyApp);
            Assert.False(rejected.GetProperty("success").GetBoolean(), rejected.ToString());
            // The IDE reports the stale entry in its error dialog; headless, the solution stays closed.
            Assert.Equal(JsonValueKind.Null, (await _app.InvokeAsync("od.solution.status")).GetProperty("path").ValueKind);

            File.WriteAllText(onlyApp, JsonSerializer.Serialize(new {
                solution = new { path = "..\\" + Path.GetFileName(solution), projects = new[] { "App\\App.csproj" } }
            }));
            Assert.True((await _app.InvokeAsync("od.open-solution", onlyApp)).GetProperty("success").GetBoolean());
            var filterStatus = await _app.InvokeAsync("od.solution.status");
            Assert.Equal(onlyApp, filterStatus.GetProperty("filter").GetString());
            Assert.Empty(filterStatus.GetProperty("filterMissingProjects").EnumerateArray());

            var tree = await _app.InvokeAsync("od.solution-tree");
            var projects = tree.GetProperty("projects").EnumerateArray().ToList();
            Assert.Equal("CSharpProject", projects.Single(p => p.GetProperty("name").GetString() == "App").GetProperty("type").GetString());
            Assert.Equal("UnloadedProject", projects.Single(p => p.GetProperty("name").GetString() == "Lib").GetProperty("type").GetString());

            // The solution node says which filter is open, like VS's filter name next to the solution.
            await _app.InvokeAsync("od.show-pad", "ProjectBrowserPad");
            JsonElement solutionNode = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                solutionNode = await _app.InvokeAsync("od.project-browser.node", "Solution");
                return solutionNode.GetProperty("found").GetBoolean();
            }, TimeSpan.FromSeconds(30)), "The Project Browser did not list the solution.");
            Assert.Contains("OnlyApp", solutionNode.GetProperty("name").GetString());

            var solutionMenuResponse = await _app.InvokeAsync("od.project-browser.context-menu", "Solution");
            Assert.True(solutionMenuResponse.GetProperty("success").GetBoolean(), solutionMenuResponse.ToString());
            var solutionMenu = solutionMenuResponse.GetProperty("items").EnumerateArray()
                .SelectMany(Flatten)
                .Where(entry => entry.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                .ToDictionary(entry => entry.GetProperty("id").GetString()!, entry => entry);
            Assert.True(solutionMenu.ContainsKey("SaveSolutionAsFilter"), "The solution menu has no Save Solution As Filter entry.");
            Assert.True(solutionMenu.ContainsKey("ShowUnloadedProjects"), "The filtered solution menu has no Show Unloaded Projects entry.");

            // Filtered-out projects are hidden like Visual Studio's default; the menu toggle reveals them.
            var hiddenState = await _app.InvokeAsync("od.solution.status");
            var libHidden = await _app.InvokeAsync("od.project-browser.node", "Project", "Lib");
            Assert.True(!libHidden.GetProperty("found").GetBoolean(),
                "filter=" + hiddenState.GetProperty("filter").GetString()
                + " showUnloaded=" + hiddenState.GetProperty("showUnloadedProjects")
                + " node=" + libHidden);
            Assert.True((await _app.InvokeAsync("od.project-browser.show-unloaded", true)).GetProperty("showUnloaded").GetBoolean());
            var libNode = await _app.InvokeAsync("od.project-browser.node", "Project", "Lib");
            Assert.True(libNode.GetProperty("found").GetBoolean());
            Assert.True(libNode.GetProperty("isUnavailable").GetBoolean());

            // A filtered-out project can be loaded for this session...
            Assert.True((await _app.InvokeAsync("od.project.reload", lib)).GetProperty("success").GetBoolean());
            Assert.Equal("CSharpProject",
                (await _app.InvokeAsync("od.project.load-state", lib)).GetProperty("type").GetString());

            // ...and Save As Filter writes the now-loaded set.
            var allFilter = Path.Combine(work, "All.slnf");
            Assert.True((await _app.InvokeAsync("od.solution.save-filter", allFilter)).GetProperty("success").GetBoolean());
            using (var all = JsonDocument.Parse(File.ReadAllText(allFilter)))
            {
                var allProjects = all.RootElement.GetProperty("solution").GetProperty("projects")
                    .EnumerateArray().Select(p => p.GetString()).ToList();
                Assert.Contains("Lib/Lib.csproj", allProjects);
                Assert.Contains("App/App.csproj", allProjects);
                var referenced = Path.GetFullPath(Path.Combine(work, all.RootElement.GetProperty("solution").GetProperty("path").GetString()!));
                Assert.Equal(Path.GetFullPath(solution), referenced);
            }

            // Unload one project and the saved filter contains only the other.
            Assert.True((await _app.InvokeAsync("od.project.unload", app)).GetProperty("success").GetBoolean());
            var onlyLib = Path.Combine(work, "OnlyLib.slnf");
            Assert.True((await _app.InvokeAsync("od.solution.save-filter", onlyLib)).GetProperty("success").GetBoolean());
            using (var only = JsonDocument.Parse(File.ReadAllText(onlyLib)))
            {
                var onlyProjects = only.RootElement.GetProperty("solution").GetProperty("projects")
                    .EnumerateArray().Select(p => p.GetString()).ToList();
                Assert.Equal(new[] { "Lib/Lib.csproj" }, onlyProjects);
            }

            // The filter, not the unload done inside it, decides the next open: reopening OnlyApp
            // loads App again and leaves Lib unloaded.
            Assert.True((await _app.InvokeAsync("od.open-solution", onlyApp)).GetProperty("success").GetBoolean());
            tree = await _app.InvokeAsync("od.solution-tree");
            Assert.Equal("CSharpProject",
                tree.GetProperty("projects").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "App").GetProperty("type").GetString());
            Assert.Equal("UnloadedProject",
                tree.GetProperty("projects").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Lib").GetProperty("type").GetString());

            // The Show Unloaded choice is remembered per filter: it was switched on earlier, so the
            // reopened filter still shows Lib.
            JsonElement reopenStatus = default, reopenNode = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                reopenStatus = await _app.InvokeAsync("od.solution.status");
                reopenNode = await _app.InvokeAsync("od.project-browser.node", "Project", "Lib");
                return reopenNode.GetProperty("found").GetBoolean();
            }, TimeSpan.FromSeconds(30)),
                "Reopening a filter forgot that its excluded projects were shown. status=" + reopenStatus + " node=" + reopenNode);

            // Switching it off is remembered too.
            Assert.False((await _app.InvokeAsync("od.project-browser.show-unloaded", false)).GetProperty("showUnloaded").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.open-solution", onlyApp)).GetProperty("success").GetBoolean());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                reopenNode = await _app.InvokeAsync("od.project-browser.node", "Project", "Lib");
                return !reopenNode.GetProperty("found").GetBoolean();
            }, TimeSpan.FromSeconds(30)), "The hidden choice was not remembered for the filter.");

            // Reopening the saved filter loads exactly its project again.
            Assert.True((await _app.InvokeAsync("od.open-solution", onlyLib)).GetProperty("success").GetBoolean());
            tree = await _app.InvokeAsync("od.solution-tree");
            Assert.Equal("UnloadedProject",
                tree.GetProperty("projects").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "App").GetProperty("type").GetString());
            Assert.Equal("CSharpProject",
                tree.GetProperty("projects").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Lib").GetProperty("type").GetString());
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        }
    }

    // Visual Studio also unloads/reloads every project in a solution folder through the folder's
    // context menu; each project keeps its own persisted state.
    [Fact]
    public async Task UnloadingASolutionFolder_UnloadsAndReloadsItsProjects()
    {
        await _app.EnsureSolutionOpenAsync(_app.SlnxFixturePath);
        try
        {
            await _app.InvokeAsync("od.show-pad", "ProjectBrowserPad");
            var app = Path.Combine(Path.GetDirectoryName(_app.SlnxFixturePath)!, "App", "App.csproj");
            var lib = Path.Combine(Path.GetDirectoryName(_app.SlnxFixturePath)!, "Lib", "Lib.csproj");

            var menu = await _app.InvokeAsync("od.project-browser.context-menu", "SolutionFolder", "src");
            Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
            var ids = menu.GetProperty("items").EnumerateArray().SelectMany(Flatten)
                .Where(entry => entry.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                .Select(entry => entry.GetProperty("id").GetString()).ToList();
            Assert.Contains("UnloadProjects", ids);
            Assert.Contains("ReloadProjects", ids);

            Assert.Equal("App", (await _app.InvokeAsync("od.solution.status")).GetProperty("startupProject").GetString());
            var started = await _app.InvokeAsync("od.project-browser.invoke-context-menu", "SolutionFolder", "UnloadProjects", "src");
            Assert.True(started.GetProperty("started").GetBoolean(), started.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                var first = await _app.InvokeAsync("od.project.load-state", app);
                var second = await _app.InvokeAsync("od.project.load-state", lib);
                return first.GetProperty("isUnloaded").GetBoolean() && second.GetProperty("isUnloaded").GetBoolean();
            }, TimeSpan.FromSeconds(30)), "Not every project in the solution folder was unloaded.");
            Assert.Equal(JsonValueKind.Null, (await _app.InvokeAsync("od.solution.status")).GetProperty("startupProject").ValueKind);

            // Both entries persist, not just the first one the folder loop touched.
            await _app.ReopenSolutionAsync(_app.SlnxFixturePath);
            Assert.Equal("UnloadedProject", (await _app.InvokeAsync("od.project.load-state", app)).GetProperty("type").GetString());
            Assert.Equal("UnloadedProject", (await _app.InvokeAsync("od.project.load-state", lib)).GetProperty("type").GetString());
            await _app.InvokeAsync("od.show-pad", "ProjectBrowserPad");
            var reload = await _app.InvokeAsync("od.project-browser.invoke-context-menu", "SolutionFolder", "ReloadProjects", "src");
            Assert.True(reload.GetProperty("started").GetBoolean(), reload.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                var first = await _app.InvokeAsync("od.project.load-state", app);
                var second = await _app.InvokeAsync("od.project.load-state", lib);
                return first.GetProperty("type").GetString() == "CSharpProject"
                    && second.GetProperty("type").GetString() == "CSharpProject";
            }, TimeSpan.FromSeconds(30)), "Not every project in the solution folder was reloaded.");
        }
        finally
        {
            await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        }
    }

    [Fact]
    public async Task SwitchLayout_Debug_KeepsOpenPadsDocked()
    {
        try
        {
            await _app.InvokeAsync("od.workbench.switch-layout", "Default");
            var before = await _app.InvokeAsync("od.layout.tool-panes");
            var visibleBefore = VisibleContentIds(before).ToHashSet();
            Assert.Contains("ProjectBrowser", visibleBefore);
            Assert.Contains("OutputPad", visibleBefore);

            var switched = await _app.InvokeAsync("od.workbench.switch-layout", "Debug");
            Assert.Equal("Debug", switched.GetProperty("layoutName").GetString());

            var during = await _app.InvokeAsync("od.layout.tool-panes");
            var visibleDuring = VisibleContentIds(during).ToHashSet();

            // Every pad that was open before the switch must still be open after it - the
            // incremental contract. (The Debug layout file itself only names ProjectBrowser +
            // OutputPad; the rest must survive via the re-dock-at-PreferredDockSide path.)
            foreach (var contentId in visibleBefore)
                Assert.True(visibleDuring.Contains(contentId),
                    $"Pad '{contentId}' was evicted by the switch to the Debug layout.");

            var currentName = await _app.InvokeAsync("od.layout.current-name");
            Assert.Equal("Debug", currentName.GetProperty("layoutName").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.workbench.switch-layout", "Default");
        }
    }

    // The Debug layout's own file may say a pad is hidden, from an earlier debugging session in which the user closed it.
    // Nobody asked for the switch, so a pad that is open when debugging starts stays open all the same.
    [Fact]
    public async Task SwitchLayout_Debug_KeepsAPadOpenThatWasClosedThereBefore()
    {
        try
        {
            await _app.InvokeAsync("od.workbench.switch-layout", "Debug");
            await _app.InvokeAsync("od.hide-pad", "ICSharpCode.SharpDevelop.Gui.ErrorListPad");
            Assert.DoesNotContain("ErrorList", VisibleContentIds(await _app.InvokeAsync("od.layout.tool-panes")));
            await _app.InvokeAsync("od.workbench.switch-layout", "Default");
            await _app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.ErrorListPad");
            Assert.Contains("ErrorList", VisibleContentIds(await _app.InvokeAsync("od.layout.tool-panes")));

            await _app.InvokeAsync("od.workbench.switch-layout", "Debug");

            Assert.Contains("ErrorList", VisibleContentIds(await _app.InvokeAsync("od.layout.tool-panes")));
        }
        finally
        {
            await _app.InvokeAsync("od.workbench.switch-layout", "Default");
        }
    }

    // Window > Save / Apply / Reset Window Layout: a saved layout comes back exactly, with the pads opened since then hidden
    // and the ones closed since then shown, and does not change unless it is saved again.
    [Fact]
    public async Task SavedWindowLayout_IsAppliedExactly_AndResetKeepsIt()
    {
        const string ErrorList = "ICSharpCode.SharpDevelop.Gui.ErrorListPad";
        const string Window = "/SharpDevelop/Workbench/MainMenu/Window";
        const string Name = "Writing & review";
        async Task<HashSet<string>> Visible() => VisibleContentIds(await _app.InvokeAsync("od.layout.tool-panes")).ToHashSet();
        async Task<string[]> Saved() => (await _app.InvokeAsync("od.layout.saved")).GetProperty("layouts").EnumerateArray().Select(n => n.GetString()!).ToArray();
        async Task<System.Text.Json.JsonElement[]> ApplyMenu() =>
            (await _app.InvokeAsync("od.menu.describe-path", Window)).GetProperty("items").EnumerateArray()
                .Single(i => (i.GetProperty("header").GetString() ?? "").Replace("_", "") == "Apply Window Layout").GetProperty("items").EnumerateArray().ToArray();
        try
        {
            await _app.InvokeAsync("od.workbench.switch-layout", "Default");
            await _app.InvokeAsync("od.layout.saved", "reset");
            var initial = await Visible();
            Assert.Contains("ProjectBrowser", initial);
            await _app.InvokeAsync("od.hide-pad", ErrorList);
            var arranged = await Visible();
            Assert.DoesNotContain("ErrorList", arranged);

            await _app.InvokeAsync("od.layout.saved", "save", Name);
            await _app.InvokeAsync("od.layout.saved", "save", "Other");
            Assert.Equal(new[] { Name, "Other" }, await Saved());

            await _app.InvokeAsync("od.show-pad", ErrorList);
            await _app.InvokeAsync("od.hide-pad", "Projects");
            Assert.DoesNotContain("ProjectBrowser", await Visible());

            await _app.InvokeAsync("od.layout.saved", "apply", Name);
            Assert.Equal(arranged.Order(), (await Visible()).Order());

            // The mode keeps what was applied, over a switch to another one and back.
            await _app.InvokeAsync("od.workbench.switch-layout", "Debug");
            await _app.InvokeAsync("od.workbench.switch-layout", "Default");
            Assert.Equal(arranged.Order(), (await Visible()).Order());

            await _app.InvokeAsync("od.layout.saved", "apply-documents-only");
            Assert.Empty(await Visible());

            await _app.InvokeAsync("od.layout.saved", "reset");
            Assert.Equal(initial.Order(), (await Visible()).Order());
            Assert.Equal(new[] { Name, "Other" }, await Saved());

            var items = await ApplyMenu();
            var headers = items.Select(i => i.GetProperty("header").GetString()).ToArray();
            Assert.Contains("Documents only", headers);
            Assert.Contains("Other", headers);
            Assert.Contains(Name, headers);
            Assert.True(items[0].GetProperty("isChecked").GetBoolean(), "The current mode is checked.");

            // What the ILSpy layout opens stays there.
            await _app.InvokeAsync("od.workbench.switch-layout", "ILSpy");
            Assert.Contains("assemblyListPane", await Visible());
            await _app.InvokeAsync("od.workbench.switch-layout", "Default");
            Assert.Equal(initial.Order(), (await Visible()).Order());
            await _app.InvokeAsync("od.workbench.switch-layout", "ILSpy");
            Assert.Contains("assemblyListPane", await Visible());
        }
        finally
        {
            foreach (string name in await Saved())
                await _app.InvokeAsync("od.layout.saved", "delete", name);
            await _app.InvokeAsync("od.workbench.switch-layout", "Default");
            await _app.InvokeAsync("od.layout.saved", "reset");
        }
    }

    // Regression coverage for the "opening a solution must surface the Projects pad" behavior
    // (doc/technotes/ilspy.md "Legacy pad migration", 2026-08-09): WpfWorkbench subscribes
    // SD.ProjectService.SolutionOpened and BringPadToFronts the Project Browser, so a freshly
    // opened solution lands with the Projects pad front-most (selected tab) rather than buried
    // behind whatever else shares its dock strip.
    [Fact]
    public async Task OpenSolution_ActivatesProjectBrowserPad()
    {
        await _app.ReopenSolutionAsync(_app.SolutionExplorerFixturePath);

        var projectBrowser = await _app.InvokeAsync("od.layout.pane-position", "ProjectBrowser");
        Assert.True(projectBrowser.GetProperty("found").GetBoolean());
        Assert.True(projectBrowser.GetProperty("isSelected").GetBoolean(),
            "Project Browser must be the selected tab after opening a solution.");

        // Belt and braces: it must be the FIRST tab of its strip, and the strip must actually
        // have siblings (otherwise "tab 0" would be trivially true for a lone pane).
        Assert.Equal(0, projectBrowser.GetProperty("tabIndex").GetInt32());
        Assert.True(projectBrowser.GetProperty("siblingCount").GetInt32() >= 2,
            "Expected the Project Browser to share its dock strip with at least one other pad.");
    }

    static IEnumerable<string> VisibleContentIds(JsonElement toolPanes)
        => toolPanes.GetProperty("panes").EnumerateArray()
            .Where(p => p.GetProperty("IsVisible").GetBoolean())
            .Select(p => p.GetProperty("ContentId").GetString()!);

    static IEnumerable<JsonElement> FlattenElements(JsonElement tree)
    {
        foreach (var root in tree.GetProperty("elements").EnumerateArray())
            foreach (var node in Flatten(root))
                yield return node;
    }

    static IEnumerable<JsonElement> Flatten(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            foreach (var child in children.EnumerateArray())
                foreach (var descendant in Flatten(child))
                    yield return descendant;
    }

    // Mutating scenarios must NOT use these shared-fixture paths - see
    // OpenIsolatedSampleAppCopyAsync. Only read-only tests may touch the tracked fixture.

    [Fact]
    public async Task AddFileToProject_CreatesFileAndAppearsInSolutionTree()
    {
        var sample = await OpenIsolatedSampleAppCopyAsync();
        try
        {
            var newFilePath = Path.Combine(sample.SampleAppDirectory, "Models", "ScratchWidgetPart.txt");

            // "None" (not "Compile") - SDK-style projects implicitly glob *.cs as Compile items, so
            // adding an explicit <Compile Include> for a file that glob would already pick up
            // creates a duplicate-item build error (NETSDK1022). "None" avoids that entirely.
            var addResult = await _app.InvokeAsync("od.solution.add-file", ProjectName, newFilePath, "None");
            Assert.True(addResult.GetProperty("success").GetBoolean());
            Assert.True(File.Exists(newFilePath));

            var files = addResult.GetProperty("files").EnumerateArray()
                .Select(f => f.GetString()!.Replace('\\', '/')).ToList();
            Assert.Contains(files, f => f.EndsWith("Models/ScratchWidgetPart.txt"));

            var tree = await _app.InvokeAsync("od.solution-tree");
            var treeFiles = tree.GetProperty("projects").EnumerateArray().Single()
                .GetProperty("files").EnumerateArray()
                .Select(f => f.GetString()!.Replace('\\', '/')).ToList();
            Assert.Contains(treeFiles, f => f.EndsWith("Models/ScratchWidgetPart.txt"));
        }
        finally
        {
            DeleteIsolatedSampleApp(sample);
        }
    }

    // A file added *outside* the project directory (SDK-style implicit item globs, e.g.
    // Microsoft.NET.Sdk.DefaultItems.props' `<None Include="**">`, are rooted at the project
    // directory) is a genuinely explicit ProjectItem, not glob-derived - so it's actually
    // removable via the normal item-collection API. See the sibling test below for what happens
    // to a file *inside* the project directory, which the glob covers regardless of item removal.
    [Fact]
    public async Task RemoveExplicitFileFromProject_DropsItFromTreeButKeepsFileOnDisk()
    {
        var sample = await OpenIsolatedSampleAppCopyAsync();
        try
        {
            var sharedDirectory = sample.SharedDirectory;
            Directory.CreateDirectory(sharedDirectory);
            var filePath = Path.Combine(sharedDirectory, "ScratchExplicit.txt");
            File.WriteAllText(filePath, "scratch content");
            await _app.InvokeAsync("od.solution.add-file", ProjectName, filePath, "None");

            var removeResult = await _app.InvokeAsync("od.solution.remove-file", ProjectName, filePath);
            Assert.True(removeResult.GetProperty("success").GetBoolean());

            var files = removeResult.GetProperty("files").EnumerateArray()
                .Select(f => f.GetString()!.Replace('\\', '/')).ToList();
            Assert.DoesNotContain(files, f => f.EndsWith("ScratchExplicit.txt"));

            // Removing the ProjectItem must not touch the file on disk.
            Assert.True(File.Exists(filePath));
        }
        finally
        {
            DeleteIsolatedSampleApp(sample);
        }
    }

    // A file physically inside the project directory is always covered by the SDK's own implicit
    // item glob, independent of any explicit ProjectItem add/remove - od.solution.remove-file
    // detects this (item.IsAddedToProject == false) and reports failure honestly instead of
    // silently no-op'ing while claiming success.
    [Fact]
    public async Task RemoveGlobCoveredFile_ReportsUnsupportedInsteadOfSilentlyNoOp()
    {
        var sample = await OpenIsolatedSampleAppCopyAsync();
        try
        {
            var filePath = Path.Combine(sample.SampleAppDirectory, "Models", "ScratchToRemove.txt");
            File.WriteAllText(filePath, "scratch content");
            await _app.InvokeAsync("od.solution.add-file", ProjectName, filePath, "None");

            var removeResult = await _app.InvokeAsync("od.solution.remove-file", ProjectName, filePath);
            Assert.False(removeResult.GetProperty("success").GetBoolean());
            Assert.Contains("implicit item glob", removeResult.GetProperty("error").GetString());

            var files = removeResult.GetProperty("files").EnumerateArray()
                .Select(f => f.GetString()!.Replace('\\', '/')).ToList();
            Assert.Contains(files, f => f.EndsWith("Models/ScratchToRemove.txt"));
            Assert.True(File.Exists(filePath));
        }
        finally
        {
            DeleteIsolatedSampleApp(sample);
        }
    }

    [Fact]
    public async Task RenameProjectFile_MovesFileAndUpdatesTree()
    {
        var sample = await OpenIsolatedSampleAppCopyAsync();
        try
        {
            var oldPath = Path.Combine(sample.SampleAppDirectory, "Models", "ScratchOldName.txt");
            var newPath = Path.Combine(sample.SampleAppDirectory, "Models", "ScratchNewName.txt");
            File.WriteAllText(oldPath, "scratch content");
            await _app.InvokeAsync("od.solution.add-file", ProjectName, oldPath, "None");

            var renameResult = await _app.InvokeAsync("od.solution.rename-file", ProjectName, oldPath, newPath);
            Assert.True(renameResult.GetProperty("success").GetBoolean());

            Assert.False(File.Exists(oldPath));
            Assert.True(File.Exists(newPath));

            var files = renameResult.GetProperty("files").EnumerateArray()
                .Select(f => f.GetString()!.Replace('\\', '/')).ToList();
            Assert.DoesNotContain(files, f => f.EndsWith("Models/ScratchOldName.txt"));
            Assert.Contains(files, f => f.EndsWith("Models/ScratchNewName.txt"));
        }
        finally
        {
            DeleteIsolatedSampleApp(sample);
        }
    }

    [Fact]
    public async Task AddProjectReference_AddsReferenceProjectItem()
    {
        var sample = await OpenIsolatedSampleAppCopyAsync();
        try
        {
            var addResult = await _app.InvokeAsync("od.solution.add-reference", ProjectName, "System.Xml");
            Assert.True(addResult.GetProperty("success").GetBoolean());

            var references = addResult.GetProperty("references").EnumerateArray()
                .Select(r => r.GetString()).ToList();
            Assert.Contains("System.Xml", references);

            Assert.Contains("System.Xml", File.ReadAllText(sample.ProjectFilePath));
        }
        finally
        {
            DeleteIsolatedSampleApp(sample);
        }
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    // Merged: Find_InSolution_FindsTermAcrossMultipleFiles, Find_MatchCase_RespectsCaseSensitivity,
    // Find_UseRegex_MatchesPattern and ShowResults_PopulatesSearchResultsPadUiTree all open the same
    // SolutionExplorerFixturePath and only run read-only searches - no mutation - so they share a
    // single open instead of four.
    [Fact]
    public async Task SolutionExplorerFixture_SearchChecks()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);

        // --- was: Find_InSolution_FindsTermAcrossMultipleFiles ---
        // "Widget" appears in both Models/Widget.cs (class declaration) and Services/WidgetService.cs
        // (usage) in the real fixture files - a genuine cross-file plain-text match, not a rename.
        var result = await _app.InvokeAsync("od.search.find", "Widget", "solution");

        Assert.True(result.GetProperty("success").GetBoolean());
        Assert.True(result.GetProperty("matchCount").GetInt32() > 1);
        Assert.True(result.GetProperty("fileCount").GetInt32() >= 2);

        var files = result.GetProperty("files").EnumerateArray()
            .Select(f => f.GetProperty("file").GetString()!.Replace('\\', '/')).ToList();
        Assert.Contains(files, f => f.EndsWith("Models/Widget.cs"));
        Assert.Contains(files, f => f.EndsWith("Services/WidgetService.cs"));

        var widgetFileMatches = result.GetProperty("files").EnumerateArray()
            .First(f => f.GetProperty("file").GetString()!.Replace('\\', '/').EndsWith("Models/Widget.cs"))
            .GetProperty("matches").EnumerateArray().ToList();
        Assert.NotEmpty(widgetFileMatches);
        Assert.True(widgetFileMatches[0].GetProperty("line").GetInt32() > 0);

        // The dialog's File types narrow every scope, not only a directory.
        var filtered = await _app.InvokeAsync("od.search.find", "Widget", "solution", false, false, false, "*.vb; WidgetS*.cs");
        var filteredFile = Assert.Single(filtered.GetProperty("files").EnumerateArray());
        Assert.EndsWith("WidgetService.cs", filteredFile.GetProperty("file").GetString()!);

        // --- was: Find_MatchCase_RespectsCaseSensitivity ---
        var caseInsensitive = await _app.InvokeAsync("od.search.find", "WIDGET", "solution", false, false, false);
        Assert.True(caseInsensitive.GetProperty("matchCount").GetInt32() > 0);

        var caseSensitive = await _app.InvokeAsync("od.search.find", "WIDGET", "solution", true, false, false);
        Assert.Equal(0, caseSensitive.GetProperty("matchCount").GetInt32());

        // --- was: Find_UseRegex_MatchesPattern ---
        var regexResult = await _app.InvokeAsync("od.search.find", @"Widget\w*", "solution", false, false, true);

        Assert.True(regexResult.GetProperty("success").GetBoolean());
        var regexFiles = regexResult.GetProperty("files").EnumerateArray()
            .Select(f => f.GetProperty("file").GetString()!.Replace('\\', '/')).ToList();
        Assert.Contains(regexFiles, f => f.EndsWith("Services/WidgetService.cs"));

        // --- was: ShowResults_PopulatesSearchResultsPadUiTree ---
        // od.search.find is headless; od.search.show-results goes through the same real
        // SearchManager.FindAllParallel engine but also feeds SearchManager.ShowSearchResults ->
        // SearchResultsPad, which the Find-in-Files dialog path never does. The pad's ResultsTreeView
        // renders each SearchNode's Text via a ContentPresenter - the TextBlocks are built from
        // Inlines (which TextBlock.Text does not expose), so the nodes carry AutomationIds
        // (SearchRootNode/SearchFileNode/SearchResultNode, see the Gui/SearchNode*.cs CreateText
        // methods) for the UI tree to identify. Poll for the async results to arrive.
        var showResult = await _app.InvokeAsync("od.search.show-results", "Widget", "solution");
        Assert.True(showResult.GetProperty("success").GetBoolean());

        // The pad is registered with defaultPosition "Bottom, Hidden" (auto-hide), whose content is
        // not realized until the pad is actually activated - the same pattern as the other pad tests.
        var showPadResult = await _app.InvokeAsync("od.show-pad", "Search Results");
        Assert.True(showPadResult.GetProperty("found").GetBoolean(), "Could not find the Search Results pad");

        JsonElement tree = default;
        List<JsonElement> elements = new();
        await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            tree = await _app.GetUITreeAsync();
            elements = FlattenElements(tree).ToList();
            return elements.Count(e =>
                e.TryGetProperty("automationId", out var a) && a.GetString() == "SearchResultNode"
                && e.TryGetProperty("isVisible", out var v) && v.GetBoolean()) >= 2;
        }, TimeSpan.FromSeconds(30));

        Assert.True(elements.Any(e =>
            e.TryGetProperty("automationId", out var a) && a.GetString() == "SearchRootNode"
            && e.TryGetProperty("isVisible", out var v) && v.GetBoolean()),
            "Expected the Search Results pad root node to be rendered and visible");

        // The default grouping is Flat (no per-file nodes); the match rows themselves are the
        // rendered content. "Widget" matches in both Models/Widget.cs and Services/WidgetService.cs
        // (see the Find_InSolution section above), so at least two real match rows must be visible.
        Assert.True(elements.Count(e =>
            e.TryGetProperty("automationId", out var a) && a.GetString() == "SearchResultNode"
            && e.TryGetProperty("isVisible", out var v) && v.GetBoolean()) >= 2,
            "Expected at least two match nodes to be rendered and visible");
    }


    // Find in Files could not accept a search term: the IDE's ComboBox template had no
    // PART_EditableTextBox, so typing went nowhere (#42, fixed in db1de25d28), and its Find All
    // handed the matches to nobody. Drive the real dialog - its scope ComboBox, its editable search
    // box and its Find All button - from open to the Search Results pad in both themes.
    // Search & Replace is an OpenDevelop.Extensibility extension: its Search menu commands come from the generated
    // manifest (ids are the command types) and its editor search panel from a TextViewExtension contribution, which the
    // text editor attaches through TextEditorExtensionDoozer's adapter.
    [Fact]
    public async Task SearchAndReplace_FindRunsFromTheSearchMenu_AndTheEditorGetsItsSearchPanel()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName, "Program.cs");
        var opened = await _app.InvokeAsync("od.open-file", file);
        Assert.True(opened.GetProperty("opened").GetBoolean(), "Program.cs did not open: " + opened);

        var panel = await _app.InvokeAsync("od.search.editor-panel");
        Assert.True(panel.GetProperty("editor").GetBoolean(), "No active text editor: " + panel);
        Assert.True(panel.GetProperty("installed").GetBoolean(), "The editor has no search panel: " + panel);

        var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Search", "SearchAndReplace.Find");
        Assert.True(ran.GetProperty("success").GetBoolean(), "Search > Find did not run: " + ran);
        Assert.Equal("extension", ran.GetProperty("kind").GetString());
        // The command runs asynchronously after the menu click: wait for its dialog.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!(await _app.InvokeAsync("od.search.dialog-status")).GetProperty("open").GetBoolean())
        {
            Assert.True(DateTime.UtcNow < deadline, "Search > Find did not open the Find in Files dialog.");
            await Task.Delay(100);
        }
        await _app.InvokeAsync("od.search.dialog-close");
    }

    [Fact]
    public async Task FindInFilesDialog_AcceptsTypedTextAndShowsResultsInBothThemes()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        var originalTheme = (await _app.InvokeAsync("od.workbench.get-theme")).GetProperty("theme").GetString() ?? "Light";
        try
        {
            foreach (var theme in new[] { "Light", "Dark" })
            {
                await _app.InvokeAsync("od.workbench.set-theme", theme);

                var opened = await _app.InvokeAsync("od.search.dialog-open");
                Assert.True(opened.GetProperty("open").GetBoolean(), "The Find in Files dialog did not open.");
                Assert.False(string.IsNullOrEmpty(opened.GetProperty("owner").GetString()),
                    "The Find in Files dialog has no owner, so it cannot centre over the workbench.");
                var secondOpen = await _app.InvokeAsync("od.search.dialog-open");
                Assert.True(secondOpen.GetProperty("reused").GetBoolean(),
                    "A second Find in Files command opened a second dialog.");

                var status = await _app.InvokeAsync("od.search.dialog-status");
                Assert.True(status.GetProperty("open").GetBoolean());
                Assert.True(status.GetProperty("editable").GetBoolean(), "The search ComboBox is not editable.");
                Assert.True(status.GetProperty("textBoxPresent").GetBoolean(),
                    "The editable ComboBox has no PART_EditableTextBox, so the dialog cannot accept typed text.");
                Assert.True(status.GetProperty("textBoxVisible").GetBoolean(), "The search text box is not visible.");
                Assert.True(status.GetProperty("textBoxEnabled").GetBoolean(), "The search text box is disabled.");
                Assert.NotEqual(status.GetProperty("windowBackground").GetString(),
                    status.GetProperty("textBoxForeground").GetString());

                var cleared = await _app.InvokeAsync("od.search.dialog-type-text", "");
                Assert.True(cleared.GetProperty("success").GetBoolean());
                Assert.False((await _app.InvokeAsync("od.search.dialog-status")).GetProperty("findNextEnabled").GetBoolean(),
                    "Find Next is enabled while the search pattern is empty.");

                var typed = await _app.InvokeAsync("od.search.dialog-type-text", "Widget");
                Assert.True(typed.GetProperty("success").GetBoolean());
                Assert.Equal("Widget", typed.GetProperty("comboText").GetString());
                Assert.Equal("Widget", typed.GetProperty("textBoxText").GetString());
                Assert.True((await _app.InvokeAsync("od.search.dialog-status")).GetProperty("findNextEnabled").GetBoolean(),
                    "Find Next is disabled after a search pattern was typed.");

                // The dialog maps SelectedIndex straight to SearchTarget; with the CurrentSelection
                // item missing, "Entire solution" selected the project instead.
                var scope = await _app.InvokeAsync("od.search.dialog-select-scope", "solution");
                Assert.True(scope.GetProperty("success").GetBoolean());
                Assert.Equal("WholeSolution", scope.GetProperty("scope").GetString());

                await _app.InvokeAsync("od.search.clear-last-results");
                var findAll = await _app.InvokeAsync("od.search.dialog-find-all");
                Assert.True(findAll.GetProperty("success").GetBoolean());
                Assert.Equal("Widget", findAll.GetProperty("pattern").GetString());
                Assert.Equal("WholeSolution", findAll.GetProperty("scope").GetString());

                JsonElement last = default;
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                {
                    last = await _app.InvokeAsync("od.search.last-results");
                    return last.TryGetProperty("found", out var found) && found.GetBoolean()
                        && last.TryGetProperty("count", out var count) && count.GetInt32() > 0;
                }, TimeSpan.FromSeconds(30)), "The Search Results pad never received the dialog's Find All results.");

                Assert.Contains("Widget", last.GetProperty("text").GetString());
                var files = last.GetProperty("matches").EnumerateArray()
                    .Select(m => m.GetProperty("filePath").GetString()!.Replace('\\', '/')).ToList();
                Assert.Contains(files, f => f.EndsWith("Models/Widget.cs"));
                Assert.Contains(files, f => f.EndsWith("Services/WidgetService.cs"));

                var closed = await _app.InvokeAsync("od.search.dialog-close");
                Assert.False(closed.GetProperty("open").GetBoolean());
            }
        }
        finally
        {
            await _app.InvokeAsync("od.workbench.set-theme", originalTheme);
        }
    }


    [Fact]
    public async Task Replace_InOpenFile_UpdatesEditorButNotDiskUntilSaved()
    {
        var sample = await OpenIsolatedSampleAppCopyAsync();
        var scratchPath = Path.Combine(sample.SampleAppDirectory, "ScratchReplaceTarget.cs");
        try
        {
            File.WriteAllText(scratchPath, "namespace SampleApp { class ScratchReplaceTarget { string Value = \"NeedleValue\"; } }");

            await _app.InvokeAsync("od.open-file", scratchPath);

            var replaceResult = await _app.InvokeAsync("od.search.replace", "NeedleValue", "ReplacedValue", "current-document");
            Assert.True(replaceResult.GetProperty("success").GetBoolean());
            Assert.Equal(1, replaceResult.GetProperty("replacedCount").GetInt32());

            // Replaced in the open editor buffer...
            var activeView = await _app.InvokeAsync("od.active-view");
            Assert.Contains("ReplacedValue", activeView.GetProperty("textPreview").GetString());

            var dirtyStatus = await _app.InvokeAsync("od.file.is-dirty", scratchPath);
            Assert.True(dirtyStatus.GetProperty("isDirty").GetBoolean());

            // ...but SearchManager.ReplaceAll only edits the in-memory document - disk is untouched
            // until an explicit save.
            Assert.Contains("NeedleValue", File.ReadAllText(scratchPath));

            await _app.InvokeAsync("od.file.save", scratchPath);
            var persisted = await OpenDevelopAppFixture.PollUntilAsync(
                () => Task.FromResult(File.Exists(scratchPath)
                    && File.ReadAllText(scratchPath).Contains("ReplacedValue", StringComparison.Ordinal)),
                TimeSpan.FromSeconds(5), initialDelayMs: 25, maxDelayMs: 200);
            Assert.True(persisted, "The saved replacement did not reach disk within 5 seconds.");
            var savedText = File.ReadAllText(scratchPath);
            Assert.Contains("ReplacedValue", savedText);
            Assert.DoesNotContain("NeedleValue", savedText);
        }
        finally
        {
            TryDelete(scratchPath);
            DeleteIsolatedSampleApp(sample);
        }
    }

    // These dirty-flag tests only need SOME writable .cs file - no solution context at all -
    // so use a plain temp dir instead of writing scratch files into the shared fixture.
    static string NewScratchDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "WorkbenchDirtyFlagTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task OpenFile_IsNotDirtyInitially()
    {
        var scratchDirectory = NewScratchDirectory();
        var path = Path.Combine(scratchDirectory, "ScratchNotDirty.cs");
        File.WriteAllText(path, "namespace SampleApp { class ScratchNotDirty { } }");
        try
        {
            await _app.InvokeAsync("od.open-file", path);

            var status = await _app.InvokeAsync("od.file.is-dirty", path);
            Assert.True(status.GetProperty("isOpen").GetBoolean());
            Assert.False(status.GetProperty("isDirty").GetBoolean());
        }
        finally
        {
            TryDelete(path);
            try { Directory.Delete(scratchDirectory, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task EditFile_MarksDirty()
    {
        var scratchDirectory = NewScratchDirectory();
        var path = Path.Combine(scratchDirectory, "ScratchEditDirty.cs");
        File.WriteAllText(path, "namespace SampleApp { class ScratchEditDirty { } }");
        try
        {
            await _app.InvokeAsync("od.open-file", path);

            var editResult = await _app.InvokeAsync("od.file.edit-text", path, "\n// edited by test\n");
            Assert.True(editResult.GetProperty("success").GetBoolean());
            Assert.True(editResult.GetProperty("isDirty").GetBoolean());

            var status = await _app.InvokeAsync("od.file.is-dirty", path);
            Assert.True(status.GetProperty("isDirty").GetBoolean());
        }
        finally
        {
            // The editor still owns the dirty in-memory document. Save it before deleting the
            // scratch file so a later solution close cannot recreate the file from that buffer.
            try { await _app.InvokeAsync("od.file.save", path); } catch { }
            TryDelete(path);
            try { Directory.Delete(scratchDirectory, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SaveFile_ClearsDirtyFlagAndPersistsContent()
    {
        var scratchDirectory = NewScratchDirectory();
        var path = Path.Combine(scratchDirectory, "ScratchSave.cs");
        File.WriteAllText(path, "namespace SampleApp { class ScratchSave { } }");
        try
        {
            await _app.InvokeAsync("od.open-file", path);
            await _app.InvokeAsync("od.file.edit-text", path, "\n// saved by test\n");

            var saveResult = await _app.InvokeAsync("od.file.save", path);
            Assert.True(saveResult.GetProperty("success").GetBoolean());
            Assert.False(saveResult.GetProperty("isDirty").GetBoolean());

            var status = await _app.InvokeAsync("od.file.is-dirty", path);
            Assert.False(status.GetProperty("isDirty").GetBoolean());

            var diskContent = File.ReadAllText(path);
            Assert.Contains("// saved by test", diskContent);
        }
        finally
        {
            TryDelete(path);
            try { Directory.Delete(scratchDirectory, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SaveAllOpenFiles_SavesEveryDirtyFile()
    {
        var scratchDirectory = NewScratchDirectory();
        var pathA = Path.Combine(scratchDirectory, "ScratchSaveAllA.cs");
        var pathB = Path.Combine(scratchDirectory, "ScratchSaveAllB.cs");
        File.WriteAllText(pathA, "namespace SampleApp { class ScratchSaveAllA { } }");
        File.WriteAllText(pathB, "namespace SampleApp { class ScratchSaveAllB { } }");
        try
        {
            await _app.InvokeAsync("od.open-file", pathA);
            await _app.InvokeAsync("od.open-file", pathB);
            await _app.InvokeAsync("od.file.edit-text", pathA, "\n// A dirty\n");
            await _app.InvokeAsync("od.file.edit-text", pathB, "\n// B dirty\n");

            var result = await _app.InvokeAsync("od.file.save-all");
            Assert.True(result.GetProperty("success").GetBoolean());
            Assert.Empty(result.GetProperty("stillDirtyFiles").EnumerateArray());

            Assert.False((await _app.InvokeAsync("od.file.is-dirty", pathA)).GetProperty("isDirty").GetBoolean());
            Assert.False((await _app.InvokeAsync("od.file.is-dirty", pathB)).GetProperty("isDirty").GetBoolean());
            Assert.Contains("// A dirty", File.ReadAllText(pathA));
            Assert.Contains("// B dirty", File.ReadAllText(pathB));
        }
        finally
        {
            TryDelete(pathA);
            TryDelete(pathB);
            try { Directory.Delete(scratchDirectory, recursive: true); } catch { }
        }
    }

    async Task OpenSolutionAndFile()
    {
        await _app.EnsureSolutionOpenAsync(_app.FixtureSolutionPath);
    }

    // Merged: OpenXmlFile_AttachesXmlTreeView, OpenXmlFile_XmlTreeViewTabTitleIsNotEmpty and
    // OpenNonXmlFile_DoesNotAttachXmlTreeView all open the same FixtureSolutionPath and only read
    // back XmlTreeView state - no mutation - so they share a single open instead of three. Keeping
    // the non-XML check last is actually a *stronger* regression check than before: it now runs
    // with a real, still-open XmlTreeView left behind by the two XML opens above, which is exactly
    // the "lingers in the window" scenario its own comment describes.
    [Fact]
    public async Task FixtureSolutionPath_XmlTreeViewChecks()
    {
        await OpenSolutionAndFile();

        // --- was: OpenXmlFile_AttachesXmlTreeView ---
        var open = await _app.InvokeAsync("od.open-file", _app.XmlFixtureFilePath);
        Assert.True(open.GetProperty("opened").GetBoolean(), $"Failed to open {_app.XmlFixtureFilePath}");

        var status = await _app.InvokeAsync("od.xml-tree-status");
        Assert.True(status.GetProperty("found").GetBoolean(), status.ToString());
        Assert.Equal("ICSharpCode.XmlEditor.XmlTreeView", status.GetProperty("viewType").GetString());

        // --- was: OpenXmlFile_XmlTreeViewTabTitleIsNotEmpty ---
        var reopen = await _app.InvokeAsync("od.open-file", _app.XmlFixtureFilePath);
        Assert.True(reopen.GetProperty("opened").GetBoolean());

        var titleStatus = await _app.InvokeAsync("od.xml-tree-status");
        Assert.True(titleStatus.GetProperty("found").GetBoolean(), titleStatus.ToString());
        Assert.False(string.IsNullOrEmpty(titleStatus.GetProperty("title").GetString()));

        // --- was: OpenNonXmlFile_DoesNotAttachXmlTreeView ---
        var csFile = System.IO.Path.Combine(
            System.IO.Path.GetDirectoryName(_app.FixtureSolutionPath)!, "PassTests.cs");
        var openCs = await _app.InvokeAsync("od.open-file", csFile);
        Assert.True(openCs.GetProperty("opened").GetBoolean());

        var csStatus = await _app.InvokeAsync("od.xml-tree-status");
        // If an XmlTreeView from a previously opened .xml file lingers in the window, found
        // will still be true — check that it's *not* associated with the .cs file.
        if (csStatus.GetProperty("found").GetBoolean())
        {
            var primaryFile = csStatus.GetProperty("primaryFile").GetString();
            Assert.False(primaryFile!.EndsWith(".cs", StringComparison.OrdinalIgnoreCase),
                $"Expected XmlTreeView NOT attached to .cs file, but found primaryFile={primaryFile}");
        }
    }

    // The XML editor is an OpenDevelop.Extensibility extension: its XML menu is shown only while an XML document is
    // active (the ActiveEditorContentType client context), with its commands in order.
    [Fact]
    public async Task XmlEditor_XmlMenu_ShowsOnlyForXmlDocuments()
    {
        await OpenSolutionAndFile();
        async Task<JsonElement?> XmlMenu()
        {
            var main = await _app.InvokeAsync("od.menu.describe-path", "/SharpDevelop/Workbench/MainMenu");
            Assert.True(main.GetProperty("success").GetBoolean(), main.ToString());
            foreach (var item in main.GetProperty("items").EnumerateArray())
                if (item.GetProperty("header").GetString() == "_XML")
                    return item;
            return null;
        }

        Assert.True((await _app.InvokeAsync("od.open-file", _app.XmlFixtureFilePath)).GetProperty("opened").GetBoolean());
        JsonElement? xml = null;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            xml = await XmlMenu();
            return xml?.GetProperty("visible").GetBoolean() == true;
        }, TimeSpan.FromSeconds(30)), "The XML menu is not shown for an XML file: " + xml);
        var headers = xml!.Value.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("header").GetString()).ToArray();
        // Create schema, Validate, Go to definition | Assign, Open, Run XSLT | Hide XPath results, Format.
        Assert.Equal(10, headers.Length);
        Assert.Equal("-", headers[3]);
        Assert.Equal("-", headers[7]);
        // The items are VS-shaped Commands: Open XSLT stays disabled while the document has no stylesheet assigned,
        // the others are enabled, and Hide XPath results is also in Edit > Format.
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            xml = await XmlMenu();
            var items = xml!.Value.GetProperty("items").EnumerateArray().ToArray();
            return !items[5].GetProperty("enabled").GetBoolean()
                && items[0].GetProperty("enabled").GetBoolean() && items[6].GetProperty("enabled").GetBoolean()
                && items[9].GetProperty("enabled").GetBoolean();
        }, TimeSpan.FromSeconds(30)), "Open XSLT is not the only disabled XML menu item: " + xml);
        var format = await _app.InvokeAsync("od.menu.describe-path", "/SharpDevelop/Workbench/MainMenu/Edit/Format");
        Assert.Contains(format.GetProperty("items").EnumerateArray(),
            i => i.GetProperty("header").GetString() == headers[8] && i.GetProperty("enabled").GetBoolean());

        var csFile = Path.Combine(Path.GetDirectoryName(_app.FixtureSolutionPath)!, "PassTests.cs");
        Assert.True((await _app.InvokeAsync("od.open-file", csFile)).GetProperty("opened").GetBoolean());
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            xml = await XmlMenu();
            return xml?.GetProperty("visible").GetBoolean() != true;
        }, TimeSpan.FromSeconds(30)), "The XML menu is still shown for a C# file: " + xml);
    }

    // The XML tree view's context menus hold the XML editor's VS-shaped Commands: each is enabled from what the tree view
    // has selected (the command tracks the selection and sets its state), and runs on the tree view the menu belongs to.
    [Fact]
    public async Task XmlEditor_XmlTreeContextMenu_FollowsTheSelectedNode()
    {
        await OpenSolutionAndFile();
        Assert.True((await _app.InvokeAsync("od.open-file", _app.XmlFixtureFilePath)).GetProperty("opened").GetBoolean());
        try
        {
            // Selects the element (again on each poll: the tree reloads its document once after it is first shown, which
            // clears the selection) and polls its menu until each listed item has the expected enabled state.
            async Task<JsonElement> MenuAsync(string xpath, string name, bool attributes, params (int Index, bool Enabled)[] expected)
            {
                JsonElement selected = default, menu = default;
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                {
                    selected = await _app.InvokeAsync("od.xml-tree.select", xpath);
                    if (!selected.GetProperty("success").GetBoolean() || selected.GetProperty("selected").GetString() != name)
                        return false;
                    menu = await _app.InvokeAsync("od.xml-tree.context-menu", attributes, -1);
                    if (!menu.GetProperty("success").GetBoolean())
                        return false;
                    var items = menu.GetProperty("items").EnumerateArray().ToArray();
                    return expected.All(e => e.Index < items.Length && items[e.Index].GetProperty("enabled").GetBoolean() == e.Enabled);
                }, TimeSpan.FromSeconds(30)), "The XML tree menu for " + xpath + " does not have the expected states "
                    + string.Join(", ", expected) + ": " + menu + " (selection: " + selected + ")");
                return menu;
            }

            // Cut, Copy, Paste, Delete | Expand all, Collapse all | Insert element before, after, Add child element |
            // Insert text before, after, Add child text | Insert comment before, after, Add child comment.
            const int Cut = 0, Copy = 1, Paste = 2, ExpandAll = 5, InsertElementBefore = 8, AddChildElement = 10,
                InsertTextBefore = 12, AddChildText = 14, InsertCommentBefore = 16;

            // The root element: nothing to insert beside it, nothing copied to paste.
            const string Root = "/configuration", Setting = "/configuration/application/settings/setting", Application = "/configuration/application";
            var menu = await MenuAsync(Root, "configuration", false, (Cut, false), (Copy, true), (Paste, false), (ExpandAll, true),
                (InsertElementBefore, false), (AddChildElement, true), (InsertTextBefore, false), (AddChildText, true), (InsertCommentBefore, true));
            var headers = menu.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("header").GetString()).ToArray();
            Assert.Equal(19, headers.Length);
            Assert.All(new[] { 4, 7, 11, 15 }, i => Assert.Equal("-", headers[i]));
            // The attributes grid: an element is selected, no attribute.
            await MenuAsync(Root, "configuration", true, (0, true), (1, false));

            // A nested element: cut and insert beside it; copying it (run on this tree view) makes paste available.
            await MenuAsync(Setting, "setting", false, (Cut, true), (InsertElementBefore, true), (Paste, false));
            var copy = await _app.InvokeAsync("od.xml-tree.context-menu", false, Copy);
            Assert.True(copy.GetProperty("clicked").GetBoolean(), copy.ToString());
            await MenuAsync(Application, "application", false, (Paste, true), (InsertElementBefore, true));
        }
        finally
        {
            await _app.InvokeAsync("od.close-all-document-views");
        }
    }

    // The text editor (AvalonEdit) extension's Edit > Folding and Edit > Format items come from its generated manifest:
    // classes, routed AvalonEditCommands and the Shell.TextEditorActive constraint that enables them in a text editor.
    [Fact]
    public async Task AvalonEdit_EditMenus_EnableTheirCommandsInATextEditor()
    {
        await OpenSolutionAndFile();
        var csFile = Path.Combine(Path.GetDirectoryName(_app.FixtureSolutionPath)!, "PassTests.cs");
        Assert.True((await _app.InvokeAsync("od.open-file", csFile)).GetProperty("opened").GetBoolean());

        JsonElement folding = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            folding = await _app.InvokeAsync("od.menu.describe-path", "/SharpDevelop/Workbench/MainMenu/Edit/Folding");
            return folding.GetProperty("success").GetBoolean()
                && folding.GetProperty("items").EnumerateArray().Count() == 3
                && folding.GetProperty("items").EnumerateArray().All(i => i.GetProperty("enabled").GetBoolean());
        }, TimeSpan.FromSeconds(30)), "Edit > Folding does not have its three enabled commands: " + folding);

        JsonElement format = default;
        string[] expected = { "EditorConfig: Show Effective Settings", "EditorConfig: Reload" };
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            format = await _app.InvokeAsync("od.menu.describe-path", "/SharpDevelop/Workbench/MainMenu/Edit/Format");
            if (!format.GetProperty("success").GetBoolean())
                return false;
            var items = format.GetProperty("items").EnumerateArray().ToArray();
            // The routed commands (upper case ... leading spaces to tabs) and the classes, each enabled.
            return expected.All(header => items.Any(i => i.GetProperty("header").GetString() == header && i.GetProperty("enabled").GetBoolean()))
                && items.Count(i => i.GetProperty("header").GetString() != "-" && i.GetProperty("enabled").GetBoolean()) >= 14;
        }, TimeSpan.FromSeconds(30)), "Edit > Format does not have the editor's enabled commands: " + format);
    }

    // Merged: ErrorList_OnBuildFailure_CapturesRealPerLineCompileErrors and
    // ErrorList_WithoutExplicitClear_StaleEntriesSurviveANewCleanBuild. Both are mutating (write a
    // broken scratch file, build, restore) and both need a genuine fresh od.open-solution for
    // isolation, but the second test's scenario - "build broken, then rebuild clean WITHOUT calling
    // od.error-list.clear, and confirm the stale entry survives" - is exactly what's left over from
    // the first test's broken build. So instead of paying two real reopens, this fact pays one: it
    // builds ScratchBroken.cs broken (asserting the OnBuildFailure diagnostics), then - deliberately
    // without clearing the Error List - deletes the broken file and rebuilds clean (asserting the
    // WithoutExplicitClear staleness behavior against the same still-populated Error List).
    // (ScratchBroken.cs also fills in for ScratchStale.cs, which was likewise a broken-syntax scratch
    // file whose only job was to make the same build fail.)
    [Fact]
    public async Task ErrorList_BuildFailureCapturesDiagnosticsThenStaleEntriesSurviveCleanRebuild()
    {
        // Isolated copy: this test deliberately breaks the build, and a crashed earlier run
        // leaving ScratchBroken.cs behind used to poison the NEXT run's clean-build assertions
        // (and any concurrently-executing collection's builds). Mutate the copy, not the tracked
        // fixture.
        var sample = await OpenIsolatedSampleAppCopyAsync();
        var brokenFilePath = Path.Combine(sample.SampleAppDirectory, "ScratchBroken.cs");
        try
        {
            File.WriteAllText(brokenFilePath,
                "namespace SampleApp {\n" +
                "    class ScratchBroken {\n" +
                "        void Method() { this is not valid csharp syntax at all }\n" +
                "    }\n" +
                "}\n");

            await _app.InvokeAsync("od.error-list.clear");

            // --- was: ErrorList_OnBuildFailure_CapturesRealPerLineCompileErrors ---
            // MinimalMSBuildEngine (a real `dotnet build` child process, per BuildTests.cs) parses its
            // own stdout/stderr for standard MSBuild diagnostic lines via a regex (DiagnosticLine in
            // MinimalMSBuildEngine.cs), reporting one BuildError per match with real file/line/column -
            // and only falls back to a single generic "Build failed (exit code non-zero)" entry if
            // nothing matched. That regex used to only handle the classic 2-number "(line,column):"
            // shape; this repo's SDK/Roslyn version instead emits a 4-number span shape -
            // "(line,col,endLine,endCol):" - for CS1002 and similar diagnostics, which silently fell
            // through the old regex, always hitting the generic fallback. Fixed by making the trailing
            // ",endLine,endColumn" group optional. This locks in the real per-line diagnostics now
            // reaching both od.build-solution's own BuildResults.Errors and the Error List pad
            // (TaskService, a separate code path - see UIBuildFeedbackSink.ReportError).
            var buildResult = await _app.InvokeAsync("od.build-solution");
            Assert.False(buildResult.GetProperty("errorCount").GetInt32() == 0, "Expected the broken scratch file to produce build errors");

            // od.build-solution's own diagnostics now have real per-line detail, not just the one
            // generic summary.
            var buildDiagnostics = buildResult.GetProperty("diagnostics").EnumerateArray().ToList();
            Assert.Contains(buildDiagnostics, d =>
                (d.GetProperty("fileName").GetString() ?? "").Replace('\\', '/').EndsWith("ScratchBroken.cs")
                && d.GetProperty("line").GetInt32() == 3
                && d.GetProperty("errorCode").GetString() == "CS1002");

            // ...and so does the separately-populated Error List pad.
            var errorList = await _app.InvokeAsync("od.error-list");
            var tasks = errorList.GetProperty("tasks").EnumerateArray().ToList();
            var brokenFileTasks = tasks.Where(t =>
                (t.GetProperty("file").GetString() ?? "").Replace('\\', '/').EndsWith("ScratchBroken.cs")).ToList();

            Assert.NotEmpty(brokenFileTasks);
            Assert.Contains(brokenFileTasks, t => t.GetProperty("type").GetString() == "Error");
            Assert.Contains(brokenFileTasks, t => t.GetProperty("line").GetInt32() == 3);
            Assert.Contains(brokenFileTasks, t => !string.IsNullOrWhiteSpace(t.GetProperty("description").GetString()));

            // The pad's own UI must render the error as real ListView rows (the JSON above is
            // TaskService's data; the ListView rows are TaskViewResources.xaml's GridView cells),
            // which only happens once AvalonDock actually shows the pad.
            var showPadResult = await _app.InvokeAsync("od.show-pad", "ErrorListPad");
            Assert.True(showPadResult.GetProperty("found").GetBoolean(), "Could not find the ErrorList pad");

            var errorListPosition = await _app.InvokeAsync("od.layout.pane-position", "ErrorList");
            Assert.True(errorListPosition.GetProperty("found").GetBoolean(), "Error List has no live AvalonDock anchorable");
            Assert.False(errorListPosition.GetProperty("isFloating").GetBoolean(),
                "Error List fell through AvalonDock's insertion fallback into a floating window");
            Assert.Equal("Bottom", errorListPosition.GetProperty("side").GetString());

            var tree = await _app.GetUITreeAsync();
            var elements = FlattenElements(tree).ToList();

            // File column (DisplayMemberBinding="{Binding File}"): an auto-generated TextBlock
            // carrying the real file path.
            Assert.Contains(elements, e =>
                e.TryGetProperty("type", out var t) && t.GetString() == "TextBlock"
                && e.TryGetProperty("text", out var txt) && (txt.GetString() ?? "").Replace('\\', '/').EndsWith("ScratchBroken.cs"));

            // Description column (explicit TextBlock bound to Description): the same text the
            // pad's TaskService reports, rendered in the visible row.
            var taskDescriptions = brokenFileTasks
                .Select(t => t.GetProperty("description").GetString())
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct().ToList();
            Assert.NotEmpty(taskDescriptions);
            Assert.Contains(elements, e =>
                e.TryGetProperty("type", out var t) && t.GetString() == "TextBlock"
                && e.TryGetProperty("text", out var txt) && taskDescriptions.Contains(txt.GetString()));

            // --- was: ErrorList_WithoutExplicitClear_StaleEntriesSurviveANewCleanBuild ---
            // Documents a real characteristic (not a test bug): od.build-solution calls
            // SD.BuildService.BuildAsync directly, bypassing the Build menu command's
            // TaskService.ClearExceptCommentTasks() - so unlike using the actual Build menu/toolbar
            // button, driving builds through this API can leave a previous build's errors in the
            // Error List pad even after a subsequent build of now-fixed code succeeds.
            //
            // Fix the code and build again, WITHOUT calling od.error-list.clear first.
            TryDelete(brokenFilePath);
            var secondBuildResult = await _app.InvokeAsync("od.build-solution");
            if (secondBuildResult.GetProperty("errorCount").GetInt32() != 0)
                Assert.Fail(await _app.DescribeBuildAsync(secondBuildResult));

            var afterFixedBuild = await _app.InvokeAsync("od.error-list");
            Assert.True(afterFixedBuild.GetProperty("errorCount").GetInt32() > 0,
                "Expected the stale error from the earlier broken build to still be present, since od.build-solution never clears the Error List pad on its own");
        }
        finally
        {
            DeleteIsolatedSampleApp(sample);
            // Leave the app's own error-list state clean for whichever test runs next in this
            // shared app instance, rather than letting od.build-solution's non-clearing behavior
            // leak this test's induced error into later tests.
            await _app.ReopenSolutionAsync(_app.SolutionExplorerFixturePath);
            await _app.InvokeAsync("od.error-list.clear");
        }
    }

    [Fact]
    public async Task WpfCodeBehindIsNestedAndTreeScrollsVertically()
    {
        await _app.EnsureSolutionOpenAsync(_app.WpfSampleSolutionPath);

        // The sample solution's project is named after its file, which differs per runtime cell
        // (LibreWpfSample's sample.csproj vs WpfHotReloadFixture.csproj), so read it instead of
        // hard-coding one.
        var solution = await _app.InvokeAsync("od.solution-tree");
        var projects = solution.GetProperty("projects").EnumerateArray().ToList();
        Assert.Single(projects);
        var state = await _app.InvokeAsync("od.project-browser-state", projects[0].GetProperty("name").GetString());
        Assert.True(state.GetProperty("success").GetBoolean(), state.ToString());
        Assert.Equal("Auto", state.GetProperty("verticalScrollBarVisibility").GetString());

        var project = state.GetProperty("project");
        var mainWindow = FindNode(project, "MainWindow.xaml");
        Assert.NotEqual(default, mainWindow.ValueKind);
        Assert.Contains(mainWindow.GetProperty("children").EnumerateArray(), child =>
            child.GetProperty("name").GetString() == "MainWindow.xaml.cs");
    }

    [Fact]
    public async Task ProjectBrowser_StickyHeadersAlignToTheActualScrollViewport()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        var shown = await _app.InvokeAsync("od.show-pad", "ProjectBrowserPad");
        Assert.True(shown.GetProperty("found").GetBoolean(), "Could not show the Project Browser pad.");

        // The fixture's Sticky/Level1/Level2/Level3 branch has enough descendants to force a
        // real scroll.  The action waits for two Render turns, so these are layout observations,
        // not a ScrollChanged-time sample.
        var first = await _app.InvokeAsync("od.project-browser.sticky-layout", 10000d, true);
        var second = await _app.InvokeAsync("od.project-browser.sticky-layout", 10000d, false);
        Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
        Assert.True(second.GetProperty("success").GetBoolean(), second.ToString());

        var rows = first.GetProperty("rows").EnumerateArray().ToArray();
        Assert.True(rows.Length >= 4, "Expected the deeply nested Sticky branch to produce multiple pinned ancestors.");

        var viewport = first.GetProperty("viewport");
        var panel = first.GetProperty("overlayPanel");
        Assert.Equal(viewport.GetProperty("x").GetDouble(), panel.GetProperty("x").GetDouble(), 2);
        Assert.Equal(viewport.GetProperty("y").GetDouble(), panel.GetProperty("y").GetDouble(), 2);

        double expectedTop = panel.GetProperty("y").GetDouble();
        foreach (var row in rows) {
            Assert.Equal(0, row.GetProperty("leftDelta").GetDouble(), 2);
            Assert.Equal(0, row.GetProperty("heightDelta").GetDouble(), 2);
            var overlay = row.GetProperty("overlay");
            Assert.Equal(expectedTop, overlay.GetProperty("y").GetDouble(), 2);
            expectedTop += overlay.GetProperty("height").GetDouble();
        }

        // A pixel discrepancy is only useful as a regression when it is deterministic.  The
        // second snapshot has the same requested (clamped) offset and must describe the same
        // overlay geometry after another pair of render turns.
        Assert.Equal(first.GetProperty("verticalOffset").GetDouble(), second.GetProperty("verticalOffset").GetDouble(), 2);
        Assert.Equal(first.GetProperty("overlayPanel").GetProperty("y").GetDouble(), second.GetProperty("overlayPanel").GetProperty("y").GetDouble(), 2);
        Assert.Equal(rows.Length, second.GetProperty("rows").GetArrayLength());
    }

    static JsonElement FindNode(JsonElement node, string name)
    {
        if (node.GetProperty("name").GetString() == name)
            return node;
        foreach (var child in node.GetProperty("children").EnumerateArray()) {
            var match = FindNode(child, name);
            if (match.ValueKind != JsonValueKind.Undefined)
                return match;
        }
        return default;
    }

    /// <summary>
    /// Pinned document tabs and the tab options, end to end: the window model (IWorkbenchWindow.IsPinned) and the tab
    /// (LayoutItem.IsPinned) write each other, a pinned tab moves in front of the others, the options written as the
    /// Options dialog writes them reach the arranged tab items, and a project's pinned files come back pinned.
    /// </summary>
    [Fact]
    public async Task DocumentTabs_PinnedTabsFollowTheWindowModel_OptionsArrangeTheTabs_AndPinsSurviveReopening()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string projectDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName);
        string program = System.IO.Path.Combine(projectDir, "Program.cs");
        string widget = System.IO.Path.Combine(projectDir, "Models", "Widget.cs");
        string service = System.IO.Path.Combine(projectDir, "Services", "WidgetService.cs");

        async Task<List<JsonElement>> TabsAsync()
        {
            var query = await _app.InvokeAsync("od.document-tabs.query");
            Assert.True(query.GetProperty("success").GetBoolean(), "od.document-tabs.query failed: " + query);
            return query.GetProperty("tabs").EnumerateArray()
                .Where(tab => tab.GetProperty("file").GetString() is string file && file.StartsWith(projectDir, StringComparison.Ordinal))
                .ToList();
        }
        static string FileOf(JsonElement tab) => tab.GetProperty("file").GetString()!;
        async Task ArrangedAsync(Func<List<JsonElement>, bool> ready, string what)
        {
            List<JsonElement> tabs = new();
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                tabs = await TabsAsync();
                return tabs.All(tab => tab.GetProperty("isVisible").GetBoolean()) && ready(tabs);
            }, TimeSpan.FromSeconds(10)), what + ": " + string.Join(" | ", tabs.Select(tab => tab.ToString())));
        }

        try
        {
            foreach (string file in new[] { program, widget, service })
            {
                var opened = await _app.InvokeAsync("od.open-file", file);
                Assert.True(opened.GetProperty("opened").GetBoolean(), file + " did not open: " + opened);
            }
            var tabs = await TabsAsync();
            Assert.Equal(new[] { program, widget, service }, tabs.Select(FileOf));
            Assert.All(tabs, tab => Assert.False(tab.GetProperty("isPinned").GetBoolean()));

            // Window model -> tab: pinning the last window moves its tab in front of the unpinned ones.
            var pinned = await _app.InvokeAsync("od.document-tabs.set-pinned", service, "True");
            Assert.True(pinned.GetProperty("success").GetBoolean(), pinned.ToString());
            tabs = await TabsAsync();
            Assert.Equal(new[] { service, program, widget }, tabs.Select(FileOf));
            Assert.True(tabs[0].GetProperty("isPinned").GetBoolean(), "The layout did not pin the tab: " + tabs[0]);

            // Tab -> window model: the tab's own pin command (its pin button and menu item) writes the window back.
            var toggled = await _app.InvokeAsync("od.document-tabs.invoke", widget, "toggle-pin");
            Assert.True(toggled.GetProperty("ran").GetBoolean(), toggled.ToString());
            tabs = await TabsAsync();
            Assert.Equal(new[] { service, widget, program }, tabs.Select(FileOf));
            Assert.True(tabs[1].GetProperty("windowIsPinned").GetBoolean(), "The tab's pin command did not reach the window: " + tabs[1]);
            Assert.False(tabs[2].GetProperty("windowIsPinned").GetBoolean());

            // Options, written as the Options dialog writes them, rearrange the open tabs at once.
            await ArrangedAsync(arranged => arranged.Select(tab => tab.GetProperty("y").GetDouble()).Distinct().Count() == 1
                && arranged[0].GetProperty("x").GetDouble() < arranged[1].GetProperty("x").GetDouble()
                && arranged[1].GetProperty("x").GetDouble() < arranged[2].GetProperty("x").GetDouble(),
                "By default the tabs are not one row from left to right");

            Assert.True((await _app.InvokeAsync("od.document-tabs.set-option", "pinned-separate-row", "True")).GetProperty("success").GetBoolean());
            await ArrangedAsync(arranged => arranged[0].GetProperty("y").GetDouble() == arranged[1].GetProperty("y").GetDouble()
                && arranged[2].GetProperty("y").GetDouble() >= arranged[0].GetProperty("y").GetDouble() + arranged[0].GetProperty("height").GetDouble() - 1,
                "The unpinned tab is not on a row below the pinned ones");
            Assert.True((await _app.InvokeAsync("od.document-tabs.set-option", "pinned-separate-row", "False")).GetProperty("success").GetBoolean());

            Assert.True((await _app.InvokeAsync("od.document-tabs.set-option", "placement", "Left")).GetProperty("success").GetBoolean());
            await ArrangedAsync(arranged => arranged.Select(tab => tab.GetProperty("x").GetDouble()).Distinct().Count() == 1
                && arranged[0].GetProperty("y").GetDouble() < arranged[1].GetProperty("y").GetDouble()
                && arranged[1].GetProperty("y").GetDouble() < arranged[2].GetProperty("y").GetDouble(),
                "With the tabs on the left they are not one list from top to bottom");
            Assert.True((await _app.InvokeAsync("od.document-tabs.set-option", "placement", "Top")).GetProperty("success").GetBoolean());

            // Close All But Pinned goes through each window's own close: the unpinned document leaves the workbench.
            var closed = await _app.InvokeAsync("od.document-tabs.invoke", service, "close-all-but-pinned");
            Assert.True(closed.GetProperty("ran").GetBoolean(), closed.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await TabsAsync()).Count == 2, TimeSpan.FromSeconds(10)),
                "Close All But Pinned left the unpinned tab open.");
            Assert.Equal(new[] { service, widget }, (await TabsAsync()).Select(FileOf));

            // Closing the solution saves the pinned files with the open ones; reopening restores both (the order of the
            // pinned tabs among themselves is the order the files are reopened in, which is not asserted).
            await _app.ReopenSolutionAsync(_app.SolutionExplorerFixturePath);
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                tabs = await TabsAsync();
                return tabs.Count == 2 && tabs.All(tab => tab.GetProperty("isPinned").GetBoolean());
            }, TimeSpan.FromSeconds(30)), "The pinned tabs did not come back pinned: " + string.Join(" | ", tabs.Select(tab => tab.ToString())));
            Assert.Equal(new[] { widget, service }, tabs.Select(FileOf).OrderBy(file => file, StringComparer.Ordinal));
            Assert.All(tabs, tab => Assert.True(tab.GetProperty("windowIsPinned").GetBoolean()));
        }
        finally
        {
            await _app.InvokeAsync("od.document-tabs.set-option", "pinned-separate-row", "False");
            await _app.InvokeAsync("od.document-tabs.set-option", "placement", "Top");
            foreach (string file in new[] { program, widget, service })
                await _app.InvokeAsync("od.document-tabs.set-pinned", file, "False");
        }
    }

    /// <summary>
    /// The preview tab from the Projects pad: a click on a file shows it in the one preview tab without activating it,
    /// the next click replaces it (the replaced window really closes), and opening the file, its Keep Open button or an
    /// edit keeps it open. With the option off a click opens nothing.
    /// </summary>
    [Fact]
    public async Task DocumentTabs_ClickingAFileInTheProjectsPadPreviewsIt_AndOpeningOrEditingKeepsItOpen()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string projectDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName);
        string program = System.IO.Path.Combine(projectDir, "Program.cs");
        string widget = System.IO.Path.Combine(projectDir, "Models", "Widget.cs");
        string service = System.IO.Path.Combine(projectDir, "Services", "WidgetService.cs");

        async Task<(List<JsonElement> Tabs, JsonElement Query)> TabsAsync()
        {
            var query = await _app.InvokeAsync("od.document-tabs.query");
            Assert.True(query.GetProperty("success").GetBoolean(), "od.document-tabs.query failed: " + query);
            return (query.GetProperty("tabs").EnumerateArray().ToList(), query);
        }
        static string FileOf(JsonElement tab) => tab.GetProperty("file").GetString()!;
        async Task<bool> ClickAsync(string nodeName)
        {
            var selected = await _app.InvokeAsync("od.project-browser.select", "File", nodeName);
            Assert.True(selected.GetProperty("success").GetBoolean(), "Could not select " + nodeName + ": " + selected);
            var previewed = await _app.InvokeAsync("od.project-browser.preview-selected");
            Assert.True(previewed.GetProperty("success").GetBoolean(), previewed.ToString());
            Assert.Equal(nodeName, previewed.GetProperty("node").GetString());
            return previewed.GetProperty("previewed").GetBoolean();
        }

        // Opening the solution brings back the files an earlier test left open in it, and they can arrive after
        // od.open-solution has returned: close until nothing is open on three samples in a row.
        List<JsonElement> tabs = new();
        JsonElement query = default;
        int quietSamples = 0;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            await _app.InvokeAsync("od.close-all-document-views");
            (tabs, query) = await TabsAsync();
            quietSamples = tabs.Count == 0 ? quietSamples + 1 : 0;
            return quietSamples >= 3;
        }, TimeSpan.FromSeconds(20), initialDelayMs: 300), "Documents kept coming back: " + string.Join(" | ", tabs.Select(tab => tab.ToString())));
        try
        {
            int windowsBefore = query.GetProperty("workbenchWindowCount").GetInt32();

            // A click previews: one italic tab at the end, shown but not activated, so the keyboard stays in the tree.
            Assert.True(await ClickAsync("Program.cs"));
            (tabs, query) = await TabsAsync();
            Assert.Equal(new[] { program }, tabs.Select(FileOf));
            Assert.True(tabs[0].GetProperty("isPreview").GetBoolean(), "The layout does not show the tab as the preview: " + tabs[0]);
            Assert.True(tabs[0].GetProperty("windowIsPreview").GetBoolean());
            Assert.True(tabs[0].GetProperty("isSelected").GetBoolean(), "The preview is not the visible tab: " + tabs[0]);
            // The docking layout activates the document it selects; the pad takes the activation back right after.
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                (tabs, query) = await TabsAsync();
                return !tabs[0].GetProperty("isActive").GetBoolean() && query.GetProperty("activeContent").GetString() == "ProjectBrowserViewModel";
            }, TimeSpan.FromSeconds(10)), "Previewing left the document active instead of the Projects pad: " + query);
            Assert.True(tabs[0].GetProperty("isSelected").GetBoolean(), "Giving the activation back hid the preview: " + tabs[0]);

            // The next click replaces the preview, and the replaced window is closed, not just hidden.
            Assert.True(await ClickAsync("Widget.cs"));
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await TabsAsync()).Tabs.Count == 1, TimeSpan.FromSeconds(10)),
                "The previous preview stayed open.");
            (tabs, query) = await TabsAsync();
            Assert.Equal(new[] { widget }, tabs.Select(FileOf));
            Assert.True(tabs[0].GetProperty("isPreview").GetBoolean());
            Assert.Equal(windowsBefore + 1, query.GetProperty("workbenchWindowCount").GetInt32());

            // Opening it as a double-click does keeps it open; the next click then previews beside it.
            await _app.InvokeAsync("od.project-browser.open-selected");
            (tabs, _) = await TabsAsync();
            Assert.False(tabs[0].GetProperty("isPreview").GetBoolean(), "Opening the previewed file left it a preview: " + tabs[0]);
            Assert.False(tabs[0].GetProperty("windowIsPreview").GetBoolean());

            Assert.True(await ClickAsync("WidgetService.cs"));
            (tabs, _) = await TabsAsync();
            Assert.Equal(new[] { widget, service }, tabs.Select(FileOf));
            Assert.True(tabs[1].GetProperty("isPreview").GetBoolean());

            // The tab's Keep Open button writes the window model back.
            var kept = await _app.InvokeAsync("od.document-tabs.invoke", service, "keep-open");
            Assert.True(kept.GetProperty("ran").GetBoolean(), kept.ToString());
            (tabs, _) = await TabsAsync();
            Assert.False(tabs[1].GetProperty("windowIsPreview").GetBoolean(), "Keep Open did not reach the window: " + tabs[1]);

            // A click on an open file only brings it to the front; it does not become the preview.
            Assert.True(await ClickAsync("Widget.cs"));
            (tabs, _) = await TabsAsync();
            Assert.Equal(new[] { widget, service }, tabs.Select(FileOf));
            Assert.True(tabs[0].GetProperty("isSelected").GetBoolean());
            Assert.False(tabs[0].GetProperty("isPreview").GetBoolean());

            // Editing a previewed document keeps it open.
            Assert.True(await ClickAsync("Program.cs"));
            var opened = await _app.InvokeAsync("od.open-file", program);
            Assert.True(opened.GetProperty("opened").GetBoolean());
            (tabs, _) = await TabsAsync();
            Assert.True(tabs.Single(tab => FileOf(tab) == program).GetProperty("isPreview").GetBoolean(),
                "Activating the preview through the file service ended the preview.");
            await _app.InvokeAsync("od.editor.type-text", " ");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                !(await TabsAsync()).Tabs.Single(tab => FileOf(tab) == program).GetProperty("windowIsPreview").GetBoolean(),
                TimeSpan.FromSeconds(10)), "Editing the previewed document left it a preview.");
            Assert.Equal(3, (await TabsAsync()).Tabs.Count);

            // With the option off a click opens nothing.
            await _app.InvokeAsync("od.close-all-document-views");
            Assert.True((await _app.InvokeAsync("od.document-tabs.set-option", "preview-selected-files", "False")).GetProperty("success").GetBoolean());
            Assert.False(await ClickAsync("Program.cs"));
            Assert.Empty((await TabsAsync()).Tabs);
        }
        finally
        {
            await _app.InvokeAsync("od.document-tabs.set-option", "preview-selected-files", "True");
            await _app.InvokeAsync("od.close-all-document-views");
        }
    }

    /// <summary>
    /// Navigation uses the preview tab too: Go To Definition into a file that is not open shows it as the preview,
    /// Ctrl+Alt+Home (Keep Tab Open) keeps it, a file that is already open keeps its own tab, and with the option off
    /// the definition opens in a normal tab.
    /// </summary>
    [Fact]
    public async Task DocumentTabs_GoToDefinitionPreviewsTheFileItOpens_AndTheKeepTabOpenShortcutKeepsIt()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string projectDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName);
        string widget = System.IO.Path.Combine(projectDir, "Models", "Widget.cs");
        string service = System.IO.Path.Combine(projectDir, "Services", "WidgetService.cs");
        const string usageAnchor = "IEnumerable<Widget";
        string serviceText = System.IO.File.ReadAllText(service);
        // One character inside the identifier, counted in the file as it is on disk.
        int usageOffset = serviceText.IndexOf(usageAnchor, StringComparison.Ordinal) + "IEnumerable<".Length + 1;
        string[] before = serviceText.Substring(0, usageOffset).Split('\n');
        int usageLine = before.Length, usageColumn = before[^1].Length + 1;

        async Task<List<JsonElement>> TabsAsync()
        {
            var query = await _app.InvokeAsync("od.document-tabs.query");
            Assert.True(query.GetProperty("success").GetBoolean(), "od.document-tabs.query failed: " + query);
            return query.GetProperty("tabs").EnumerateArray().ToList();
        }
        static string FileOf(JsonElement tab) => tab.GetProperty("file").GetString()!;
        async Task CloseEverythingAsync()
        {
            List<JsonElement> tabs = new();
            int quietSamples = 0;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                await _app.InvokeAsync("od.close-all-document-views");
                tabs = await TabsAsync();
                quietSamples = tabs.Count == 0 ? quietSamples + 1 : 0;
                return quietSamples >= 3;
            }, TimeSpan.FromSeconds(20), initialDelayMs: 300), "Documents kept coming back: " + string.Join(" | ", tabs.Select(tab => tab.ToString())));
        }
        // Runs the editor's own Go To Definition command at the usage and waits for Widget.cs to be the active tab.
        async Task<JsonElement> GoToDefinitionAsync()
        {
            Assert.True((await _app.InvokeAsync("od.file.set-caret-offset", service, usageOffset)).GetProperty("success").GetBoolean());
            var ran = await _app.InvokeAsync("od.menu.invoke", "ICSharpCode.SharpDevelop.Editor.Commands.GoToDefinition");
            Assert.True(ran.GetProperty("success").GetBoolean(), ran.ToString());
            JsonElement target = default;
            List<JsonElement> tabs = new();
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                tabs = await TabsAsync();
                target = tabs.FirstOrDefault(tab => FileOf(tab) == widget);
                return target.ValueKind == JsonValueKind.Object && target.GetProperty("isActive").GetBoolean();
            }, TimeSpan.FromSeconds(20)), "Go To Definition did not show Widget.cs: " + string.Join(" | ", tabs.Select(tab => tab.ToString())));
            return target;
        }

        await CloseEverythingAsync();
        try
        {
            Assert.True((await _app.InvokeAsync("od.open-file", service)).GetProperty("opened").GetBoolean());
            // The language service answers once the project is loaded into it.
            JsonElement definition = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                definition = await _app.InvokeAsync("od.go-to-definition", service, usageLine, usageColumn);
                return definition.TryGetProperty("count", out var count) && count.GetInt32() > 0;
            }, TimeSpan.FromSeconds(60), initialDelayMs: 500), "No definition for the Widget usage: " + definition);

            // The definition's file was not open: it becomes the preview, and the file navigated from keeps its tab.
            var target = await GoToDefinitionAsync();
            Assert.True(target.GetProperty("isPreview").GetBoolean(), "The navigated file is not the preview: " + target);
            Assert.True(target.GetProperty("windowIsPreview").GetBoolean());
            var tabs = await TabsAsync();
            Assert.Equal(new[] { service, widget }, tabs.Select(FileOf));
            Assert.False(tabs[0].GetProperty("isPreview").GetBoolean());

            // The Navigate Back button lists the history by file.
            var navigation = await _app.InvokeAsync("od.toolbar.describe-path", "/SharpDevelop/Workbench/ToolBar/Navigation");
            var history = navigation.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("kind").GetString() == "SplitButton").GetProperty("items").EnumerateArray().ToList();
            Assert.Contains(history, i => i.GetProperty("header").GetString() == "WidgetService.cs" && i.GetProperty("items").GetArrayLength() > 0);
            Assert.Equal("-", history[^2].GetProperty("header").GetString());

            // The View menu's pads bind their shortcuts at startup, without the menu being opened: F4 shows the properties.
            Assert.True((await _app.InvokeAsync("od.keybindings.invoke", "F4")).GetProperty("executed").GetBoolean());

            // Ctrl+Alt+Home keeps the active preview open.
            var kept = await _app.InvokeAsync("od.keybindings.invoke", "Control|Alt|Home");
            Assert.True(kept.GetProperty("bound").GetBoolean() && kept.GetProperty("executed").GetBoolean(), kept.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                var widgetTab = (await TabsAsync()).Single(tab => FileOf(tab) == widget);
                return !widgetTab.GetProperty("isPreview").GetBoolean() && !widgetTab.GetProperty("windowIsPreview").GetBoolean();
            }, TimeSpan.FromSeconds(10)), "Keep Tab Open left the tab a preview.");

            // Navigating to a file that is already open only shows it.
            target = await GoToDefinitionAsync();
            Assert.False(target.GetProperty("isPreview").GetBoolean(), "An open file became the preview: " + target);
            Assert.Equal(2, (await TabsAsync()).Count);

            // With the option off the definition opens in a normal tab.
            await CloseEverythingAsync();
            Assert.True((await _app.InvokeAsync("od.document-tabs.set-option", "preview-navigated-files", "False")).GetProperty("success").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.open-file", service)).GetProperty("opened").GetBoolean());
            target = await GoToDefinitionAsync();
            Assert.False(target.GetProperty("isPreview").GetBoolean(), "The option did not turn the navigation preview off: " + target);
        }
        finally
        {
            await _app.InvokeAsync("od.document-tabs.set-option", "preview-navigated-files", "True");
            await _app.InvokeAsync("od.close-all-document-views");
        }
    }

    /// <summary>
    /// The tab options that follow Visual Studio's: tabs colored by project or by file extension, the tab list
    /// beside the documents sorted by name and grouped by project, and the close button, bold title and width
    /// limits reaching the docking layout. Read from the layout, not from the options.
    /// </summary>
    [Fact]
    public async Task DocumentTabs_AreColoredSortedAndGroupedByTheOptions()
    {
        await _app.EnsureSolutionOpenAsync(_app.SolutionExplorerFixturePath);
        string projectDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_app.SolutionExplorerFixturePath)!, ProjectName);
        string widget = System.IO.Path.Combine(projectDir, "Models", "Widget.cs");
        string service = System.IO.Path.Combine(projectDir, "Services", "WidgetService.cs");
        // A file of no project, with another extension. Its name sorts before the two project files.
        string notesDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-tab-options-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(notesDir);
        string notes = System.IO.Path.Combine(notesDir, "Notes.txt");
        System.IO.File.WriteAllText(notes, "notes");

        async Task<JsonElement> QueryAsync()
        {
            var query = await _app.InvokeAsync("od.document-tabs.query");
            Assert.True(query.GetProperty("success").GetBoolean(), "od.document-tabs.query failed: " + query);
            return query;
        }
        async Task<JsonElement> SetAsync(string name, string value)
        {
            var set = await _app.InvokeAsync("od.document-tabs.set-option", name, value);
            Assert.True(set.GetProperty("success").GetBoolean(), $"Setting {name}={value} failed: {set}");
            return await QueryAsync();
        }
        static string Name(JsonElement tab) => System.IO.Path.GetFileName(tab.GetProperty("file").GetString()!);
        // The Start Page can come back while the test runs; only the tabs of the three files count.
        static IEnumerable<JsonElement> FileTabs(JsonElement query) => query.GetProperty("tabs").EnumerateArray()
            .Where(tab => tab.GetProperty("file").ValueKind == JsonValueKind.String);
        static Dictionary<string, JsonElement> ByName(JsonElement query) => FileTabs(query).ToDictionary(Name);
        static string Color(JsonElement query, string name) => ByName(query)[name].GetProperty("tabColor").GetString()!;
        // Polls until the arranged tabs satisfy the condition: an option reaches the tab items with the next layout pass.
        async Task<JsonElement> WaitAsync(Func<JsonElement, bool> condition, string what)
        {
            JsonElement query = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                query = await QueryAsync();
                return condition(query);
            }, TimeSpan.FromSeconds(15)), what + ": " + query);
            return query;
        }

        await _app.InvokeAsync("od.close-all-document-views");
        try
        {
            // Opened in an order that is neither by name nor by project.
            foreach (string file in new[] { widget, notes, service })
                Assert.True((await _app.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean(), "Could not open " + file);
            var query = await WaitAsync(q => FileTabs(q).Count() == 3, "The three files are not open");

            // Every tab knows its project; nothing is colored until asked.
            Assert.Equal(ProjectName, ByName(query)["Widget.cs"].GetProperty("tabGroup").GetString());
            Assert.Equal(ProjectName, ByName(query)["WidgetService.cs"].GetProperty("tabGroup").GetString());
            Assert.Equal("", ByName(query)["Notes.txt"].GetProperty("tabGroup").GetString());
            Assert.All(ByName(query).Values, tab => Assert.Equal("", tab.GetProperty("tabColor").GetString()));

            // By project: the project's files share a color, the file of no project has none.
            query = await SetAsync("color-by", "Project");
            Assert.NotEqual("", Color(query, "Widget.cs"));
            Assert.Equal(Color(query, "Widget.cs"), Color(query, "WidgetService.cs"));
            Assert.Equal("", Color(query, "Notes.txt"));

            // By extension: the two .cs files share a color and the .txt file has another one.
            query = await SetAsync("color-by", "FileExtension");
            Assert.NotEqual("", Color(query, "Widget.cs"));
            Assert.Equal(Color(query, "Widget.cs"), Color(query, "WidgetService.cs"));
            Assert.NotEqual("", Color(query, "Notes.txt"));
            Assert.NotEqual(Color(query, "Widget.cs"), Color(query, "Notes.txt"));

            query = await SetAsync("color-by", "None");
            Assert.All(ByName(query).Values, tab => Assert.Equal("", tab.GetProperty("tabColor").GetString()));

            // The list beside the documents: in the order opened, then by name, then grouped by project
            // with the file of no project first and one header for the project.
            static string[] TopToBottom(JsonElement q) => FileTabs(q)
                .Where(tab => tab.GetProperty("isVisible").GetBoolean())
                .OrderBy(tab => tab.GetProperty("y").GetDouble()).Select(Name).ToArray();
            await SetAsync("placement", "Left");
            query = await WaitAsync(q => TopToBottom(q).SequenceEqual(new[] { "Widget.cs", "Notes.txt", "WidgetService.cs" }),
                "The list is not in the order the files were opened");
            Assert.Empty(query.GetProperty("groupHeaders").EnumerateArray());

            await SetAsync("sort-list", "True");
            await WaitAsync(q => TopToBottom(q).SequenceEqual(new[] { "Notes.txt", "Widget.cs", "WidgetService.cs" }),
                "The list is not sorted by name");

            await SetAsync("sort-list", "False");
            await SetAsync("group-list", "True");
            query = await WaitAsync(q => q.GetProperty("groupHeaders").GetArrayLength() == 1
                    && TopToBottom(q).SequenceEqual(new[] { "Notes.txt", "Widget.cs", "WidgetService.cs" }),
                "The list is not grouped by project");
            Assert.Equal(ProjectName, query.GetProperty("groupHeaders")[0].GetString());

            await SetAsync("group-list", "False");
            await SetAsync("placement", "Top");

            // The remaining options reach the docking layout, and a minimum width widens the arranged tabs
            // (those that still fit: the others are hidden, as tabs that do not fit always are).
            query = await SetAsync("close-button", "False");
            Assert.False(query.GetProperty("showCloseButton").GetBoolean());
            query = await SetAsync("bold-selected", "True");
            Assert.True(query.GetProperty("boldSelectedTab").GetBoolean());
            await SetAsync("min-width", "260");
            query = await WaitAsync(q =>
                {
                    var shown = q.GetProperty("tabs").EnumerateArray().Where(tab => tab.GetProperty("isVisible").GetBoolean()).ToList();
                    // The selected tab stays in view: when it no longer fits, the layout brings it to the front.
                    return shown.Count > 0 && shown.All(tab => tab.GetProperty("containerWidth").GetDouble() >= 259.5)
                        && shown.Any(tab => tab.GetProperty("isSelected").GetBoolean());
                },
                "A tab is narrower than the minimum width, or the selected tab is hidden");
            Assert.Equal(260, query.GetProperty("minTabWidth").GetDouble());
            // A maximum below the minimum is not applied; one above it is.
            query = await SetAsync("max-width", "100");
            Assert.Equal(0, query.GetProperty("maxTabWidth").GetDouble());
            query = await SetAsync("max-width", "400");
            Assert.Equal(400, query.GetProperty("maxTabWidth").GetDouble());
        }
        finally
        {
            foreach (var (name, value) in new[] {
                ("placement", "Top"), ("color-by", "None"), ("sort-list", "False"), ("group-list", "False"),
                ("close-button", "True"), ("bold-selected", "False"), ("min-width", "0"), ("max-width", "0") })
                await _app.InvokeAsync("od.document-tabs.set-option", name, value);
            await _app.InvokeAsync("od.close-all-document-views");
            try { System.IO.Directory.Delete(notesDir, recursive: true); } catch (System.IO.IOException) { }
        }
    }
}

// The Start Page at startup, each time in an IDE of its own: the shared one turns it off (OD_TEST_NO_START_PAGE).
[Collection("00 Fresh startup")]
public sealed class StartupTests
{
    const string StartPage = "ICSharpCode.StartPage.StartPageToolWindow";

    /// <summary>The environment of an IDE that shows the Start Page at startup, as a user's does.</summary>
    internal static readonly IReadOnlyDictionary<string, string?> WithStartPage = new Dictionary<string, string?> { ["OD_TEST_NO_START_PAGE"] = null };

    [Fact]
    public async Task EmptyStartup_LoadsStartPageAddInAndShowsStartPage()
    {
        await RunAsync(WithStartPage, async (ide, _) =>
        {
            var addIns = (await ide.InvokeAsync("od.addins")).GetProperty("addins").EnumerateArray();
            Assert.Contains(addIns, a => a.GetProperty("fileName").GetString()!.Contains("StartPage.addin"));
            await WaitForStartPageAsync(ide);
        });
    }

    // The Start Page's process can take seconds to start. What the user opened meanwhile stays in front, and the page
    // does not open at all; View > Start Page still shows it.
    [Fact]
    public async Task SlowStartPage_DoesNotCoverAFileOpenedMeanwhile()
    {
        var environment = new Dictionary<string, string?>(WithStartPage) { ["OD_TEST_EXTENSION_HOST_DELAY"] = "15000" };
        await RunAsync(environment, async (ide, work) =>
        {
            string file = System.IO.Path.Combine(work, "opened.txt");
            System.IO.File.WriteAllText(file, "opened by the user");
            Assert.False((await ReadStartPageAsync(ide)).GetProperty("success").GetBoolean(), "The Start Page opened before the file; the delay is too short.");
            await ide.InvokeAsync("od.open-file", file);

            // The log line is the proof that the delayed command got its turn.
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => Task.FromResult(ide.Output.Contains("ShowStartPageCommand was cancelled")),
                TimeSpan.FromSeconds(60)), "The Start Page command was not cancelled:\n" + ide.Output);
            Assert.False((await ReadStartPageAsync(ide)).GetProperty("success").GetBoolean(), "The Start Page opened after the file.");
            var view = await ide.InvokeAsync("od.active-view");
            Assert.Equal("opened.txt", System.IO.Path.GetFileName(view.GetProperty("fileName").GetString()));

            await ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/View", "ICSharpCode.StartPage.ShowStartPageCommand");
            await WaitForStartPageAsync(ide);
        });
    }

    // As in Visual Studio, the page closes when a solution starts to load, not when it has loaded.
    [Fact]
    public async Task StartPage_ClosesWhenASolutionStartsToLoad()
    {
        await RunAsync(WithStartPage, async (ide, _) =>
        {
            await WaitForStartPageAsync(ide);
            await ide.InvokeAsync("od.test.solution-publish-delay", "20000");
            Task<System.Text.Json.JsonElement> opening = ide.InvokeAsync("od.open-solution", StartupPreviousSolutionTests.FixtureSolution());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !(await ReadStartPageAsync(ide)).GetProperty("success").GetBoolean(),
                TimeSpan.FromSeconds(15)), "The Start Page stayed open while the solution loaded.");
            var status = await ide.InvokeAsync("od.solution.status");
            Assert.Equal(System.Text.Json.JsonValueKind.Null, status.GetProperty("path").ValueKind);
            await opening;
        });
    }

    static async Task RunAsync(IReadOnlyDictionary<string, string?> environment, Func<IsolatedIde, string, Task> test)
    {
        string work = System.IO.Directory.CreateTempSubdirectory("od-it-startup-").FullName;
        try
        {
            using var ide = await IsolatedIde.StartAsync(System.IO.Directory.CreateDirectory(System.IO.Path.Combine(work, "config")).FullName, environment);
            await test(ide, work);
        }
        finally
        {
            try { System.IO.Directory.Delete(work, recursive: true); } catch (System.IO.IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static Task<System.Text.Json.JsonElement> ReadStartPageAsync(IsolatedIde ide) => ide.InvokeAsync("od.extension-tool-window.read", StartPage, "VersionText");

    /// <summary>Waits until the Start Page shows its content and is the active view.</summary>
    internal static async Task WaitForStartPageAsync(IsolatedIde ide)
    {
        System.Text.Json.JsonElement read = default, view = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            read = await ReadStartPageAsync(ide);
            view = await ide.InvokeAsync("od.active-view");
            return read.GetProperty("success").GetBoolean() && view.GetProperty("active").GetBoolean()
                && view.GetProperty("typeName").GetString() == "ICSharpCode.SharpDevelop.Extensibility.ExtensionDocumentView";
        }, TimeSpan.FromSeconds(90)), "The Start Page is not the active view: " + read + " " + view);
    }
}
