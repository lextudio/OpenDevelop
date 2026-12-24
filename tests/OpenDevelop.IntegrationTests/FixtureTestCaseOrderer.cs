using Xunit.Sdk;
using Xunit.v3;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// Keeps integration tests in a stable, fixture-oriented order. The order is also applied when a
/// runner selects a class, method, or arbitrary filtered subset of the suite.
/// </summary>
public sealed class FixtureTestCaseOrderer : ITestCaseOrderer
{
    public IReadOnlyCollection<TTestCase> OrderTestCases<TTestCase>(
        IReadOnlyCollection<TTestCase> testCases)
        where TTestCase : notnull, ITestCase
        => testCases
            // xUnit executes a class as an indivisible group. Sort classes first so an assembly
            // run and every filtered subset choose the same group order, then sort the mixed
            // Workbench/AddIn classes by their fixture project.
            .OrderBy(testCase => GetClassOrder(GetName(testCase)))
            .ThenBy(testCase => GetFixtureOrder(GetName(testCase)))
            .ThenBy(testCase => GetScenarioOrder(GetName(testCase)))
            .ThenBy(GetName, StringComparer.Ordinal)
            .ToArray();

    static string GetName<TTestCase>(TTestCase testCase)
        where TTestCase : notnull, ITestCase
        => $"{testCase.TestClassName}.{testCase.TestMethodName}";

    static int GetClassOrder(string testName)
    {
        if (testName.Contains("DevFlowTests", StringComparison.Ordinal)) return 0;
        if (testName.Contains("StartupTests", StringComparison.Ordinal)) return 10;
        if (testName.Contains("WorkbenchTests", StringComparison.Ordinal)) return 20;
        // Its fixture starts the shared IDE again with the sample extension, and without it afterwards.
        if (testName.Contains("ExtensibilitySampleTests", StringComparison.Ordinal)) return 22;
        if (testName.Contains("StopAfterFirstFailureBuildTests", StringComparison.Ordinal)) return 21;
        // Solution-folder journeys on their own SlnxFixture copies; same app state as WorkbenchTests.
        if (testName.Contains("SolutionFolderTests", StringComparison.Ordinal)) return 25;
        // Project node commands (rename/delete/remove) on their own SlnxFixture copies; same app state.
        if (testName.Contains("ProjectLifecycleTests", StringComparison.Ordinal)) return 25;
        if (testName.Contains("FolderWorkspaceTests", StringComparison.Ordinal)) return 25;
        // Launch-target drop-down journey on its own temporary project; same app state.
        if (testName.Contains("LaunchTargetTests", StringComparison.Ordinal)) return 25;
        if (testName.Contains("AddReferenceTests", StringComparison.Ordinal)) return 26;
        if (testName.Contains("ProjectOptionsIntegrationTests", StringComparison.Ordinal)) return 27;
        if (testName.Contains("T4IntegrationTests", StringComparison.Ordinal)) return 28;
        if (testName.Contains("AddInTests", StringComparison.Ordinal)) return 30;
        // Terminal pad journeys through its DevFlow actions; the Project Browser one opens the SolutionExplorerFixture itself.
        if (testName.Contains("TerminalPadTests", StringComparison.Ordinal) || testName.Contains("TerminalCrossPlatformTests", StringComparison.Ordinal)) return 31;
        if (testName.Contains("DebuggerIntegrationTests", StringComparison.Ordinal)) return 50;
        if (testName.Contains("AndroidDebuggingIntegrationTests", StringComparison.Ordinal)) return 51;
        if (testName.Contains("RuntimeUpgradeIntegrationTests", StringComparison.Ordinal)) return 60;
        // Launches and hot-reloads its own application, so it runs after the debugger journeys
        // that own the debug session.
        if (testName.Contains("WpfHotReloadJourneyTests", StringComparison.Ordinal)) return 70;
        // Reopens the XSG fixture like the hot-reload journeys do, so it follows them.
        if (testName.Contains("XBindDesignerJourneyTests", StringComparison.Ordinal)) return 71;
        // Starts its own isolated IDE process (own config and DevFlow port), so it does not touch
        // the shared app's state. This only orders classes inside mixed runs; the class's named
        // collection ("90 ...") is what places it after the others, as collections sort by name.
        if (testName.Contains("SdkSelectedAtStartupIntegrationTests", StringComparison.Ordinal)) return 80;
        // Same isolated-IDE story as the class above: its own process, config directory and port.
        if (testName.Contains("MissingSdkStartupIntegrationTests", StringComparison.Ordinal)) return 82;
        if (testName.Contains("Net11ProjectIntegrationTests", StringComparison.Ordinal)) return 81;
        // Isolated IDE again (own config directory, port and process): the settings file on disk at startup is the state under test.
        if (testName.Contains("EditorOptionsAtStartupIntegrationTests", StringComparison.Ordinal)) return 83;
        // Isolated IDE (own config directory, port and process): a temporary tree whose .editorconfig files are the state under test.
        if (testName.Contains("EditorConfigIndentationIntegrationTests", StringComparison.Ordinal)) return 85;
        // Isolated IDE again: temporary files under .editorconfig save rules are the state under test.
        if (testName.Contains("EditorConfigSaveIntegrationTests", StringComparison.Ordinal)) return 86;
        // Isolated IDE with a throwaway project that restores StyleCop.Analyzers from nuget.org.
        if (testName.Contains("StyleCopAnalyzersIntegrationTests", StringComparison.Ordinal)) return 87;
        // Isolated IDE with a throwaway project that needs no package: Roslynator's refactorings in the light bulb.
        if (testName.Contains("RoslynatorRefactoringsIntegrationTests", StringComparison.Ordinal)) return 88;
        if (testName.Contains("SdkAnalyzerIntegrationTests", StringComparison.Ordinal)) return 89;
        // Isolated IDE with workspace trust enabled, so a classic .sln opens without migration.
        if (testName.Contains("ClassicSolutionUnloadIntegrationTests", StringComparison.Ordinal)) return 84;
        // Isolated IDE per fact with a pre-trusted, generated JS/TS/ASP.NET Core workspace: F5 debugging over CDP.
        if (testName.Contains("ScriptDebuggingIntegrationTests", StringComparison.Ordinal)) return 90;
        // Isolated IDE on a generated solution of several console programs.
        if (testName.Contains("MultipleStartupProjectsIntegrationTests", StringComparison.Ordinal)) return 90;
        // Isolated IDEs on empty configuration directories ("98 ..." collections): what RC3 checked by hand.
        if (testName.Contains("FreshConfigurationIntegrationTests", StringComparison.Ordinal)) return 91;
        if (testName.Contains("SyntaxThemeIntegrationTests", StringComparison.Ordinal)) return 92;
        if (testName.Contains("SharedProjectBuildIntegrationTests", StringComparison.Ordinal)) return 93;
        if (testName.Contains("ContainerBuildFileIntegrationTests", StringComparison.Ordinal)) return 93;
        if (testName.Contains("ErrorListFilterIntegrationTests", StringComparison.Ordinal)) return 94;
        // Exercises fixture cleanup in an isolated temporary directory without starting the IDE.
        if (testName.Contains("WpfDesignerFixtureCleanupTests", StringComparison.Ordinal)) return 95;
        return 1000;
    }

