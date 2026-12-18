# Test providers: other languages in the Unit Tests pad

Status: implemented for project files (`.pyproj` through PythonBinding's pytest provider). Every type below is new and
OpenDevelop-only, so it is marked `[Experimental(ODEXT003)]`: Visual Studio's extensibility has no test API (VS plugs
test frameworks in as VSTest/MTP adapters inside the test process, which does not fit a Python or JavaScript runner).
.NET tests stay on Microsoft.Testing.Platform (`MtpTestFramework`); this API is for the other languages.

## Goal

A Keystone extension (out of process) makes the tests of its language appear and run in the existing Unit Tests pad,
next to the MTP projects: the same tree, result icons and roll-up, Run/Debug/Run Failed commands, Output and Error List.
The first user is PythonBinding (pytest); the shape should also fit unittest, Jest/Vitest and Go.

Not in this version: folder workspaces (see the open questions), code coverage and profiling (`ITest`-based commands stay
.NET only), CodeLens on test methods, and continuous/watch runs.

## API (`OpenDevelop.Extensibility.Testing`, `Testing.cs`)

Modelled on VS Code's Testing API (TestController / TestItem / TestRun), reduced to what the pad shows, and shaped like
Keystone's other providers (`ProjectLauncher`, `DebugConfigurationProvider`): an abstract `ExtensionPart` the IDE finds by
its `[Contribution]` attribute.

```csharp
public sealed class TestProviderConfiguration
{
    public TestProviderConfiguration(string displayName, params string[] projectExtensions); // "pytest", ".pyproj"
}

public abstract class TestProvider : ExtensionPart
{
    public abstract TestProviderConfiguration TestProviderConfiguration { get; }
    public abstract Task<IReadOnlyList<TestItem>> DiscoverTestsAsync(TestDiscoveryContext context, CancellationToken ct);
    public abstract Task RunTestsAsync(TestRunContext context, CancellationToken ct);
}

public sealed record TestDiscoveryContext(string ProjectPath);
public sealed record TestRunContext(string ProjectPath, IReadOnlyList<string> TestIds, bool Debug, ITestResultSink Results);

public enum TestItemKind { Folder, File, Class, Method, Case }
public sealed record TestItem(string Id, string Label, TestItemKind Kind)
{
    public string? FilePath { get; init; }   // Go to Definition, Error List
    public int Line { get; init; }           // 1-based; 0 for the file's start
    public IReadOnlyList<TestItem> Children { get; init; }
}

public enum TestOutcome { Passed, Failed, Skipped, Errored }
public sealed record TestResultReport(string TestId, TestOutcome Outcome) { Duration, Message, StackTrace, FilePath, Line }

public interface ITestResultSink { StartedAsync(testId); ReportAsync(result); OutputAsync(text); }

extensibility.Testing().InvalidateTestsAsync(projectPath, ct);   // the tests changed: discover again
```

- `Id` is the provider's own address, opaque to the IDE; it must be stable across discoveries so a node keeps its
  result. For pytest it is what pytest selects by: a folder or file path, a node id, or a parameterized test's node id
  without its parameters.
- An empty `TestIds` runs the whole project; otherwise they are the outermost selected items.
- `Errored` (a setup or collection error) shows as failed. A result whose id the tree lacks (a case made at run time) is
  added under the node whose id is the longest start of it. A selected test with no result when the run ends is failed.
- There is no list of watched files: the provider knows which saves matter and calls `InvalidateTestsAsync`.
- Debugging is the provider's: with `Debug = true` it starts its runner under the debug adapter API it already uses for
  F5 (`DebugAdapterLaunch`); the IDE only waits for the run to end.

## How it reaches the pad

The pad, tree view and commands are unchanged; the host adapts a provider to the classic `ITestFramework` model.

```
extension (add-in host)                  IDE
TestProvider        <-- DiscoverTestsWithAsync / RunTestsWithAsync (IExtensionProcessRpc) --
                                         ExtensionCommandFactory.DiscoverTestsAsync / RunTestsAsync
                                         ExtensionTestProvider (TestProvider codon, Base)
                                         ExtensionTestFramework / ExtensionTestProject / ExtensionTestRunner (UnitTesting)
ITestResultSink     -- IExtensibilityHost.ReportTestRunEventAsync(TestRunEventInfo{RunId}) -->  ExtensionTestProvider.Dispatch
```

