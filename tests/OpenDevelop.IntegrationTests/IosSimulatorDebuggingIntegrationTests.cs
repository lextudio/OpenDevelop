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

            // On a machine where others use the booted simulator, OD_IOS_SIMULATOR holds the UDID of another one
            if (Environment.GetEnvironmentVariable("OD_IOS_SIMULATOR") is { Length: > 0 } simulator)
                await ide.InvokeAsync("od.ios-simulator.select", simulator);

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

                // The adapter did not start the app, so Restart ends it and starts the project again
                var restart = await ide.InvokeAsync(DebugStartBudget, "od.debug.restart", 420);
                Assert.True(restart.GetProperty("stopped").GetBoolean(), restart + "\n" + await ide.InvokeAsync("od.debug.output"));
                Assert.Equal(breakLine, (await ide.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32());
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
    /// The same app on an iPhone or iPad, on a USB cable or in the same Wi-Fi network. It replaces the app with that bundle ID on the device, so it runs only when OD_IOS_DEVICE_BUNDLE_ID
    /// names one that a provisioning profile on this Mac covers (a run from Xcode makes the profile).
    /// </summary>
    [Fact]
    public async Task IosApp_DebugsOnAPhysicalDevice_AndStoppingEndsTheApp()
    {
        string? bundleId = Environment.GetEnvironmentVariable("OD_IOS_DEVICE_BUNDLE_ID");
        Assert.SkipWhen(string.IsNullOrEmpty(bundleId), "Set OD_IOS_DEVICE_BUNDLE_ID to a bundle ID that may be replaced on the connected device.");

        using var work = new IsolatedWorkspace("od-ios-device");
        using var ide = await IsolatedIde.StartAsync(work.Config);
        foreach (var candidate in SdkRootCandidates.WithSdk11())
            await ide.InvokeAsync("od.sdk.add-custom-root", candidate);
        var (sdkRoot, sdkVersion) = FindSdk11WithIosWorkload(await ide.InvokeAsync("od.sdk.list"));
        Assert.SkipWhen(sdkRoot == null, "No SDK 11 root with the .NET 11 iOS workload is installed (packs/Microsoft.iOS.Sdk.net11.0_*).");
        await SdkRootCandidates.SelectAsync(ide, sdkRoot!);

        var (solution, appDelegate, breakLine) = await CreateIosAppAsync(work.Root, sdkRoot!, sdkVersion!);
        var code = (await File.ReadAllLinesAsync(appDelegate)).ToList();
        code.InsertRange(breakLine - 1, ["        int answer = 42;", "        System.GC.KeepAlive(answer);"]);
        await File.WriteAllLinesAsync(appDelegate, code);
        int logLine = breakLine + 1;
        breakLine += 2;
        string project = Path.Combine(work.Root, "IosApp", "IosApp.csproj");
        string infoPlist = Path.Combine(work.Root, "IosApp", "Info.plist");
        string info = await File.ReadAllTextAsync(infoPlist);
        Assert.Contains("com.companyname.IosApp", info, StringComparison.Ordinal);
        await File.WriteAllTextAsync(infoPlist, info.Replace("com.companyname.IosApp", bundleId, StringComparison.Ordinal));
        await ide.InvokeAsync("od.open-solution", solution);
        await WaitForProjectItemsAsync(ide, "IosApp");

        // A simulator's UDID is a GUID, a device's is not
        var choices = await ide.InvokeAsync("od.ios-simulator.choices");
        var device = choices.GetProperty("choices").EnumerateArray().Where(c => c.GetProperty("label").GetString()!.EndsWith('\u2022'))
            .Select(c => c.GetProperty("udid").GetString()).FirstOrDefault(udid => udid != null && !Guid.TryParse(udid, out _));
        Assert.True(device != null, "No physical iOS device is connected.");
        await ide.InvokeAsync("od.ios-simulator.select", device!);

        // Without debugging first: the debugged run then has to replace a running app
        Assert.False(await IsRunningOnDeviceAsync(device!, "IosApp"), "The app already runs on the device.");
        await ide.InvokeAsync("od.workbench.invoke-shortcut", "ctrl+f5");
        await WaitUntilRunningOnDeviceAsync(ide, device!, expected: true, TimeSpan.FromMinutes(4));

        await ide.InvokeAsync("od.debug.set-breakpoint", appDelegate, breakLine);
        Assert.True((await ide.InvokeAsync("od.debug.add-logpoint", appDelegate, logLine, "logpoint {answer}")).GetProperty("success").GetBoolean());
        var start = await ide.InvokeAsync(DebugStartBudget, "od.debug.start", project, true, 420);
        try
        {
            Assert.True(start.GetProperty("stopped").GetBoolean(), start + "\n" + await ide.InvokeAsync("od.debug.output"));
            Assert.EndsWith(Path.Combine("IosApp", "AppDelegate.cs"), start.GetProperty("currentFile").GetString());
            Assert.Equal(breakLine, start.GetProperty("currentLine").GetInt32());
            Assert.Contains("application", (await ide.InvokeAsync("od.debug.locals")).ToString(), StringComparison.Ordinal);
            Assert.Contains("logpoint 42", (await ide.InvokeAsync("od.debug.output")).ToString(), StringComparison.Ordinal);

            var restart = await ide.InvokeAsync(DebugStartBudget, "od.debug.restart", 420);
            Assert.True(restart.GetProperty("stopped").GetBoolean(), restart + "\n" + await ide.InvokeAsync("od.debug.output"));
            Assert.Equal(breakLine, (await ide.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32());
        }
        finally
        {
            await ide.InvokeAsync("od.debug.stop");
        }
        Assert.False((await ide.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean());

        await WaitUntilRunningOnDeviceAsync(ide, device!, expected: false, TimeSpan.FromSeconds(30));
    }

    static async Task WaitUntilRunningOnDeviceAsync(IsolatedIde ide, string device, bool expected, TimeSpan budget)
    {
        var deadline = DateTime.UtcNow + budget;
        while (await IsRunningOnDeviceAsync(device, "IosApp") != expected)
        {
            string output = (await ide.InvokeAsync("od.debug.output")).ToString();
            Assert.True(DateTime.UtcNow < deadline && !output.Contains("ERROR:", StringComparison.Ordinal),
                "The app " + (expected ? "never ran on the device" : "still runs on the device after debugging was stopped") + ": " + output);
            await Task.Delay(1000, TestContext.Current.CancellationToken);
        }
    }

    static async Task<bool> IsRunningOnDeviceAsync(string device, string executable)
    {
        var list = new ProcessStartInfo("/usr/bin/xcrun") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var argument in new[] { "devicectl", "device", "info", "processes", "--device", device })
            list.ArgumentList.Add(argument);
        using var process = Process.Start(list)!;
        string output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, process.ExitCode);
        return output.Contains("/" + executable + ".app/" + executable, StringComparison.Ordinal);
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

        // Each version of .NET for iOS wants one version of Xcode, and the newest installed one may want a newer Xcode than this Mac has
        if (await XcodeVersionAsync() is { } xcode && Directory.Exists(Path.Combine(sdkRoot, "packs", "Microsoft.iOS.Sdk.net11.0_" + xcode)))
        {
            string project = Path.Combine(work, "IosApp", "IosApp.csproj");
            string text = await File.ReadAllTextAsync(project);
            Assert.Contains("<TargetFramework>net11.0-ios</TargetFramework>", text, StringComparison.Ordinal);
            await File.WriteAllTextAsync(project, text.Replace("net11.0-ios<", "net11.0-ios" + xcode + "<", StringComparison.Ordinal));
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

    /// <summary>The selected Xcode's version as major.minor, or null.</summary>
    static async Task<string?> XcodeVersionAsync()
    {
        using var process = Process.Start(new ProcessStartInfo("/usr/bin/xcodebuild", "-version") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var error = process.StandardError.ReadToEndAsync();
        string output = await process.StandardOutput.ReadToEndAsync();
        await error;
        await process.WaitForExitAsync();
        var match = System.Text.RegularExpressions.Regex.Match(output, @"^Xcode (\d+\.\d+)");
        return match.Success ? match.Groups[1].Value : null;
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
