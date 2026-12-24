using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Xunit;
using Xunit.Sdk;

namespace OpenDevelop.IntegrationTests;

// Launches OpenDevelop once per test collection, waits for the DevFlow agent (port 9223),
// and exposes helpers to invoke actions. Disposing kills the app.
//
// Prerequisites:
//   1. Build OpenDevelop in Debug:
//        dotnet build src/Main/SharpDevelop/SharpDevelop.csproj -c Debug
//   2. Build the fixture project that OpenDevelop opens:
//        dotnet build tests/fixtures/SampleTestProject/SampleTestProject.csproj
public sealed class OpenDevelopAppFixture : IAsyncLifetime
{
    // SharpDevelop pins its DevFlow agent to 9299 (see DevFlowPort.cs), dedicated to this app so
    // it doesn't collide with unrelated local services on the shared default (9223). Override via
    // env var DEVFLOW_AGENT_PORT if needed.
    static readonly int Port = int.TryParse(
        Environment.GetEnvironmentVariable("DEVFLOW_AGENT_PORT"), out var p) && p > 0 ? p : 9299;
    // The agent listens on 127.0.0.1 only and closes the connection after each answer. "localhost" is tried as ::1 first,
    // which Windows gives up after about 2 s, in every call.
    static readonly string BaseUrl = $"http://127.0.0.1:{Port}";

    // Exposed so tests that need a raw HttpClient (rather than InvokeAsync/GetStatusAsync) don't
    // have to hardcode the port -- see the "InvokeActions_ListsRegisteredActions" bug where a
    // hardcoded "localhost:9223" only worked by coincidence while the app's default matched 9223.
    public string DevFlowBaseUrl => BaseUrl;

