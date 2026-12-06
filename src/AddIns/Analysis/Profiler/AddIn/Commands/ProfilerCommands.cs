using ICSharpCode.Core;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using ICSharpCode.SharpDevelop;
using ICSharpCode.UnitTesting;
using Microsoft.Win32;
using OpenDevelop.Profiler.AddIn.Services;

namespace OpenDevelop.Profiler.AddIn.Commands;

/// <summary>Analysis &gt; Profiler &gt; Profile Current Project (CPU).</summary>
[Contribution]
public sealed class ProfileProjectCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.ProfileProject}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 1,
		EnabledWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => CaptureCoordinator.ProfileCurrentProject());
}

/// <summary>Analysis &gt; Profiler &gt; Allocation Profile Current Project: the same launch, recording allocations.</summary>
[Contribution]
public sealed class ProfileProjectAllocationsCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.ProfileProjectAllocations}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 2,
		EnabledWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => CaptureCoordinator.ProfileCurrentProjectAllocations());
}

/// <summary>Analysis &gt; Profiler &gt; Attach CPU Profiler to Process.</summary>
[Contribution]
public sealed class AttachCpuProfilerCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.AttachCpu}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 3,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => CaptureCoordinator.AttachCpu());
}

/// <summary>Analysis &gt; Profiler &gt; Attach CPU Profiler to Debugged Process.</summary>
[Contribution]
public sealed class ProfileDebuggedProcessCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.ProfileDebugged}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 4,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => CaptureCoordinator.ProfileDebuggedProcess());
}

/// <summary>Analysis &gt; Profiler &gt; Attach Allocation Profiler to Process.</summary>
[Contribution]
public sealed class AttachAllocationProfilerCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.AttachAllocation}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 5,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => CaptureCoordinator.AttachAllocation());
}

/// <summary>Analysis &gt; Profiler &gt; Attach to Diagnostic Port.</summary>
[Contribution]
public sealed class AttachDiagnosticPortCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.AttachPort}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 6,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => CaptureCoordinator.AttachDiagnosticPort());
}

/// <summary>Analysis &gt; Profiler &gt; Capture Memory Dump of Process.</summary>
[Contribution]
public sealed class CaptureMemoryDumpCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.CaptureDump}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 8,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => CaptureCoordinator.CaptureDump());
}

/// <summary>Analysis &gt; Profiler &gt; Capture Managed Heap Snapshot.</summary>
[Contribution]
public sealed class CaptureHeapSnapshotCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.CaptureHeap}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 7,
		SeparatorBefore = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => CaptureCoordinator.CaptureHeap());
}

/// <summary>Unit Tests pad &gt; Run with Profiler: samples the test host while the selected tests run.</summary>
[Contribution]
public sealed class ProfileSelectedTestsCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.UnitTests.RunWithProfiler}") {
		Placements = [CommandPlacement.KnownPlacements.UnitTestsContextMenu],
		EnabledWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(Run);

	// The pad's context menu acts on the pad's selection.
	static void Run()
	{
		var testService = SD.GetRequiredService<ITestService>();
		if (testService.IsRunningTests)
			return;
		var pad = SD.Workbench.GetPad(typeof(UnitTestsPad))?.PadContent as UnitTestsPad;
		var tests = TestableCondition.GetTests(testService.OpenSolution, pad?.TreeView).ToList();
		CaptureCoordinator.ProfileTests(tests);
	}
}

/// <summary>Analysis &gt; Profiler &gt; Profiler Settings.</summary>
[Contribution]
public sealed class ProfilerSettingsCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.Settings}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 11,
		SeparatorBefore = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => Dialogs.SettingsWindow.ShowSettings(SD.Workbench.MainWindow));
}

/// <summary>Analysis &gt; Profiler &gt; Profiling Sessions.</summary>
[Contribution]
public sealed class ShowProfilingSessionsCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.Sessions}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 9,
		SeparatorBefore = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => Dialogs.SessionsWindow.ShowWindow());
}

/// <summary>Analysis &gt; Profiler &gt; Open Profiling Report.</summary>
[Contribution]
public sealed class OpenProfilingReportCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Profiler.Menu.OpenReport}") {
		Placements = [ProfilerExtension.ProfilerMenu],
		Order = 10,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(Open);

	static void Open()
	{
		var dialog = new OpenFileDialog
		{
			Filter = StringParser.Parse("${res:AddIns.Profiler.FileFilter.Capture}") + "|*.nettrace" + "|" + StringParser.Parse("${res:AddIns.Profiler.FileFilter.Dump}") + "|*.dmp;*.mdmp;*.hdmp|"
				+ StringParser.Parse("${res:SharpDevelop.FileFilter.AllFiles}") + "|*.*",
			CheckFileExists = true,
		};
		if (dialog.ShowDialog() == true)
			CaptureCoordinator.OpenReport(dialog.FileName);
	}
}
