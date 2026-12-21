using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// Debugging a net11.0-ios app in the iOS Simulator (Debugger.AddIn's IosSimulatorProjectBehavior, see
/// doc/technotes/uno-mobile-designer.md section 4c): build for iossimulator-arm64, install, launch stopped, attach
/// SharpDbg with the app's own retargeted mscordbi, stop at a breakpoint in FinishedLaunching.
///
/// Needs macOS, an SDK 11 root that carries the .NET 11 iOS workload, and an iPhone simulator; it skips otherwise.
/// Installing the workload here would cost gigabytes, so the test only uses one that exists. The CI lane
/// 'mobile-ios' installs that SDK 11 under ~/.dotnet and boots an iPhone on the xcode-27 image, whose Xcode 27
/// the workload set's iOS 27 SDK requires.
/// </summary>
[Collection("93 iOS Simulator debugging (isolated IDE)")]
public sealed class IosSimulatorDebuggingIntegrationTests
{
    /// <summary>The IDE's own watchdog inside od.debug.start is 420 s; give the HTTP call more than that (the
    /// default 4-minute budget cancels the request while a device build is still running).</summary>
    static readonly TimeSpan DebugStartBudget = TimeSpan.FromMinutes(8);

    static string RepositoryRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Directory.Build.props")))
            directory = Path.GetDirectoryName(directory);
        return directory ?? throw new DirectoryNotFoundException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }

    static string OpenAvalonSdkVersion(string repositoryRoot) => System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(repositoryRoot, "global.json"))).RootElement.GetProperty("msbuild-sdks").GetProperty("OpenAvalon.Sdk").GetString()!;

    [Fact]
    public async Task IosApp_DebugsInTheSimulator_AndStopsAtABreakpointInFinishedLaunching()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The iOS Simulator exists on macOS only.");
        Assert.SkipUnless(await HasIphoneSimulatorAsync(), "No available iPhone simulator (xcrun simctl).");

        string work = Path.Combine(Path.GetTempPath(), "opendevelop-ios-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string config = Directory.CreateDirectory(Path.Combine(work, "config")).FullName;
            using var ide = await IsolatedIde.StartAsync(config);

            // .NET 11 is not discovered automatically (DotNetSdkService.HighestAutomaticallyDiscoveredSdkMajor):
            // opt in the folder that holds it, like Tools > Options > .NET SDK > Add Custom Path.
            foreach (var candidate in SdkRootCandidates.WithSdk11())
                await ide.InvokeAsync("od.sdk.add-custom-root", candidate);

            var (sdkRoot, sdkVersion) = FindSdk11WithIosWorkload(await ide.InvokeAsync("od.sdk.list"));
            Assert.SkipWhen(sdkRoot == null, "No SDK 11 root with the .NET 11 iOS workload is installed (packs/Microsoft.iOS.Sdk.net11.0_*).");
            // Builds use only the SDK selected in Options (or the startup SDK), so the SDK 11 root the global.json pins must be selected, not just registered.
            await SdkRootCandidates.SelectAsync(ide, sdkRoot!);

            var (solution, appDelegate, breakLine) = await CreateIosAppAsync(work, sdkRoot!, sdkVersion!);
            var open = await ide.InvokeAsync("od.open-solution", solution);
            Assert.True(open.GetProperty("success").GetBoolean(), open.ToString());
            await WaitForProjectItemsAsync(ide, "IosApp");

            var breakpoint = await ide.InvokeAsync("od.debug.set-breakpoint", appDelegate, breakLine);
            Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());

            // A cold simulator boot plus the first device build can take minutes
            var start = await ide.InvokeAsync(DebugStartBudget, "od.debug.start", Path.Combine(work, "IosApp", "IosApp.csproj"), true, 420);
            try
            {
                Assert.True(start.GetProperty("stopped").GetBoolean(), "The app never stopped at the breakpoint: " + start);
                // The debugger reports the resolved path (/private/var/... for a /var/... temp folder on macOS)
                Assert.EndsWith(Path.Combine("IosApp", "AppDelegate.cs"), start.GetProperty("currentFile").GetString());
                Assert.Equal(breakLine, start.GetProperty("currentLine").GetInt32());

                var stack = await ide.InvokeAsync("od.debug.call-stack");
                Assert.Contains(stack.EnumerateArray(), frame =>
                    (frame.GetProperty("Name").GetString() ?? "").Contains("AppDelegate.FinishedLaunching", StringComparison.Ordinal));
            }
            finally
            {
                await ide.InvokeAsync("od.debug.stop");
            }
            Assert.False((await ide.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean());
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { /* a lingering handle; the temp folder is swept eventually */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task IosApp_IsDebuggedBesideAConsoleProgram_OfTheSameRun()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The iOS Simulator exists on macOS only.");
        Assert.SkipUnless(await HasIphoneSimulatorAsync(), "No available iPhone simulator (xcrun simctl).");

        using var work = new IsolatedWorkspace("od-ios-run");
        using var ide = await IsolatedIde.StartAsync(work.Config);
        foreach (var candidate in SdkRootCandidates.WithSdk11())
            await ide.InvokeAsync("od.sdk.add-custom-root", candidate);
        var (sdkRoot, sdkVersion) = FindSdk11WithIosWorkload(await ide.InvokeAsync("od.sdk.list"));
        Assert.SkipWhen(sdkRoot == null, "No SDK 11 root with the .NET 11 iOS workload is installed (packs/Microsoft.iOS.Sdk.net11.0_*).");
        await SdkRootCandidates.SelectAsync(ide, sdkRoot!);

        var (_, appDelegate, breakLine) = await CreateIosAppAsync(work.Root, sdkRoot!, sdkVersion!);
        await MobileStartupRun.CheckAsync(ide, work.Root, "IosApp", appDelegate, breakLine, endApp: async () => {
            using var terminate = Process.Start("/usr/bin/xcrun", ["simctl", "terminate", "booted", "com.companyname.IosApp"]);
            await terminate.WaitForExitAsync(TestContext.Current.CancellationToken);
        });
    }

    /// <summary>
    /// Debugs an OpenAvalon WPF application on its iOS head: OpenAvalon.Sdk generates the entry point, and the breakpoint is
    /// in the application's own startup code, called from the framework in the package. This does not start a Designer
    /// device-preview host; the project restores into a private package cache.
    /// </summary>
    [Fact]
    public async Task OpenAvalonIosApp_F5StopsInTheApplicationStartup()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The iOS Simulator exists on macOS only.");
        Assert.SkipUnless(await HasIphoneSimulatorAsync(), "No available iPhone simulator (xcrun simctl).");

        string work = Path.Combine(Path.GetTempPath(), "opendevelop-openavalon-ios-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
			string repositoryRoot = RepositoryRoot();
			string packageVersion = OpenAvalonSdkVersion(repositoryRoot);
            string config = Directory.CreateDirectory(Path.Combine(work, "config")).FullName;
            using var ide = await IsolatedIde.StartAsync(config);
            foreach (var candidate in SdkRootCandidates.WithSdk11())
                await ide.InvokeAsync("od.sdk.add-custom-root", candidate);
            var (sdkRoot, sdkVersion) = FindSdk11WithIosWorkload(await ide.InvokeAsync("od.sdk.list"));
            Assert.SkipWhen(sdkRoot == null, "No SDK 11 root with the .NET 11 iOS workload is installed (packs/Microsoft.iOS.Sdk.net11.0_*).");
            // Builds use only the SDK selected in Options (or the startup SDK), so the SDK 11 root the global.json pins must be selected, not just registered.
            await SdkRootCandidates.SelectAsync(ide, sdkRoot!);

            await File.WriteAllTextAsync(Path.Combine(work, "global.json"),
                "{ \"sdk\": { \"version\": \"" + sdkVersion + "\", \"allowPrerelease\": true, \"rollForward\": \"disable\" } }\n");
            string app = Directory.CreateDirectory(Path.Combine(work, "OpenAvalonIosApp")).FullName;
            string nugetConfig = OpenAvalonMobilePackageSource.TryCreateConfig(repositoryRoot, "OpenAvalon.iOS", packageVersion, out string skipReason);
            if (nugetConfig == null)
                Assert.Skip(skipReason!); // not SkipWhen: it rejects the null reason of the case where a source exists
            await File.WriteAllTextAsync(Path.Combine(app, "NuGet.config"), nugetConfig);
            string project = Path.Combine(app, "OpenAvalonIosApp.csproj");
            await File.WriteAllTextAsync(project, $$"""
                <Project Sdk="OpenAvalon.Sdk/{{packageVersion}}">
                  <PropertyGroup>
                    <TargetFramework>net11.0-ios</TargetFramework>
                    <RuntimeIdentifier>iossimulator-arm64</RuntimeIdentifier>
                    <SupportedOSPlatformVersion>15.0</SupportedOSPlatformVersion>
                    <OutputType>Exe</OutputType>
                    <ApplicationId>com.opendevelop.openavalontest</ApplicationId>
                    <OpenAvalonApplication>OpenAvalonIosApp.App</OpenAvalonApplication>
                    <CodesignKey></CodesignKey>
                    <UseInterpreter>true</UseInterpreter>
                    <MtouchLink>None</MtouchLink>
                    <RestorePackagesPath>$(MSBuildThisFileDirectory).packages</RestorePackagesPath>
                    <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
                  </PropertyGroup>
                </Project>
                """);
            string source = Path.Combine(app, "App.cs");
            await File.WriteAllTextAsync(source, """
                using System.Windows;

                namespace OpenAvalonIosApp;

                public sealed class App : Application
                {
                    protected override void OnStartup(StartupEventArgs e)
                    {
                        base.OnStartup(e);
                        MainWindow = new Window { Title = "OpenAvalon debugger test" };
                        MainWindow.Show();
                    }
                }
                """);
            string solution = Path.Combine(app, "OpenAvalonIosApp.slnx");
            await File.WriteAllTextAsync(solution, "<Solution><Project Path=\"OpenAvalonIosApp.csproj\" /></Solution>");
            var open = await ide.InvokeAsync("od.open-solution", solution);
            Assert.True(open.GetProperty("success").GetBoolean(), open.ToString());
            await WaitForProjectItemsAsync(ide, "OpenAvalonIosApp");

            var breakpoint = await ide.InvokeAsync("od.debug.set-breakpoint", source, 9);
            Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());
            var started = await ide.InvokeAsync(DebugStartBudget, "od.debug.start", project, true, 420);
            try
            {
                Assert.True(started.GetProperty("stopped").GetBoolean(), started.ToString());
                Assert.EndsWith("App.cs", started.GetProperty("currentFile").GetString());
                Assert.Equal(9, started.GetProperty("currentLine").GetInt32());
                var stack = await ide.InvokeAsync("od.debug.call-stack");
                Assert.Contains(stack.EnumerateArray(), frame =>
                    (frame.GetProperty("Name").GetString() ?? "").Contains("System.Windows.Application", StringComparison.Ordinal));
            }
            finally
            {
                await ide.InvokeAsync("od.debug.stop");
            }
            Assert.False((await ide.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean());
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>A discovered root with an 11.x SDK and the net11 iOS SDK pack, and that SDK version, or nulls.</summary>
    static (string? Root, string? Version) FindSdk11WithIosWorkload(JsonElement sdkList)
    {
        foreach (var sdk in sdkList.GetProperty("sdks").EnumerateArray())
        {
            string? root = sdk.GetProperty("RootPath").GetString();
            if (root == null || !Directory.Exists(Path.Combine(root, "sdk")) || !Directory.Exists(Path.Combine(root, "packs")))
                continue;
            if (!Directory.GetDirectories(Path.Combine(root, "packs"), "Microsoft.iOS.Sdk.net11.0_*").Any())
                continue;
            string? version = Directory.GetDirectories(Path.Combine(root, "sdk")).Select(Path.GetFileName)
                .Where(name => name != null && name.StartsWith("11.", StringComparison.Ordinal))
                .OrderByDescending(name => name, StringComparer.Ordinal)
                .FirstOrDefault();
            if (version != null)
                return (root, version);
        }
        return (null, null);
    }

    /// <summary>`dotnet new ios` from that root, pinned to its SDK by global.json, with a slnx; returns the line of
    /// FinishedLaunching's <c>return true;</c>.</summary>
    static async Task<(string Solution, string AppDelegate, int BreakLine)> CreateIosAppAsync(string work, string sdkRoot, string sdkVersion)
    {
        await File.WriteAllTextAsync(Path.Combine(work, "global.json"),
            "{ \"sdk\": { \"version\": \"" + sdkVersion + "\", \"allowPrerelease\": true, \"rollForward\": \"disable\" } }\n");
        var create = new ProcessStartInfo(Path.Combine(sdkRoot, "dotnet")) {
            WorkingDirectory = work,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "new", "ios", "-n", "IosApp", "-o", "IosApp" })
            create.ArgumentList.Add(argument);
        create.Environment["DOTNET_ROOT"] = sdkRoot;
        using (var process = Process.Start(create)!)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, "dotnet new ios failed: " + await output + await error);
        }

        string appDelegate = Path.Combine(work, "IosApp", "AppDelegate.cs");
        var lines = await File.ReadAllLinesAsync(appDelegate);
        int finishedLaunching = Array.FindIndex(lines, line => line.Contains("FinishedLaunching", StringComparison.Ordinal));
        int returnTrue = Array.FindIndex(lines, Math.Max(finishedLaunching, 0), line => line.Trim() == "return true;");
        Assert.True(finishedLaunching >= 0 && returnTrue > finishedLaunching, "The ios template's AppDelegate changed shape:\n" + string.Join("\n", lines));

        string solution = Path.Combine(work, "IosApp", "IosApp.slnx");
        await File.WriteAllTextAsync(solution, "<Solution>\n  <Project Path=\"IosApp.csproj\" />\n</Solution>\n");
        return (solution, appDelegate, returnTrue + 1);
    }

    static async Task WaitForProjectItemsAsync(IsolatedIde ide, string name)
    {
        JsonElement tree = default;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (DateTime.UtcNow < deadline)
        {
            tree = await ide.InvokeAsync("od.solution-tree");
            if (tree.GetProperty("projects").EnumerateArray().Any(p =>
                    p.GetProperty("name").GetString() == name && p.GetProperty("files").GetArrayLength() > 0))
                return;
            await Task.Delay(500);
        }
        Assert.Fail(name + " never loaded with its items: " + tree);
    }

    static async Task<bool> HasIphoneSimulatorAsync()
    {
        try
        {
            var list = new ProcessStartInfo("/usr/bin/xcrun") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "simctl", "list", "devices", "available", "-j" })
                list.ArgumentList.Add(argument);
            using var process = Process.Start(list)!;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            return process.ExitCode == 0 && output.Contains("\"name\" : \"iPhone", StringComparison.Ordinal);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
