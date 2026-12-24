using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

[Collection("40 New project dialog fixture")]
public sealed class NewProjectDialogIntegrationTests
{
    readonly OpenDevelopAppFixture _app;
    public NewProjectDialogIntegrationTests(OpenDevelopAppFixture app) => _app = app;

    [Fact]
    public async Task BlazorFrameworkChoice_HasVisibleFallbackLabel()
    {
        var template = await _app.InvokeAsync("od.template.inspect", "Blazor Web App");
        var framework = template.GetProperty("Parameters")
            .EnumerateArray()
            .Single(parameter => parameter.GetProperty("Name").GetString() == "Framework");

        var choices = framework.GetProperty("Choices");
        var expected = await DefaultFrameworkAsync();
        Assert.Equal(expected, choices.GetProperty(expected).GetString());
    }

    /// <summary>What New Project starts with: net10.0 if the SDK in use has the .NET 10 runtime, else its newest runtime.</summary>
    async Task<string> DefaultFrameworkAsync()
    {
        var root = (await _app.InvokeAsync("od.sdk.list")).GetProperty("effective").GetProperty("RootPath").GetString()!;
        var majors = Directory.GetDirectories(Path.Combine(root, "shared", "Microsoft.NETCore.App"))
            .Select(d => int.Parse(Path.GetFileName(d).Split('.')[0])).ToHashSet();
        return $"net{(majors.Contains(10) ? 10 : majors.Max())}.0";
    }

    [Fact]
    public async Task NewFileDialog_ConstructsAndExposesTemplatePicker()
    {
        var targetDirectory = Path.Combine(Path.GetTempPath(), "opendevelop-new-item-dialog");
        Directory.CreateDirectory(targetDirectory);
        var opened = await _app.InvokeAsync("od.new-item-dialog", targetDirectory);
        Assert.True(opened.GetProperty("started").GetBoolean());
        try
        {
            JsonElement tree = default;
            for (var attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(250);
                tree = await _app.GetUITreeAsync();
                var text = tree.ToString();
                if (text.Contains("NewItemWindow") && text.Contains("Item name:") && text.Contains("Template options:"))
                    return;
            }
            Assert.Fail("New File dialog did not expose its item-name and template-option controls. UI tree: " + tree);
        }
        finally
        {
            var closed = await _app.InvokeAsync("od.new-item-dialog.close");
            Assert.True(closed.GetProperty("closed").GetBoolean());
        }
    }