- Build time: `AddInManifestGenerator` writes a `TestProvider` codon (class, displayName, projectExtensions) into
  `/SharpDevelop/UnitTesting/TestProviders`; `TestProviderDoozer` (`ICSharpCode.SharpDevelop.addin`) builds an
  `ExtensionTestProvider`, whose `DiscoverFactory`/`RunFactory` `CallHelper` points at `ExtensionCommandFactory`.
- `ExtensionCommandFactory` calls the provider in the extension's process (`ExtensionProcessHost`) or in process, as for
  `ProjectLauncher`. Both sides go through `ExtensibilityHosting.DiscoverTestsAsync`/`RunTestsAsync`, which builds the
  sink from the part's own host: each report becomes a `TestRunEventInfo` carrying the run id, sent back through the
  usual host chain (`ExtensibilityRpc`, `RemoteExtensibilityHost`, `ExtensibilityHostServer`, `JoinedExtensibilityHost`,
  `SDExtensibilityHost`). `ExtensionTestProvider.RunAsync` registers the run id for the length of the run and drops
  reports of runs that ended.
- UnitTesting (`Providers/ExtensionTests.cs`): `ExtensionTestFramework` is a host contribution beside
  `MtpTestFramework` and matches the project file's extension. `ExtensionTestProject` discovers when first expanded, on
  Refresh and on `InvalidateTestsAsync` (a newer discovery cancels an older one; a failed discovery keeps the tree) and
  merges the items by id, so results survive. Nodes are `ExtensionTestNamespace` (folder, file), `ExtensionTestClass` and
  `ExtensionTestMethod` (test, case), the names DevFlow's `od.unit-test.tree` classifies by. `ExtensionTestRunner` turns
  reports into `TestFinished` and output into the Unit Tests category. The pad's Refresh and its test count know the
  extension project as they know `MtpTestProject`.

## PythonBinding: pytest (`PythonPytest.cs`, `pytest/od_pytest.py`)

- `.pyproj` projects; the interpreter is the project's `InterpreterPath`, else Options or the environment found beside
  the project (`PythonInterpreterLocator`), as F5 uses. `SearchPath` goes on `PYTHONPATH`.
- pytest runs in the project's folder with `--rootdir .` (the real folder: a project path through a symbolic link, such as
  macOS's `/var`, otherwise gives node ids nothing can select) and `-p od_pytest`, a plugin beside the add-in that writes
  JSON lines (collected items, starts, results, collection errors, the end) to the file in `OD_PYTEST_REPORT`. It writes
  to a file of its own because pytest captures the standard streams; pytest's console output is not parsed.
- Discovery: `--collect-only -q`; the node ids become folders, files, classes, tests and, for a parameterized test, a
  test whose cases are its parameter sets. Without pytest the pad's log says how to install it.
- Run: the selected ids; results are read from the file while pytest runs, so they appear one by one, and pytest's own
  output goes to the Unit Tests output.
- Debug: debugpy launches the same command (`"module": "pytest"`) in the IDE's debugger; the run ends with the plugin's
  last line.
- A saved Python file makes the pad discover its project's tests again.

## Open questions

1. Folder workspaces (a folder with `pyproject.toml` and no `.pyproj`): the classic model is per `IProject`, and
   `FolderWorkspace` opens none. Proposal: `TestProviderConfiguration.FolderMarkers` (as `ProjectLanguage.FolderMarkers`),
   `TestDiscoveryContext.ProjectPath` then being the folder, and `TestSolution` gaining one test root per matching folder
   workspace, which `ITestProject.Project` being null for that root has to tolerate.
2. Should a provider be able to run tests in a terminal instead of the Output pad (for tests that read input)? Not now.
3. Coverage for Python (coverage.py) would need the code coverage add-in to accept results not tied to an `ITest`.
