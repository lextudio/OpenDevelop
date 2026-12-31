using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class FolderWorkspaceTests
{
    [Fact]
    public void DetectsRootManifestsAndChecksPathBoundaries()
    {
        var root = Path.Combine(Path.GetTempPath(), "js-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "nested"));
        try {
            Assert.Null(FolderWorkspace.FindManifest(root));
            File.WriteAllText(Path.Combine(root, "nested", "package.json"), "{}");
            Assert.Null(FolderWorkspace.FindManifest(root));
            File.WriteAllText(Path.Combine(root, "tsconfig.json"), "{}");
            Assert.Equal(Path.Combine(root, "tsconfig.json"), FolderWorkspace.FindManifest(root));
            File.WriteAllText(Path.Combine(root, "package.json"), "{}");
            Assert.Equal(Path.Combine(root, "package.json"), FolderWorkspace.FindManifest(root));
            Assert.True(FolderWorkspace.ContainsFile(root, Path.Combine(root, "nested", "index.ts")));
            Assert.False(FolderWorkspace.ContainsFile(root, root + "-other/index.ts"));
            Assert.False(FolderWorkspace.ContainsFile(root, Path.Combine(root, "..", "outside.ts")));
        } finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void EnumerateFiles_ListsWhatTheFolderViewShows()
    {
        var root = Path.Combine(Path.GetTempPath(), "folder-files-" + Guid.NewGuid().ToString("N"));
        foreach (string file in new[] { "Dockerfile", ".env", "src/app.js", ".git/config", "node_modules/a/index.js", "src/node_modules/b.js" }) {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, file))!);
            File.WriteAllText(Path.Combine(root, file), "");
        }
        try {
            // A link back to the root would never end.
            if (!OperatingSystem.IsWindows())
                Directory.CreateSymbolicLink(Path.Combine(root, "loop"), root);
            Assert.Equal([".env", "Dockerfile", "src/app.js"],
                FolderWorkspace.EnumerateFiles(root).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Where(f => f != "loop").Order(StringComparer.Ordinal));
        } finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void SymlinkInsideWorkspaceRemainsAWorkspaceDocument()
    {
        if (OperatingSystem.IsWindows()) return;
        var parent = Path.Combine(Path.GetTempPath(), "js-link-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "workspace");
        Directory.CreateDirectory(root);
        try {
            string outside = Path.Combine(parent, "outside.ts");
            File.WriteAllText(outside, "");
            string link = Path.Combine(root, "link.ts");
            File.CreateSymbolicLink(link, outside);
            Assert.True(FolderWorkspace.ContainsFile(root, link));
            Assert.False(FolderWorkspace.ContainsFile(root, outside));
        } finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void ExistingCaseAliasesFollowTheFilesystem()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var parent = Path.Combine(Path.GetTempPath(), "case-test-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "Project");
        var alias = Path.Combine(parent, "project");
        Directory.CreateDirectory(root);
        try {
            File.WriteAllText(Path.Combine(root, "file.ts"), "");
            bool sameDirectory = Directory.Exists(alias);
            Assert.Equal(sameDirectory, FolderWorkspace.ContainsFile(root, Path.Combine(alias, "file.ts")));
            if (!sameDirectory) {
                Directory.CreateDirectory(alias);
                File.WriteAllText(Path.Combine(alias, "file.ts"), "");
                Assert.False(FolderWorkspace.ContainsFile(root, Path.Combine(alias, "file.ts")));
            }
        } finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void SupersededFolderScanStopsBeforeEnumeratingTheWholeTree()
    {
        var root = Path.Combine(Path.GetTempPath(), "scan-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            for (int i = 0; i < 100; i++) File.WriteAllText(Path.Combine(root, i + ".ts"), "");
            var assembly = System.Reflection.Assembly.Load("OpenDevelop");
            var builder = assembly.GetType("ICSharpCode.SharpDevelop.Services.ProjectBrowserTreeBuilder", throwOnError: true)!;
            var method = builder.GetMethod("BuildFolderTree", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            int checks = 0;
            Func<bool> cancelled = () => ++checks == 5;
            var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => method.Invoke(null, new object[] { root, cancelled }));
            Assert.IsType<OperationCanceledException>(error.InnerException);
            Assert.Equal(5, checks);
        } finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void FileBasedAppsStartWithAShebangOrDirectivesBeforeAnyCode()
    {
        Assert.True(FileBasedApps.StartsWithDirectives(["#!/usr/bin/env -S dotnet --", "Console.WriteLine();"]));
        Assert.True(FileBasedApps.StartsWithDirectives(["// tool", "", "#:package Humanizer@2.14.1", "Console.WriteLine();"]));
        Assert.True(FileBasedApps.StartsWithDirectives(["  #:property Nullable=enable"]));
        Assert.False(FileBasedApps.StartsWithDirectives(["Console.WriteLine();"]));
        Assert.False(FileBasedApps.StartsWithDirectives(["using System;", "#:package Humanizer@2.14.1"]));
        Assert.False(FileBasedApps.StartsWithDirectives(["", "#!/usr/bin/env dotnet"]));
        Assert.False(FileBasedApps.StartsWithDirectives([]));
    }

    [Fact]
    public void AFolderOfFileBasedAppsIsAWorkspaceUnlessItHoldsAProject()
    {
        var root = Path.Combine(Path.GetTempPath(), "fba-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "nested"));
        try {
            File.WriteAllText(Path.Combine(root, "plain.cs"), "class Plain { }");
            File.WriteAllText(Path.Combine(root, "nested", "deep.cs"), "#!/usr/bin/env dotnet\nConsole.WriteLine();");
            Assert.Null(FolderWorkspace.FindTrustFile(root));
            string b = Path.Combine(root, "b.cs"), a = Path.Combine(root, "a.cs");
            File.WriteAllText(b, "#:property Nullable=enable\nConsole.WriteLine();");
            File.WriteAllText(a, "\uFEFF#!/usr/bin/env -S dotnet --\nConsole.WriteLine();");
            Assert.Equal(new[] { a, b }, FileBasedApps.FindEntryPoints(root));
            Assert.Equal(a, FolderWorkspace.FindTrustFile(root));
            File.WriteAllText(Path.Combine(root, "package.json"), "{}");
            Assert.Equal(Path.Combine(root, "package.json"), FolderWorkspace.FindTrustFile(root));
            File.Delete(Path.Combine(root, "package.json"));
            File.WriteAllText(Path.Combine(root, "tool.csproj"), "<Project />");
            Assert.True(FileBasedApps.HasProjectOrSolution(root));
            Assert.Empty(FileBasedApps.FindEntryPoints(root));
            Assert.Null(FolderWorkspace.FindTrustFile(root));
        } finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void APlainFileThatIsAProgramIsAnAppUnlessAProjectOwnsIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "fba-plain-" + Guid.NewGuid().ToString("N"));
        string nested = Path.Combine(root, "nested"), script = Path.Combine(nested, "script.cs"), main = Path.Combine(nested, "main.cs"),
            types = Path.Combine(nested, "types.cs"), app = Path.Combine(nested, "app.cs");
        Directory.CreateDirectory(nested);
        try {
            File.WriteAllText(script, "using System;\nConsole.WriteLine();");
            File.WriteAllText(main, "namespace N;\nclass P { static void Main() { } }");
            File.WriteAllText(types, "class T { void Main() { } }");
            Assert.Equal(new[] { main, script }, FileBasedApps.FindEntryPoints(nested));
            Assert.Equal(script, FolderWorkspace.ChooseFile(root, script, hasManifest: false, [], out _));

            // A changed file is read again.
            File.WriteAllText(script, "class NoLongerAProgram { }");
            Assert.False(FileBasedApps.IsEntryPoint(script));

            // The project's own Program.cs is not an app; a file with directives says itself that it is one.
            File.WriteAllText(Path.Combine(root, "tool.csproj"), "<Project />");
            File.WriteAllText(app, "#:property Nullable=enable\nConsole.WriteLine();");
            Assert.False(FileBasedApps.IsEntryPoint(main));
            Assert.True(FileBasedApps.IsEntryPoint(app));
        } finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void F5StartsTheActiveScriptOfAnExtension_ElseTheOnlyFileThatRunsByItself()
    {
        var root = Path.Combine(Path.GetTempPath(), "fba-scripts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            ExtensionFileRunner[] runners = [new(() => typeof(object), ".ps1;.cs")];
            string script = Path.Combine(root, "Build.PS1"), app = Path.Combine(root, "app.cs"), plain = Path.Combine(root, "plain.cs");
            File.WriteAllText(plain, "class Plain { }");
            // An extension does not take C# files: only the IDE's own rule says which of them run.
            Assert.Null(FolderWorkspace.ChooseFile(root, plain, hasManifest: false, runners, out string problem));
            Assert.Contains("no file F5 can start", problem);
            File.WriteAllText(script, "Write-Output 1");
            Assert.Equal(script, FolderWorkspace.ChooseFile(root, plain, hasManifest: false, runners, out problem));
            Assert.Null(FolderWorkspace.ChooseFile(root, null, hasManifest: true, runners, out problem));
            Assert.Null(problem);
            // The open script starts, not the folder's C# app; without either open the choice is the user's.
            File.WriteAllText(app, "#!/usr/bin/env dotnet\nConsole.WriteLine(1);");
            Assert.Equal(script, FolderWorkspace.ChooseFile(root, script, hasManifest: false, runners, out problem));
            Assert.Equal(script, FolderWorkspace.ChooseFile(root, script, hasManifest: true, runners, out problem));
            Assert.Equal(app, FolderWorkspace.ChooseFile(root, app, hasManifest: false, runners, out problem));
            Assert.Null(FolderWorkspace.ChooseFile(root, null, hasManifest: false, runners, out problem));
            Assert.Contains("several", problem);
            Assert.Equal(app, FolderWorkspace.ChooseFile(root, script, hasManifest: false, [], out problem));
            // Beside a project a script starts only when it is open: it may well be the project's deployment.
            File.Delete(app);
            File.WriteAllText(Path.Combine(root, "a.csproj"), "<Project />");
            Assert.Null(FolderWorkspace.ChooseFile(root, null, hasManifest: false, runners, out problem));
            Assert.Contains("no file F5 can start", problem);
            Assert.Equal(script, FolderWorkspace.ChooseFile(root, script, hasManifest: false, runners, out problem));
        } finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void AScriptGetsItsLaunchProfile_AndNoArgumentsWithoutOne()
    {
        string script = Path.Combine(Path.GetTempPath(), "scripts", "build.ps1"), folder = Path.GetDirectoryName(script)!;
        var profiles = FileRunners.LaunchProfiles(script, FileBasedAppRunner.ParseLaunchProfiles("""
            { "profiles": {
              "other program": { "commandName": "Executable", "executablePath": "make" },
              "all": { "commandName": "Project", "commandLineArgs": "-Target 'a b'", "workingDirectory": "../work", "environmentVariables": { "CI": "1" } },
              "plain": { "commandName": "Project" }
            } }
            """));
        Assert.Equal(["all", "plain"], profiles.Select(p => p.Name));
        Assert.Equal(3, FileRunners.LaunchProfiles("/w/app.cs", [profiles[0], profiles[1], new("x", true, "make", "", null, new Dictionary<string, string>())]).Count);

        var all = FileRunners.CreateContext(script, debug: true, FileBasedAppRunner.EffectiveLaunchProfile(profiles, null));
        Assert.Equal((script, Path.Combine(Path.GetTempPath(), "work"), true, "-Target 'a b'"), (all.FilePath, all.WorkingDirectory, all.Debug, all.Arguments));
        Assert.Equal("1", all.Environment!["CI"]);
        var plain = FileRunners.CreateContext(script, debug: false, FileBasedAppRunner.EffectiveLaunchProfile(profiles, "plain"));
        Assert.Equal((folder, false, ""), (plain.WorkingDirectory, plain.Debug, plain.Arguments));
        Assert.Null(FileRunners.CreateContext(script, debug: false, null).Arguments);
    }

    [Fact]
    public void F5RunsTheActiveAppElseTheNodeFolderElseTheOnlyApp()
    {
        var root = Path.Combine(Path.GetTempPath(), "fba-choose-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            string plain = Path.Combine(root, "plain.cs"), first = Path.Combine(root, "first.cs"), second = Path.Combine(root, "second.cs");
            File.WriteAllText(plain, "class Plain { }");
            Assert.Null(FolderWorkspace.ChooseFile(root, plain, hasManifest: false, [], out string problem));
            Assert.Contains("no file F5 can start", problem);
            File.WriteAllText(first, "#!/usr/bin/env dotnet\nConsole.WriteLine(1);");
            Assert.Equal(first, FolderWorkspace.ChooseFile(root, plain, hasManifest: false, [], out problem));
            Assert.Null(problem);
            Assert.Null(FolderWorkspace.ChooseFile(root, plain, hasManifest: true, [], out problem));
            Assert.Null(problem);
            File.WriteAllText(second, "#!/usr/bin/env dotnet\nConsole.WriteLine(2);");
            Assert.Null(FolderWorkspace.ChooseFile(root, null, hasManifest: false, [], out problem));
            Assert.Contains("several", problem);
            Assert.Equal(second, FolderWorkspace.ChooseFile(root, second, hasManifest: true, [], out problem));
            string outside = Path.Combine(root + "-other", "app.cs");
            Assert.Null(FolderWorkspace.ChooseFile(root, outside, hasManifest: false, [], out problem));
            Assert.Contains("several", problem);
        } finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ConvertingMakesTheProjectBesideTheAppAndTakesItsLaunchSettings()
    {
        string folder = Path.Combine(Path.GetTempPath(), "od-fba-convert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try {
            string app = Path.Combine(folder, "tool.cs");
            Assert.Equal(["project", "convert", app], FileBasedAppRunner.ConvertArguments(app));
            Assert.Equal(Path.Combine(folder, "tool"), FileBasedAppRunner.ConvertedProjectDirectory(app));
            Assert.Equal(Path.Combine(folder, "tool", "tool.csproj"), FileBasedAppRunner.ConvertedProjectFile(app));
            Assert.Equal(Path.Combine(folder, "tool", "tool.cs"), FileBasedAppRunner.ConvertedAppFile(app));

            string launchSettings = Path.Combine(folder, "tool", "Properties", "launchSettings.json");
            Assert.False(FileBasedAppRunner.CopyLaunchSettings(app));    // the app has none
            Assert.False(File.Exists(launchSettings));
            File.WriteAllText(Path.Combine(folder, "tool.run.json"), "{\"profiles\":{\"tool\":{\"commandName\":\"Project\",\"commandLineArgs\":\"a b\"}}}");
            Assert.True(FileBasedAppRunner.CopyLaunchSettings(app));
            Assert.Contains("\"a b\"", File.ReadAllText(launchSettings));
            File.WriteAllText(launchSettings, "{}");
            Assert.False(FileBasedAppRunner.CopyLaunchSettings(app));    // the project's own settings stay
            Assert.Equal("{}", File.ReadAllText(launchSettings));
        } finally {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void LaunchSettingsAreTheRunJsonBesideTheAppWithOneProjectProfile()
    {
        string app = Path.Combine(Path.GetTempPath(), "tool \"x\".cs");
        Assert.Equal(Path.Combine(Path.GetTempPath(), "tool \"x\".run.json"), FileBasedAppRunner.LaunchSettingsFile(app));

        // The shape the SDK reads (dotnet run --file and run-api take the first Project profile), named after the app.
        using var settings = System.Text.Json.JsonDocument.Parse(FileBasedAppRunner.LaunchSettingsTemplate(app));
        var profiles = settings.RootElement.GetProperty("profiles").EnumerateObject().ToArray();
        var profile = Assert.Single(profiles);
        Assert.Equal("tool \"x\"", profile.Name);
        Assert.Equal("Project", profile.Value.GetProperty("commandName").GetString());
        Assert.Equal("", profile.Value.GetProperty("commandLineArgs").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Object, profile.Value.GetProperty("environmentVariables").ValueKind);
    }

    [Fact]
    public void AChosenLaunchProfileReplacesTheFirstOneTheSdkTakes()
    {
        // As SDK 11.0.100 reads them: comments and trailing commas allowed, command names case-sensitive, others skipped.
        var profiles = FileBasedAppRunner.ParseLaunchProfiles("""
            {
              // the SDK's default is the first runnable profile
              "profiles": {
                "first": { "commandName": "Project", "commandLineArgs": "one", "environmentVariables": { "WHICH": "first", "ONLY_FIRST": "1" } },
                "iis": { "commandName": "IISExpress" },
                "lower": { "commandName": "project" },
                "second": { "commandName": "Project", "commandLineArgs": "two", "environmentVariables": { "WHICH": "second" } },
                "tool": { "commandName": "Executable", "executablePath": "/bin/echo", "commandLineArgs": "zz", "workingDirectory": "sub" },
              },
            }
            """);
        Assert.Equal(["first", "second", "tool"], profiles.Select(p => p.Name));
        Assert.True(profiles[2].IsExecutable);
        Assert.Equal("/bin/echo", profiles[2].ExecutablePath);

        Assert.Equal("second", FileBasedAppRunner.EffectiveLaunchProfile(profiles, "second").Name);
        Assert.Equal("first", FileBasedAppRunner.EffectiveLaunchProfile(profiles, "removed since").Name);
        Assert.Equal("first", FileBasedAppRunner.EffectiveLaunchProfile(profiles, null).Name);
        Assert.Null(FileBasedAppRunner.EffectiveLaunchProfile([], "second"));

        // Ctrl+F5 hands the choice to dotnet run.
        Assert.Equal(["run", "--file", "/w/app.cs"], FileBasedAppRunner.RunArguments("/w/app.cs"));
        Assert.Equal(["run", "--file", "/w/app.cs", "--launch-profile", "second"], FileBasedAppRunner.RunArguments("/w/app.cs", "second"));
        Assert.Equal(["build", "/w/app.cs", "-getProperty:RunCommand"], FileBasedAppRunner.AppProgramArguments("/w/app.cs"));

        // F5: run-api always takes the first profile, so the IDE swaps in the chosen one.
        string directory = Path.Combine(Path.GetTempPath(), "w");
        string app = Path.Combine(directory, "app.cs");
        var fromRunApi = new FileBasedAppRunCommand("/cache/app", "one", directory, new Dictionary<string, string> {
            ["DOTNET_ROOT_ARM64"] = "/usr/local/share/dotnet", ["DOTNET_LAUNCH_PROFILE"] = "first", ["WHICH"] = "first", ["ONLY_FIRST"] = "1",
        });
        Assert.Same(fromRunApi, FileBasedAppRunner.ApplyLaunchProfile(fromRunApi, app, profiles, profiles[0], "/cache/app"));
        Assert.Same(fromRunApi, FileBasedAppRunner.ApplyLaunchProfile(fromRunApi, app, profiles, null, "/cache/app"));

        var second = FileBasedAppRunner.ApplyLaunchProfile(fromRunApi, app, profiles, profiles[1], "/cache/app");
        Assert.Equal("/cache/app", second.ExecutablePath);
        Assert.Equal("two", second.Arguments);
        Assert.Equal(directory, second.WorkingDirectory);
        Assert.Equal(new Dictionary<string, string> {
            ["DOTNET_ROOT_ARM64"] = "/usr/local/share/dotnet", ["DOTNET_LAUNCH_PROFILE"] = "second", ["WHICH"] = "second",
        }, second.Environment);

        var tool = FileBasedAppRunner.ApplyLaunchProfile(fromRunApi, app, profiles, profiles[2], "/cache/app");
        Assert.Equal("/bin/echo", tool.ExecutablePath);
        Assert.Equal("zz", tool.Arguments);
        Assert.Equal(Path.Combine(directory, "sub"), tool.WorkingDirectory);
        Assert.Equal("tool", tool.Environment["DOTNET_LAUNCH_PROFILE"]);
        Assert.False(tool.Environment.ContainsKey("WHICH"));

        // run-api described an Executable profile, so the app's own program came from elsewhere.
        var fromTool = new FileBasedAppRunCommand("/bin/echo", "zz", directory, new Dictionary<string, string> { ["DOTNET_LAUNCH_PROFILE"] = "tool" });
        var first = FileBasedAppRunner.ApplyLaunchProfile(fromTool, app, profiles, profiles[0], "/cache/app");
        Assert.Equal("/cache/app", first.ExecutablePath);
        Assert.Equal("one", first.Arguments);
        Assert.Equal("1", first.Environment["ONLY_FIRST"]);
    }

    [Fact]
    public void BuildAndRebuildRunDotnetBuildOnTheApp()
    {
        Assert.Equal(["build", "/w/app.cs"], FileBasedAppRunner.BuildArguments("/w/app.cs", rebuild: false));
        Assert.Equal(["build", "/w/app.cs", "--no-incremental"], FileBasedAppRunner.BuildArguments("/w/app.cs", rebuild: true));
    }

    [Fact]
    public void BuildOutputErrorsAndWarningsGoToTheErrorList()
    {
        // What `dotnet build app.cs` printed (SDK 11.0.100), and an MSBuild summary repeating one line with its project.
        string output = string.Join("\n",
            "/w/app.cs> /usr/local/share/dotnet/dotnet build /w/app.cs",
            "  Determining projects to restore...",
            "  Restored /w/app.cs.csproj (in 193 ms).",
            "/w/app.cs(3,19): error CS0103: The name 'missing' does not exist in the current context",
            "/w/app.cs(2,5): warning CS0219: The variable 'unused' is assigned but its value is never used\r",
            "/sdk/Microsoft.NET.TargetFrameworkInference.targets(195,5): error NETSDK1045: The current .NET SDK does not support targeting .NET 99.0.",
            "CSC : error CS2001: Source file 'gone.cs' could not be found. [/w/app.cs.csproj]",
            "lib/helper.cs(7): warning CS8602: Dereference of a possibly null reference.",
            "    /w/app.cs(3,19): error CS0103: The name 'missing' does not exist in the current context",
            "Build FAILED.");
        var errors = FileBasedAppRunner.ParseBuildOutput(output, "/w");

        Assert.Equal([
            ("/w/app.cs", 3, 19, "CS0103", "The name 'missing' does not exist in the current context", false),
            ("/w/app.cs", 2, 5, "CS0219", "The variable 'unused' is assigned but its value is never used", true),
            ("/sdk/Microsoft.NET.TargetFrameworkInference.targets", 195, 5, "NETSDK1045", "The current .NET SDK does not support targeting .NET 99.0.", false),
            ("", -1, -1, "CS2001", "Source file 'gone.cs' could not be found.", false),
            (Path.GetFullPath("/w/lib/helper.cs"), 7, -1, "CS8602", "Dereference of a possibly null reference.", true),
        ], errors.Select(e => (e.FileName, e.Line, e.Column, e.ErrorCode, e.ErrorText, e.IsWarning)));
    }

    [Fact]
    public void RunApiAnswersAreReadIntoTheProgramToDebug()
    {
        const string file = "/work/tools/app.cs";
        using (var request = System.Text.Json.JsonDocument.Parse(FileBasedAppRunner.RunCommandRequest(file))) {
            Assert.Equal("GetRunCommand", request.RootElement.GetProperty("$type").GetString());
            Assert.Equal(file, request.RootElement.GetProperty("EntryPointFileFullPath").GetString());
        }
        Assert.Equal(new[] { "run", "--file", file }, FileBasedAppRunner.RunArguments(file));

        var command = FileBasedAppRunner.ParseRunCommand("""
            {"$type":"RunCommand","Version":1,"ExecutablePath":"/cache/app-1/bin/debug/app","CommandLineArguments":"a b","WorkingDirectory":"","EnvironmentVariables":{"DOTNET_ROOT_ARM64":"/usr/local/share/dotnet"}}
            """, file);
        Assert.Equal("/cache/app-1/bin/debug/app", command.ExecutablePath);
        Assert.Equal("a b", command.Arguments);
        Assert.Equal(Path.GetDirectoryName(file), command.WorkingDirectory);
        Assert.Equal("/usr/local/share/dotnet", command.Environment["DOTNET_ROOT_ARM64"]);

        var error = Assert.Throws<InvalidOperationException>(() => FileBasedAppRunner.ParseRunCommand(
            """{"$type":"Error","Version":1,"Message":"Could not find a part of the path.","Details":"..."}""", file));
        Assert.Contains("Could not find a part of the path.", error.Message);
        Assert.Throws<InvalidOperationException>(() => FileBasedAppRunner.ParseRunCommand("""{"$type":"RunCommand","Version":1}""", file));
    }

    [Fact]
    public void SwitchViewsOffersTheFolderViewAndTheSolutionsBesideIt()
    {
        string root = Path.Combine(Path.GetTempPath(), "FolderViews-" + Guid.NewGuid().ToString("N"));
        string node = Path.Combine(root, "web");
        string plain = Path.Combine(root, "plain");
        Directory.CreateDirectory(node);
        Directory.CreateDirectory(plain);
        try {
            File.WriteAllText(Path.Combine(node, "package.json"), "{}");
            string web = Path.Combine(node, "web.slnx"), legacy = Path.Combine(node, "Legacy.sln"), only = Path.Combine(plain, "Only.sln");
            foreach (var file in new[] { web, legacy, only })
                File.WriteAllText(file, "");
            File.WriteAllText(Path.Combine(node, "notes.slnf"), "{}");

            // A folder: its Folder View is current, then its solutions in ordinal order (no filter files).
            Assert.Equal([new FolderWorkspace.View(null, true), new(legacy, false), new(web, false)], FolderWorkspace.Views(null, node));
            // A solution: it is current, then the other solutions and, as the folder is a workspace, its Folder View.
            Assert.Equal([new FolderWorkspace.View(web, true), new(legacy, false), new(null, false)], FolderWorkspace.Views(web, null));
            // A solution whose folder is no workspace offers no Folder View.
            Assert.Equal([new FolderWorkspace.View(only, true)], FolderWorkspace.Views(only, null));
            Assert.Empty(FolderWorkspace.Views(null, null));

            // Project files of the given extensions switch like solutions; the one a lone project's solution holds is the
            // open view already.
            string pyproj = Path.Combine(node, "Web2.pyproj"), nodeproj = Path.Combine(node, "web2.nodeproj");
            File.WriteAllText(pyproj, "");
            File.WriteAllText(nodeproj, "");
            // Legacy.csproj has Legacy.sln for its view.
            File.WriteAllText(Path.Combine(node, "Legacy.csproj"), "");
            string[] extensions = [".pyproj", ".nodeproj", ".csproj"];
            Assert.Equal([new FolderWorkspace.View(null, true), new(legacy, false), new(web, false), new(pyproj, false), new(nodeproj, false)],
                FolderWorkspace.Views(null, node, extensions));
            string generated = Path.Combine(node, "Web2.sln");
            Assert.Equal([new FolderWorkspace.View(generated, true), new(legacy, false), new(web, false), new(nodeproj, false), new(null, false)],
                FolderWorkspace.Views(generated, null, extensions, [pyproj.ToUpperInvariant()]));

            // A folder with a language's marker and no project file of the language can get one, named after the folder.
            FolderWorkspace.ProjectFileKind[] kinds = [new(".pyproj", "Py.Sdk", ["pyproject.toml"]), new(".nodeproj", "Node.Sdk", ["package.json"]),
                new(".gfproj", "Gf.Sdk", ["gen.toml"])];
            string py = Path.Combine(root, "py");
            Directory.CreateDirectory(py);
            File.WriteAllText(Path.Combine(py, "pyproject.toml"), "");
            string created = Path.Combine(py, "py.pyproj");
            Assert.Equal([new FolderWorkspace.View(null, true), new(created, false, "Py.Sdk")],
                FolderWorkspace.Views(null, py + Path.DirectorySeparatorChar, extensions, null, kinds));
            // A folder with a solution has a project system already.
            File.WriteAllText(Path.Combine(plain, "pyproject.toml"), "");
            Assert.Equal([new FolderWorkspace.View(null, true), new(only, false)], FolderWorkspace.Views(null, plain, extensions, null, kinds));
            // web has its .pyproj and .nodeproj already, and no gen.toml.
            Assert.DoesNotContain(FolderWorkspace.Views(null, node, extensions, null, kinds), v => v.NewProjectSdk != null);
            FolderWorkspace.CreateProjectFile(created, "Py.Sdk");
            Assert.Equal("<Project Sdk=\"Py.Sdk\" />\n", File.ReadAllText(created));
            Assert.Throws<IOException>(() => FolderWorkspace.CreateProjectFile(created, "Other.Sdk"));
            Assert.Equal([new FolderWorkspace.View(null, true), new(created, false)], FolderWorkspace.Views(null, py, extensions, null, kinds));
        } finally {
            Directory.Delete(root, true);
        }
    }
}