    internal static int GetFixtureOrder(string testName)
    {
        // Application state that does not require a solution.
        if (ContainsAny(testName, "DevFlowTests", "StartupTests", "AddIn_IsLoaded",
                "AddInsList_", "UpdateCheck_", "Service_Is", "SdkList_", "SdkSelect_"))
            return 0;

        if (ContainsAny(testName, "SolutionExplorerFixture", "BuildSolution_", "SolutionTree_",
                "OpenSolution_", "OpenFile_", "EditFile_", "SaveFile_", "SaveAllOpenFiles_",
                "AddFileToProject_", "RemoveExplicitFile", "RemoveGlobCoveredFile",
                "RenameProjectFile_", "AddProjectReference_", "Replace_InOpenFile_",
                "ErrorList_", "OpenSln", "Roslyn", "FindReferences_", "RenameSymbol_",
                "ExtractInterface_", "ProjectContextMenu_"))
            return 10;

        if (ContainsAny(testName, "SampleTestProject", "UnitTest", "FixtureSolutionPath_Xml"))
            return 20;

        if (testName.Contains("Debugger", StringComparison.Ordinal)
            || testName.Contains("DebugStart_", StringComparison.Ordinal)
            || testName.Contains("BreakpointHit_", StringComparison.Ordinal)
            || testName.Contains("ContinueDebug_", StringComparison.Ordinal)
            || testName.Contains("StepInto", StringComparison.Ordinal))
            return 40;

        if (testName.Contains("FSharp", StringComparison.Ordinal))
            return 50;
        if (testName.Contains("VBFixture", StringComparison.Ordinal)
            || testName.Contains("VBAddIn", StringComparison.Ordinal))
            return 60;
        if (ContainsAny(testName, "Wpf", "Xaml", "DesignSurface", "SamplePane"))
            return 70;
        if (testName.Contains("WinForms", StringComparison.Ordinal))
            return 80;
        if (testName.Contains("Git", StringComparison.Ordinal))
            return 90;
        if (testName.Contains("Package", StringComparison.Ordinal))
            return 100;
        if (testName.Contains("RuntimeUpgrade", StringComparison.Ordinal)
            || testName.Contains("Retargeting", StringComparison.Ordinal))
            return 110;
        if (testName.Contains("IlSpy", StringComparison.Ordinal)
            || testName.Contains("Assembly", StringComparison.Ordinal))
            return 120;

        return 1000;
    }

    static int GetScenarioOrder(string testName)
    {
        if (ContainsAny(testName, "IsAvailable", "IsLoaded", "Service_Is", "AddInsList_"))
            return 0;
        if (ContainsAny(testName, "Open", "Loads", "Tree_", "Shows"))
            return 10;
        if (ContainsAny(testName, "Build", "Run", "Debug"))
            return 20;
        if (ContainsAny(testName, "Clear", "Remove", "Missing", "FailsCleanly"))
            return 90;
        return 50;
    }

    static bool ContainsAny(string value, params string[] fragments)
        => fragments.Any(fragment => value.Contains(fragment, StringComparison.Ordinal));
}

/// <summary>Orders the one-class collections before xUnit creates their class runners.</summary>
public sealed class FixtureTestCollectionOrderer : ITestCollectionOrderer
{
    public IReadOnlyCollection<TTestCollection> OrderTestCollections<TTestCollection>(
        IReadOnlyCollection<TTestCollection> testCollections)
        where TTestCollection : notnull, ITestCollection
        => testCollections
            .OrderBy(collection => collection.TestCollectionDisplayName, StringComparer.Ordinal)
            .ToArray();
}
