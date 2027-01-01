using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// JavaScript and TypeScript debugging over the Chrome DevTools Protocol, through the real F5, Step and Stop commands
/// (<c>ICSharpCode.SharpDevelop.Project.Commands.*</c>) and the Callstack and Local variables pads:
/// a Node folder workspace (package.json "main", on-disk TypeScript source maps, a VS Code <c>.vscode/launch.json</c>),
/// a folder of C# file-based apps debugged with the managed debugger,
/// an ASP.NET Core server-rendered app whose page script is debugged next to the managed debugger, and a standalone
/// Blazor WebAssembly app started with <c>dotnet run</c>.
///
/// Every fact starts its own IDE (own config directory, own DevFlow port) with workspace trust enabled and the
/// fixture folder pre-trusted in that config directory's <c>workspace-trust.json</c>, so killing the IDE's process
/// tree at the end also ends whatever node, server, adapter or browser it started. The fixtures are written at
/// test time under a real (not symlinked) temporary path: on macOS <c>/var</c> and <c>/tmp</c> are links into
/// <c>/private</c>, which breaks Razor's namespace generation and the debugger's file mapping.
///
/// The browser facts need an installed Chromium-family browser (Chrome, Edge or Chromium) and skip with the reason
/// otherwise; they carry <c>[Trait("Category", "Browser")]</c> so a CI plan can keep them observe. They kill every
/// debug browser process that appeared while they ran, so none outlives a killed IDE.
/// </summary>
[Collection("90 Script debugging (isolated IDE)")]
public sealed class ScriptDebuggingIntegrationTests : IDisposable
{
    const string Commands = "ICSharpCode.SharpDevelop.Project.Commands.";
    static readonly TimeSpan BreakTimeout = TimeSpan.FromMinutes(4);

    readonly string root = Path.Combine(RealPath(Path.GetTempPath()), "od-script-debug-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string configDir;
    IsolatedIde? ide;
    // Processes that ran before this fact: never killed by its cleanup.
    readonly HashSet<int> preexisting = Snapshot();

    public ScriptDebuggingIntegrationTests()
    {
        Directory.CreateDirectory(root);
        configDir = Path.Combine(root, "config");
        Directory.CreateDirectory(configDir);
    }

    // ---- 1. Node folder workspace: package.json "main" -------------------------------------------------------------

    [Fact]
    public async Task NodeFolder_F5_HitsBreakpoint_ShowsFrameAndLocals_Steps_AndStopEndsNode()
    {
        RequireNode();
        string folder = Path.Combine(root, "node-app");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "package.json"), "{ \"name\": \"node-app\", \"main\": \"main.js\" }\n");
        string main = Path.Combine(folder, "main.js");
        File.WriteAllText(main, string.Join("\n",
            "function add(left, right) {",
            "  const sum = left + right;",   // 2: breakpoint
            "  return sum;",                 // 3: after one Step
            "}",
            "const total = add(2, 3);",
            "console.log('total=' + total);",
            ""));

        await StartIdeAsync(folder);
        await OpenFolderAsync(folder);
        await SetBreakpointAsync(main, 2);
        // Through the menu items, so that their enabled state counts: there is no solution and no managed debugger here.
        await AssertDebugMenuAsync(enabled: ["Run", "Run without debugger"], disabled: ["Continue debugging", "Step over", "Stop process"]);
        await RunDebugMenuItemAsync("Run");

        var frame = await WaitForTopFrameAsync(main, 2);
        Assert.Contains("add", Text(frame, "Name"));
        var locals = await LocalsAsync();
        Assert.Contains(locals, l => Text(l, "Name") == "left" && Text(l, "Value") == "2");
        Assert.Contains(locals, l => Text(l, "Name") == "right" && Text(l, "Value") == "3");
        Assert.True(NodeProcessesFor(main).Count > 0, "The paused node process for " + main + " is not running.\n" + await DiagnosticsAsync());