    // The bundled "C# File-Based App" item template: one .cs file that dotnet run builds without a project. Once it opens,
    // the IDE takes it for an app, so the Build menu offers to build it (doc/technotes/file-based-apps.md).
    [Fact]
    public async Task NewFileDialog_CreatesAFileBasedApp_ThatTheBuildMenuOffersToBuild()
    {
        var directory = Path.Combine(Path.GetTempPath(), "opendevelop-new-file-based-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Assert.True((await _app.InvokeAsync("od.new-item-dialog", directory)).GetProperty("started").GetBoolean());
            await WaitForWindowAsync("NewItemWindow");
            await WaitForTemplatesAsync("item");
            var submitted = await _app.InvokeAsync("od.new-item-dialog.create", "C# File-Based App", "hello");
            Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());
            var app = Path.Combine(directory, "hello.cs");
            await WaitForFileAsync(app);
            var text = await File.ReadAllTextAsync(app);
            Assert.StartsWith("#!/usr/bin/env dotnet\n", text.ReplaceLineEndings("\n"));
            Assert.Contains("`dotnet run hello.cs`", text);
            Assert.Contains("Console.WriteLine(\"Hello, World!\");", text);

            string menu = "";
            for (var attempt = 0; attempt < 80; attempt++)
            {
                var result = await _app.InvokeAsync("od.menu.describe-path", "/SharpDevelop/Workbench/MainMenu/Build");
                menu = result.ToString();
                if (result.GetProperty("items").EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Object
                        && item.TryGetProperty("header", out var header) && header.GetString()?.Replace("_", "") == "Build File-Based App"
                        && item.GetProperty("visible").GetBoolean() && item.GetProperty("enabled").GetBoolean()))
                    return;
                await Task.Delay(250);
            }
            Assert.Fail("The Build menu did not offer to build the new app: " + menu);
        }
        finally
        {
            await _app.InvokeAsync("od.new-item-dialog.close");
            await _app.InvokeAsync("od.close-all-document-views");
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task NewSolutionDialog_CreatesProjectAndSolutionFiles() => await CreateConsoleSolutionAndBuildAsync(expectedFramework: await DefaultFrameworkAsync());

    // Issue #19: the machine there evaluated the new project under SDK 9.0.316, where the Roslyn
    // targets path comes out empty. An unusable selection must never be used as an older SDK;
    // the project may be created, but its build must report the invalid explicit selection rather
    // than silently choosing a different SDK:
    //  - fake-sdk9-root: the same shape with an empty SDK 9 folder, without the download;
    //  - 10.0: the bare version string the reporter had selected, which is not a root at all.
    [Theory]
    [InlineData("fake-sdk9-root")]
    [InlineData("10.0")]
    public async Task NewSolutionDialog_StillCreatesAWorkingProject_WhenTheSelectedSdkIsUnusable(string selection)
    {
        var fakeRoot = Path.Combine(Path.GetTempPath(), "opendevelop-fake-sdk9-" + Guid.NewGuid().ToString("N"));
        string? customRoot = null;
        JsonElement removed = default;
        try
        {
            string selected = selection;
            if (selection == "fake-sdk9-root")
            {
                Directory.CreateDirectory(Path.Combine(fakeRoot, "sdk", "9.0.316"));
                await File.WriteAllTextAsync(Path.Combine(fakeRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), "");
                selected = customRoot = fakeRoot;
            }

            if (customRoot is not null)
            {
                var added = await _app.InvokeAsync("od.sdk.add-custom-root", customRoot);
                Assert.True(added.GetProperty("success").GetBoolean(), added.ToString());

                // Discovered, so the selection below really is "an SDK the IDE knows but must not use".
                var list = await _app.InvokeAsync("od.sdk.list");
                Assert.Contains(list.GetProperty("sdks").EnumerateArray(), s =>
                    string.Equals(TrimRoot(s.GetProperty("RootPath").GetString()), TrimRoot(customRoot), StringComparison.OrdinalIgnoreCase)
                    && s.GetProperty("HighestSdkVersion").GetString()!.StartsWith("9."));
            }

            var select = await _app.InvokeAsync("od.sdk.select", selected);
            Assert.True(select.GetProperty("success").GetBoolean(), select.ToString());

            // The unusable selection must really be stored; otherwise "effective is SDK 10" below
            // would hold trivially and nothing would have been tested.
            var afterSelect = await _app.InvokeAsync("od.sdk.list");
            Assert.Equal(selected, afterSelect.GetProperty("selectedRootPath").GetString());

            // Tell "this machine has no .NET 10+ SDK" (environment) apart from "the IDE returned none
            // although one is discovered" (product regression).
            var discovered = (await _app.InvokeAsync("od.sdk.list")).GetProperty("sdks").EnumerateArray().ToList();
            Assert.True(discovered.Any(s => int.TryParse(s.GetProperty("HighestSdkVersion").GetString()?.Split('.')[0], out var v) && v >= 10),
                "This machine has no discovered .NET SDK 10 or newer, which the IDE (net10.0) needs.");

            var effective = select.GetProperty("effective");
            Assert.True(effective.ValueKind == JsonValueKind.Object,
                "A .NET 10+ SDK is discovered, but no effective SDK was returned after selecting an unusable one.");
            var effectiveVersion = effective.GetProperty("HighestSdkVersion").GetString();
            Assert.True(int.TryParse(effectiveVersion?.Split('.')[0], out var major) && major >= 10,
                $"Selecting '{selected}' made SDK {effectiveVersion} effective; it must never be older than .NET 10.");
            if (customRoot is not null)
                Assert.NotEqual(TrimRoot(customRoot), TrimRoot(effective.GetProperty("RootPath").GetString()));

            // A non-empty Options selection is authoritative for child builds. It must never be
            // silently replaced by some other SDK; users clear or correct it in Options. The
            // separately-covered default path creates and builds a net10 project with the startup SDK.
            await CreateConsoleSolutionAndBuildAsync(framework: "net10.0", expectedFramework: "net10.0", expectBuildSuccess: false);
        }
        finally
        {
            await _app.InvokeAsync("od.sdk.select", "");
            if (customRoot is not null)
                // A different spelling than the one added: removal must match by directory, so a
                // regression to raw string comparison leaves the root behind and fails below.
                removed = await _app.InvokeAsync("od.sdk.remove-custom-root", customRoot + Path.DirectorySeparatorChar);
            if (Directory.Exists(fakeRoot)) Directory.Delete(fakeRoot, recursive: true);
        }

        // Checked after the cleanup so a failure above is not masked, and a leaked root is not silent.
        if (customRoot is not null)
            Assert.True(removed.GetProperty("removed").GetInt32() >= 1,
                $"The custom SDK root '{customRoot}' was not removed again: {removed}");
    }

    static string TrimRoot(string? path) => (path ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    async Task CreateConsoleSolutionAndBuildAsync(string? framework = null, string? expectedFramework = null, bool expectBuildSuccess = true)
    {
        var root =Path.Combine(Path.GetTempPath(), "opendevelop-new-solution-" + Guid.NewGuid().ToString("N"));
        const string solutionName = "CreatedSolution";
        const string projectName = "CreatedConsole";
        try
        {
            Assert.True((await _app.InvokeAsync("od.new-solution-dialog")).GetProperty("started").GetBoolean());
            await WaitForWindowAsync("NewProjectWindow");
            await WaitForTemplatesAsync("project");
			var submitted = await _app.InvokeAsync("od.new-solution-dialog.create", "Console App", projectName, root, solutionName, framework);
            Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());

            var solutionRoot = Path.Combine(root, solutionName);
            var projectDirectory = Path.Combine(solutionRoot, projectName);
            var projectFile = Path.Combine(projectDirectory, projectName + ".csproj");
            var programFile = Path.Combine(projectDirectory, "Program.cs");
            await WaitForFileAsync(projectFile);
            await WaitForFileAsync(Path.Combine(solutionRoot, solutionName + ".slnx"));
            Assert.Contains("Microsoft.NET.Sdk", await File.ReadAllTextAsync(projectFile));
            Assert.Contains("<TargetFramework>" + (expectedFramework ?? framework ?? "net10.0") + "</TargetFramework>", await File.ReadAllTextAsync(projectFile));
            Assert.Contains("Hello, World!", await File.ReadAllTextAsync(programFile));

            // Files alone are not sufficient: issue #19 wrote the template then failed while the IDE
            // loaded its SDK-style project. Verify the created project reached the live solution model
            // and can pass through the same in-process evaluation/build path a user sees.
            var solution = await WaitForProjectInSolutionAsync(Path.Combine(solutionRoot, solutionName + ".slnx"), projectFile);
            Assert.Equal(Path.Combine(solutionRoot, solutionName + ".slnx"), solution.GetProperty("solutionFile").GetString());
            Assert.Contains(solution.GetProperty("projects").EnumerateArray(), p =>
                p.GetProperty("name").GetString() == projectName
                && p.GetProperty("fileName").GetString() == projectFile);

            var build = await _app.InvokeAsync("od.build-solution", projectName);
            Assert.True(build.GetProperty("success").GetBoolean(), build.ToString());
            if (expectBuildSuccess)
                Assert.Equal("Success", build.GetProperty("result").GetString());
            else
                Assert.Equal("Error", build.GetProperty("result").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.new-solution-dialog.close");
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // File > New > Solution > "WPF Application (OpenAvalon)": a project on the OpenAvalon SDK that builds with nuget.org alone.
    [Fact]
    public async Task OpenAvalonWpfTemplate_CreatesAProjectThatBuilds()
    {
        var root = Path.Combine(Path.GetTempPath(), "opendevelop-new-wpf-" + Guid.NewGuid().ToString("N"));
        const string solutionName = "CreatedWpfSolution";
        const string projectName = "CreatedWpf";
        try
        {
            // As on a user's machine: only nuget.org, and none of the packages that this repository has restored.
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(Path.Combine(root, "NuGet.config"),
                "<configuration><packageSources><clear /><add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" /></packageSources></configuration>");
            await File.WriteAllTextAsync(Path.Combine(root, "Directory.Build.props"),
                "<Project><PropertyGroup><RestorePackagesPath>" + Path.Combine(root, "packages") + "</RestorePackagesPath></PropertyGroup></Project>");

            Assert.True((await _app.InvokeAsync("od.new-solution-dialog")).GetProperty("started").GetBoolean());
            await WaitForWindowAsync("NewProjectWindow");
            await WaitForTemplatesAsync("project");
            var submitted = await _app.InvokeAsync("od.new-solution-dialog.create", "WPF Application (OpenAvalon)", projectName, root, solutionName);
            Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());

            var solutionRoot = Path.Combine(root, solutionName);
            var projectFile = Path.Combine(solutionRoot, projectName, projectName + ".csproj");
            await WaitForFileAsync(projectFile);
            Assert.Matches("Sdk=\"OpenAvalon\\.Sdk/[0-9]+\\.", await File.ReadAllTextAsync(projectFile));
            Assert.Contains("x:Class=\"" + projectName + ".MainWindow\"", await File.ReadAllTextAsync(Path.Combine(solutionRoot, projectName, "MainWindow.xaml")));
            await WaitForProjectInSolutionAsync(Path.Combine(solutionRoot, solutionName + ".slnx"), projectFile);

            var build = await _app.InvokeAsync("od.build-solution", projectName);
            Assert.True(build.GetProperty("success").GetBoolean(), build.ToString());
            Assert.True(build.GetProperty("result").GetString() == "Success", build.ToString());
            Assert.True(Directory.Exists(Path.Combine(root, "packages", "openavalon.wpf")), "The packages did not come from nuget.org.");
        }
        finally
        {
            await _app.InvokeAsync("od.new-solution-dialog.close");
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // File > New > Solution > "Node Project" (the TypeScript add-in's template): a .nodeproj on OpenDevelop.Node.Sdk with a
    // package.json named after the project, added to the new solution with its project type and loaded as a Node project.
    // Building it needs npm and is covered by ScriptDebuggingIntegrationTests.NodeProject_InASolution_*.
    [Fact]
    public async Task NodeProjectTemplate_CreatesANodeProjectInTheSolution()
    {
        var root = Path.Combine(Path.GetTempPath(), "opendevelop-new-nodeproj-" + Guid.NewGuid().ToString("N"));
        const string solutionName = "NodeSolution";
        const string projectName = "MyNodeApp";
        try
        {
            Assert.True((await _app.InvokeAsync("od.new-solution-dialog")).GetProperty("started").GetBoolean());
            await WaitForWindowAsync("NewProjectWindow");
            await WaitForTemplatesAsync("project");
            var submitted = await _app.InvokeAsync("od.new-solution-dialog.create", "Node Project", projectName, root, solutionName);
            Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());

            var solutionRoot = Path.Combine(root, solutionName);
            var projectDirectory = Path.Combine(solutionRoot, projectName);
            var projectFile = Path.Combine(projectDirectory, projectName + ".nodeproj");
            var solutionFile = Path.Combine(solutionRoot, solutionName + ".slnx");
            await WaitForFileAsync(projectFile);
            await WaitForFileAsync(solutionFile);
            Assert.Contains("Sdk=\"OpenDevelop.Node.Sdk\"", await File.ReadAllTextAsync(projectFile));
            // npm package names are lower case.
            using (var package = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(projectDirectory, "package.json"))))
            {
                Assert.Equal("mynodeapp", package.RootElement.GetProperty("name").GetString());
                Assert.Equal("node index.js", package.RootElement.GetProperty("scripts").GetProperty("start").GetString());
            }
            Assert.True(File.Exists(Path.Combine(projectDirectory, "index.js")));
            Assert.True(File.Exists(Path.Combine(projectDirectory, ".gitignore")));

            var solution = await WaitForProjectInSolutionAsync(solutionFile, projectFile);
            Assert.Contains(solution.GetProperty("projects").EnumerateArray(), p =>
                p.GetProperty("name").GetString() == projectName && p.GetProperty("fileName").GetString() == projectFile);
            // MSBuild's solution parser (dotnet build of the .slnx) needs the type of an extension it does not know.
            Assert.Contains("3de54b07-0b80-49db-aa9f-d3a7e376647a", (await File.ReadAllTextAsync(solutionFile)).ToLowerInvariant());
        }
        finally
        {
            await _app.InvokeAsync("od.new-solution-dialog.close");
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // The same "Node Project" entry in TypeScript: tsc compiles src into dist with source maps, and "main" is the compiled file,
    // so F5 debugs it with breakpoints in the .ts sources. Building needs npm and the network, so the project is not built here.
    [Fact]
    public async Task NodeProjectTemplate_InTypeScript_CompilesSrcIntoDistWithSourceMaps()
    {
        var root = Path.Combine(Path.GetTempPath(), "opendevelop-new-nodeproj-ts-" + Guid.NewGuid().ToString("N"));
        const string solutionName = "NodeTsSolution";
        const string projectName = "MyTsApp";
        try
        {
            Assert.True((await _app.InvokeAsync("od.new-solution-dialog")).GetProperty("started").GetBoolean());
            await WaitForWindowAsync("NewProjectWindow");
            await WaitForTemplatesAsync("project");
            var submitted = await _app.InvokeAsync("od.new-solution-dialog.create", "Node Project", projectName, root, solutionName, "", "TypeScript");
            Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());

            var solutionRoot = Path.Combine(root, solutionName);
            var projectDirectory = Path.Combine(solutionRoot, projectName);
            var projectFile = Path.Combine(projectDirectory, projectName + ".nodeproj");
            var solutionFile = Path.Combine(solutionRoot, solutionName + ".slnx");
            await WaitForFileAsync(projectFile);
            await WaitForFileAsync(solutionFile);
            Assert.Contains("Sdk=\"OpenDevelop.Node.Sdk\"", await File.ReadAllTextAsync(projectFile));
            using (var package = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(projectDirectory, "package.json"))))
            {
                Assert.Equal("mytsapp", package.RootElement.GetProperty("name").GetString());
                Assert.Equal("dist/index.js", package.RootElement.GetProperty("main").GetString());
                var scripts = package.RootElement.GetProperty("scripts");
                Assert.Equal("tsc", scripts.GetProperty("build").GetString());
                Assert.Equal("node dist/index.js", scripts.GetProperty("start").GetString());
                Assert.True(package.RootElement.GetProperty("devDependencies").TryGetProperty("typescript", out _));
            }
            using (var tsconfig = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(projectDirectory, "tsconfig.json"))))
            {
                var options = tsconfig.RootElement.GetProperty("compilerOptions");
                Assert.True(options.GetProperty("sourceMap").GetBoolean());
                Assert.Equal("src", options.GetProperty("rootDir").GetString());
                Assert.Equal("dist", options.GetProperty("outDir").GetString());
            }
            Assert.True(File.Exists(Path.Combine(projectDirectory, "src", "index.ts")));
            Assert.False(File.Exists(Path.Combine(projectDirectory, "index.js")), "The JavaScript variant was created.");

            await WaitForProjectInSolutionAsync(solutionFile, projectFile);
            Assert.Contains("3de54b07-0b80-49db-aa9f-d3a7e376647a", (await File.ReadAllTextAsync(solutionFile)).ToLowerInvariant());
        }
        finally
        {
            await _app.InvokeAsync("od.new-solution-dialog.close");
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // File > New > Solution > "OpenDevelop Extension", then its three item templates, built in the IDE: a second IDE that
    // loads the output (as F5 starts it) shows the generated commands in the Tools menu and runs them.
    [Fact]
    public async Task ExtensionTemplates_CreateAnExtensionThatBuildsAndRuns()
    {
        var root = Path.Combine(Path.GetTempPath(), "opendevelop-extension-" + Guid.NewGuid().ToString("N"));
        // Not an identifier: the namespace must become one.
        const string projectName = "My-Extension";
        IsolatedIde? ide = null;
        try
        {
            Assert.True((await _app.InvokeAsync("od.new-solution-dialog")).GetProperty("started").GetBoolean());
            await WaitForWindowAsync("NewProjectWindow");
            await WaitForTemplatesAsync("project");
            var submitted = await _app.InvokeAsync("od.new-solution-dialog.create", "OpenDevelop Extension", projectName, root, "ExtensionSolution");
            Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());
            var projectDirectory = Path.Combine(root, "ExtensionSolution", projectName);
            var projectFile = Path.Combine(projectDirectory, projectName + ".csproj");
            await WaitForFileAsync(projectFile);
            await WaitForProjectInSolutionAsync(Path.Combine(root, "ExtensionSolution", "ExtensionSolution.slnx"), projectFile);

            foreach (var (template, itemName) in new[] {
                ("OpenDevelop Extension Command", "AddedCommand"),
                ("OpenDevelop Extension Tool Window", "AddedWindow"),
                ("OpenDevelop Extension Options Page", "AddedOptions"),
            })
            {
                Assert.True((await _app.InvokeAsync("od.new-item-dialog", projectDirectory)).GetProperty("started").GetBoolean());
                await WaitForWindowAsync("NewItemWindow");
                await WaitForTemplatesAsync("item");
                submitted = await _app.InvokeAsync("od.new-item-dialog.create", template, itemName);
                Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());
                await WaitForFileAsync(Path.Combine(projectDirectory, itemName + ".cs"));
                Assert.Contains("class " + itemName, await File.ReadAllTextAsync(Path.Combine(projectDirectory, itemName + ".cs")));
            }

            var build = await _app.InvokeAsync("od.build-solution", projectName, "rebuild");
            Assert.True(build.GetProperty("success").GetBoolean() && build.GetProperty("result").GetString() == "Success", build.ToString());
            var output = Path.Combine(projectDirectory, "bin", "Debug");
            Assert.True(File.Exists(Path.Combine(output, projectName + ".addin")), "No generated manifest in " + output);

            ide = await IsolatedIde.StartAsync(Path.Combine(root, "config"), new Dictionary<string, string?>(), "-addindir:" + output);
            foreach (var command in new[] { "My_Extension.HelloCommand", "MyExtension.AddedCommand" })
            {
                await ide.InvokeAsync("od.test.suppressed-dialogs", true);
                var ran = await ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", command);
                Assert.True(ran.GetProperty("success").GetBoolean() && ran.GetProperty("ran").GetBoolean(), ran + "\n" + ide.Output);
                Assert.Equal("extension", ran.GetProperty("kind").GetString());
                var dialogs = (await ide.InvokeAsync("od.test.suppressed-dialogs", true)).GetProperty("dialogs").ToString();
                Assert.Contains("Active document: none", dialogs);
            }
        }
        finally
        {
            ide?.Dispose();
            await _app.InvokeAsync("od.new-solution-dialog.close");
            await _app.InvokeAsync("od.new-item-dialog.close");
            await _app.InvokeAsync("od.close-all-document-views");
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task NewFileDialog_CreatesTemplateOutput()
    {
        var targetDirectory = Path.Combine(Path.GetTempPath(), "opendevelop-new-file-" + Guid.NewGuid().ToString("N"));
        const string itemName = "GeneratedTemplate";
        try
        {
            Directory.CreateDirectory(targetDirectory);
            Assert.True((await _app.InvokeAsync("od.new-item-dialog", targetDirectory)).GetProperty("started").GetBoolean());
            await WaitForWindowAsync("NewItemWindow");
            await WaitForTemplatesAsync("item");
            var submitted = await _app.InvokeAsync("od.new-item-dialog.create", "Text Template (.tt)", itemName);
            Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());

            var output = Path.Combine(targetDirectory, itemName + ".tt");
            await WaitForFileAsync(output);
            var text = await File.ReadAllTextAsync(output);
            Assert.Contains("namespace GeneratedFromT4", text);
            Assert.Contains("class GeneratedTemplate", text);
        }
        finally
        {
            await _app.InvokeAsync("od.new-item-dialog.close");
            if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, recursive: true);
        }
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
            await WaitForWindowAsync("NewItemWindow");
            await WaitForTemplatesAsync("item");
            var submitted = await _app.InvokeAsync("od.new-item-dialog.create", "Extensibility Sample File", itemName);
            Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());

            var output = Path.Combine(targetDirectory, itemName + ".odsample");
            await WaitForFileAsync(output);
            Assert.StartsWith("Created from the extensibility sample template: ", await File.ReadAllTextAsync(output));
        }
        finally
        {
            await _app.InvokeAsync("od.new-item-dialog.close");
            await _app.InvokeAsync("od.close-all-document-views");
            if (Directory.Exists(targetDirectory)) Directory.Delete(targetDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task NewSolutionDialog_ConstructsAndExposesTemplatePicker()
    {
        var opened = await _app.InvokeAsync("od.new-solution-dialog");
        Assert.True(opened.GetProperty("started").GetBoolean());
        try
        {
            JsonElement tree = default;
            for (var attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(250);
                tree = await _app.GetUITreeAsync();
                var text = tree.ToString();
                // Step 1 chooses the template: its list ends above the button row.
                if (text.Contains("NewProjectWindow") && text.Contains("Choose a template") && AssertListsStayAboveButtonRow(tree))
                    break;
            }
            Assert.Contains("Choose a template", tree.ToString());

            // Step 2 names and configures the project.
            Assert.True((await _app.InvokeAsync("od.new-solution-dialog.next")).GetProperty("next").GetBoolean());
            for (var attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(250);
                tree = await _app.GetUITreeAsync();
                var text = tree.ToString();
                if (text.Contains("Configure your new project") && text.Contains("Project name:") && text.Contains("Template options:"))
                    return;
            }
            Assert.Fail("New Solution dialog did not expose its project-name and template-option controls. UI tree: " + tree);
        }
        finally
        {
            var closed = await _app.InvokeAsync("od.new-solution-dialog.close");
            Assert.True(closed.GetProperty("closed").GetBoolean());
        }
    }

    [Fact]
    public async Task NewSolutionDialog_ShowsItsTextsInTheUILanguage()
    {
        var previous = (await _app.InvokeAsync("od.ui-language", "zh-Hans")).GetProperty("previous").GetString();
        try
        {
            Assert.True((await _app.InvokeAsync("od.new-solution-dialog")).GetProperty("started").GetBoolean());
            await WaitForTemplatesAsync("project");
            string text = "";
            for (var attempt = 0; attempt < 20 && !(text.Contains("选择模板") && text.Contains("个模板可用")); attempt++)
            {
                await Task.Delay(250);
                text = Decoded(await _app.GetUITreeAsync());
            }
            // Step 1: the title, a category heading, the language box, the status line and the buttons. The platform heading is
            // below the visible part of the list on a small screen, where the tree does not have it.
            foreach (var shown in new[] { "选择模板", "项目类型", "控制台", "所有语言", "个模板可用", "下一步" })
                Assert.Contains(shown, text);
            foreach (var english in new[] { "Choose a template", "Project type", "All languages", "template(s)", "\"Next\"" })
                Assert.DoesNotContain(english, text);

            // Step 2 names the template being configured and goes back.
            Assert.True((await _app.InvokeAsync("od.new-solution-dialog.next")).GetProperty("next").GetBoolean());
            for (var attempt = 0; attempt < 20 && !text.Contains("配置新项目"); attempt++)
            {
                await Task.Delay(250);
                text = Decoded(await _app.GetUITreeAsync());
            }
            Assert.Contains("配置新项目", text);
            Assert.Contains("上一步", text);
            Assert.DoesNotContain("Configure your new project", text);
        }
        finally
        {
            await _app.InvokeAsync("od.new-solution-dialog.close");
            await _app.InvokeAsync("od.ui-language", previous);
        }
    }

    // The tree's JSON escapes non-ASCII text (\u9009...).
    static string Decoded(JsonElement tree) => System.Text.RegularExpressions.Regex.Unescape(tree.ToString());

    // (Create/Cancel is the lowest button row.) The template list and category tree are bounded by the dialog (so they scroll) and end above the Create/Cancel row.
    static bool AssertListsStayAboveButtonRow(JsonElement tree)
    {
        double? listsBottom = null, buttonsTop = null;
        void Walk(JsonElement n, bool inDialog)
        {
            if (n.ValueKind == JsonValueKind.Array) { foreach (var c in n.EnumerateArray()) Walk(c, inDialog); return; }
            if (n.ValueKind != JsonValueKind.Object) return;
            var type = n.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            inDialog |= type != null && type.Contains("NewProjectWindow");
            if (inDialog && type != null && n.TryGetProperty("bounds", out var b) && b.ValueKind == JsonValueKind.Object)
            {
                var top = b.GetProperty("y").GetDouble();
                var bottom = top + b.GetProperty("height").GetDouble();
                if (type == "ListView" || type == "ListBox") listsBottom = Math.Max(listsBottom ?? bottom, bottom);
                else if (type == "Button") buttonsTop = Math.Max(buttonsTop ?? top, top);
            }
            foreach (var p in n.EnumerateObject()) Walk(p.Value, inDialog);
        }
        Walk(tree, false);
        // Bounds are null until the dialog has been laid out: report "not measurable yet" so the caller polls again.
        if (!listsBottom.HasValue || !buttonsTop.HasValue) return false;
        Assert.True(listsBottom <= buttonsTop + 1, $"Template list/category tree bottom {listsBottom} overlaps the button row at {buttonsTop}.");
        return true;
    }

    async Task WaitForWindowAsync(string windowType)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if ((await _app.GetUITreeAsync()).ToString().Contains(windowType)) return;
            await Task.Delay(250);
        }
        Assert.Fail($"Expected {windowType} to appear.");
    }

    async Task WaitForTemplatesAsync(string kind)
    {
        for (var attempt = 0; attempt < 80; attempt++)
        {
            var status = await _app.InvokeAsync("od.new-template-dialog.status");
            if (status.GetProperty("open").GetBoolean()
                && status.GetProperty("kind").GetString() == kind
                && status.GetProperty("templateCount").GetInt32() > 0)
                return;
            await Task.Delay(250);
        }
        Assert.Fail($"The {kind} template dialog did not finish loading its templates.");
    }

    static async Task WaitForFileAsync(string path)
    {
        for (var attempt = 0; attempt < 80; attempt++)
        {
            if (File.Exists(path)) return;
            await Task.Delay(250);
        }
        Assert.Fail($"Expected generated file was not created: {path}");
    }

    async Task<JsonElement> WaitForProjectInSolutionAsync(string solutionFile, string projectFile)
    {
        for (var attempt = 0; attempt < 80; attempt++)
        {
            var solution = await _app.InvokeAsync("od.solution-tree");
            if (solution.GetProperty("solutionFile").GetString() == solutionFile
                && solution.GetProperty("projects").EnumerateArray().Any(p => p.GetProperty("fileName").GetString() == projectFile))
                return solution;
            await Task.Delay(250);
        }
        Assert.Fail($"Timed out waiting for '{projectFile}' to load into '{solutionFile}'.");
        return default;
    }
}