	// Must exceed the longest per-action `timeoutSeconds` argument used anywhere in this suite
	// (the longest is a build-and-run action's own budget of a few minutes) -
	// otherwise this client-side timeout can abort a request the server-side action was still
	// legitimately allowed to keep polling for, throwing a misleading "request failed" exception
	// instead of the actual (or timed-out) result.
	readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(240) };
	readonly string _mutationLeaseId = Guid.NewGuid().ToString("N");
	readonly object _outputLock = new();
	readonly StringBuilder _appOutput = new();
	Process? _app;
	// Set for the lifetime of one launch; see AppLogPath.
	string? _appLogPath;
	DateTime _appStartedUtc;
	readonly string _configDirectory = Path.Combine(Path.GetTempPath(), "od-integration-config", Guid.NewGuid().ToString("N"));

	// The in-memory _appOutput ring buffer is only ever surfaced through an InvokeAsync exception -
	// which means the one failure mode that matters most is exactly the one it cannot report: the
	// app dying *during startup*, before any action is invoked, takes its whole output with it. Each
	// launch therefore also streams stdout/stderr to its own file that outlives the run, so a silent
	// startup death can be diagnosed after the fact (a fatal stack overflow prints "Stack overflow."
	// plus repeating frames to stderr and bypasses every managed handler, so this file is the only
	// place that evidence ever lands). Override the directory with OD_TEST_LOG_DIR.
	public string? AppLogPath => _appLogPath;

	/// <summary>The log files of every IDE this test process launched, this fixture's and <see cref="T:IsolatedIde"/>'s; see IdeLogOnFailureAttribute.</summary>
	internal static readonly System.Collections.Concurrent.ConcurrentQueue<string> IdeLogPaths = new();

    public string OpenDevelopProjectPath => LocateOpenDevelopProject();
    public string FixtureSolutionPath => LocateFixtureProject();
    public string SolutionExplorerFixturePath => LocateSolutionExplorerFixture();
    public string DebugTestProjectPath => LocateDebugTestProject();
	public string WpfHotReloadFixturePath => LocateWpfHotReloadFixture();
	public string WpfHotReloadClassLibFixturePath => LocateFixtureFile("WpfHotReloadClassLibFixture", "WpfHotReloadClassLibFixture.slnx");
	// The Microsoft-adapter twin of the same class-library shape (issue #18). Windows-only in
	// practice: Microsoft WPF needs the Windows Desktop runtime.
	public string WpfHotReloadClassLibFixtureMicrosoftPath => LocateFixtureFile("WpfHotReloadClassLibFixture.Microsoft", "WpfHotReloadClassLibFixture.slnx");
    // A template rather than a path used in place: the runtime-upgrade test rewrites the
    // project's TargetFramework, so it works on a per-test copy instead of this repo's tracked
    // fixture (same reasoning as the NuGet and Git fixtures).
    public string RuntimeUpgradeTemplatePath => LocateRuntimeUpgradeTemplate();
    public string SlnxFixturePath => LocateSlnxFixture();
    // The generic WPF designer fixture. Designers serve a project only with its own runtime
    // (XamlFrameworkDetector), and Microsoft WPF runs only on Windows, so off Windows these tests
    // exercise the LibreWPF copy of the same sample instead of the Microsoft project.
    public string WpfSampleSolutionPath => OperatingSystem.IsWindows() ? LocateWpfSampleSolution() : LibreWpfSampleSolutionPath;
    /// <summary>The runtime cell <see cref="WpfSampleSolutionPath"/> belongs to. Tests that use that OS-dependent path
    /// must assert this cell, never a hard-coded one; prefer the explicit cell fixtures below in new tests.</summary>
    public string WpfSampleCell => OperatingSystem.IsWindows() ? RuntimeCell.MicrosoftWpf : RuntimeCell.LibreWpf;
    public string LibreWpfSampleSolutionPath => LocateLibreWpfSampleSolution();
    /// <summary>The "sample" WPF project (MainWindow, SamplePane, App) for one cell: the Microsoft project for
    /// <see cref="RuntimeCell.MicrosoftWpf"/>, its LibreWPF copy for <see cref="RuntimeCell.LibreWpf"/>. Their XAML is
    /// identical, so a test written against one runs unchanged against the other.</summary>
    public string WpfPaneSampleSolutionPath(string cell) => cell switch {
        RuntimeCell.MicrosoftWpf => LocateWpfSampleSolution(),
        RuntimeCell.LibreWpf => LibreWpfSampleSolutionPath,
        _ => throw new ArgumentException("Not a WPF cell: " + cell, nameof(cell))
    };
    // LibreWinForms counterpart of WinFormsSample (OpenAvalon.Sdk + UseWindowsForms). Its Form1 sources
    // are links to WinFormsSample's, which the WinForms designer attributes to this project.
    public string LibreWinFormsSampleSolutionPath => LocateSample(Path.Combine("src", "Samples", "LibreWinFormsSample", "LibreWinFormsSample.slnx"));
    public string MicrosoftWpfSampleSolutionPath => LocateMicrosoftWpfSampleSolution();
    public string WinFormsSampleSolutionPath => LocateWinFormsSampleSolution();
    // The solution the WinForms designer tests design Form1 through: the Microsoft WinForms sample on
    // Windows, elsewhere its LibreWinForms counterpart, which links the same Form1 sources (so every
    // Form1.cs/Form1.Designer.cs path stays under WinFormsSampleSolutionPath's directory).
    public string FormsDesignSolutionPath => OperatingSystem.IsWindows() ? WinFormsSampleSolutionPath : LibreWinFormsSampleSolutionPath;
    /// <summary>The runtime cell <see cref="FormsDesignSolutionPath"/> belongs to; assert this cell, never a hard-coded one.</summary>
    public string FormsDesignCell => OperatingSystem.IsWindows() ? RuntimeCell.MicrosoftWinForms : RuntimeCell.LibreWinForms;
    /// <summary>Writes a fixture file, retrying while another process still holds it (the previous test's designer or host
    /// can release a document a moment after its view closed); the whole-cell run hit an IOException on MainWindow.xaml.</summary>
    public static async Task WriteAllTextWithRetryAsync(string path, string contents)
    {
        for (var attempt = 1; ; attempt++) {
            try { await File.WriteAllTextAsync(path, contents); return; }
            catch (IOException) when (attempt < 20) { await Task.Delay(500); }
        }
    }

    /// <summary>The bytes of every project file next to <paramref name="solutionPath"/>, for <see cref="RestoreProjectFiles"/>.
    /// A designer save may add a new .resx to the project (the LibreWinForms sample links Form1 but not its .resx), and a
    /// test that leaves that edit behind changes what the next run starts from.</summary>
    public static Dictionary<string, byte[]> SnapshotProjectFiles(string solutionPath)
        => Directory.GetFiles(Path.GetDirectoryName(solutionPath)!, "*.*proj").ToDictionary(path => path, File.ReadAllBytes);

    public static void RestoreProjectFiles(Dictionary<string, byte[]> snapshot)
    {
        foreach (var (path, bytes) in snapshot)
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                File.WriteAllBytes(path, bytes);
    }
    // Null when no WPF-Samples checkout is present. WpfGalleryDesignerTests is optional and skips
    // rather than fails in that case - the WPFGallery
    // sample app (part of the official microsoft/WPF-Samples repo) is a large external checkout,
    // not a fixture this repository vendors.
    public string? WpfGalleryRoot => TryLocateWpfGalleryRoot();
    public string AspNetCoreSampleSolutionPath => LocateAspNetCoreSampleSolution();
    public string FSharpFixtureSolutionPath => LocateFSharpFixture();
    public string VBFixtureSolutionPath => LocateVBFixture();
    public string VbWinFormsSampleSolutionPath => LocateVbWinFormsSample();
    public string NuGetFixtureTemplatePath => LocateNuGetFixtureTemplate();
    public string LocalNuGetFeedPath => LocateLocalNuGetFeed();
    public string XmlFixtureFilePath => LocateXmlFixtureFile();

    // The fixture is assembly-scoped, so one invocation owns exactly one app process. Keep the gate
    // as cross-instance protection for custom runners or accidental future collection fixtures.
    static readonly SemaphoreSlim FixtureGate = new(1, 1);
    bool _gateHeld;

    public async ValueTask InitializeAsync()
    {
        // Each step before the IDE starts reports how long it took: a CI run once spent five minutes
        // here without writing a line, and its log could not say in which step.
        var step = Stopwatch.StartNew();
        void Report(string name)
        {
            Console.WriteLine($"[fixture] {name}: {step.ElapsedMilliseconds} ms");
            step.Restart();
        }

        // Fail instead of sharing the port or fixture files with another active test instance.
        _gateHeld = await FixtureGate.WaitAsync(TimeSpan.FromSeconds(300));
        if (!_gateHeld)
            throw new TimeoutException("Another OpenDevelop integration fixture still owns the test gate.");
        Report("test gate");

        try {
            await StartWithCleanupOnFailureAsync(async () => {
                CaptureFixtureBaseline();
                Report("git status of tests/fixtures" + (_fixtureBaseline is null ? " (unavailable: the fixtures are not checked after this run)" : ""));
                SweepAbandonedConfigDirectories(Path.Combine(Path.GetTempPath(), "od-integration-config"), DateTime.UtcNow,
                    Process.GetProcessesByName("OpenDevelop").Length != 0 || Process.GetProcessesByName("SharpDevelop").Length != 0);
                Report("sweep of abandoned config directories");
                await WaitForPortFreeAsync(TimeSpan.FromSeconds(30));
                Report("wait for the DevFlow port");
                await StartAsync();
                Report("IDE start");
            });
        } catch {
            _gateHeld = false;
            FixtureGate.Release();
            throw;
        }
    }

    internal string ConfigDirectory => _configDirectory;

    internal async Task StartWithCleanupOnFailureAsync(Func<Task> start)
    {
        try {
            await start();
        } catch {
            StopApp();
            await CleanUpRunArtifactsAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        StopApp();
        _http.Dispose();
        // Clean our private configuration before allowing another fixture to start.
        await CleanUpRunArtifactsAsync();
        if (_gateHeld)
        {
            _gateHeld = false;
            FixtureGate.Release();
        }
        VerifyFixturesUnchanged();
    }

    #region Run artifact cleanup

    // Only the private configuration directory belongs to this run. Profiling stores and other
    // runs' directories may contain user data and are not safe to clean up here.
    // Set OD_TEST_KEEP_ARTIFACTS=1 to retain this run's directory for diagnosis.
    const string KeepArtifactsVariable = "OD_TEST_KEEP_ARTIFACTS";
    const string OwnershipMarker = ".opendevelop-test-owner";
    const string OwnershipVersion = "OpenDevelop integration fixture v1";

    static bool KeepArtifacts =>
        Environment.GetEnvironmentVariable(KeepArtifactsVariable) is { Length: > 0 } value && value != "0";

    readonly List<string> _runArtifactDirectories = new();

    /// <summary>
    /// Registers a directory a test created for this run (a copied fixture solution, for
    /// instance). It is deleted with the private configuration directory at shutdown, once the
    /// IDE that may still have it open has stopped; OD_TEST_KEEP_ARTIFACTS=1 keeps it.
    /// </summary>
    public string RegisterRunArtifactDirectory(string path)
    {
        lock (_runArtifactDirectories)
            _runArtifactDirectories.Add(path);
        return path;
    }

    async Task CleanUpRunArtifactsAsync()
    {
        if (KeepArtifacts)
            return;
        string[] directories;
        lock (_runArtifactDirectories)
            directories = _runArtifactDirectories.ToArray();
        foreach (var directory in directories)
            await TryDeleteDirectoryAsync(directory);
        await TryDeleteDirectoryAsync(_configDirectory);
    }

    // A crashed runner can leave large traces behind. Only directories with our explicit marker,
    // a GUID name, an old marker timestamp, and a dead owner are candidates. An orphaned IDE can
    // outlive its runner, so while any IDE is running we leave every abandoned directory alone.
    // Unmarked older runs and explicitly retained artifacts are never swept.
    internal static void SweepAbandonedConfigDirectories(string root, DateTime nowUtc, bool ideRunning)
    {
        if (ideRunning || !Directory.Exists(root))
            return;
        foreach (var path in Directory.EnumerateDirectories(root)) {
            try {
                if (!Guid.TryParseExact(Path.GetFileName(path), "N", out _)
                    || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    continue;
                var marker = Path.Combine(path, OwnershipMarker);
                if (!File.Exists(marker) || nowUtc - File.GetLastWriteTimeUtc(marker) < TimeSpan.FromDays(1))
                    continue;
                var lines = File.ReadAllLines(marker);
                if (lines.Length != 2 || lines[0] != OwnershipVersion || !int.TryParse(lines[1], out int pid) || pid <= 0)
                    continue;
                try {
                    using var owner = Process.GetProcessById(pid);
                    if (!owner.HasExited)
                        continue;
                } catch (ArgumentException) {
                    // No process with this ID exists. A reused ID is conservatively kept above.
                }
                Directory.Delete(path, recursive: true);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) {
                // Unverifiable ownership or a file in use: preserve it for the next run.
            }
        }
    }

    // Best effort: the app was only just killed, and Windows can hold a trace open for a moment
    // after its process is gone. Failing to delete garbage must never fail the run.
    async Task TryDeleteDirectoryAsync(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 10)
                {
                    AppendAppOutput("fixture", $"WARNING: could not delete test artifacts '{path}': {ex.Message}");
                    return;
                }
                await Task.Delay(500);
            }
        }
    }

    #endregion

    #region Fixture integrity

    // tests/fixtures is tracked source, but the app under test writes to disk (od.rename-symbol
    // and od.extract-interface apply edits with ApplyEditsToFile). A test - or a product bug -
    // that mutates a fixture leaves the working tree dirty, and the NEXT run then starts from
    // poisoned input: a single stray rename of Widget.cs was measured to fail 4-8 otherwise
    // unrelated tests on the following run, which is why this suite's failure set kept changing
    // between runs. Silent contamination is the problem, so this reports the damage against the
    // run that observed it. Preserve edits: developers may be changing fixtures concurrently.
    string? _fixtureBaseline;

    void CaptureFixtureBaseline() => _fixtureBaseline = ReadFixtureStatus();

    void VerifyFixturesUnchanged()
    {
        if (_fixtureBaseline is null)
            return;
        var current = ReadFixtureStatus();
        if (current is null || string.Equals(current, _fixtureBaseline, StringComparison.Ordinal))
            return;

        var diff = RunGit("diff -- tests/fixtures") ?? "(diff unavailable)";

        // Deliberately reported, not thrown. Throwing from an assembly fixture's disposal makes
        // xUnit attribute a "Test Assembly Cleanup Failure" to every test in the assembly, which
        // turned an 81-test run into 162 results with 82 failures and buried the one real failure.
        // Report the change without discarding either pre-existing or concurrent developer edits.
        var banner = new StringBuilder();
        banner.AppendLine();
        banner.AppendLine("################ FIXTURE CONTAMINATION ################");
        banner.AppendLine("Tracked files under tests/fixtures changed during this run. Changes were preserved.");
        banner.AppendLine("Concurrent developer edits must never be overwritten by test cleanup. If a test caused this,");
        banner.AppendLine("test must work on a temp copy, or the app wrote outside the solution it was told");
        banner.AppendLine("to change.");
        banner.AppendLine("git status before: " + _fixtureBaseline);
        banner.AppendLine("git status after:  " + current);
        banner.AppendLine(diff);
        banner.AppendLine("#######################################################");
        Console.WriteLine(banner.ToString());
        AppendAppOutput("fixture", banner.ToString());
    }

    string? ReadFixtureStatus() => RunGit("status --porcelain -- tests/fixtures");

    const int GitTimeoutMilliseconds = 60_000;

    static string? RunGit(string arguments)
    {
        var repoRoot = LocateRepoRoot();
        if (repoRoot is null)
            return null;
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = repoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                psi.ArgumentList.Add(argument);
            using var process = Process.Start(psi);
            if (process is null)
                return null;
            // Both streams are read as they arrive, so git never blocks on a full pipe, and the wait
            // is bounded: reading to the end first would wait for as long as git runs.
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(GitTimeoutMilliseconds))
            {
                Console.WriteLine($"[fixture] git {arguments} did not finish in {GitTimeoutMilliseconds / 1000} s and was stopped.");
                try { process.Kill(entireProcessTree: true); } catch { /* It may have just exited. */ }
                return null;
            }
            if (!Task.WaitAll(new Task[] { output, error }, 5_000))
                return null;
            return output.Result;
        }
        catch
        {
            // No git available (or not a checkout): integrity checking is best-effort and must
            // never turn into its own failure mode.
            return null;
        }
    }

    static string? LocateRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    #endregion

    internal static string ResolveLogDirectory()
    {
        var dir = Environment.GetEnvironmentVariable("OD_TEST_LOG_DIR");
        if (string.IsNullOrEmpty(dir))
            dir = Path.Combine(Path.GetTempPath(), "od-test-logs");
        Directory.CreateDirectory(dir);
        return dir;
    }

    async Task StartAsync()
    {
        _appStartedUtc = DateTime.UtcNow;
		Directory.CreateDirectory(_configDirectory);
        if (!KeepArtifacts)
            await File.WriteAllLinesAsync(Path.Combine(_configDirectory, OwnershipMarker),
                new[] { OwnershipVersion, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        var installedApp = ResolveInstalledOpenDevelop();
        ProcessStartInfo psi;
        if (installedApp is null)
        {
            psi = new ProcessStartInfo(ResolveDotNetHost());
        }
        else if (installedApp.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            // An apphost-free, platform-neutral payload (SharpDevelop.csproj UseAppHost=false, see
            // dist.ps1) is started with a dotnet host rather than a bundled native executable.
            psi = new ProcessStartInfo(ResolveDotNetHost())
            {
                WorkingDirectory = Path.GetDirectoryName(installedApp)!,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add(installedApp);
        }
        else
        {
            psi = new ProcessStartInfo(installedApp)
            {
                WorkingDirectory = Path.GetDirectoryName(installedApp)!,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
        }
        if (installedApp is null)
        {
            psi.WorkingDirectory = Path.GetDirectoryName(OpenDevelopProjectPath)!;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            foreach (var a in new[] { "run", "--project", OpenDevelopProjectPath, "-f", "net11.0-windows", "--no-build" })
                psi.ArgumentList.Add(a);
        }
		// Keep a test run independent from the developer's persisted layout and UI language.
		// ResourceService otherwise prefers CoreProperties.UILanguage from that profile over LANG.
		psi.ArgumentList.Add("-configdir:" + _configDirectory);
		if (_withExtensibilitySample) {
			// The test-only add-in written against the OpenDevelop.Extensibility API (not shipped, so not in AddIns/).
			string extensibilitySample = Path.Combine(FindRepoRoot(), "tests", "OpenDevelop.ExtensibilitySample.AddIn", "bin", "Debug", "net11.0");
			if (!File.Exists(Path.Combine(extensibilitySample, "OpenDevelop.ExtensibilitySample.AddIn.addin")))
				throw new FileNotFoundException("The sample extension was not built: " + extensibilitySample);
			psi.ArgumentList.Add("-addindir:" + extensibilitySample);
		}
        // Tells the app it is being driven by the integration-test agent: the main window shows
        // without activating (ShowActivated=false), so a test run never steals focus from whatever
        // the user is doing on the machine (measured annoyance - the WPF window grabs activation on
        // every fixture launch otherwise).
        psi.Environment["OD_TEST_MODE"] = "1";
        // The Start Page opens from an extension process, at a moment no test controls; View > Start Page still shows it.
        psi.Environment["OD_TEST_NO_START_PAGE"] = "1";
        psi.Environment["OD_TEST_ILSPY_SETTINGS_FILE"] = Path.Combine(_configDirectory, "ILSpy.xml");
        psi.Environment["OD_TEST_PROFILER_STORE"] = Path.Combine(_configDirectory, "profiling");
        // Integration assertions intentionally use the canonical English UI strings. Do not let
        // the developer machine's locale (or a translated UI under test) turn those assertions
        // into false product failures. This applies only to the OpenDevelop child process.
        psi.Environment["LANG"] = "en_US.UTF-8";
        psi.Environment["LC_ALL"] = "en_US.UTF-8";
        // An external add-in project opened by this instance is evaluated in this child process.
        // Forward the resolved installed app rather than requiring each add-in integration test to
        // duplicate OPENDEVELOP_APP_PATH in its shell invocation.
        if (installedApp is not null)
            psi.Environment["OPENDEVELOP_APP_PATH"] = installedApp;
        // Forwards the outer test-runner's own OD_WINUI_RUNTIME
        // into the launched app, same pattern as DEVFLOW_AGENT_PORT above: one ambient override for
        // the whole test process, not a per-collection setting (xUnit constructs collection
        // fixtures itself with no constructor-injection point for that). Tests that need a specific
        // WinUI backend (see MicrosoftWinUI / Uno cells) are run as their own `dotnet test` invocation
        // with this set, rather than mixed into the same run as the default-backend suite.
		var winUIRuntime = Environment.GetEnvironmentVariable("OD_WINUI_RUNTIME");
		if (!string.IsNullOrEmpty(winUIRuntime))
			psi.Environment["OD_WINUI_RUNTIME"] = winUIRuntime;
		// PROGPU_WPF_TRACE_INPUT makes LibreWPF log each pointer event and where it drops one (see InputTraceTail).
		foreach (var variable in new[] { "OD_FORMS_RUNTIME", "OD_WPF_RUNTIME", "PROGPU_WPF_TRACE_INPUT" }) {
			var value = Environment.GetEnvironmentVariable(variable);
			if (!string.IsNullOrEmpty(value))
				psi.Environment[variable] = value;
		}
        ConfigureDotNetEnvironment(psi);

        _app = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start OpenDevelop");
        try
        {
            _appLogPath = Path.Combine(
                ResolveLogDirectory(),
                $"od-app-{_appStartedUtc:yyyyMMdd-HHmmss}-pid{_app.Id}.log");
            File.WriteAllText(_appLogPath, $"# OpenDevelop test launch {_appStartedUtc:O} pid {_app.Id}{Environment.NewLine}");
            IdeLogPaths.Enqueue(_appLogPath);
        }
        catch
        {
            // Best-effort - losing the log file must not fail the run itself.
            _appLogPath = null;
        }
		_app.OutputDataReceived += (_, e) => AppendAppOutput("stdout", e.Data);
		_app.ErrorDataReceived += (_, e) => AppendAppOutput("stderr", e.Data);
		_app.BeginOutputReadLine();
		_app.BeginErrorReadLine();

        await WaitForAgentAsync(TimeSpan.FromSeconds(120));
		await ClaimMutationLeaseAsync();
        await WaitForWorkbenchReadyAsync(TimeSpan.FromSeconds(120));
    }

    bool _withExtensibilitySample;

    /// <summary>Starts the IDE again, with or without the sample extension; no solution is open then. For <see cref="ExtensibilitySampleFixture"/>.</summary>
    internal async Task RestartAsync(bool withExtensibilitySample)
    {
        StopApp();
        _withExtensibilitySample = withExtensibilitySample;
        await WaitForPortFreeAsync(TimeSpan.FromSeconds(30));
        await StartAsync();
    }

    void StopApp()
    {
        try { if (_app is { HasExited: false }) _app.Kill(entireProcessTree: true); } catch { }
        _app = null;
    }

    async Task WaitForAgentAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var resp = await _http.GetAsync($"{BaseUrl}/api/v1/agent/status");
                if (resp.IsSuccessStatusCode) return;
            }
            catch { }

            // A startup death is terminal: the agent can never come up, so waiting out the full
            // timeout only delays the report by ~2 minutes and (worse) used to hide the cause behind
            // a bare TimeoutException. Fail immediately with the process's exit status and log path.
            if (_app is { HasExited: true })
            {
                // Give the async output readers a moment to flush the final lines - the last thing
                // printed before the abort is exactly the interesting part.
                await Task.Delay(500);
                throw new InvalidOperationException(
                    $"OpenDevelop exited during startup before the DevFlow agent came up on {BaseUrl}. "
                    + DescribeAppFailureContext()
                    + $"\nApp output:\n{GetRecentAppOutput()}");
            }

            await Task.Delay(1000);
        }
        throw new TimeoutException(
            $"DevFlow agent did not respond on {BaseUrl} within {timeout}. "
            + DescribeAppFailureContext()
            + $"\nApp output:\n{GetRecentAppOutput()}");
    }

	async Task ClaimMutationLeaseAsync()
	{
		using var content = new StringContent(
			JsonSerializer.Serialize(new {
				action = "claim",
				leaseId = _mutationLeaseId,
				holderKind = "integration-test",
				label = "OpenDevelop integration tests",
				force = true
			}), Encoding.UTF8, "application/json");
		using var response = await _http.PostAsync($"{BaseUrl}/api/v1/agent/lease", content);
		var body = await response.Content.ReadAsStringAsync();
		if (!response.IsSuccessStatusCode)
			throw new InvalidOperationException("Could not claim the DevFlow mutation lease: " + body);
		using var document = JsonDocument.Parse(body);
		if (!document.RootElement.TryGetProperty("allowed", out var allowed) || !allowed.GetBoolean())
			throw new InvalidOperationException("DevFlow mutation lease was not granted: " + body);
		_http.DefaultRequestHeaders.Remove("X-DevFlow-Lease");
		_http.DefaultRequestHeaders.Add("X-DevFlow-Lease", _mutationLeaseId);
	}

    /// <summary>
    /// The DevFlow agent binds inside the App constructor - long BEFORE the workbench has
    /// finished building its layout (dockingManager_Loaded, pad creation, initial solution
    /// restore). Tests that start immediately on agent-up raced that tail of startup and failed
    /// instantly (measured: LSP/refactoring facts failing at ~1s because their od.open-file
    /// landed mid-load). Wait for a cheap workbench-backed action to answer successfully AND
    /// stably (two consistent reads) before declaring the app testable.
    /// </summary>
    async Task WaitForWorkbenchReadyAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        var lastError = "";
        var stableReads = 0;
        string? previous = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var content = new StringContent("{\"args\":[]}", System.Text.Encoding.UTF8, "application/json");
                using var resp = await _http.PostAsync($"{BaseUrl}/api/v1/invoke/actions/od.active-view", content);
                var body = await resp.Content.ReadAsStringAsync();
                // Parse instead of substring-matching: the envelope is INDENTED JSON
                // ("success": true), so a compact-literal Contains check never fires.
                var success = false;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(body);
                    success = doc.RootElement.GetProperty("success").GetBoolean();
                }
                catch { }
                if (resp.IsSuccessStatusCode && success)
                {
                    stableReads = body == previous ? stableReads + 1 : 0;
                    previous = body;
                    if (stableReads >= 1)
                        return;
                }
                else
                {
                    lastError = body;
                    stableReads = 0;
                }
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                stableReads = 0;
            }
            await Task.Delay(250);
        }
        throw new TimeoutException(
            $"OpenDevelop workbench did not become ready within {timeout} (last od.active-view response: {lastError}). "
            + DescribeAppFailureContext());
    }

    async Task WaitForPortFreeAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (!IsPortInUse(Port))
                return;
            await Task.Delay(500);
        }
        throw new TimeoutException($"DevFlow port {Port} is already in use; refusing to connect to another process.");
    }

    internal static bool IsPortInUse(int port)
    {
        // Windows exposes the real listener table, which excludes TIME_WAIT connections. macOS
        // does not reliably provide that table, so it uses the bind probes below instead.
        if (OperatingSystem.IsWindows())
            return System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners().Any(endpoint => endpoint.Port == port);
        if (IsLoopbackPortInUse(System.Net.IPAddress.Loopback, port))
            return true;
        return System.Net.Sockets.Socket.OSSupportsIPv6
            && IsLoopbackPortInUse(System.Net.IPAddress.IPv6Loopback, port);
    }

    static bool IsLoopbackPortInUse(System.Net.IPAddress address, int port)
    {
        // BSD may allow a second SO_REUSEADDR bind over an active reusable listener. A real
        // connection detects that listener first; no application request is sent on the socket.
        using (var probe = new System.Net.Sockets.Socket(address.AddressFamily,
            System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp)) {
            try {
                probe.Connect(address, port);
                return true;
            } catch (System.Net.Sockets.SocketException ex) when (ex.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused) {
                // No listener accepted the connection; bind below also detects non-listening owners.
            } catch (System.Net.Sockets.SocketException ex) when (address.Equals(System.Net.IPAddress.IPv6Loopback)
                && ex.SocketErrorCode is System.Net.Sockets.SocketError.AddressNotAvailable
                    or System.Net.Sockets.SocketError.AddressFamilyNotSupported
                    or System.Net.Sockets.SocketError.NetworkUnreachable) {
                return false;
            } catch (System.Net.Sockets.SocketException) {
                // A reset, timeout or other uncertain network state is not evidence that the
                // port is safe to use. Fail closed instead of connecting to an unknown process.
                return true;
            }
        }
        var listener = new System.Net.Sockets.TcpListener(address, port);
        try
        {
            listener.Server.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Socket,
                System.Net.Sockets.SocketOptionName.ReuseAddress, true);
            listener.Start();
            return false;
        }
        catch (System.Net.Sockets.SocketException ex) when (ex.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse)
        {
            return true;
        }
        catch (System.Net.Sockets.SocketException ex) when (address.Equals(System.Net.IPAddress.IPv6Loopback)
            && ex.SocketErrorCode is System.Net.Sockets.SocketError.AddressNotAvailable
                or System.Net.Sockets.SocketError.AddressFamilyNotSupported
                or System.Net.Sockets.SocketError.ProtocolNotSupported)
        {
            // IPv6 can be supported by the OS but disabled on the loopback interface.
            return false;
        }
        finally { listener.Stop(); }
    }

	// od.open-solution is never a no-op app-side: it unconditionally closes the current solution
	// (force-closing views, canceling builds, saving prefs) and reloads a fresh MSBuild project
	// tree from disk, even when the requested path is already open. That full reload is expensive
	// and, across ~90 facts in this suite, mostly redundant - many consecutive facts re-open the
	// exact same fixture solution just to run another read-only query against it.
	//
	// EnsureSolutionOpenAsync lets read-only facts skip the reopen when this exact path is already
	// open. The source of truth is the app itself, not an in-memory cache: the app is queried for
	// its currently open solution path (od.solution.status), so a fact is never misled by other
	// facts that opened a different solution directly via od.open-solution (which, unlike this
	// helper, does not record anything on the test side). Correctness never depends on xUnit's
	// (unguaranteed) test execution order: whichever fact runs, if the requested path is not the
	// app's current solution, it reopens; if it is, it's safe to skip only because the caller has
	// verified the fact does not depend on a fresh reload for isolation (no dirty documents, no
	// project mutation, no leftover build/debug/test-run state from a previous fact). Facts that
	// mutate solution/project state, run builds/debug sessions/unit test runs, or otherwise rely
	// on od.open-solution's full-reset side effects as their isolation mechanism must keep calling
	// ReopenSolutionAsync (or InvokeAsync("od.open-solution", ...) directly) so they always get a
	// genuine fresh reload.

	public async Task EnsureSolutionOpenAsync(string path)
	{
		var status = await InvokeAsync("od.solution.status");
		string? current = status.TryGetProperty("path", out var p) ? p.GetString() : null;
		if (string.Equals(current, path, StringComparison.Ordinal))
			return;
		await InvokeAsync("od.open-solution", path);
	}

	public async Task<JsonElement> ReopenSolutionAsync(string path)
	{
		var result = await InvokeAsync("od.open-solution", path);
		return result;
	}

	/// <summary>
	/// Assertion message for a build that didn't come out as expected. A bare
	/// <c>Assert.Equal("Success", ...)</c> reports only "Success vs Error", which says nothing
	/// about *why* the compiler failed - reproducing it meant relaunching the app by hand and
	/// querying DevFlow (that is how the F# globalization-invariant failure, FS0193, was finally
	/// identified). This pulls the same information into the failure message: the build's own
	/// diagnostics, the Error List, and the tail of the Output pad's real build log.
	///
	/// Call it only on the failure path - each call is three extra DevFlow round trips.
	/// </summary>
	public async Task<string> DescribeBuildAsync(JsonElement buildResult)
	{
		var description = new StringBuilder();
		description.AppendLine("Build did not produce the expected result.");
		description.AppendLine("od.build-solution returned: " + buildResult);
		await AppendActionAsync(description, "Error List", "od.error-list");
		await AppendOutputPadAsync(description);
		return description.ToString();
	}

	async Task AppendActionAsync(StringBuilder description, string label, string action)
	{
		try {
			description.AppendLine(label + ": " + await InvokeAsync(action));
		} catch (Exception ex) {
			// A diagnostic helper must never replace the real assertion failure with its own.
			description.AppendLine(label + " unavailable: " + ex.Message);
		}
	}

	async Task AppendOutputPadAsync(StringBuilder description)
	{
		const int MaxOutputChars = 4000;
		try {
			var output = await InvokeAsync("od.output-text");
			var text = output.TryGetProperty("text", out var value) ? value.GetString() : output.ToString();
			text ??= string.Empty;
			description.AppendLine("Output pad (category " +
				(output.TryGetProperty("category", out var category) ? category.GetString() : "?") + "):");
			description.AppendLine(text.Length <= MaxOutputChars
				? text
				: "...(truncated)..." + text.Substring(text.Length - MaxOutputChars));
		} catch (Exception ex) {
			description.AppendLine("Output pad unavailable: " + ex.Message);
		}
	}

	// Polling loops throughout this suite were written as `while (deadline) { check; delay(fixed) }`
	// with delays picked ad hoc (100ms-1000ms). Timing data (2026-08-11 investigation,
	// doc/technotes/integration-testing.md) showed the fixed delay - not build cost or per-call
	// DevFlow latency - dominates wall-clock for polling-heavy facts: e.g.
	// UnitTestRun_StreamsResultsBeforeWholeRunCompletes spent 10s of its 36s total in actual HTTP
	// calls, the other 26s in Task.Delay between polls; DragToolboxItem_OntoDesignSurface spent 9s
	// of 50s in HTTP calls. A condition that's already true on the first or second check still pays
	// a full fixed delay before that's discovered. Exponential backoff (short first delay, doubling
	// up to a cap) fixes this without changing any test's pass/fail semantics: fast-converging
	// conditions return almost immediately; slow ones still get polled at a reasonable cadence and
	// still respect the same overall timeout as before.
	/// <summary>
	/// Linux only: watches the X input events around a native press with <c>xinput test-xi2 --root</c> (a passive XI2
	/// listener, it takes nothing away from the app). <see cref="X11EventMonitor.Stop"/> returns the button events with the
	/// window the server delivered each to (event/child), which tells a press routed elsewhere (a grab, another client's
	/// window) from one the IDE window received and lost. Elsewhere, or without xinput, it reports that instead.
	/// </summary>
	public static X11EventMonitor StartX11EventMonitor() => new();

	public sealed class X11EventMonitor : IDisposable
	{
		readonly Process? process;
		readonly StringBuilder output = new();
		readonly string? unavailable;

		internal X11EventMonitor()
		{
			if (!OperatingSystem.IsLinux()) { unavailable = "(X11 event capture is Linux only)"; return; }
			try {
				// stdbuf -oL: on a pipe xinput's stdout is block-buffered, and Stop kills it, which would lose the buffered events.
				process = Process.Start(new ProcessStartInfo("stdbuf", "-oL xinput test-xi2 --root") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
				if (process == null) { unavailable = "(xinput did not start)"; return; }
				process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
				process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine("stderr: " + e.Data); };
				process.BeginOutputReadLine();
				process.BeginErrorReadLine();
				Thread.Sleep(300); // let it select the events before the press
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) {
				unavailable = "(xinput unavailable: " + ex.Message + ")";
			}
		}

		/// <summary>Ends the capture if <see cref="Stop"/> was not reached (the press threw): the listener must not outlive it.</summary>
		public void Dispose()
		{
			try { if (process is { HasExited: false }) process.Kill(); } catch (InvalidOperationException) { }
			process?.Dispose();
		}

		/// <summary>Stops the capture; the button press/release events seen, each with its detail lines.</summary>
		public string Stop()
		{
			if (unavailable != null) return unavailable;
			Thread.Sleep(300);
			try { if (process is { HasExited: false }) process.Kill(); } catch (InvalidOperationException) { }
			process?.WaitForExit(2000);
			string text; lock (output) text = output.ToString();
			var lines = text.Split('\n');
			var picked = new List<string>();
			for (int i = 0; i < lines.Length; i++) {
				if (!lines[i].Contains("ButtonPress") && !lines[i].Contains("ButtonRelease") && !lines[i].StartsWith("stderr:")) continue;
				for (int j = i; j < Math.Min(lines.Length, i + 14) && (j == i || !lines[j].StartsWith("EVENT")); j++)
					if (j == i || lines[j].Contains("device") || lines[j].Contains("detail") || lines[j].Contains("root:") || lines[j].Contains("event:") || lines[j].Contains("windows:") || lines[j].Contains("flags"))
						picked.Add(lines[j].TrimEnd());
			}
			return picked.Count == 0
				? $"X input events during the press: no ButtonPress/ButtonRelease seen ({lines.Length} lines captured)"
				: "X input events during the press:\n" + string.Join("\n", picked.Take(60));
		}
	}

	/// <summary>
	/// The last LibreWPF input-trace lines ("ProGPU WPF input ...") of this launch's app log: which pointer events reached the
	/// window host and where one was dropped (modal scope, popup, activation hook, no route). Empty unless the test process
	/// ran with PROGPU_WPF_TRACE_INPUT=1, which the fixture forwards to the app.
	/// </summary>
	public string InputTraceTail(int lines = 40)
	{
		if (Environment.GetEnvironmentVariable("PROGPU_WPF_TRACE_INPUT") is not ("1" or "true"))
			return "(LibreWPF input trace off: set PROGPU_WPF_TRACE_INPUT=1)";
		try {
			if (_appLogPath == null || !File.Exists(_appLogPath)) return "(no app log)";
			using var stream = new FileStream(_appLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
			using var reader = new StreamReader(stream);
			var trace = new Queue<string>();
			string? line;
			while ((line = reader.ReadLine()) != null) {
				if (!line.Contains("ProGPU WPF input", StringComparison.Ordinal)) continue;
				trace.Enqueue(line);
				if (trace.Count > lines) trace.Dequeue();
			}
			return trace.Count == 0 ? "(no LibreWPF input-trace lines: the press never reached the window host, or this LibreWPF predates the trace)"
				: "LibreWPF input trace (last " + trace.Count + "):\n" + string.Join("\n", trace);
		} catch (Exception ex) {
			return "(input trace unreadable: " + ex.Message + ")";
		}
	}

	/// <summary>
	/// Linux only: where the X pointer is, which window is under it and the X window stack, for a native press that never
	/// reached the main window. Needs xdotool and xwininfo (x11-utils), which the CI display prerequisites install;
	/// elsewhere, or without them, it says so instead of failing.
	/// </summary>
	public static string X11PointerDiagnostics()
	{
		if (!OperatingSystem.IsLinux()) return "(X11 pointer diagnostics are Linux only)";
		static string Run(string file, string arguments, int maxLines)
		{
			try {
				using var process = Process.Start(new ProcessStartInfo(file, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
				if (process == null) return $"({file} did not start)";
				var output = process.StandardOutput.ReadToEndAsync();
				_ = process.StandardError.ReadToEndAsync(); // drained so a chatty tool cannot block on a full pipe
				if (!process.WaitForExit(5000)) { try { process.Kill(); } catch (InvalidOperationException) { } return $"({file} timed out)"; }
				var lines = output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries);
				return string.Join("\n", lines.Take(maxLines)) + (lines.Length > maxLines ? $"\n... {lines.Length - maxLines} more lines" : "");
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) {
				return $"({file} unavailable: {ex.Message})";
			}
		}
		var location = Run("xdotool", "getmouselocation --shell", 10);
		var window = System.Text.RegularExpressions.Regex.Match(location, @"WINDOW=(\d+)").Groups[1].Value;
		var under = window.Length > 0 ? Run("xdotool", $"getwindowname {window}", 2) + " pid " + Run("xdotool", $"getwindowpid {window}", 2) + "\n" + Run("xwininfo", $"-id {window}", 20) : "";
		return "X pointer: " + location.Replace('\n', ' ') + "\nWindow under the pointer: " + under + "\nX window tree:\n" + Run("xwininfo", "-root -tree", 60);
	}

	public static async Task<bool> PollUntilAsync(
		Func<Task<bool>> condition,
		TimeSpan timeout,
		int initialDelayMs = 50,
		int maxDelayMs = 1000)
	{
		var deadline = DateTime.UtcNow + timeout;
		int delayMs = initialDelayMs;
		while (true)
		{
			if (await condition())
				return true;
			if (DateTime.UtcNow >= deadline)
				return false;
			await Task.Delay(Math.Min(delayMs, maxDelayMs));
			delayMs = Math.Min(delayMs * 2, maxDelayMs);
		}
	}

	/// <summary>Runs <c>od.forms-designer.undo</c> or <c>od.forms-designer.redo</c> and waits for it to take effect.
	/// Saving a form leaves its source tab active, and the action switches back to the designer tab, which
	/// reloads; the command does nothing until the reload has finished, and the action then reports
	/// <c>success: false</c> (it used to report success for a history step that never happened). The last
	/// result is returned if it never runs, so a caller asserting <c>success</c> fails with the reason.</summary>
	public async Task<JsonElement> InvokeFormsHistoryAsync(string action, TimeSpan? timeout = null)
	{
		var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
		while (true) {
			var result = await InvokeAsync(action);
			if (result.GetProperty("success").GetBoolean() || DateTime.UtcNow >= deadline)
				return result;
			await Task.Delay(500);
		}
	}

	/// <summary>Hides the hosted ILSpy panes a test opened. They are dock panes, not legacy pads, and on a shared
	/// instance they keep squeezing the document area for every later test. Never initializes ILSpy itself.</summary>
	public async Task HideIlSpyPanesAsync()
	{
		try { await InvokeAsync("od.ilspy.hide-all-panes"); } catch (Exception) { }
	}

	/// <summary>
	/// Gives the editor the whole window for a test that aims at editor lines: maximizes the main window and hides the tool
	/// panes. The CI runners have a 1024x768 screen, where the default layout left the editor 390x392 and a line of the test
	/// program below its bottom edge. Disposing shows the panes again, so the layout a debug session saves keeps them; call
	/// it after a debug session has started, whose layout switch would show them again.
	/// </summary>
	public async Task<IAsyncDisposable> GiveTheEditorTheWindowAsync()
	{
		var maximized = await InvokeAsync("od.window.maximize");
		if (!maximized.GetProperty("success").GetBoolean())
			throw new InvalidOperationException("The main window could not be maximized: " + maximized);
		// Floating ones too: on the Windows runner a floating tool window sat over the Icon Bar and took the click.
		var hidden = await InvokeAsync("od.layout.hide-tool-panes", true);
		var panes = string.Join(",", hidden.GetProperty("hidden").EnumerateArray().Select(pane => pane.GetString()));
		return new ToolPanesShownAgain(this, panes);
	}

	sealed class ToolPanesShownAgain(OpenDevelopAppFixture app, string panes) : IAsyncDisposable
	{
		public async ValueTask DisposeAsync()
		{
			if (panes.Length > 0)
				await app.InvokeAsync("od.layout.show-tool-panes", panes);
		}
	}

	public async Task<JsonElement> InvokeAsync(string action, params object[] args)
	{
		var sw = Stopwatch.StartNew();
		try
		{
			return await InvokeAsyncCore(action, args);
		}
		finally
		{
			RecordTiming(action, sw.ElapsedMilliseconds);
		}
	}

	async Task<JsonElement> InvokeAsyncCore(string action, object[] args)
	{
		var body = JsonSerializer.Serialize(new { args });
		using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
		HttpResponseMessage resp;
		try
		{
			resp = await _http.PostAsync($"{BaseUrl}/api/v1/invoke/actions/{action}", content);
		}
		catch (Exception ex)
		{
			// The request timed out while the process lives: its UI thread is stuck, and only its stacks say where.
			var hang = ex is OperationCanceledException && _app is { HasExited: false } app ? "\n" + await HangReport.CaptureAsync(app.Id, ResolveLogDirectory()) : "";
			throw new InvalidOperationException($"Action '{action}' request failed. {DescribeAppFailureContext()}{hang}\nRecent app output:\n{GetRecentAppOutput()}", ex);
		}
		using (resp)
		{
			if (!resp.IsSuccessStatusCode)
			{
				var err = await resp.Content.ReadAsStringAsync();
				throw new InvalidOperationException($"Action '{action}' failed ({(int)resp.StatusCode}): {err}\n{DescribeAppFailureContext()}\nRecent app output:\n{GetRecentAppOutput()}");
			}
			var envelope = await resp.Content.ReadFromJsonAsync<JsonElement>();
			var raw = envelope.TryGetProperty("returnValue", out var rv) ? rv.GetString() : null;
			if (string.IsNullOrEmpty(raw))
				throw new InvalidOperationException($"Action '{action}' returned no value: {envelope}\nRecent app output:\n{GetRecentAppOutput()}");
			return JsonDocument.Parse(raw).RootElement.Clone();
		}
	}

	// Ad-hoc timing instrumentation (doc/technotes/integration-testing.md investigation, 2026-08-11):
	// appends one CSV line per od.* HTTP round-trip so a representative slice of tests can be run
	// and the actual per-action time distribution inspected afterward, instead of guessing from
	// total suite wall-clock. Test name comes from xUnit's ambient TestContext so lines can be
	// grouped per-[Fact] without threading a label through every InvokeAsync call site. Remove this
	// (and the TIMING_LOG_PATH env var / _timingLock field) once the investigation concludes.
	static readonly object _timingLock = new();
	static void RecordTiming(string action, long elapsedMs)
	{
		var path = Environment.GetEnvironmentVariable("OD_TEST_TIMING_LOG");
		if (string.IsNullOrEmpty(path))
			return;
		var testName = TestContext.Current?.Test?.TestDisplayName ?? "?";
		var line = $"{DateTime.UtcNow:O},{testName},{action},{elapsedMs}{Environment.NewLine}";
		lock (_timingLock)
		{
			File.AppendAllText(path, line);
		}
	}

    public async Task<JsonElement> GetStatusAsync()
    {
        using var resp = await _http.GetAsync($"{BaseUrl}/api/v1/agent/status");
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    // System.Text.Json's default MaxDepth (64) is too shallow for a full WPF visual tree - real
    // windows nest well past that (panels within panels within docking containers etc.), so the
    // default-options read threw "The maximum configured depth of 64 has been exceeded" on a real
    // window instead of returning the tree.
    static readonly JsonSerializerOptions DeepJsonOptions = new() { MaxDepth = 256 };

    public async Task<JsonElement> GetUITreeAsync()
    {
        using var resp = await _http.GetAsync($"{BaseUrl}/api/v1/ui/tree");
        resp.EnsureSuccessStatusCode();
        var tree = await resp.Content.ReadFromJsonAsync<JsonElement>(DeepJsonOptions);
        // DevFlow 0.2.8 emits its top-level windows directly as an array; older agents use
        // { elements: [...] }. Keep the fixture contract stable for tests which inspect windows.
        if (tree.ValueKind != JsonValueKind.Array)
            return tree;
		using var normalized = JsonDocument.Parse("{\"elements\":" + tree.GetRawText() + "}", new JsonDocumentOptions { MaxDepth = 256 });
        return normalized.RootElement.Clone();
    }

    // Tap by UI-tree element id. On macOS (DevFlow 0.2.7+) this is a real OS click at the element's
    // centre - CheckBoxes toggle, Commands run, disabled buttons do nothing - so the app must be the
    // active one first (call od.activate: OD_TEST_MODE never activates it, and an inactive app
    // spends the first click on activating itself). On Windows it is the native tap as before.
    public async Task TapAsync(string elementId)
    {
        using var content = new StringContent(JsonSerializer.Serialize(new { id = elementId }), System.Text.Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{BaseUrl}/api/v1/ui/actions/tap", content);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode || !JsonDocument.Parse(body).RootElement.GetProperty("success").GetBoolean())
            throw new InvalidOperationException($"ui/tap {elementId} failed ({(int)resp.StatusCode}): {body}");
    }

    // Synthetic pointer input (real OS-level input via cliclick, per src/Libraries/AvalonDock/
    // source/DevFlowIntegrationTests/DevFlowClient.cs's identical PressAsync/DragMoveAsync/
    // ReleaseAsync) - screen coordinates, not app-relative. Callers get the coordinates from a
    // DevFlow action that computes real on-screen bounds for the element being pressed/dragged
    // onto (e.g. od.wpf-designer.toolbox.query-item-bounds), never hardcoded.

    /// <summary>
    /// Whether od.activate actually put the window in front, per the reporting platform.
    ///
    /// "foregrounded" is verified on Windows (GetForegroundWindow() == hwnd after the
    /// SetForegroundWindow dance) and on macOS (NSRunningApplication.isActive after activating the
    /// application): CGEventPost goes to the frontmost application, so a window that is only
    /// natively focused while another application is in front receives no pointer events, and a
    /// test accepting that failed later with zero recorded mouse-downs instead of here. Only Linux,
    /// where od.activate cannot verify the foreground, falls back to "nativeFocused" (the real
    /// GLFW/Silk window's Focus()/TopMost).
    /// </summary>
    static bool IsForegrounded(JsonElement activation)
    {
        if (activation.TryGetProperty("foregrounded", out var foreground)
            && foreground.ValueKind == JsonValueKind.True)
            return true;
        return OperatingSystem.IsLinux()
            && activation.TryGetProperty("nativeFocused", out var native)
            && native.ValueKind == JsonValueKind.True;
    }

    async Task EnsureForegroundForPointerInputAsync()
    {
        JsonElement activation = default;
        var foregrounded = false;
        for (var attempt = 0; attempt < 3 && !foregrounded; attempt++)
        {
            activation = await InvokeAsync("od.activate");
            foregrounded = IsForegrounded(activation);
            if (!foregrounded)
                await Task.Delay(100);
        }
        if (!foregrounded)
            throw new InvalidOperationException("OpenDevelop could not be brought to the OS foreground before pointer input: " + activation);
    }

    public async Task<JsonElement> PressPointerAsync(double x, double y, bool ensureForeground = true, string button = null)
    {
        // The click begins a real OS gesture. Bring the native OpenDevelop window to the actual
        // foreground immediately before it, rather than relying on a designer test having
        // activated it earlier (other windows/processes may have stolen focus while it waited).
        if (ensureForeground)
        {
            JsonElement activation = default;
            var foregrounded = false;
            for (var attempt = 0; attempt < 3 && !foregrounded; attempt++)
            {
                activation = await InvokeAsync("od.activate");
                foregrounded = IsForegrounded(activation);
                if (!foregrounded)
                    await Task.Delay(100);
            }
            if (!foregrounded)
                throw new InvalidOperationException("OpenDevelop could not be brought to the OS foreground before pointer input: " + activation);
        }
        return await PostPointActionAsync("press", x, y, button);
    }
    public Task<JsonElement> MovePointerAsync(double x, double y) => PostPointActionAsync("move", x, y);
    public Task<JsonElement> DragMovePointerAsync(double x, double y) => PostPointActionAsync("drag-move", x, y);
    public Task<JsonElement> ReleasePointerAsync(double x, double y, string button = null) => PostPointActionAsync("release", x, y, button);

    /// <summary>Holds a real OS key across later native pointer actions (for example Ctrl-click
    /// and Ctrl-drag), rather than sending an element-scoped semantic key event.</summary>
    public async Task<JsonElement> KeyDownAsync(string key, bool ensureForeground = true)
    {
        if (ensureForeground)
            await EnsureForegroundForPointerInputAsync();
        return await PostKeyActionAsync("keydown", key);
    }

    /// <summary>Releases a key previously held by <see cref="KeyDownAsync"/>.</summary>
    public Task<JsonElement> KeyUpAsync(string key) => PostKeyActionAsync("keyup", key);

    /// <summary>The application's current keyboard input source id (DevFlow
    /// /api/v1/ui/input-source): a Pinyin/IME source composes real keys into its characters, so a
    /// typing test must be on a plain layout.</summary>
    public async Task<JsonElement> GetInputSourceAsync()
    {
        using var resp = await _http.GetAsync($"{BaseUrl}/api/v1/ui/input-source");
        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"ui/input-source failed ({(int)resp.StatusCode}): {err}\n{DescribeAppFailureContext()}\nRecent app output:\n{GetRecentAppOutput()}");
        }
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Selects an input source in the application process; returns { ok, current, error }.</summary>
    public async Task<JsonElement> SelectInputSourceAsync(string id)
    {
        var body = JsonSerializer.Serialize(new { id });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{BaseUrl}/api/v1/ui/input-source", content);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"ui/input-source failed ({(int)resp.StatusCode}): {err}\n{DescribeAppFailureContext()}\nRecent app output:\n{GetRecentAppOutput()}");
        }
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Delivers the move/release half of a decomposed native drag with evenly-spaced
    /// points. Callers deliberately keep the press, geometry lookup, retry policy and post-drag
    /// assertions local to their designer-specific test.</summary>
    public async Task DragPointerInStepsAsync(double fromX, double fromY, double toX, double toY,
        int steps = 6, int stepDelayMs = 80)
    {
        for (var step = 1; step <= steps; step++)
        {
            var t = step / (double)steps;
            var moved = await DragMovePointerAsync(fromX + (toX - fromX) * t, fromY + (toY - fromY) * t);
            if (!moved.GetProperty("ok").GetBoolean())
                throw new InvalidOperationException("ui/actions/drag-move failed: " + moved);
            await Task.Delay(stepDelayMs);
        }
        var released = await ReleasePointerAsync(toX, toY);
        if (!released.GetProperty("ok").GetBoolean())
            throw new InvalidOperationException("ui/actions/release failed: " + released);
    }

    /// <summary>Checks the common surface-geometry protocol invariant used by every visual
    /// designer: selection encloses the selected element and the resize handle is its bottom
    /// right corner. Geometry actions remain backend-specific; their JSON contract is not.</summary>
    public static void AssertSurfaceGeometryConsistent(JsonElement geometry, string label)
    {
        static (double x, double y, double width, double height) Bounds(JsonElement value, string name)
            => (value.GetProperty(name).GetProperty("x").GetDouble(),
                value.GetProperty(name).GetProperty("y").GetDouble(),
                value.GetProperty(name).GetProperty("width").GetDouble(),
                value.GetProperty(name).GetProperty("height").GetDouble());

        var element = Bounds(geometry, "element");
        var selection = Bounds(geometry, "selection");
        var handleX = geometry.GetProperty("handle").GetProperty("x").GetDouble();
        var handleY = geometry.GetProperty("handle").GetProperty("y").GetDouble();
        Assert.True(element.width > 0 && element.height > 0, label + ": selected element has zero size: " + geometry);
        Assert.True(Math.Abs(selection.x - element.x) <= 1 && Math.Abs(selection.y - element.y) <= 1
            && Math.Abs(selection.width - element.width) <= 1 && Math.Abs(selection.height - element.height) <= 1,
            label + ": selection outline drifted from rendered element.\nelement=" + element + "\nselection=" + selection + "\n" + geometry);
        Assert.True(Math.Abs(handleX - (element.x + element.width)) <= 2 && Math.Abs(handleY - (element.y + element.height)) <= 2,
            label + ": resize handle not at element bottom-right.\nelement=" + element + "\nhandle=(" + handleX + "," + handleY + ")\n" + geometry);
    }

    public async Task<JsonElement> DragPointerAsync(double fromX, double fromY, double toX, double toY, int steps = 6)
    {
        // Unlike PressPointerAsync, this endpoint contains the whole native gesture in one
        // request.  It still needs the same immediate foreground check: an earlier activation
        // can be invalidated while the caller obtains fresh source/target geometry.
        await EnsureForegroundForPointerInputAsync();
        var body = JsonSerializer.Serialize(new { global = true, fromX, fromY, toX, toY, steps });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{BaseUrl}/api/v1/ui/actions/drag", content);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"ui/actions/drag failed ({(int)resp.StatusCode}): {await resp.Content.ReadAsStringAsync()}");
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    public async Task<JsonElement> ClickPointerAsync(double x, double y, int clickCount = 1, bool ensureForeground = true)
    {
        JsonElement activation = default;
        var foregrounded = !ensureForeground;
        for (var attempt = 0; attempt < 3 && !foregrounded; attempt++)
        {
            activation = await InvokeAsync("od.activate");
            foregrounded = IsForegrounded(activation);
            if (!foregrounded)
                await Task.Delay(100);
        }
        if (!foregrounded)
            throw new InvalidOperationException("OpenDevelop could not be brought to the OS foreground before pointer input: " + activation);

        var body = JsonSerializer.Serialize(new { x, y, global = true, clickCount });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{BaseUrl}/api/v1/ui/actions/click", content);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"ui/actions/click failed ({(int)resp.StatusCode}): {err}\n{DescribeAppFailureContext()}\nRecent app output:\n{GetRecentAppOutput()}");
        }
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    async Task<JsonElement> PostPointActionAsync(string action, double x, double y, string button = null)
    {
        // The DevFlow press/move/release endpoints feed the Windows native-input pump. Its
        // default coordinate contract is the screen-space PointToScreen values returned by the
        // designer queries above. In contrast, the one-shot drag endpoint accepts a separate
        // global flag; adding that flag to this protocol prevents the embedded Forms HWND from
        // receiving the mouse messages.
        var body = button == null ? JsonSerializer.Serialize(new { x, y }) : JsonSerializer.Serialize(new { x, y, button });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{BaseUrl}/api/v1/ui/actions/{action}", content);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"ui/actions/{action} failed ({(int)resp.StatusCode}): {err}\n{DescribeAppFailureContext()}\nRecent app output:\n{GetRecentAppOutput()}");
        }
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    async Task<JsonElement> PostKeyActionAsync(string action, string key)
    {
        var body = JsonSerializer.Serialize(new { key });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{BaseUrl}/api/v1/ui/actions/{action}", content);
        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"ui/actions/{action} failed ({(int)resp.StatusCode}): {err}\n{DescribeAppFailureContext()}\nRecent app output:\n{GetRecentAppOutput()}");
        }
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    internal static string LocateOpenDevelopProject()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "src", "Main", "SharpDevelop", "SharpDevelop.csproj");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate src/Main/SharpDevelop/SharpDevelop.csproj by walking up from " + AppContext.BaseDirectory);
    }

    static string? ResolveInstalledOpenDevelop()
    {
        var configured = Environment.GetEnvironmentVariable("OPENDEVELOP_APP_PATH");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!File.Exists(configured))
                throw new FileNotFoundException("OPENDEVELOP_APP_PATH does not point to an executable OpenDevelop binary.", configured);
            return configured;
        }

        // Tests must always use the Debug build via `dotnet run`, not the installed app.
        // The installed app may lack latest DevFlow actions/code. To test the installed app,
        // set OPENDEVELOP_APP_PATH=/Applications/OpenDevelop.app/Contents/MacOS/OpenDevelop.
        return null;
    }

    static string LocateFixtureProject()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "SampleTestProject", "SampleTestProject.csproj");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/SampleTestProject/SampleTestProject.csproj by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateSolutionExplorerFixture()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "SolutionExplorerFixture", "SolutionExplorerFixture.sln");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/SolutionExplorerFixture/SolutionExplorerFixture.sln by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateSlnxFixture()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "SlnxFixture", "SlnxFixture.slnx");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/SlnxFixture/SlnxFixture.slnx by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateDebugTestProject()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "DebugTestApp", "DebugTestApp.csproj");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/DebugTestApp/DebugTestApp.csproj by walking up from " + AppContext.BaseDirectory);
    }

	static string LocateFixtureFile(string fixture, string file)
	{
		var dir = AppContext.BaseDirectory;
		while (dir is not null)
		{
			var candidate = Path.Combine(dir, "tests", "fixtures", fixture, file);
			if (File.Exists(candidate)) return candidate;
			dir = Path.GetDirectoryName(dir);
		}
		throw new FileNotFoundException($"Could not locate tests/fixtures/{fixture}/{file} by walking up from " + AppContext.BaseDirectory);
	}

	static string LocateWpfHotReloadFixture()
	{
		var dir = AppContext.BaseDirectory;
		while (dir is not null)
		{
			var candidate = Path.Combine(dir, "tests", "fixtures", "WpfHotReloadFixture", "WpfHotReloadFixture.slnx");
			if (File.Exists(candidate)) return candidate;
			dir = Path.GetDirectoryName(dir);
		}
		throw new FileNotFoundException("Could not locate tests/fixtures/WpfHotReloadFixture/WpfHotReloadFixture.slnx by walking up from " + AppContext.BaseDirectory);
	}

	static string LocateAspNetCoreSampleSolution()
	{
		var dir = AppContext.BaseDirectory;
		while (dir is not null)
		{
			var candidate = Path.Combine(dir, "src", "Samples", "AspNetCoreSample", "AspNetCoreSample.sln");
			if (File.Exists(candidate)) return candidate;
			dir = Path.GetDirectoryName(dir);
		}
		throw new FileNotFoundException("Could not locate src/Samples/AspNetCoreSample/AspNetCoreSample.sln by walking up from " + AppContext.BaseDirectory);
	}

    static string LocateRuntimeUpgradeTemplate()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "RuntimeUpgradeApp");
            if (File.Exists(Path.Combine(candidate, "RuntimeUpgradeApp.csproj"))) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/RuntimeUpgradeApp/RuntimeUpgradeApp.csproj by walking up from " + AppContext.BaseDirectory);
    }


    static string LocateNuGetFixtureTemplate()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "NuGetFixture");
            if (File.Exists(Path.Combine(candidate, "NuGetFixture.sln"))) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/NuGetFixture/NuGetFixture.sln by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateFSharpFixture()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "FSharpFixture", "FSharpFixture.sln");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/FSharpFixture/FSharpFixture.sln by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateVBFixture()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "VBFixture", "VBFixture.sln");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/VBFixture/VBFixture.sln by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateVbWinFormsSample()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "VbWinFormsFixture", "VbWinFormsFixture.sln");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/VbWinFormsFixture/VbWinFormsFixture.sln by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateLocalNuGetFeed()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "LocalNuGetFeed");
            if (File.Exists(Path.Combine(candidate, "OpenDevelop.TestPackage.1.0.0.nupkg"))) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/LocalNuGetFeed/OpenDevelop.TestPackage.1.0.0.nupkg by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateWpfSampleSolution()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "WpfHotReloadFixture", "WpfHotReloadFixture.slnx");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/WpfHotReloadFixture/WpfHotReloadFixture.slnx by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateSample(string relativePath)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, relativePath);
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException("Could not locate " + relativePath + " by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateLibreWpfSampleSolution()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "WpfDesignerFixture", "Libre", "LibreWpfSample.slnx");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/WpfDesignerFixture/Libre/LibreWpfSample.slnx by walking up from " + AppContext.BaseDirectory);
    }

    static string LocateWinFormsSampleSolution()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "src", "Samples", "WinFormsSample", "WinFormsSample.sln");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate src/Samples/WinFormsSample/WinFormsSample.sln by walking up from " + AppContext.BaseDirectory);
    }

    // The real WPF-Samples checkout (microsoft/WPF-Samples) is optional. Order: explicit
    // OD_WPF_GALLERY_ROOT (pointing directly at the "Sample Applications/WPFGallery" folder), then
    // a sibling "WPF-Samples" directory at any ancestor of the test binary (the usual layout is
    // <repos>/WPF-Samples next to <repos>/wpf-tools/OpenDevelop).
    static string? TryLocateWpfGalleryRoot()
    {
        const string RelativeGalleryProject = "WPFGallery.csproj";
        var relativeGalleryDir = Path.Combine("Sample Applications", "WPFGallery");

        var configured = Environment.GetEnvironmentVariable("OD_WPF_GALLERY_ROOT");
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(Path.Combine(configured, RelativeGalleryProject)) ? configured : null;

        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "WPF-Samples", relativeGalleryDir);
            if (File.Exists(Path.Combine(candidate, RelativeGalleryProject))) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    static string LocateMicrosoftWpfSampleSolution()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "WpfDesignerFixture", "Microsoft", "MicrosoftWpfSample.slnx");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException("Could not locate tests/fixtures/WpfDesignerFixture/Microsoft/MicrosoftWpfSample.slnx");
    }

    static string LocateXmlFixtureFile()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "tests", "fixtures", "SampleTestProject", "Sample.xml");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        throw new FileNotFoundException(
            "Could not locate tests/fixtures/SampleTestProject/Sample.xml by walking up from " + AppContext.BaseDirectory);
    }

    internal static string ResolveDotNetHost()
    {
        var envHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(envHost) && File.Exists(envHost) && DotNetHostResolvesSdk(envHost))
            return envHost;

        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "..", "librewpf", ".dotnet", "dotnet");
            candidate = Path.GetFullPath(candidate);
            if (File.Exists(candidate) && DotNetHostResolvesSdk(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }

        // ConfigureDotNetEnvironment needs a concrete host path in order to derive DOTNET_ROOT
        // and the SDK/MSBuild folders for the child IDE. On Windows a bare "dotnet" falls back
        // to PATH successfully when launching, but File.Exists("dotnet") is false, so the
        // environment setup used to silently no-op and SDK-style WinUI fixtures could not load.
        var systemHost = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "dotnet",
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        if (File.Exists(systemHost) && DotNetHostResolvesSdk(systemHost))
            return systemHost;

        return "dotnet";
    }

    // A dotnet host found on disk (e.g. a sibling "librewpf" checkout's bundled runtime) can carry
    // an SDK version that doesn't satisfy this repo's global.json (rollForward doesn't cross major
    // versions) - in that case "dotnet run" fails instantly with a "compatible SDK not found"
    // error, but StartAsync only ever finds out indirectly, by timing out 120s later waiting for a
    // DevFlow agent that never started. Validate the candidate actually resolves an SDK for this
    // repo before preferring it over the plain "dotnet" already on PATH.
    static bool DotNetHostResolvesSdk(string dotnetPath)
    {
        try
        {
            var psi = new ProcessStartInfo(dotnetPath, "--version")
            {
                WorkingDirectory = FindRepoRoot(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(psi);
            if (process is null)
                return false;
            if (!process.WaitForExit(10000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "global.json"))) return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return AppContext.BaseDirectory;
    }

	static void ConfigureDotNetEnvironment(ProcessStartInfo psi)
    {
        var dotnet = ResolveDotNetHost();
        if (!File.Exists(dotnet))
            return;

        var dotnetRoot = Path.GetDirectoryName(dotnet)!;

        // Homebrew's formula layout splits the package: the "dotnet" binary resolves into
        // <Cellar>/<version>/bin/dotnet, but the actual SDK/runtime tree (with "sdk/", "shared/",
        // etc.) lives in the sibling <Cellar>/<version>/libexec. Using dotnetRoot ("bin") directly
        // means sdkRoot below never exists, so this whole method used to silently no-op past that
        // point - including never setting MSBuildEnableWorkloadResolver=false (see comment below),
        // which let early-run solution loads hit the exact MSB4236
        // "WorkloadAutoImportPropsLocator SDK not found" project-load failure this env var exists
        // to avoid. Same fix as DotNetSdkService.ResolvePathDotnetRoot() in the main app.
        var sdkRoot = Path.Combine(dotnetRoot, "sdk");
        if (!Directory.Exists(sdkRoot)) {
            var siblingLibexec = Path.Combine(Path.GetDirectoryName(dotnetRoot) ?? "", "libexec");
            if (Directory.Exists(Path.Combine(siblingLibexec, "sdk")))
                dotnetRoot = siblingLibexec;
        }
        psi.Environment["DOTNET_ROOT"] = dotnetRoot;
        psi.Environment["DOTNET_HOST_PATH"] = dotnet;

        sdkRoot = Path.Combine(dotnetRoot, "sdk");
        if (!Directory.Exists(sdkRoot))
            return;

        // Highest *stable* SDK by numeric version. Ordinal name order puts "8.0.418" after
        // "10.0.401" and "11.0.100-rc.1" ('8' > '1'), which pointed the child's MSBuild paths at
        // SDK 8 and made "dotnet run" fail with a missing ComputeRunArguments target.
        var sdkDir = Directory.GetDirectories(sdkRoot)
            .Select(d => (Dir: d, Name: Path.GetFileName(d)))
            .Where(s => !s.Name.Contains('-') && Version.TryParse(s.Name, out _))
            .OrderBy(s => Version.Parse(s.Name))
            .Select(s => s.Dir)
            .LastOrDefault();
        if (sdkDir == null)
            return;

        psi.Environment["MSBuildSDKsPath"] = Path.Combine(sdkDir, "Sdks");
        psi.Environment["MSBuildExtensionsPath"] = sdkDir;
        psi.Environment["MSBuildToolsPath"] = sdkDir;
        psi.Environment["MSBuildToolsVersion"] = "Current";
        psi.Environment["MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET"] = Path.Combine(sdkDir, "SdkResolvers");
        psi.Environment["MSBUILD_NUGET_PATH"] = sdkDir;

        // The bundled preview SDK's workload manifest/resolver setup only works through the
        // `dotnet` CLI muxer (which has its own workload resolution baked in); SharpDevelop's
        // in-process MSBuild hosting (Microsoft.Build.Execution, used to evaluate opened
        // projects) doesn't get that and intermittently fails project loads with
        // "ProjectLoadException: The SDK 'Microsoft.NET.SDK.WorkloadAutoImportPropsLocator'
        // specified could not be found." Not needed for plain console/class-library projects.
        psi.Environment["MSBuildEnableWorkloadResolver"] = "false";
	}

	void AppendAppOutput(string stream, string? line)
	{
		if (line == null)
			return;
		lock (_outputLock)
		{
			_appOutput.Append('[').Append(stream).Append("] ").AppendLine(line);
			if (_appOutput.Length > 100_000)
				_appOutput.Remove(0, _appOutput.Length - 100_000);
			if (_appLogPath != null)
			{
				try { File.AppendAllText(_appLogPath, $"[{stream}] {line}{Environment.NewLine}"); }
				catch { /* Best-effort - see AppLogPath. */ }
			}
		}
	}

	// Whether the app process is gone, and if so how it died - the distinction the fixture used to
	// lose entirely. On macOS a SIGABRT surfaces as exit code 134, and a .NET fatal stack overflow
	// aborts the same way; the code alone narrows a "silent startup death" to a signal kill vs a
	// clean managed exit vs a still-running-but-unresponsive agent.
	string DescribeAppProcess()
	{
		var app = _app;
		if (app == null)
			return "AppProcess=none";
		try
		{
			if (!app.HasExited)
				return $"AppProcess=running pid={app.Id}";
			var code = app.ExitCode;
			var signal = code > 128 ? $" (signal {code - 128})" : "";
			return $"AppProcess=exited pid={app.Id} exitCode={code}{signal}";
		}
		catch (Exception ex)
		{
			return $"AppProcess=unknown ({ex.GetType().Name})";
		}
	}

	// macOS writes a .ips crash report per abnormal termination. Surfacing the paths of reports
	// written since this launch turns "the app vanished with no output" into a concrete artifact -
	// for a stack overflow the report's repeating frame names name the offending call site, which is
	// the only way to identify it (managed handlers never run).
	string DescribeRecentCrashReports()
	{
		try
		{
			var dir = Path.Combine(
				Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
				"Library", "Logs", "DiagnosticReports");
			if (!Directory.Exists(dir))
				return "";
			var since = _appStartedUtc.AddSeconds(-5);
			var hits = Directory.EnumerateFiles(dir, "*.ips")
				.Select(f => new FileInfo(f))
				.Where(f => f.LastWriteTimeUtc >= since)
				.Where(f => f.Name.StartsWith("OpenDevelop", StringComparison.OrdinalIgnoreCase)
					|| f.Name.StartsWith("SharpDevelop", StringComparison.OrdinalIgnoreCase)
					|| f.Name.StartsWith("dotnet", StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(f => f.LastWriteTimeUtc)
				.Take(3)
				.Select(f => f.FullName)
				.ToList();
			return hits.Count == 0 ? "" : $"\nCrash reports since launch:\n  {string.Join("\n  ", hits)}";
		}
		catch
		{
			return "";
		}
	}

	// One string carrying every out-of-band diagnostic: how the process is doing, where its full
	// log is, and any crash report it left behind. Attached to every failure path that previously
	// reported only the truncated in-memory output.
	string DescribeAppFailureContext()
	{
		var log = _appLogPath == null ? "" : $"\nApp log: {_appLogPath}";
		return $"{DescribeAppProcess()}{log}{DescribeRecentCrashReports()}";
	}

	string GetRecentAppOutput()
	{
		lock (_outputLock)
		{
			return _appOutput.ToString();
		}
	}
}

/// <summary>
/// What an IDE that stopped answering is doing: the managed stack of every thread (dotnet-stack) and the processes
/// running beside it, written to one log file that CI uploads. Kept in this file because the external add-in suites
/// link it by name.
/// </summary>
static class HangReport
{
	const int MaxReports = 3;
	static int reports;

	/// <summary>Writes the report and returns a summary with the UI thread's stack. Never throws.</summary>
	public static async Task<string> CaptureAsync(int processId, string directory)
	{
		if (Interlocked.Increment(ref reports) > MaxReports)
			return "Hang report: skipped, this run already wrote " + MaxReports + ".";
		try
		{
			var processes = OperatingSystem.IsWindows()
				? await RunAsync("powershell", "-NoProfile", "-Command",
					"Get-CimInstance Win32_Process | Sort-Object CreationDate | ForEach-Object { '{0,7} {1,7} {2:HH:mm:ss.fff} {3} {4}' -f $_.ProcessId, $_.ParentProcessId, $_.CreationDate, $_.Name, $_.CommandLine }")
				: await RunAsync("ps", "-axo", "pid,ppid,etime,command");
			processId = FindIde(processes, processId);
			var tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools",
				OperatingSystem.IsWindows() ? "dotnet-stack.exe" : "dotnet-stack");
			var stacks = File.Exists(tool)
				? await RunAsync(tool, "report", "--process-id", processId.ToString(System.Globalization.CultureInfo.InvariantCulture))
				: $"No stacks: {tool} is missing (dotnet tool install --global dotnet-stack).";
			var path = Path.Combine(directory, $"od-hang-{DateTime.UtcNow:yyyyMMdd-HHmmss}-pid{processId}.log");
			await File.WriteAllTextAsync(path, $"IDE process {processId}, {DateTime.UtcNow:O}\n\n== processes ==\n{processes}\n== stacks ==\n{stacks}\n");
			return $"Hang report: {path}\nUI thread:\n{FindUiThread(stacks)}";
		}
		catch (Exception ex)
		{
			return "Hang report failed: " + ex.Message;
		}
	}

	// The test may have started "dotnet run", which starts the IDE as a child and only waits for it.
	internal static int FindIde(string processes, int started)
	{
		var lines = processes.ReplaceLineEndings("\n").Split('\n')
			.Select(line => Regex.Match(line, @"^\s*(?<id>\d+)\s+(?<parent>\d+)\s+(?<command>.*)$")).Where(match => match.Success).ToArray();
		var own = lines.FirstOrDefault(line => line.Groups["id"].Value == started.ToString(System.Globalization.CultureInfo.InvariantCulture));
		if (own == null || !Regex.IsMatch(own.Groups["command"].Value, @"dotnet(\.exe)?""?\s+run\s"))
			return started;
		var ide = lines.FirstOrDefault(line => line.Groups["parent"].Value == own.Groups["id"].Value && line.Groups["command"].Value.Contains("-configdir:", StringComparison.Ordinal));
		return ide == null ? started : int.Parse(ide.Groups["id"].Value, System.Globalization.CultureInfo.InvariantCulture);
	}

	// dotnet-stack prints one block per thread, starting with "Thread (0x...):", the innermost frame first.
	static string FindUiThread(string stacks)
	{
		var threads = stacks.ReplaceLineEndings("\n").Split("\nThread (");
		var ui = threads.FirstOrDefault(thread => thread.Contains("SharpDevelopMain.", StringComparison.Ordinal));
		return ui == null ? "(not found) " + stacks[..Math.Min(stacks.Length, 2000)] : ui.TrimEnd();
	}

	static async Task<string> RunAsync(string fileName, params string[] arguments)
	{
		var start = new ProcessStartInfo(fileName) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
		foreach (var argument in arguments)
			start.ArgumentList.Add(argument);
		// The tool may target an older runtime than the ones installed.
		start.Environment["DOTNET_ROLL_FORWARD"] = "Major";
		using var process = Process.Start(start)!;
		var output = process.StandardOutput.ReadToEndAsync();
		var error = process.StandardError.ReadToEndAsync();
		try
		{
			await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(60));
			return await output + await error;
		}
		catch (TimeoutException)
		{
			process.Kill(entireProcessTree: true);
			return $"{Path.GetFileName(fileName)} did not finish within 60 s.";
		}
	}
}