        await AssertDebugMenuAsync(enabled: ["Continue debugging", "Step over", "Step into", "Step out", "Stop process"], disabled: ["Run", "Run without debugger"]);
        await RunDebugMenuItemAsync("Step over");
        await WaitForTopFrameAsync(main, 3);
        Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "sum" && Text(l, "Value") == "5");

        await RunDebugMenuItemAsync("Stop");
        await WaitUntilAsync(() => Task.FromResult(NodeProcessesFor(main).Count == 0), TimeSpan.FromSeconds(30),
            () => "Stop did not end the node process of " + main);
        await WaitUntilAsync(async () => (await CallStackAsync()).Count == 0, TimeSpan.FromSeconds(30), () => "The Callstack pad still shows frames after Stop");
        await AssertDebugMenuAsync(enabled: ["Run", "Run without debugger"], disabled: ["Continue debugging", "Stop process"]);
    }

    // ---- 1b. C# file-based app folder: dotnet build, dotnet run-api, the managed debugger -----------------------------

    [Fact]
    public async Task FileBasedAppFolder_AnalysesTheApp_F5DebugsIt_AndCtrlF5RunsItInTheTerminal()
    {
        string folder = Path.Combine(root, "csharp-app");
        Directory.CreateDirectory(folder);
        // A unique name: the SDK caches the build under <runfile>/<name>-<hash>, which this fact deletes afterwards.
        string name = "odfba" + Guid.NewGuid().ToString("N")[..8];
        string app = Path.Combine(folder, name + ".cs");
        File.WriteAllText(app, string.Join("\n",
            "#!/usr/bin/env -S dotnet --",
            "#:property Nullable=enable",
            "#:property DefineConstants=ODFBA_BUILT",     // known to the editor only from the app's build (csc.rsp)
            "int left = args.Length, right = 3;",         // 2 only with the arguments of the app's launch settings
            "int sum = left + right;",                    // 5: breakpoint
            "Console.WriteLine($\"total={sum}\");",
            "int unused = 0;",                            // CS0219: a warning only semantic analysis of the app gives
            "#if ODFBA_BUILT",
            "int builtOnly = 0;",                         // CS0219 too, once the editor compiles as the build did
            "#endif",
            ""));
        try {
            await StartIdeAsync(folder);
            await OpenFolderAsync(folder);

            // The editor analyses the app as the SDK builds it: no CS9314/CS9298 for the directives, no CS8805 for
            // top-level statements, no CS0103 for Console without implicit usings; only the real CS0219 warning.
            Assert.True((await ide!.InvokeAsync("od.open-file", app)).GetProperty("opened").GetBoolean());
            string tags = "";
            await WaitUntilAsync(async () => (tags = (await ide.InvokeAsync("od.editor.error-tags")).ToString()).Contains("CS0219", StringComparison.Ordinal),
                TimeSpan.FromSeconds(90), () => "The editor never showed the app's CS0219 warning: " + tags);
            foreach (string falseError in new[] { "CS9314", "CS9298", "CS8805", "CS0103" })
                Assert.DoesNotContain(falseError, tags);
            Assert.DoesNotContain("builtOnly", tags);

            // Build > Build File-Based App: dotnet build into the Build output. The build left its compiler arguments in
            // the SDK's cache, and the editor now compiles the app with them: its #:property define (as it would #:package
            // references) makes the code under #if visible.
            var built = await ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Build", "Build file-based app");
            Assert.True(built.GetProperty("success").GetBoolean() && built.GetProperty("ran").GetBoolean(), built.ToString());
            string output = "";
            await WaitUntilAsync(async () => (output = Text(await ide.InvokeAsync("od.output-text", "Build"), "text")).Contains(name + ".cs -> ", StringComparison.Ordinal),
                TimeSpan.FromMinutes(3), () => "Build File-Based App did not build the app: " + output);
            await WaitUntilAsync(async () => (tags = (await ide.InvokeAsync("od.editor.error-tags")).ToString()).Contains("builtOnly", StringComparison.Ordinal),
                TimeSpan.FromSeconds(60), () => "The editor did not take the app's build into account: " + tags);
            // The build's own warnings are in the Error List, at their place in the app.
            var errorList = await ide.InvokeAsync("od.error-list");
            Assert.Contains(errorList.GetProperty("tasks").EnumerateArray(), task => Text(task, "source") == "Build" && Text(task, "type") == "Warning"
                && Text(task, "description").Contains("CS0219", StringComparison.Ordinal) && Text(task, "file") == app && task.GetProperty("line").GetInt32() == 9);

            // Debug > File-Based App Launch Settings writes <name>.run.json and opens it; its arguments reach F5 and Ctrl+F5.
            string settings = Path.Combine(folder, name + ".run.json");
            var opened = await ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "File-based app launch settings");
            Assert.True(opened.GetProperty("success").GetBoolean() && opened.GetProperty("ran").GetBoolean(), opened.ToString());
            string active = "";
            await WaitUntilAsync(async () => SamePath(active = Text(await ide.InvokeAsync("od.active-view"), "fileName"), settings),
                TimeSpan.FromSeconds(30), () => "The launch settings did not open: " + active);
            string template = File.ReadAllText(settings);
            Assert.Contains("\"commandLineArgs\": \"\"", template);
            Assert.True((await ide.InvokeAsync("od.close-all-document-views")).GetProperty("success").GetBoolean());
            // A second profile, which runs only once the user picks it in Debug > File-Based App Launch Profile.
            File.WriteAllText(settings, template.Replace("\"commandLineArgs\": \"\"", "\"commandLineArgs\": \"alpha beta\"", StringComparison.Ordinal)
                .Replace("\"environmentVariables\": {}\n    }", "\"environmentVariables\": {}\n    },\n    \"solo\": { \"commandName\": \"Project\", \"commandLineArgs\": \"solo\" }", StringComparison.Ordinal));
            Assert.Contains("\"solo\"", File.ReadAllText(settings));

            await SetBreakpointAsync(app, 5);
            await AssertDebugMenuAsync(enabled: ["Run", "Run without debugger"], disabled: ["Continue debugging", "Step over", "Stop process"]);
            await RunDebugMenuItemAsync("Run");

            await WaitForTopFrameAsync(app, 5, BreakTimeout + TimeSpan.FromMinutes(1));
            var locals = await LocalsAsync();
            Assert.Contains(locals, l => Text(l, "Name") == "left" && Text(l, "Value") == "2");
            Assert.Contains(locals, l => Text(l, "Name") == "right" && Text(l, "Value") == "3");
            var debugger = await ide!.InvokeAsync("od.debug.service-info");
            Assert.True(debugger.GetProperty("isDebugging").GetBoolean(), "The managed debugger is not running the app: " + debugger);
            // dotnet build of a file prints "<name>.cs -> <cache>/bin/debug/<name>.dll" and no summary line.
            Assert.Contains(name + ".cs -> ", Text(await ide.InvokeAsync("od.output-text", "Build"), "text"));

            await RunDebugMenuItemAsync("Stop");
            await WaitUntilAsync(async () => !(await ide.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean(),
                TimeSpan.FromSeconds(60), () => "The managed debugger is still running " + app + " after Stop");
            await AssertDebugMenuAsync(enabled: ["Run", "Run without debugger"], disabled: ["Continue debugging", "Stop process"]);

            // Ctrl+F5: dotnet run --file in the integrated terminal, which shows the app's output.
            await RunDebugMenuItemAsync("RunWithoutDebugger");
            string screen = "";
            await WaitUntilAsync(async () => (screen = Text(await ide.InvokeAsync("od.terminal.text"), "text")).Contains("total=5", StringComparison.Ordinal),
                TimeSpan.FromSeconds(120), () => "Run without debugger did not show the app's output in the terminal: " + screen);
            Assert.False((await ide.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean(), "Run without debugger started the debugger");

            // Debug > File-Based App Launch Profile: the first profile until the user picks another, which then reaches
            // Ctrl+F5 (dotnet run --launch-profile) and F5 (run-api always describes the first one).
            const string ProfileMenu = "/SharpDevelop/Workbench/MainMenu/Debug/FileBasedAppLaunchProfile";
            Assert.True((await ide.InvokeAsync("od.open-file", app)).GetProperty("opened").GetBoolean());
            async Task<string> CheckedProfile() => string.Join(",", (await ide.InvokeAsync("od.menu.describe-path", ProfileMenu)).GetProperty("items")
                .EnumerateArray().Where(i => i.GetProperty("isChecked").GetBoolean()).Select(i => i.GetProperty("header").GetString()));
            Assert.Equal(name, await CheckedProfile());
            Assert.True((await ide.InvokeAsync("od.menu.click-built-item", ProfileMenu, "solo")).GetProperty("clicked").GetBoolean());
            string checkedProfile = "";
            await WaitUntilAsync(async () => (checkedProfile = await CheckedProfile()) == "solo", TimeSpan.FromSeconds(30),
                () => "Picking the solo profile left " + checkedProfile + " checked");
            await RunDebugMenuItemAsync("RunWithoutDebugger");
            await WaitUntilAsync(async () => (screen = Text(await ide.InvokeAsync("od.terminal.text"), "text")).Contains("total=4", StringComparison.Ordinal),
                TimeSpan.FromSeconds(120), () => "Ctrl+F5 did not run the solo profile: " + screen);
            await RunDebugMenuItemAsync("Run");
            await WaitForTopFrameAsync(app, 5, BreakTimeout + TimeSpan.FromMinutes(1));
            Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "left" && Text(l, "Value") == "1");
            await RunDebugMenuItemAsync("Stop");
            await WaitUntilAsync(async () => !(await ide.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean(),
                TimeSpan.FromSeconds(60), () => "The managed debugger is still running " + app + " after Stop");

            // Build > Convert File-Based App to Project: dotnet project convert writes <name>/<name>.csproj beside the app,
            // which stays; the app's launch settings go with it, and the project opens when the user says so.
            Assert.True((await ide.InvokeAsync("od.open-file", app)).GetProperty("opened").GetBoolean());
            await ide.InvokeAsync("od.test.queue-dialog-answer", "question", "[\"yes\"]");
            var converted = await ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Build", "Convert file-based app to project");
            Assert.True(converted.GetProperty("success").GetBoolean() && converted.GetProperty("ran").GetBoolean(), converted.ToString());
            string project = Path.Combine(folder, name, name + ".csproj");
            string status = "";
            await WaitUntilAsync(async () => {
                    status = (await ide.InvokeAsync("od.solution.status")).ToString() + "; Build output: " + Text(await ide.InvokeAsync("od.output-text", "Build"), "text");
                    return status.Contains("\"startupProject\":\"" + name + "\"", StringComparison.Ordinal);
                }, TimeSpan.FromMinutes(2), () => "The converted project did not open: " + status);
            Assert.Contains("<OutputType>Exe</OutputType>", File.ReadAllText(project));
            Assert.Contains("alpha beta", File.ReadAllText(Path.Combine(folder, name, "Properties", "launchSettings.json")));
            Assert.True(File.Exists(app), "Converting removed the app file");
        } finally {
            string cache = Path.Combine(OperatingSystem.IsWindows() ? Path.GetTempPath() : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "dotnet", "runfile");
            if (Directory.Exists(cache))
                foreach (string built in Directory.GetDirectories(cache, name + "-*"))
                    try { Directory.Delete(built, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A plain .cs file, without directives, in a folder without a project: analysed, F5 and the context menu's Run.</summary>
    [Fact]
    public async Task PlainCSharpFileFolder_AnalysesTheFile_F5DebugsIt_AndTheContextMenuRunsIt()
    {
        string folder = Path.Combine(root, "plain-csharp");
        Directory.CreateDirectory(folder);
        string name = "odplain" + Guid.NewGuid().ToString("N")[..8];
        string app = Path.Combine(folder, name + ".cs");
        File.WriteAllText(app, "var numbers = new List<int> { 1, 2 };\nint sum = numbers.Sum();\nConsole.WriteLine($\"sum={sum}\");\nint unused = 0;\n");
        try {
            await StartIdeAsync(folder);
            await OpenFolderAsync(folder);
            Assert.True((await ide!.InvokeAsync("od.open-file", app)).GetProperty("opened").GetBoolean());
            string tags = "";
            await WaitUntilAsync(async () => (tags = (await ide.InvokeAsync("od.editor.error-tags")).ToString()).Contains("CS0219", StringComparison.Ordinal),
                TimeSpan.FromSeconds(90), () => "The editor never showed the file's CS0219 warning: " + tags);
            foreach (string falseError in new[] { "CS8805", "CS0103", "CS0246" })
                Assert.DoesNotContain(falseError, tags);

            await SetBreakpointAsync(app, 3);
            await RunDebugMenuItemAsync("Run");
            await WaitForTopFrameAsync(app, 3, BreakTimeout + TimeSpan.FromMinutes(1));
            Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "sum" && Text(l, "Value") == "3");
            await RunDebugMenuItemAsync("Stop");
            await WaitUntilAsync(async () => !(await ide.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean(),
                TimeSpan.FromSeconds(60), () => "The managed debugger is still running " + app + " after Stop");

            var ran = await ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/ViewContent/AvalonEdit/ContextMenu", "Run file-based app");
            Assert.True(ran.GetProperty("success").GetBoolean() && ran.GetProperty("ran").GetBoolean(), ran.ToString());
            string screen = "";
            await WaitUntilAsync(async () => (screen = Text(await ide.InvokeAsync("od.terminal.text"), "text")).Contains("sum=3", StringComparison.Ordinal),
                TimeSpan.FromSeconds(120), () => "Run File-Based App did not show the program's output in the terminal: " + screen);
        } finally {
            string cache = Path.Combine(OperatingSystem.IsWindows() ? Path.GetTempPath() : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "dotnet", "runfile");
            if (Directory.Exists(cache))
                foreach (string built in Directory.GetDirectories(cache, name + "-*"))
                    try { Directory.Delete(built, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ---- 2. TypeScript with on-disk source maps ----------------------------------------------------------------------

    [Fact]
    public async Task TypeScriptFolder_F5_HitsBreakpointAtTheOriginalTypeScriptLine()
    {
        RequireNode();
        string tsc = FindOnPath("tsc") ?? "";
        Assert.SkipWhen(tsc.Length == 0, "The TypeScript compiler (tsc) is not on PATH; it compiles the fixture's source maps.");
        string folder = Path.Combine(root, "ts-app");
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        File.WriteAllText(Path.Combine(folder, "package.json"), "{ \"name\": \"ts-app\", \"main\": \"dist/main.js\" }\n");
        File.WriteAllText(Path.Combine(folder, "tsconfig.json"),
            "{ \"compilerOptions\": { \"target\": \"es2020\", \"module\": \"commonjs\", \"sourceMap\": true, \"outDir\": \"dist\", \"rootDir\": \"src\", \"strict\": true } }\n");
        string source = Path.Combine(folder, "src", "main.ts");
        File.WriteAllText(source, string.Join("\n",
            "interface Pair {",
            "  left: number;",
            "  right: number;",
            "}",
            "function add(pair: Pair): number {",
            "  const sum = pair.left + pair.right;",   // 6 in TypeScript, 3 in the emitted JavaScript (after "use strict" and the function line)
            "  return sum;",
            "}",
            "const total = add({ left: 2, right: 3 });",
            "console.log(`total=${total}`);",
            ""));
        var compile = RunTool(tsc, folder, "-p", folder);
        Assert.True(compile.ExitCode == 0, "tsc failed: " + compile.Output);
        string emitted = Path.Combine(folder, "dist", "main.js");
        Assert.True(File.Exists(emitted + ".map"), "tsc wrote no source map next to " + emitted);
        Assert.Equal("const sum = pair.left + pair.right;", File.ReadAllLines(emitted)[2].Trim());

        await StartIdeAsync(folder);
        await OpenFolderAsync(folder);
        await SetBreakpointAsync(source, 6);
        await InvokeCommandAsync("Execute");

        await WaitForTopFrameAsync(source, 6);
        Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "pair");
        await InvokeCommandAsync("StopDebuggingCommand");
        await WaitUntilAsync(() => Task.FromResult(NodeProcessesFor(emitted).Count == 0), TimeSpan.FromSeconds(30),
            () => "Stop did not end the node process of " + emitted);
    }

    // ---- 3. .vscode/launch.json "node" configuration -----------------------------------------------------------------

    [Fact]
    public async Task NodeFolder_LaunchJsonNodeConfiguration_DrivesF5()
    {
        RequireNode();
        string folder = Path.Combine(root, "launch-app");
        Directory.CreateDirectory(Path.Combine(folder, ".vscode"));
        Directory.CreateDirectory(Path.Combine(folder, "tools"));
        // No "main" and no start script: only launch.json says what F5 debugs, and its args reach the program.
        File.WriteAllText(Path.Combine(folder, "package.json"), "{ \"name\": \"launch-app\" }\n");
        File.WriteAllText(Path.Combine(folder, ".vscode", "launch.json"), """
            {
              // VS Code accepts comments here.
              "version": "0.2.0",
              "configurations": [
                {
                  "type": "node",
                  "request": "launch",
                  "name": "Run the tool",
                  "program": "${workspaceFolder}/tools/tool.js",
                  "args": ["from-launch-json"]
                }
              ]
            }
            """);
        string tool = Path.Combine(folder, "tools", "tool.js");
        File.WriteAllText(tool, string.Join("\n",
            "const argument = process.argv[2];",
            "const message = 'argument=' + argument;",   // 2: breakpoint
            "console.log(message);",
            ""));

        await StartIdeAsync(folder);
        await OpenFolderAsync(folder);
        await SetBreakpointAsync(tool, 2);
        // The toolbar's buttons refresh by themselves when the folder opens and when the program starts and stops.
        await ClickToolBarAsync("Run");

        await WaitForTopFrameAsync(tool, 2);
        Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "argument" && Text(l, "Value").Contains("from-launch-json"));
        // A moment after the stop. Until then a click on it does nothing: it asks first whether something is being debugged.
        await WaitUntilAsync(async () => !(await ide!.InvokeAsync("od.toolbar.click", "Run")).GetProperty("visible").GetBoolean(), TimeSpan.FromSeconds(15),
            () => "Run is still shown while debugging");
        await ClickToolBarAsync("Stop");
        await WaitUntilAsync(() => Task.FromResult(NodeProcessesFor(tool).Count == 0), TimeSpan.FromSeconds(30),
            () => "Stop did not end the node process of " + tool);
    }

    // ---- 3b. Node project (.nodeproj, Sdk="OpenDevelop.Node.Sdk") in a solution -------------------------------------

    /// <summary>Where the TypeScript add-in deploys the Node projects' SDK (from the opendevelop-node-sdk repository).</summary>
    static string NodeSdkProps()
    {
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir)) {
            if (File.Exists(Path.Combine(dir, "OpenDevelop.Mvp.slnx")))
                return Path.Combine(dir, "AddIns", "BackendBindings", "TypeScriptBinding", "Sdks", "OpenDevelop.Node.Sdk", "Sdk", "Sdk.props");
        }
        return "OpenDevelop.Mvp.slnx not found above " + AppContext.BaseDirectory;
    }

    [Fact]
    public async Task NodeProject_InASolution_ShowsItsFiles_BuildsWithNpm_F5DebugsMainThenLaunchJson_AndCtrlF5RunsItsStartScript()
    {
        RequireNode();
        string sdk = NodeSdkProps();
        Assert.SkipUnless(File.Exists(sdk), "OpenDevelop.Node.Sdk is not deployed beside the TypeScript add-in (clone "
            + "lextudio/opendevelop-node-sdk beside OpenDevelop and rebuild TypeScriptBinding): " + sdk);
        string solutionFolder = Path.Combine(root, "node-solution");
        string client = Path.Combine(solutionFolder, "client");
        string server = Path.Combine(solutionFolder, "server");
        Directory.CreateDirectory(Path.Combine(client, "src"));
        Directory.CreateDirectory(server);
        File.WriteAllText(Path.Combine(client, "client.nodeproj"), "<Project Sdk=\"OpenDevelop.Node.Sdk\" />\n");
        File.WriteAllText(Path.Combine(client, "package.json"), """
            {
              "name": "client",
              "version": "1.0.0",
              "main": "src/main.js",
              "scripts": {
                "start": "node src/main.js",
                "build": "node build.js"
              }
            }
            """);
        // No dependencies, and npm may not go online: the install the SDK runs before the build stays on this machine.
        File.WriteAllText(Path.Combine(client, ".npmrc"), "offline=true\naudit=false\nfund=false\nupdate-notifier=false\n");
        File.WriteAllText(Path.Combine(client, "build.js"), string.Join("\n",
            "const fs = require('fs');",
            "fs.mkdirSync('dist', { recursive: true });",
            "fs.copyFileSync('src/main.js', 'dist/main.js');",
            ""));
        string main = Path.Combine(client, "src", "main.js");
        File.WriteAllText(main, string.Join("\n",
            "const left = 2, right = 3;",
            "const sum = left + right;",          // 2: breakpoint
            "console.log('total=' + sum);",
            ""));
        // An installed package: a project's file list leaves node_modules out.
        Directory.CreateDirectory(Path.Combine(client, "node_modules", "left-pad"));
        File.WriteAllText(Path.Combine(client, "node_modules", "left-pad", "index.js"), "module.exports = 1;\n");
        // A .NET project that needs the Node project built first.
        File.WriteAllText(Path.Combine(server, "server.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
              <ItemGroup><ProjectReference Include="../client/client.nodeproj" ReferenceOutputAssembly="false" /></ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(server, "Program.cs"), "System.Console.WriteLine(\"server\");\n");
        // An .slnx names the type of a project extension it does not know (dotnet sln add writes it from the SDK).
        string solution = Path.Combine(solutionFolder, "app.slnx");
        File.WriteAllText(solution, """
            <Solution>
              <Project Path="client/client.nodeproj" Type="3de54b07-0b80-49db-aa9f-d3a7e376647a" />
              <Project Path="server/server.csproj" />
            </Solution>
            """);

        await StartIdeAsync(solutionFolder);
        await OpenSolutionAsync(solution);

        // The Projects pad lists the files the SDK gives the project, whatever their kind, and none of node_modules.
        JsonElement nodeProject = default;
        string tree = "";
        await WaitUntilAsync(async () => {
            var projects = (await ide!.InvokeAsync("od.solution-tree")).GetProperty("projects");
            tree = projects.ToString();
            nodeProject = projects.EnumerateArray().FirstOrDefault(p => Text(p, "name") == "client");
            return nodeProject.ValueKind == JsonValueKind.Object && nodeProject.GetProperty("files").GetArrayLength() > 0;
        }, TimeSpan.FromSeconds(60), () => "The Node project did not load: " + tree);
        var files = nodeProject.GetProperty("files").EnumerateArray().Select(f => f.GetString()!).ToList();
        foreach (string expected in new[] { main, Path.Combine(client, "build.js"), Path.Combine(client, "package.json"), Path.Combine(client, ".npmrc") })
            Assert.Contains(files, f => SamePath(f, expected));
        Assert.DoesNotContain(files, f => f.Contains("node_modules", StringComparison.Ordinal));

        // Build: npm install and the build script, then the .NET project that references it.
        var build = await ide!.InvokeAsync("od.build-solution");
        Assert.True(Text(build, "result") == "Success", "The solution did not build: " + build);
        Assert.True(File.Exists(Path.Combine(client, "dist", "main.js")), "The build script did not run: " + Text(build, "buildLog"));
        Assert.Contains("server -> ", Text(build, "buildLog"));

        // F5: the package.json "main" file under the Node debugger.
        await SetBreakpointAsync(main, 2);
        await AssertDebugMenuAsync(enabled: ["Run", "Run without debugger"], disabled: ["Continue debugging", "Stop process"]);
        await RunDebugMenuItemAsync("Run");
        await WaitForTopFrameAsync(main, 2);
        var locals = await LocalsAsync();
        Assert.Contains(locals, l => Text(l, "Name") == "left" && Text(l, "Value") == "2");
        Assert.True(NodeProcessesFor(main).Count > 0, "The paused node process for " + main + " is not running.\n" + await DiagnosticsAsync());
        await RunDebugMenuItemAsync("Stop");
        await WaitUntilAsync(() => Task.FromResult(NodeProcessesFor(main).Count == 0), TimeSpan.FromSeconds(30),
            () => "Stop did not end the node process of " + main);
        await AssertDebugMenuAsync(enabled: ["Run", "Run without debugger"], disabled: ["Continue debugging", "Stop process"]);

        // F5 with a launch.json in the project folder: the debugger's provider for its configuration wins over "main",
        // ${workspaceFolder} is the project folder, and the configuration's args reach the program.
        Directory.CreateDirectory(Path.Combine(client, ".vscode"));
        Directory.CreateDirectory(Path.Combine(client, "tools"));
        File.WriteAllText(Path.Combine(client, ".vscode", "launch.json"), """
            {
              "version": "0.2.0",
              "configurations": [
                { "type": "node", "request": "launch", "name": "Run the tool", "program": "${workspaceFolder}/tools/tool.js", "args": ["from-launch-json"] }
              ]
            }
            """);
        string tool = Path.Combine(client, "tools", "tool.js");
        File.WriteAllText(tool, string.Join("\n",
            "const argument = process.argv[2];",
            "const message = 'argument=' + argument;",   // 2: breakpoint
            "console.log(message);",
            ""));
        await SetBreakpointAsync(tool, 2);
        await RunDebugMenuItemAsync("Run");
        await WaitForTopFrameAsync(tool, 2);
        Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "argument" && Text(l, "Value").Contains("from-launch-json"));
        await RunDebugMenuItemAsync("Stop");
        await WaitUntilAsync(() => Task.FromResult(NodeProcessesFor(tool).Count == 0), TimeSpan.FromSeconds(30),
            () => "Stop did not end the node process of " + tool);
        await AssertDebugMenuAsync(enabled: ["Run", "Run without debugger"], disabled: ["Continue debugging", "Stop process"]);

        // Ctrl+F5: the project's StartupCommand (its "start" script) in the integrated terminal; launch.json is F5's only.
        await RunDebugMenuItemAsync("RunWithoutDebugger");
        string screen = "";
        await WaitUntilAsync(async () => (screen = Text(await ide!.InvokeAsync("od.terminal.text"), "text")).Contains("total=5", StringComparison.Ordinal),
            TimeSpan.FromSeconds(120), () => "Run without debugger did not show the start script's output in the terminal: " + screen);
        Assert.Contains("node src/main.js", screen);
    }

    // ---- 4. ASP.NET Core server-rendered page ------------------------------------------------------------------------

    [Fact]
    [Trait("Category", "Browser")]
    public async Task AspNetCorePage_F5_RunsManagedDebuggerOnTheDll_HitsFingerprintedScriptBreakpoint_AndOneStopEndsAll()
    {
        string browser = RequireBrowser();
        string folder = Path.Combine(root, "WebPageFixture");
        int port = FreePort();
        CopyFixture("WebPageFixture", folder);
        SetPort(folder, port);
        string script = Path.Combine(folder, "wwwroot", "js", "site.js");
        string solution = WriteSolution(folder, "WebPageFixture.csproj");

        var before = Snapshot();
        await StartIdeAsync(folder);
        await OpenSolutionAsync(solution);
        await SetBreakpointAsync(script, 2);
        await InvokeCommandAsync("Execute");

        var frame = await WaitForTopFrameAsync(script, 2, BreakTimeout + TimeSpan.FromMinutes(2));
        Assert.Contains("pageTotal", Text(frame, "Name"));
        Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "left" && Text(l, "Value") == "2");
        var debugger = await ide!.InvokeAsync("od.debug.service-info");
        Assert.True(debugger.GetProperty("isDebugging").GetBoolean(), "The managed debugger is not running the server: " + debugger);
        string dll = Path.Combine(folder, "bin", "Debug", "net11.0", "WebPageFixture.dll");
        var started = NewProcesses(before);
        Assert.Contains(started, p => p.CommandLine.Contains(dll, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(started, p => IsDotnetRun(p.CommandLine, folder));
        Assert.Contains(started, p => IsDebugBrowser(p.CommandLine, browser));
        using var http = new HttpClient();
        var page = await http.GetStringAsync($"http://localhost:{port}/", TestContext.Current.CancellationToken);
        Assert.Matches(@"/js/site\.[a-z0-9]+\.js", page);

        await InvokeCommandAsync("StopDebuggingCommand");
        await WaitUntilAsync(async () => !(await ide.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean(),
            TimeSpan.FromSeconds(60), () => "The managed debugger is still running after one Stop");
        await WaitUntilAsync(() => Task.FromResult(!NewProcesses(before).Any(p =>
                p.CommandLine.Contains(dll, StringComparison.OrdinalIgnoreCase)
                || p.CommandLine.Contains("SharpDbg", StringComparison.OrdinalIgnoreCase)
                || IsDebugBrowser(p.CommandLine, browser))),
            TimeSpan.FromSeconds(60),
            () => "One Stop left the server, SharpDbg or the debug browser running:\n" + string.Join("\n", NewProcesses(before).Select(p => p.Pid + " " + p.CommandLine)));
    }

    /// <summary>Copies a checked-in fixture project (without build output) below the fact's real temp path.</summary>
    static void CopyFixture(string name, string target)
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "tests", "fixtures", name))) dir = Path.GetDirectoryName(dir);
        if (dir == null) throw new DirectoryNotFoundException("Could not locate tests/fixtures/" + name + " above " + AppContext.BaseDirectory);
        string source = Path.Combine(dir, "tests", "fixtures", name);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)) {
            var relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(target, relative))!);
            File.Copy(file, Path.Combine(target, relative));
        }
    }

    static void Substitute(string file, Dictionary<string, string> values)
    {
        string text = File.ReadAllText(file);
        foreach (var (token, value) in values) text = text.Replace(token, value);
        File.WriteAllText(file, text);
    }

    /// <summary>The checked-in launch profile carries the placeholder port 5000; every fact needs its own.</summary>
    static void SetPort(string folder, int port) =>
        Substitute(Path.Combine(folder, "Properties", "launchSettings.json"), new() { ["localhost:5000"] = "localhost:" + port });

    // ---- 4b. Blazor Server component -----------------------------------------------------------------------------------

    [Fact]
    public async Task BlazorServerComponent_F5_HitsBreakpointInRazorFile_AndStopEndsTheDebugger()
    {
        string folder = Path.Combine(root, "RazorServerFixture");
        int port = FreePort();
        CopyFixture("RazorServerFixture", folder);
        SetPort(folder, port);
        string razor = Path.Combine(folder, "Components", "Home.razor");
        string solution = WriteSolution(folder, "RazorServerFixture.csproj");
        int line = Array.FindIndex(File.ReadAllLines(razor), l => l.Contains("total = left + 3", StringComparison.Ordinal)) + 1;
        Assert.True(line > 0);

        var before = Snapshot();
        await StartIdeAsync(folder);
        await OpenSolutionAsync(solution);
        await SetBreakpointAsync(razor, line);
        await InvokeCommandAsync("Execute");

        // The component renders only on a request; keep asking until the server is up and the request pauses at the breakpoint.
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        using var stopRequests = new CancellationTokenSource();
        var requests = Task.Run(async () => {
            while (!stopRequests.IsCancellationRequested) {
                try { await http.GetStringAsync($"http://localhost:{port}/", stopRequests.Token); return; }
                catch (HttpRequestException ex) when (ex.StatusCode is null) { await Task.Delay(500, CancellationToken.None); }
                catch (HttpRequestException ex) { throw new InvalidOperationException("The Razor page answered " + ex.StatusCode, ex); }
                catch (OperationCanceledException) { return; }
            }
        }, CancellationToken.None);
        try {
            var frame = await WaitForTopFrameAsync(razor, line, BreakTimeout + TimeSpan.FromMinutes(2));
            Assert.Contains("OnInitialized", Text(frame, "Name"));
            Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "left" && Text(l, "Value") == "2");
            var debugger = await ide!.InvokeAsync("od.debug.service-info");
            Assert.True(debugger.GetProperty("isDebugging").GetBoolean(), "The managed debugger is not running the server: " + debugger);
            await InvokeCommandAsync("ContinueDebuggingCommand");
            await requests.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        } finally {
            stopRequests.Cancel();
        }

        await InvokeCommandAsync("StopDebuggingCommand");
        await WaitUntilAsync(async () => !(await ide!.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean(),
            TimeSpan.FromSeconds(60), () => "The managed debugger is still running after one Stop");
    }

    [Fact]
    public async Task RazorPagesView_F5_HitsBreakpointInCshtmlFile_AndStopEndsTheDebugger()
    {
        string folder = Path.Combine(root, "RazorPagesFixture");
        int port = FreePort();
        CopyFixture("RazorPagesFixture", folder);
        SetPort(folder, port);
        string razor = Path.Combine(folder, "Pages", "Index.cshtml");
        string solution = WriteSolution(folder, "RazorPagesFixture.csproj");
        int line = Array.FindIndex(File.ReadAllLines(razor), l => l.Contains("int total = left + 3", StringComparison.Ordinal)) + 1;
        Assert.True(line > 0);

        var before = Snapshot();
        await StartIdeAsync(folder);
        await OpenSolutionAsync(solution);
        await SetBreakpointAsync(razor, line);
        await InvokeCommandAsync("Execute");

        // The component renders only on a request; keep asking until the server is up and the request pauses at the breakpoint.
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        using var stopRequests = new CancellationTokenSource();
        var requests = Task.Run(async () => {
            while (!stopRequests.IsCancellationRequested) {
                try { await http.GetStringAsync($"http://localhost:{port}/", stopRequests.Token); return; }
                catch (HttpRequestException ex) when (ex.StatusCode is null) { await Task.Delay(500, CancellationToken.None); }
                catch (HttpRequestException ex) { throw new InvalidOperationException("The Razor page answered " + ex.StatusCode, ex); }
                catch (OperationCanceledException) { return; }
            }
        }, CancellationToken.None);
        try {
            var frame = await WaitForTopFrameAsync(razor, line, BreakTimeout + TimeSpan.FromMinutes(2));
            Assert.False(string.IsNullOrEmpty(Text(frame, "Name")));
            Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "left" && Text(l, "Value") == "2");
            var debugger = await ide!.InvokeAsync("od.debug.service-info");
            Assert.True(debugger.GetProperty("isDebugging").GetBoolean(), "The managed debugger is not running the server: " + debugger);
            await InvokeCommandAsync("ContinueDebuggingCommand");
            await requests.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        } finally {
            stopRequests.Cancel();
        }

        await InvokeCommandAsync("StopDebuggingCommand");
        await WaitUntilAsync(async () => !(await ide!.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean(),
            TimeSpan.FromSeconds(60), () => "The managed debugger is still running after one Stop");
    }

    [Fact]
    [Trait("Category", "Browser")]
    public async Task BlazorServerInteractive_ClickInTheBrowser_HitsBreakpointInTheRazorEventHandler()
    {
        string browser = RequireBrowser();
        string folder = Path.Combine(root, "BlazorInteractiveFixture");
        int port = FreePort();
        CopyFixture("BlazorInteractiveFixture", folder);
        SetPort(folder, port);
        string razor = Path.Combine(folder, "Components", "Pages", "Counter.razor");
        string solution = WriteSolution(folder, "BlazorInteractiveFixture.csproj");
        int line = Array.FindIndex(File.ReadAllLines(razor), l => l.Contains("count += step", StringComparison.Ordinal)) + 1;
        Assert.True(line > 0);

        var before = Snapshot();
        await StartIdeAsync(folder);
        await OpenSolutionAsync(solution);
        await SetBreakpointAsync(razor, line);
        await InvokeCommandAsync("Execute");

        // The IDE opens no debug browser for a server-rendered Blazor app, so drive one over CDP: load the page, then click the
        // button until the circuit is connected and the handler runs on the server, under the managed debugger.
        int cdpPort = FreePort();
        string profile = Path.Combine(root, "cdp-browser-profile");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        await WaitUntilAsync(async () => {
            try { return (await http.GetAsync($"http://localhost:{port}/", TestContext.Current.CancellationToken)).IsSuccessStatusCode; }
            catch (HttpRequestException) { return false; }
            catch (TaskCanceledException) { return false; }
        }, TimeSpan.FromMinutes(3), () => "The Blazor Server app never answered on port " + port);
        var chrome = Process.Start(new ProcessStartInfo(browser) {
            ArgumentList = { "--headless=new", "--remote-debugging-port=" + cdpPort, "--user-data-dir=" + profile, "--no-first-run", "--no-default-browser-check", $"http://localhost:{port}/" },
            UseShellExecute = false,
        })!;
        using var stopClicks = new CancellationTokenSource();
        try {
            var clicker = Task.Run(async () => {
                while (!stopClicks.IsCancellationRequested) {
                    try {
                        var targets = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{cdpPort}/json/list", stopClicks.Token)).RootElement;
                        foreach (var target in targets.EnumerateArray())
                            if (target.GetProperty("type").GetString() == "page" && target.GetProperty("url").GetString()!.Contains($":{port}/", StringComparison.Ordinal))
                                await EvaluateInPageAsync(target.GetProperty("webSocketDebuggerUrl").GetString()!, "document.getElementById('inc')?.click()", stopClicks.Token);
                    } catch (Exception ex) when (ex is HttpRequestException or System.Net.WebSockets.WebSocketException or TaskCanceledException or OperationCanceledException or IOException) { }
                    try { await Task.Delay(2000, stopClicks.Token); } catch (OperationCanceledException) { }
                }
            }, CancellationToken.None);

            var frame = await WaitForTopFrameAsync(razor, line, BreakTimeout + TimeSpan.FromMinutes(2));
            Assert.Contains("Increment", Text(frame, "Name"));
            Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "step" && Text(l, "Value") == "2");
            stopClicks.Cancel();
            await clicker;
        } finally {
            stopClicks.Cancel();
            try { if (!chrome.HasExited) chrome.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            chrome.Dispose();
            try { Directory.Delete(profile, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        await InvokeCommandAsync("ContinueDebuggingCommand");
        await InvokeCommandAsync("StopDebuggingCommand");
        await WaitUntilAsync(async () => !(await ide!.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean(),
            TimeSpan.FromSeconds(60), () => "The managed debugger is still running after one Stop");
    }

    static async Task EvaluateInPageAsync(string webSocketUrl, string expression, CancellationToken cancellationToken)
    {
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        await socket.ConnectAsync(new Uri(webSocketUrl), cancellationToken);
        var request = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id = 1, method = "Runtime.evaluate", @params = new { expression } }));
        await socket.SendAsync(request, System.Net.WebSockets.WebSocketMessageType.Text, true, cancellationToken);
        var buffer = new byte[16 * 1024];
        await socket.ReceiveAsync(buffer, cancellationToken);
        try { await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch (System.Net.WebSockets.WebSocketException) { }
    }

    // ---- 5. Standalone Blazor WebAssembly ----------------------------------------------------------------------------

    [Fact]
    [Trait("Category", "Browser")]
    public Task StandaloneBlazorWasm_F5_StartsWithDotnetRun_AndHitsJsInteropBreakpointInAppJs() => RunStandaloneBlazorAsync(11);

    [Fact]
    [Trait("Category", "Browser")]
    public Task StandaloneBlazorWasm_Net10_HitsManagedAndJavaScriptBreakpoints() => RunStandaloneBlazorAsync(10);

    async Task RunStandaloneBlazorAsync(int major)
    {
        string browser = RequireBrowser();
        string folder = Path.Combine(root, "BlazorWasmFixture");
        int port = FreePort();
        PrepareWasm(folder, major, port, "BlazorWasmFixture");
        string appJs = Path.Combine(folder, "wwwroot", "app.js");
        string solution = WriteSolution(folder, "BlazorWasmFixture.csproj");

        var before = Snapshot();
        await StartIdeAsync(folder);
        await OpenSolutionAsync(solution);
        await SetBreakpointAsync(appJs, 2);
        string program = Path.Combine(folder, "Program.cs");
        int managedLine = Array.FindIndex(File.ReadAllLines(program), line => line.Contains("await js.InvokeVoidAsync", StringComparison.Ordinal)) + 1;
        Assert.True(managedLine > 0);
        await SetBreakpointAsync(program, managedLine);
        await InvokeCommandAsync("Execute");

        await WaitForTopFrameAsync(program, managedLine, BreakTimeout + TimeSpan.FromMinutes(4));
        await InvokeCommandAsync("ContinueDebuggingCommand");
        await WaitForTopFrameAsync(appJs, 2, BreakTimeout + TimeSpan.FromMinutes(4));
        Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "left" && Text(l, "Value") == "2");
        var started = NewProcesses(before);
        Assert.Contains(started, p => major == 11 ? IsDotnetRun(p.CommandLine, folder)
            : p.CommandLine.Contains("blazor-devserver.dll", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(started, p => IsDebugBrowser(p.CommandLine, browser));

        await InvokeCommandAsync("StopDebuggingCommand");
        await WaitUntilAsync(() => Task.FromResult(!NewProcesses(before).Any(p => IsDotnetRun(p.CommandLine, folder)
            || p.CommandLine.Contains("blazor-devserver.dll", StringComparison.OrdinalIgnoreCase) || IsDebugBrowser(p.CommandLine, browser))),
            TimeSpan.FromSeconds(60),
            () => "Stop left the dev server or the debug browser running:\n" + string.Join("\n", NewProcesses(before).Select(p => p.Pid + " " + p.CommandLine)));
    }

    /// <summary>
    /// Copies the standalone WebAssembly fixture to <paramref name="folder"/> as <paramref name="projectName"/>.csproj, restored
    /// for .NET <paramref name="major"/> and served on <paramref name="port"/>; skips the fact when that runtime is missing.
    /// </summary>
    static string PrepareWasm(string folder, int major, int port, string projectName)
    {
        string version = InstalledAspNetCoreVersion(major);
        Assert.SkipWhen(version.Length == 0, $"No .NET {major} ASP.NET Core runtime is installed.");
        CopyFixture("BlazorWasmFixture", folder);
        string project = Path.Combine(folder, projectName + ".csproj");
        if (projectName != "BlazorWasmFixture")
            File.Move(Path.Combine(folder, "BlazorWasmFixture.csproj"), project);
        Substitute(project, new() {
            ["__TFM__"] = $"net{major}.0",
            ["__VERSION__"] = version,
            ["__SERVER_PACKAGE__"] = major == 11 ? "Gateway" : "WebAssembly.DevServer",
        });
        // .NET 10's dev server still hosts the Mono debug proxy, which the launch profile points the browser at.
        Substitute(Path.Combine(folder, "Properties", "launchSettings.json"), new() {
            ["__INSPECT__"] = major == 10 ? "\"inspectUri\": \"{wsProtocol}://{url.hostname}:{url.port}/_framework/debug/ws-proxy?browser={browserInspectUri}\"," : "",
        });
        SetPort(folder, port);
        return project;
    }

    // ---- 7. Two standalone WebAssembly projects of different majors in one solution ----------------------------------

    /// <summary>Writes Wasm10 (net10) and Wasm11 (net11) side by side and a solution listing both.</summary>
    string PrepareTwoMajors(out int port10, out int port11, bool net11First = false)
    {
        string folder = Path.Combine(root, "TwoMajors");
        port10 = FreePort();
        port11 = FreePort();
        while (port11 == port10) port11 = FreePort();
        PrepareWasm(Path.Combine(folder, "Wasm10"), 10, port10, "Wasm10");
        PrepareWasm(Path.Combine(folder, "Wasm11"), 11, port11, "Wasm11");
        string solution = Path.Combine(folder, "TwoMajors.slnx");
        string[] names = net11First ? ["Wasm11", "Wasm10"] : ["Wasm10", "Wasm11"];
        File.WriteAllText(solution, "<Solution>\n" + string.Concat(names.Select(n => $"  <Project Path=\"{n}/{n}.csproj\" />\n")) + "</Solution>\n");
        return solution;
    }

    static int ManagedLine(string program)
    {
        int line = Array.FindIndex(File.ReadAllLines(program), l => l.Contains("await js.InvokeVoidAsync", StringComparison.Ordinal)) + 1;
        Assert.True(line > 0);
        return line;
    }

    /// <summary>The .NET 11 SDK's own debug proxy (WasmAppHost/BrowserDebugHost.dll from the WebAssembly pack).</summary>
    static bool IsSdkProxy(string commandLine)
        => commandLine.Contains("BrowserDebugHost.dll", StringComparison.OrdinalIgnoreCase)
            && commandLine.Contains("webassembly.pack", StringComparison.OrdinalIgnoreCase);

    static bool IsDevServer(string commandLine, string folder)
        => commandLine.Contains("blazor-devserver.dll", StringComparison.OrdinalIgnoreCase)
            && commandLine.Contains(folder, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// One solution, two WebAssembly projects restored for different majors: each F5 must take the route of the startup
    /// project itself (net10: the dev server's ws-proxy; net11: the SDK's BrowserDebugHost), not of the other project.
    /// </summary>
    [Fact]
    [Trait("Category", "Browser")]
    public async Task TwoWasmProjectsOfDifferentMajors_EachStartupProjectTakesItsOwnRoute()
    {
        string browser = RequireBrowser();
        string solution = PrepareTwoMajors(out _, out _);
        string folder = Path.GetDirectoryName(solution)!;

        var before = Snapshot();
        await StartIdeAsync(folder);
        await OpenSolutionAsync(solution);
        foreach (var (name, major) in new[] { ("Wasm10", 10), ("Wasm11", 11), ("Wasm10", 10) }) {
            string project = Path.Combine(folder, name);
            string program = Path.Combine(project, "Program.cs");
            string appJs = Path.Combine(project, "wwwroot", "app.js");
            int managedLine = ManagedLine(program);
            var startup = await ide!.InvokeAsync("od.project-browser.set-startup-project", name);
            Assert.True(startup.GetProperty("success").GetBoolean(), startup.ToString());
            await ide.InvokeAsync("od.debug.clear-breakpoints");
            await SetBreakpointAsync(program, managedLine);
            await SetBreakpointAsync(appJs, 2);
            var round = Snapshot();
            await InvokeCommandAsync("Execute");

            await WaitForTopFrameAsync(program, managedLine, BreakTimeout + TimeSpan.FromMinutes(4));
            await InvokeCommandAsync("ContinueDebuggingCommand");
            await WaitForTopFrameAsync(appJs, 2, BreakTimeout + TimeSpan.FromMinutes(4));
            Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "left" && Text(l, "Value") == "2");
            var started = NewProcesses(round);
            if (major == 11) {
                Assert.Contains(started, p => IsDotnetRun(p.CommandLine, project));
                Assert.Contains(started, p => IsSdkProxy(p.CommandLine));
            } else {
                // The net10 dev server starts its own BrowserDebugHost from the DevServer package; the SDK 11 proxy must not run.
                Assert.Contains(started, p => IsDevServer(p.CommandLine, project));
                Assert.DoesNotContain(started, p => IsSdkProxy(p.CommandLine));
            }
            // Neither project's server may run for the other one.
            string other = Path.Combine(folder, name == "Wasm10" ? "Wasm11" : "Wasm10");
            Assert.DoesNotContain(started, p => IsDotnetRun(p.CommandLine, other) || IsDevServer(p.CommandLine, other));

            await InvokeCommandAsync("StopDebuggingCommand");
            await WaitUntilAsync(() => Task.FromResult(!NewProcesses(before).Any(p => IsDotnetRun(p.CommandLine, project)
                    || IsDevServer(p.CommandLine, project) || IsDebugBrowser(p.CommandLine, browser)
                    || p.CommandLine.Contains("BrowserDebugHost.dll", StringComparison.OrdinalIgnoreCase))),
                TimeSpan.FromSeconds(60),
                () => $"Stop of {name} left processes running:\n" + string.Join("\n", NewProcesses(before).Select(p => p.Pid + " " + p.CommandLine)));
        }
    }

    /// <summary>
    /// Multiple startup projects: the page of Wasm11 is debugged. Wasm10 starts without debugging, also when it is set to be
    /// debugged: one page is debugged at a time, the first. The net11 breakpoints hit, the net10 app is served on its own port,
    /// and one Stop ends both.
    /// </summary>
    [Theory]
    [InlineData("StartWithoutDebugging")]
    [InlineData("Start")]
    [Trait("Category", "Browser")]
    public async Task TwoWasmProjectsOfDifferentMajors_MultipleStartup_DebugsOneServesTheOther_AndOneStopEndsBoth(string secondAction)
    {
        string browser = RequireBrowser();
        string solution = PrepareTwoMajors(out int port10, out _, net11First: secondAction == "Start");
        string folder = Path.GetDirectoryName(solution)!;
        string wasm10 = Path.Combine(folder, "Wasm10");
        string wasm11 = Path.Combine(folder, "Wasm11");
        string program = Path.Combine(wasm11, "Program.cs");
        string appJs = Path.Combine(wasm11, "wwwroot", "app.js");
        int managedLine = ManagedLine(program);

        var before = Snapshot();
        await StartIdeAsync(folder);
        await OpenSolutionAsync(solution);
        var configured = await ide!.InvokeAsync("od.solution.set-startup-projects", "Wasm11=Start;Wasm10=" + secondAction);
        Assert.True(configured.GetProperty("success").GetBoolean(), configured.ToString());
        await SetBreakpointAsync(program, managedLine);
        await SetBreakpointAsync(appJs, 2);
        // A breakpoint in the undebugged project must not stop anything.
        await SetBreakpointAsync(Path.Combine(wasm10, "wwwroot", "app.js"), 2);
        await InvokeCommandAsync("Execute");

        await WaitForTopFrameAsync(program, managedLine, BreakTimeout + TimeSpan.FromMinutes(4));
        await InvokeCommandAsync("ContinueDebuggingCommand");
        await WaitForTopFrameAsync(appJs, 2, BreakTimeout + TimeSpan.FromMinutes(4));
        using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) }) {
            string page = "";
            await WaitUntilAsync(async () => {
                try { page = await http.GetStringAsync($"http://localhost:{port10}/"); } catch (HttpRequestException) { return false; }
                return page.Contains("blazor.webassembly.js", StringComparison.Ordinal);
            }, TimeSpan.FromMinutes(3), () => $"The undebugged net10 project is not served on port {port10}: {page}");
        }
        var started = NewProcesses(before);
        Assert.Contains(started, p => IsDotnetRun(p.CommandLine, wasm11));
        Assert.Contains(started, p => IsDotnetRun(p.CommandLine, wasm10) || IsDevServer(p.CommandLine, wasm10));

        await InvokeCommandAsync("StopDebuggingCommand");
        await WaitUntilAsync(() => Task.FromResult(!NewProcesses(before).Any(p => IsDotnetRun(p.CommandLine, wasm11)
                || IsDotnetRun(p.CommandLine, wasm10) || IsDevServer(p.CommandLine, wasm10) || IsDebugBrowser(p.CommandLine, browser)
                || p.CommandLine.Contains("BrowserDebugHost.dll", StringComparison.OrdinalIgnoreCase))),
            TimeSpan.FromSeconds(60),
            () => "One Stop left a project running:\n" + string.Join("\n", NewProcesses(before).Select(p => p.Pid + " " + p.CommandLine)));
    }

    // ---- IDE plumbing ------------------------------------------------------------------------------------------------

    async Task StartIdeAsync(string trustedFolder)
    {
        File.WriteAllText(Path.Combine(configDir, "workspace-trust.json"), JsonSerializer.Serialize(new
        {
            version = 1,
            trusted = new[] { new { path = trustedFolder, trustedAt = DateTime.UtcNow, source = "integration-test" } },
        }));
        ide = await IsolatedIde.StartAsync(configDir, new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
    }

    async Task OpenFolderAsync(string folder)
    {
        var queued = await ide!.InvokeAsync("od.test.queue-dialog-answer", "folder", JsonSerializer.Serialize(new[] { folder }));
        Assert.True(queued.GetProperty("success").GetBoolean(), queued.ToString());
        var opened = await ide.InvokeAsync("od.main-menu.invoke-id", "Open", "FolderWorkspace");
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
        await WaitUntilAsync(async () => (await ide.InvokeAsync("od.project-browser.node", "WorkspaceFolder", Path.GetFileName(folder))).GetProperty("found").GetBoolean(),
            TimeSpan.FromSeconds(30), () => "The folder workspace " + folder + " did not open");
    }

    async Task OpenSolutionAsync(string solution)
    {
        var opened = await ide!.InvokeAsync("od.open-solution", solution);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
    }

    async Task SetBreakpointAsync(string file, int line)
    {
        var set = await ide!.InvokeAsync("od.debug.set-breakpoint", file, line);
        Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());
        Assert.Contains(set.GetProperty("lines").EnumerateArray(), l => l.GetInt32() == line);
    }

    async Task InvokeCommandAsync(string command)
    {
        var result = await ide!.InvokeAsync("od.menu.invoke", Commands + command);
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
    }

    const string DebugMenu = "/SharpDevelop/Workbench/MainMenu/Debug";

    /// <summary>Runs the Debug menu's item with this id if its conditions allow it; a disabled item fails the test, unlike with <see cref="InvokeCommandAsync"/>.</summary>
    async Task RunDebugMenuItemAsync(string id)
    {
        var result = await ide!.InvokeAsync("od.menu.invoke-path", DebugMenu, id);
        Assert.True(result.GetProperty("success").GetBoolean() && result.GetProperty("ran").GetBoolean(), id + ": " + result);
    }

    /// <summary>Clicks the main window's toolbar button once it is shown and enabled.</summary>
    async Task ClickToolBarAsync(string id)
    {
        string last = "";
        await WaitUntilAsync(async () => {
            var result = await ide!.InvokeAsync("od.toolbar.click", id);
            last = result.ToString();
            return result.TryGetProperty("clicked", out var clicked) && clicked.GetBoolean();
        }, TimeSpan.FromSeconds(15), () => $"The toolbar's {id} button cannot be clicked: {last}");
    }

    async Task AssertDebugMenuAsync(string[] enabled, string[] disabled)
    {
        string menu = "";
        await WaitUntilAsync(async () => {
            var result = await ide!.InvokeAsync("od.menu.describe-path", DebugMenu);
            menu = result.ToString();
            var items = result.GetProperty("items").EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).ToList();
            bool Has(string header, bool state) => items.Any(i => Text(i, "header").Replace("_", "") == header && i.GetProperty("enabled").GetBoolean() == state);
            return enabled.All(h => Has(h, true)) && disabled.All(h => Has(h, false));
        }, TimeSpan.FromSeconds(15), () => $"Debug menu: expected enabled [{string.Join(", ", enabled)}] and disabled [{string.Join(", ", disabled)}], got {menu}");
    }

    async Task<List<JsonElement>> CallStackAsync()
        => (await ide!.InvokeAsync("od.debug.pad-snapshot", "CallStackPad")).GetProperty("items").EnumerateArray().ToList();

    async Task<List<JsonElement>> LocalsAsync()
        => (await ide!.InvokeAsync("od.debug.pad-snapshot", "LocalVarPad")).GetProperty("items").EnumerateArray().ToList();

    /// <summary>Waits until the Callstack pad's top frame is <paramref name="file"/>:<paramref name="line"/> and returns it.</summary>
    async Task<JsonElement> WaitForTopFrameAsync(string file, int line, TimeSpan? timeout = null)
    {
        JsonElement top = default;
        List<JsonElement> last = new();
        await WaitUntilAsync(async () =>
        {
            last = await CallStackAsync();
            if (last.Count == 0)
                return false;
            top = last[0];
            return SamePath(Text(top, "FilePath"), file) && top.GetProperty("Line").GetInt32() == line;
        }, timeout ?? BreakTimeout, () => $"The debugger did not stop at {file}:{line}. Callstack: [{string.Join(", ", last.Select(f => f.ToString()))}]");
        return top;
    }

    async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout, Func<string> describe)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try {
                if (await condition()) return;
            } catch (HttpRequestException ex) {
                Assert.Fail("The IDE connection failed: " + ex.Message + "\n" + (ide?.Output ?? ""));
            }
            if (DateTime.UtcNow > deadline)
                Assert.Fail(describe() + "\n" + await DiagnosticsAsync());
            await Task.Delay(500);
        }
    }

    async Task<string> DiagnosticsAsync()
    {
        if (ide is null)
            return "";
        string Channel(JsonElement e) => e.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
        string Tail(string s) => s.Length > 6000 ? s[^6000..] : s;
        try
        {
            return "--- Debug output ---\n" + Tail(Channel(await ide.InvokeAsync("od.output-text", "Debug")))
                + "\n--- Build output ---\n" + Tail(Channel(await ide.InvokeAsync("od.output-text", "Build")))
                + "\n--- Processes started by this fact ---\n" + string.Join("\n", NewProcesses(preexisting).Select(p => p.Pid + " " + p.CommandLine))
                + "\n--- IDE log (without language-server chatter) ---\n"
                + Tail(string.Join("\n", ide.Output.Split('\n').Where(l => !l.Contains("LSP server log", StringComparison.Ordinal))));
        }
        catch (Exception ex)
        {
            return "(diagnostics unavailable: " + ex.Message + ")\n" + Tail(ide.Output);
        }
    }

    static string Text(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString() : "";

    static bool SamePath(string actual, string expected)
        => actual.Length > 0 && string.Equals(Path.GetFullPath(actual), Path.GetFullPath(expected),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    static string WriteSolution(string folder, string project)
    {
        string solution = Path.Combine(folder, Path.GetFileNameWithoutExtension(project) + ".slnx");
        File.WriteAllText(solution, $"<Solution>\n  <Project Path=\"{project}\" />\n</Solution>\n");
        return solution;
    }

    // ---- 6. Hosted Blazor WebAssembly: a net11 server hosting a net10 client ---------------------------------------------

    [Fact]
    [Trait("Category", "Browser")]
    public async Task HostedBlazorWasm_Net11ServerWithNet10Client_HitsClientManagedAndJavaScriptBreakpoints()
    {
        string browser = RequireBrowser();
        string version = InstalledAspNetCoreVersion(10);
        Assert.SkipWhen(version.Length == 0, "No .NET 10 ASP.NET Core runtime is installed.");
        string folder = Path.Combine(root, "HostedBlazorFixture");
        int port = FreePort();
        CopyFixture("HostedBlazorFixture", folder);
        Substitute(Path.Combine(folder, "Server", "Server.csproj"), new() { ["__VERSION__"] = version });
        Substitute(Path.Combine(folder, "Client", "Client.csproj"), new() { ["__VERSION__"] = version });
        SetPort(Path.Combine(folder, "Server"), port);
        string appJs = Path.Combine(folder, "Client", "wwwroot", "app.js");
        string program = Path.Combine(folder, "Client", "Program.cs");
        int managedLine = Array.FindIndex(File.ReadAllLines(program), line => line.Contains("await js.InvokeVoidAsync", StringComparison.Ordinal)) + 1;
        Assert.True(managedLine > 0);
        // The server is listed first, which makes it the startup project; the client comes along as its project reference.
        string solution = Path.Combine(folder, "HostedBlazorFixture.slnx");
        File.WriteAllText(solution, "<Solution>\n  <Project Path=\"Server/Server.csproj\" />\n  <Project Path=\"Client/Client.csproj\" />\n</Solution>\n");

        var before = Snapshot();
        await StartIdeAsync(folder);
        await OpenSolutionAsync(solution);
        await SetBreakpointAsync(appJs, 2);
        await SetBreakpointAsync(program, managedLine);
        await InvokeCommandAsync("Execute");

        await WaitForTopFrameAsync(program, managedLine, BreakTimeout + TimeSpan.FromMinutes(4));
        await InvokeCommandAsync("ContinueDebuggingCommand");
        await WaitForTopFrameAsync(appJs, 2, BreakTimeout + TimeSpan.FromMinutes(4));
        Assert.Contains(await LocalsAsync(), l => Text(l, "Name") == "left" && Text(l, "Value") == "2");
        string dll = Path.Combine(folder, "Server", "bin", "Debug", "net11.0", "Server.dll");
        var started = NewProcesses(before);
        Assert.Contains(started, p => p.CommandLine.Contains(dll, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(started, p => IsDebugBrowser(p.CommandLine, browser));

        await InvokeCommandAsync("StopDebuggingCommand");
        await WaitUntilAsync(async () => !(await ide!.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean(),
            TimeSpan.FromSeconds(60), () => "The managed debugger is still running after one Stop");
        await WaitUntilAsync(() => Task.FromResult(!NewProcesses(before).Any(p =>
                p.CommandLine.Contains(dll, StringComparison.OrdinalIgnoreCase) || IsDebugBrowser(p.CommandLine, browser))),
            TimeSpan.FromSeconds(60),
            () => "Stop left the server or the debug browser running:\n" + string.Join("\n", NewProcesses(before).Select(p => p.Pid + " " + p.CommandLine)));
    }

    // ---- Prerequisites -----------------------------------------------------------------------------------------------

    static void RequireNode() => Assert.SkipWhen(FindOnPath("node") is null, "Node.js is not on PATH.");

    /// <summary>The browser the IDE itself will pick (same candidates as ChromiumExecutableLocator.FindInstalled).</summary>
    static string RequireBrowser()
    {
        string? found = BrowserCandidates().FirstOrDefault(File.Exists);
        Assert.SkipWhen(found is null, "No Chromium-family browser (Chrome, Edge or Chromium) is installed; the page debug session needs one.");
        return found!;
    }

    static IEnumerable<string> BrowserCandidates()
    {
        if (Environment.GetEnvironmentVariable("CHROME_PATH") is { Length: > 0 } chosen)
            yield return chosen;
        if (OperatingSystem.IsWindows())
        {
            foreach (var dir in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
            {
                string path = Environment.GetFolderPath(dir);
                if (path.Length == 0)
                    continue;
                yield return Path.Combine(path, "Google", "Chrome", "Application", "chrome.exe");
                yield return Path.Combine(path, "Microsoft", "Edge", "Application", "msedge.exe");
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
            yield return "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge";
            yield return "/Applications/Chromium.app/Contents/MacOS/Chromium";
        }
        else
        {
            foreach (var name in new[] { "google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "microsoft-edge" })
                yield return "/usr/bin/" + name;
            yield return "/snap/bin/chromium";
        }
    }

    static string InstalledAspNetCoreVersion(int major)
    {
        var result = RunTool(OpenDevelopAppFixture.ResolveDotNetHost(), Environment.CurrentDirectory, "--list-runtimes");
        return result.Output.Split('\n')
            .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length >= 2 && p[0] == "Microsoft.AspNetCore.App" && p[1].StartsWith(major + ".", StringComparison.Ordinal) && !p[1].Contains('-'))
            .Select(p => p[1])
            .LastOrDefault() ?? "";
    }

    static string? FindOnPath(string tool)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in OperatingSystem.IsWindows() ? new[] { tool + ".exe", tool + ".cmd" } : new[] { tool })
            {
                string candidate = Path.Combine(dir, name);
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }

    static (int ExitCode, string Output) RunTool(string file, string workingDirectory, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            return (-1, "timed out");
        }
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    /// <summary>A path without links in any of its directories (macOS: /var and /tmp live under /private).</summary>
    static string RealPath(string path)
    {
        string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        string? rootPart = Path.GetPathRoot(full);
        string current = rootPart ?? "";
        foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (new DirectoryInfo(current).ResolveLinkTarget(returnFinalTarget: true) is { } target)
                current = target.FullName;
        }
        return current;
    }

    static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    // ---- Processes ---------------------------------------------------------------------------------------------------

    sealed record ProcessInfo(int Pid, string CommandLine);

    static List<ProcessInfo> Processes()
    {
        var list = new List<ProcessInfo>();
        if (OperatingSystem.IsWindows())
        {
            var result = RunTool("powershell", Environment.CurrentDirectory, "-NoProfile", "-Command",
                "Get-CimInstance Win32_Process | ForEach-Object { \"$($_.ProcessId)`t$($_.CommandLine)\" }");
            foreach (var line in result.Output.Split('\n'))
            {
                var parts = line.TrimEnd('\r').Split('\t', 2);
                if (parts.Length == 2 && int.TryParse(parts[0], out int pid))
                    list.Add(new ProcessInfo(pid, parts[1]));
            }
        }
        else
        {
            var result = RunTool("/bin/ps", "/", "-axww", "-o", "pid=", "-o", "command=");
            foreach (var line in result.Output.Split('\n'))
            {
                var trimmed = line.Trim();
                int space = trimmed.IndexOf(' ');
                if (space > 0 && int.TryParse(trimmed[..space], out int pid))
                    list.Add(new ProcessInfo(pid, trimmed[(space + 1)..]));
            }
        }
        return list;
    }

    static HashSet<int> Snapshot() => Processes().Select(p => p.Pid).ToHashSet();

    static List<ProcessInfo> NewProcesses(HashSet<int> before) => Processes().Where(p => !before.Contains(p.Pid)).ToList();

    static List<ProcessInfo> NodeProcessesFor(string script)
        => Processes().Where(p => p.CommandLine.Contains(script, StringComparison.OrdinalIgnoreCase) && p.CommandLine.Contains("node", StringComparison.OrdinalIgnoreCase)).ToList();

    static bool IsDotnetRun(string commandLine, string folder)
        => commandLine.Contains("dotnet", StringComparison.OrdinalIgnoreCase)
            && System.Text.RegularExpressions.Regex.IsMatch(commandLine, @"(^|\s)run(\s|$)")
            && commandLine.Contains(folder, StringComparison.OrdinalIgnoreCase);

    // Not the default browser, which a project that runs without debugging opens: it may be the same program, and Stop leaves it open.
    static bool IsDebugBrowser(string commandLine, string browser)
    {
        // Helper processes run from the app bundle's Frameworks folder, so match the bundle (or install folder), not the executable.
        string bundle = browser.Contains(".app/", StringComparison.Ordinal) ? browser[..(browser.IndexOf(".app/", StringComparison.Ordinal) + 4)] : Path.GetDirectoryName(browser)!;
        return commandLine.Contains(bundle, StringComparison.OrdinalIgnoreCase)
            && (commandLine.Contains("--remote-debugging-port", StringComparison.Ordinal) || commandLine.Contains("OpenDevelop-blazor-", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        // Everything this IDE started (node, the server, SharpDbg, the adapter, the browser) is in its process tree...
        ide?.Dispose();
        // ...except what re-parented itself: a debug browser or a server started from the fixture folder.
        var browsers = BrowserCandidates().Where(File.Exists).ToList();
        foreach (var p in NewProcesses(preexisting))
        {
            if (browsers.Any(b => IsDebugBrowser(p.CommandLine, b)) || p.CommandLine.Contains(root, StringComparison.OrdinalIgnoreCase))
            {
                try { using var process = Process.GetProcessById(p.Pid); process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try { Directory.Delete(root, true); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(1000); }
        }
    }
}
