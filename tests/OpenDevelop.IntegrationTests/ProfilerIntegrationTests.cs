using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The Profiler end to end inside the real IDE: a capture of a real process through the add-in's capture
/// coordinator, the report it opens, and reopening that report from its file. The probes
/// (<c>od.profiler.*</c>) run the same coordinator and read the same views the menu commands and a user's
/// clicks do; only the process picker, which needs a person, is skipped.
/// </summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class ProfilerIntegrationTests : IAsyncDisposable
{
	const int HeldObjectCount = 12345;

	readonly OpenDevelopAppFixture app;
	readonly List<Process> started = [];
	// Diagnostic-port socket files a test created in the temp folder (not named pipes, which the OS reclaims).
	readonly List<string> socketFiles = [];

	public ProfilerIntegrationTests(OpenDevelopAppFixture app) => this.app = app;

	public ValueTask DisposeAsync()
	{
		foreach (var process in started)
		{
			// Kill throws Win32Exception as well as InvalidOperationException when the process is
			// already exiting, and either one here would skip the remaining disposals and hide the
			// real test failure.
			try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
			process.Dispose();
		}
		foreach (var socket in socketFiles)
		{
			try { File.Delete(socket); } catch { /* best effort: the temp folder is not ours to fail a run over */ }
		}
		return ValueTask.CompletedTask;
	}

	[Fact]
	public async Task CpuCapture_OpensAReportWhoseCallTreeNamesTheHotMethod()
	{
		// This journey verifies the default store. Other tests deliberately set a custom store,
		// so reset that setting rather than depending on their execution order.
		var settings = await app.InvokeAsync("od.profiler.settings", 0, 0, "");
		Assert.True(settings.GetProperty("success").GetBoolean(), settings.ToString());
		Assert.True((await app.ReopenSolutionAsync(app.DebugTestProjectPath)).GetProperty("success").GetBoolean());
		var solution = await app.InvokeAsync("od.solution-tree");
		Assert.Contains(solution.GetProperty("projects").EnumerateArray(), project =>
			project.GetProperty("name").GetString() == "DebugTestApp");
		var fixture = await StartFixtureAsync("cpu", 60);

		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 3);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());
		Assert.True(File.Exists(capture.GetProperty("path").GetString()));
		Assert.StartsWith(Path.Combine(app.ConfigDirectory, "profiling") + Path.DirectorySeparatorChar,
			capture.GetProperty("path").GetString(), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

		var report = await app.InvokeAsync("od.profiler.report");
		Assert.Equal("cpu", report.GetProperty("kind").GetString());
		var state = report.GetProperty("state");
		Assert.Equal("CallTree", state.GetProperty("mode").GetString());
		Assert.True(state.GetProperty("samples").GetInt32() > 100);
		var rows = state.GetProperty("tree").EnumerateArray().ToList();
		var hot = rows.Single(row => row.GetProperty("name").GetString()!.Contains("HotLeaf"));
		Assert.True(hot.GetProperty("selfMs").GetDouble() > 0);
		// The hot path opens expanded, so the caller sits right above it in the tree.
		var hotIndex = rows.IndexOf(hot);
		Assert.Contains("Outer", rows[hotIndex - 1].GetProperty("name").GetString());
		Assert.True(rows[hotIndex].GetProperty("depth").GetInt32() > rows[hotIndex - 1].GetProperty("depth").GetInt32());
	}

	[Fact]
	public async Task CpuReport_FunctionsCallerCalleeFindAndRange()
	{
		var fixture = await StartFixtureAsync("cpu", 60);
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 3);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());
		await app.InvokeAsync("od.profiler.report");

		// Functions: ordered by self time, so the hot method leads.
		Assert.True((await app.InvokeAsync("od.profiler.cpu.set-mode", "Functions")).GetProperty("success").GetBoolean());
		var functions = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("functions");
		Assert.Contains("HotLeaf", functions[0].GetProperty("name").GetString());

		// Caller/Callee of the hot method: called by Outer, calls nothing, all of its time is its own body.
		Assert.True((await app.InvokeAsync("od.profiler.cpu.show-caller-callee", "HotLeaf")).GetProperty("result").GetProperty("found").GetBoolean());
		var neighbours = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.Equal("CallerCallee", neighbours.GetProperty("mode").GetString());
		var callerCallee = neighbours.GetProperty("callerCallee");
		Assert.Contains("HotLeaf", callerCallee.GetProperty("function").GetString());
		Assert.Contains("Outer", callerCallee.GetProperty("callers")[0].GetString());
		Assert.Empty(callerCallee.GetProperty("callees").EnumerateArray());

		// Ring Diagram: the same tree as concentric rings, focused on the root, one ring per call depth.
		Assert.True((await app.InvokeAsync("od.profiler.cpu.set-mode", "RingDiagram")).GetProperty("success").GetBoolean());
		var ring = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("ring");
		Assert.Equal("Root", ring.GetProperty("focus").GetString());
		Assert.True(ring.GetProperty("slices").GetInt32() >= 3, ring.ToString());
		Assert.True(ring.GetProperty("levels").GetInt32() >= 3, ring.ToString());

		// Find: the floating find box reports its match count, and a miss reports none.
		var found = (await app.InvokeAsync("od.profiler.cpu.find", "HotLeaf")).GetProperty("result");
		Assert.Equal((1, 1), (found.GetProperty("current").GetInt32(), found.GetProperty("total").GetInt32()));
		Assert.Equal(0, (await app.InvokeAsync("od.profiler.cpu.find", "no-such-function")).GetProperty("result").GetProperty("total").GetInt32());

		// Range: selecting part of the timeline recomputes every view for it; clearing restores the capture.
		var whole = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		var duration = whole.GetProperty("durationMs").GetDouble();
		await app.InvokeAsync("od.profiler.cpu.select-range", duration * 0.25, duration * 0.75);
		var ranged = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.True(ranged.GetProperty("hasRange").GetBoolean());
		Assert.Contains(" to ", ranged.GetProperty("status").GetString());
		await app.InvokeAsync("od.profiler.cpu.clear-range");
		Assert.False((await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("hasRange").GetBoolean());
	}

	[Fact]
	public async Task AllocationCapture_ShowsWhichTypeTakesTheMemoryAndWhoAllocatesIt()
	{
		var fixture = await StartFixtureAsync("alloc", 60);

		var capture = await app.InvokeAsync("od.profiler.capture-allocation", fixture.Id, 3);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());

		var report = await app.InvokeAsync("od.profiler.report");
		var state = report.GetProperty("state");
		Assert.Equal("Kilobytes", state.GetProperty("unit").GetString());
		var status = state.GetProperty("status").GetString()!;
		Assert.Contains("allocation samples", status);
		Assert.DoesNotContain("${res:", status);

		await app.InvokeAsync("od.profiler.cpu.set-mode", "Functions");
		state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		var top = state.GetProperty("functions").EnumerateArray().First();
		Assert.Equal("System.Byte[]", top.GetProperty("name").GetString());
		Assert.Equal("[Allocated type]", top.GetProperty("module").GetString());

		// The callers of the type are the methods that allocate it.
		var neighbours = await app.InvokeAsync("od.profiler.cpu.show-caller-callee", "System.Byte[]");
		Assert.True(neighbours.GetProperty("result").GetProperty("found").GetBoolean(), neighbours.ToString());
		state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		var callers = state.GetProperty("callerCallee").GetProperty("callers").EnumerateArray().Select(c => c.GetString()).ToList();
		Assert.Contains(callers, name => name!.Contains("Allocator.Buffers"));
	}

	[Fact]
	public async Task CpuReport_ShowsTheRuntimeCountersAndExportsCsv()
	{
		var fixture = await StartFixtureAsync("cpu", 60);
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 4);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());

		await app.InvokeAsync("od.profiler.cpu.set-mode", "Counters");
		var state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.Equal("Counters", state.GetProperty("mode").GetString());
		var counters = state.GetProperty("counters");
		Assert.False(counters.GetProperty("empty").GetBoolean());
		var charts = counters.GetProperty("charts").EnumerateArray().Select(c => c.GetString()!).ToList();
		Assert.Contains(charts, text => text.StartsWith("GC Heap Size", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(counters.GetProperty("points").EnumerateArray(), points => points.GetInt32() >= 2);

		// Export what the Functions view shows; the file is what a spreadsheet would open.
		await app.InvokeAsync("od.profiler.cpu.set-mode", "Functions");
		var path = Path.Combine(Path.GetTempPath(), "od-export-" + Guid.NewGuid().ToString("N") + ".csv");
		try
		{
			var exported = await app.InvokeAsync("od.profiler.export", path);
			Assert.True(exported.GetProperty("success").GetBoolean(), exported.ToString());
			var lines = await File.ReadAllLinesAsync(path);
			Assert.Equal("Function,Module,Total (ms),Total (%),Self (ms),Self (%)", lines[0].TrimStart((char)0xFEFF));
			Assert.Contains(lines, line => line.Contains("HotLeaf"));
		}
		finally
		{
			File.Delete(path);
		}
	}

	[Fact]
	public async Task DiagnosticPort_ProfilesAProgramThatConnectsToTheAddressTheIdeListensAt()
	{
		// The program is started the way an operator elsewhere would: told where to connect, held at startup. Nothing here
		// gives the IDE its process id.
		var address = OperatingSystem.IsWindows()
			? "odp-it-" + Guid.NewGuid().ToString("N")[..10]
			: Path.Combine(Path.GetTempPath(), "odp-it-" + Guid.NewGuid().ToString("N")[..10] + ".sock");
		if (!OperatingSystem.IsWindows())
			socketFiles.Add(address);
		var listening = app.InvokeAsync("od.profiler.listen-port", address, "Cpu", 3, 90);
		await Task.Delay(2000);

		var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
		info.ArgumentList.Add("exec");
		info.ArgumentList.Add(LocateFixtureDll());
		info.ArgumentList.Add("cpu");
		info.ArgumentList.Add("60");
		info.Environment["DOTNET_DiagnosticPorts"] = address + ",suspend";
		var program = Process.Start(info)!;
		started.Add(program);

		var result = await listening;
		Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
		var state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.True(state.GetProperty("samples").GetInt32() > 100);
		Assert.Contains(
			state.GetProperty("tree").EnumerateArray(), row => row.GetProperty("name").GetString()!.Contains("HotLeaf"));
	}

	[Fact]
	public async Task Dialogs_LoadAndTheirTextIsLocalised()
	{
		foreach (var (name, expected) in new[] { ("settings", "Profiler Settings"), ("port", "Attach to Diagnostic Port") })
		{
			var shown = await app.InvokeAsync("od.profiler.show-dialog", name);
			Assert.True(shown.GetProperty("success").GetBoolean(), shown.ToString());
			var title = shown.GetProperty("title").GetString()!;
			Assert.Equal(expected, title);
			Assert.DoesNotContain("${res:", title);
		}
		var closed = await app.InvokeAsync("od.profiler.close-dialogs");
		Assert.Equal(2, closed.GetProperty("closed").GetInt32());
	}

	[Fact]
	public async Task AllocationLaunch_RecordsAProgramFromItsFirstInstruction()
	{
		var launched = await app.InvokeAsync("od.profiler.launch-allocation", LocateFixtureDll(), "alloc 60", 4);
		Assert.True(launched.GetProperty("success").GetBoolean(), launched.ToString());

		var state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.Equal("Kilobytes", state.GetProperty("unit").GetString());
		await app.InvokeAsync("od.profiler.cpu.set-mode", "Functions");
		state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.Equal("System.Byte[]", state.GetProperty("functions").EnumerateArray().First().GetProperty("name").GetString());
	}

	[Fact]
	public async Task LargeCaptures_RecomputeTheirViewsOffTheUiThreadAndStillShowTheRightData()
	{
		var fixture = await StartFixtureAsync("cpu", 60);
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 3);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());
		await app.InvokeAsync("od.profiler.report");
		try
		{
			// A threshold of one sample sends every recomputation through the background path.
			await app.InvokeAsync("od.profiler.cpu.background-threshold", 1);
			await app.InvokeAsync("od.profiler.cpu.just-my-code", false);
			await app.InvokeAsync("od.profiler.cpu.set-mode", "Functions");
			var state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");

			Assert.Equal("Functions", state.GetProperty("mode").GetString());
			Assert.False(state.GetProperty("justMyCode").GetBoolean());
			Assert.Contains(
				state.GetProperty("functions").EnumerateArray(), row => row.GetProperty("name").GetString()!.Contains("HotLeaf"));

			await app.InvokeAsync("od.profiler.cpu.set-mode", "CallTree");
			state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
			Assert.Contains(
				state.GetProperty("tree").EnumerateArray(), row => row.GetProperty("name").GetString()!.Contains("HotLeaf"));
		}
		finally
		{
			await app.InvokeAsync("od.profiler.cpu.background-threshold", 100_000);
		}
	}

	[Fact]
	public async Task Debugger_TellsTheProfilerWhichProcessItIsDebugging()
	{
		var fixture = await StartFixtureAsync("cpu", 120);
		var before = await app.InvokeAsync("od.profiler.debugged-process");
		Assert.Equal(System.Text.Json.JsonValueKind.Null, before.GetProperty("processId").ValueKind);

		var attached = await app.InvokeAsync("od.debug.attach", fixture.Id, false, 60);
		try
		{
			Assert.True(attached.GetProperty("attached").GetBoolean(), attached.ToString());
			var debugged = await app.InvokeAsync("od.profiler.debugged-process");
			Assert.Equal(fixture.Id, debugged.GetProperty("processId").GetInt32());

			// The process is under the debugger and the id the debugger reports is the one the profiler can sample.
			var capture = await app.InvokeAsync("od.profiler.capture-cpu", debugged.GetProperty("processId").GetInt32(), 3);
			Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());
		}
		finally
		{
			await app.InvokeAsync("od.debug.stop");
		}

		var after = await app.InvokeAsync("od.profiler.debugged-process");
		Assert.Equal(System.Text.Json.JsonValueKind.Null, after.GetProperty("processId").ValueKind);
	}

	[Fact]
	public async Task HeapSnapshot_WithTheContentsScan_ListsDuplicateStringsAndSparseArrays()
	{
		var fixture = await StartFixtureAsync("contents", 120);
		await app.InvokeAsync("od.profiler.scan-contents", true);
		try
		{
			var snapshot = await app.InvokeAsync("od.profiler.capture-heap", fixture.Id);
			Assert.True(snapshot.GetProperty("success").GetBoolean(), snapshot.ToString());

			var contents = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("contents");
			Assert.Contains("objects read", contents.GetProperty("summary").GetString());
			Assert.DoesNotContain("${res:", contents.GetProperty("summary").GetString());
			var duplicate = contents.GetProperty("duplicates").EnumerateArray()
				.Single(d => d.GetProperty("Preview").GetString()!.StartsWith("duplicate-string-held-by-the-fixture"));
			Assert.True(duplicate.GetProperty("Copies").GetInt64() >= 2000);
			Assert.Contains(
				contents.GetProperty("sparse").EnumerateArray(),
				d => d.GetProperty("Type").GetString() == "System.Int32[]" && d.GetProperty("Length").GetInt64() == 200_000);
		}
		finally
		{
			await app.InvokeAsync("od.profiler.scan-contents", false);
		}

		// Without the scan the tab says how to get one.
		var plain = await app.InvokeAsync("od.profiler.capture-heap", fixture.Id);
		Assert.True(plain.GetProperty("success").GetBoolean(), plain.ToString());
		var note = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("contents").GetProperty("summary").GetString();
		Assert.Contains("not read", note);
	}

	[Fact]
	public async Task MemoryDump_IsWrittenOpenedAndReadAsHeapContentsAndThreads()
	{
		var fixture = await StartFixtureAsync("contents", 120);

		var written = await app.InvokeAsync("od.profiler.capture-dump", fixture.Id);
		Assert.True(written.GetProperty("success").GetBoolean(), written.ToString());
		var path = written.GetProperty("path").GetString()!;
		Assert.EndsWith(".dmp", path);
		Assert.True(new FileInfo(path).Length > 1_000_000);
		Assert.False(fixture.HasExited);

		var report = await app.InvokeAsync("od.profiler.report");
		Assert.Equal("dump", report.GetProperty("kind").GetString());
		var state = report.GetProperty("state");
		Assert.Contains(".NET", state.GetProperty("info").GetString());
		Assert.DoesNotContain("${res:", state.GetProperty("info").GetString());

		// The heap tab is the heap report: the held strings, and what the contents scan found in the same read.
		var heap = state.GetProperty("heap");
		Assert.Contains(heap.GetProperty("rows").EnumerateArray(), row => row.GetProperty("name").GetString() == "System.String" && row.GetProperty("count").GetInt32() >= 2000);
		Assert.Contains(
			heap.GetProperty("contents").GetProperty("duplicates").EnumerateArray(),
			d => d.GetProperty("Preview").GetString()!.StartsWith("duplicate-string-held-by-the-fixture"));

		// The threads tab: the program's threads, and a stack for the one selected.
		var threads = state.GetProperty("threads");
		var all = threads.GetProperty("threads").EnumerateArray().ToList();
		Assert.NotEmpty(all);
		var main = all.First(t => t.GetProperty("frames").GetInt32() > 0);
		await app.InvokeAsync("od.profiler.dump.show-tab", "threads");
		var selected = await app.InvokeAsync("od.profiler.dump.select-thread", main.GetProperty("ManagedId").GetInt32());
		Assert.True(selected.GetProperty("result").GetProperty("found").GetBoolean());
		state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.Equal("threadsTab", state.GetProperty("tab").GetString());
		Assert.NotEmpty(state.GetProperty("threads").GetProperty("stack").EnumerateArray());
	}

	[Fact]
	public async Task Settings_DecideWhereCapturesGoAndHowManyAreKept()
	{
		var folder = Path.Combine(Path.GetTempPath(), "od-profiler-settings 目录 " + Guid.NewGuid().ToString("N")[..8]);
		try
		{
			var applied = await app.InvokeAsync("od.profiler.settings", 1, 150, folder);
			Assert.Equal(1, applied.GetProperty("retainedSessions").GetInt32());
			Assert.Equal(150, applied.GetProperty("largeCaptureMegabytes").GetInt32());

			var fixture = await StartFixtureAsync("cpu", 90);
			var first = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 2);
			Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
			var second = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 2);
			Assert.True(second.GetProperty("success").GetBoolean(), second.ToString());
			var third = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 2);
			Assert.True(third.GetProperty("success").GetBoolean(), third.ToString());

			// Captures went to the chosen folder (spaces and non-ASCII in it), and starting the third removed the older ones
			// beyond the limit of one kept before it, so the folder holds the latest two at most.
			Assert.StartsWith(folder, third.GetProperty("path").GetString());
			var sessions = Directory.GetDirectories(folder);
			Assert.InRange(sessions.Length, 1, 2);
			Assert.True(File.Exists(third.GetProperty("path").GetString()));
			Assert.False(File.Exists(first.GetProperty("path").GetString()), "the oldest capture should have been pruned");
		}
		finally
		{
			await app.InvokeAsync("od.profiler.settings", 30, 200, "");
			if (Directory.Exists(folder))
				Directory.Delete(folder, recursive: true);
		}
	}

	[Fact]
	public async Task CpuReport_ComparesTheFunctionsWithAnEarlierCapture()
	{
		var fixture = await StartFixtureAsync("cpu", 120);
		var before = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 2);
		Assert.True(before.GetProperty("success").GetBoolean(), before.ToString());
		var baselinePath = before.GetProperty("path").GetString()!;
		var after = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 2);
		Assert.True(after.GetProperty("success").GetBoolean(), after.ToString());

		var compared = await app.InvokeAsync("od.profiler.cpu.compare", baselinePath);
		Assert.True(compared.GetProperty("success").GetBoolean(), compared.ToString());

		var state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.True(state.GetProperty("comparing").GetBoolean());
		Assert.Equal("Functions", state.GetProperty("mode").GetString());
		Assert.Contains(Path.GetFileName(baselinePath), state.GetProperty("status").GetString());
		// A resource key that is missing from the built string table shows up verbatim, which no other assertion would notice.
		Assert.DoesNotContain("${res:", state.GetProperty("status").GetString());
		// The same program twice: the hot function is still the hot function, and its share barely moved.
		var hot = state.GetProperty("functions").EnumerateArray()
			.Single(row => row.GetProperty("name").GetString()!.Contains("HotLeaf"));
		var change = hot.GetProperty("selfChange").GetString()!;
		Assert.EndsWith(" pp", change);
		Assert.True(Math.Abs(double.Parse(change[..^3].Replace("+", ""), System.Globalization.CultureInfo.CurrentCulture)) < 10, change);
		// The colour of a change follows its sign (red for a larger share, green for a smaller one); a change that rounds to
		// 0.0 pp is left out because either side of the rounding is a fair reading.
		Assert.All(state.GetProperty("functions").EnumerateArray(), row =>
		{
			var text = row.GetProperty("selfChange").GetString()!;
			var points = double.Parse(text[..^3].Replace("+", ""), System.Globalization.CultureInfo.CurrentCulture);
			if (Math.Abs(points) >= 0.1)
				Assert.Equal(points > 0 ? "Grew" : "Shrank", row.GetProperty("selfTrend").GetString());
		});

		await app.InvokeAsync("od.profiler.cpu.stop-compare");
		state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.False(state.GetProperty("comparing").GetBoolean());
	}

	[Fact]
	public async Task HeapSnapshot_CountsTheObjectsTheFixtureHolds_AndComparesTwoSnapshots()
	{
		var fixture = await StartFixtureAsync("heap", 120);

		var first = await app.InvokeAsync("od.profiler.capture-heap", fixture.Id);
		Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
		var report = await app.InvokeAsync("od.profiler.report");
		Assert.Equal("heap", report.GetProperty("kind").GetString());
		var held = report.GetProperty("state").GetProperty("rows").EnumerateArray()
			.Single(row => row.GetProperty("name").GetString() == "HeldObject");
		Assert.Equal(HeldObjectCount, held.GetProperty("count").GetInt32());

		// Selecting a type shows who holds it alive (path to a GC root) and who references it.
		var selected = await app.InvokeAsync("od.profiler.heap.select-type", "HeldObject");
		Assert.True(selected.GetProperty("result").GetProperty("selected").GetBoolean(), selected.ToString());
		var details = selected.GetProperty("result").GetProperty("details");
		var path = details.GetProperty("path").EnumerateArray().Select(item => item.GetString()).ToList();
		Assert.StartsWith("GC root", path[0]);
		Assert.Contains(path, line => line!.EndsWith("→ HeldObject[]"));
		Assert.EndsWith("→ HeldObject", path[^1]);
		Assert.Equal("HeldObject[]", details.GetProperty("referencedBy")[0].GetProperty("name").GetString());
		Assert.Contains(details.GetProperty("references").EnumerateArray(), link => link.GetProperty("name").GetString() == "System.String");

		// Insights: the fixture's 200 listeners are kept alive by handlers on a static event, and the array holding the
		// held objects is among the objects keeping the most memory alive.
		var insights = details.GetProperty("insights");
		var listener = insights.GetProperty("handlerTargets").EnumerateArray().Single(t => t.GetProperty("type").GetString() == "Listener");
		Assert.True(listener.GetProperty("delegates").GetInt64() >= 200, listener.ToString());
		Assert.Contains(insights.GetProperty("retainers").EnumerateArray(), r => r.GetProperty("type").GetString() == "HeldObject[]");

		// Retained size: the held objects keep their names and payloads alive, so a type's retained size exceeds its own,
		// and the largest instance of the array that holds them all retains what the whole list does.
		var shallow = report.GetProperty("state").GetProperty("rows").EnumerateArray()
			.Single(row => row.GetProperty("name").GetString() == "HeldObject").GetProperty("size").GetInt64();
		Assert.True(details.GetProperty("retained").GetInt64() > shallow, details.ToString());
		var instances = details.GetProperty("instances").EnumerateArray().ToList();
		Assert.NotEmpty(instances);
		Assert.True(instances[0].GetProperty("retained").GetInt64() >= instances[0].GetProperty("size").GetInt64());

		var array = (await app.InvokeAsync("od.profiler.heap.select-type", "HeldObject[]")).GetProperty("result").GetProperty("details");
		Assert.True(array.GetProperty("instances")[0].GetProperty("retained").GetInt64() > shallow);
		var instancePath = (await app.InvokeAsync("od.profiler.heap.select-instance", 0)).GetProperty("result").GetProperty("details")
			.GetProperty("path").EnumerateArray().Select(item => item.GetString()).ToList();
		Assert.StartsWith("GC root", instancePath[0]);
		Assert.EndsWith("→ HeldObject[]", instancePath[^1]);

		// The type filter narrows the table.
		await app.InvokeAsync("od.profiler.heap.filter", "HeldObject");
		var filtered = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("rows").EnumerateArray()
			.Select(row => row.GetProperty("name").GetString()).ToList();
		Assert.All(filtered, name => Assert.Contains("HeldObject", name));
		await app.InvokeAsync("od.profiler.heap.filter", "");

		// A second snapshot of the same process: the held type did not grow, so it is absent from the diff.
		var second = await app.InvokeAsync("od.profiler.capture-heap", fixture.Id);
		Assert.True(second.GetProperty("success").GetBoolean(), second.ToString());
		var compared = await app.InvokeAsync("od.profiler.heap.compare", first.GetProperty("path").GetString()!);
		Assert.True(compared.GetProperty("success").GetBoolean(), compared.ToString());
		var diff = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.True(diff.GetProperty("comparing").GetBoolean());
		Assert.DoesNotContain(diff.GetProperty("rows").EnumerateArray(), row => row.GetProperty("name").GetString() == "HeldObject");
		await app.InvokeAsync("od.profiler.heap.stop-compare");
		Assert.False((await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("comparing").GetBoolean());
	}

	[Fact]
	public async Task Sessions_AreRecordedAndTheirCapturesReopenAsReports()
	{
		var fixture = await StartFixtureAsync("cpu", 60);
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 2);
		var path = capture.GetProperty("path").GetString()!;

		var sessions = await app.InvokeAsync("od.profiler.sessions");
		var recorded = sessions.GetProperty("sessions").EnumerateArray().First(session => session.GetProperty("processId").GetInt32() == fixture.Id);
		Assert.Equal("Cpu", recorded.GetProperty("kind").GetString());
		Assert.Equal("Completed", recorded.GetProperty("status").GetString());
		Assert.True(recorded.GetProperty("artifactExists").GetBoolean());

		// Reopening needs nothing but the file: close everything, open the raw capture again.
		var reopened = await app.InvokeAsync("od.open-file", path);
		Assert.True(reopened.GetProperty("opened").GetBoolean(), reopened.ToString());
		// The report is the Profiler extension's document editor, which reads the file itself.
		Assert.EndsWith("ExtensionEditorView", reopened.GetProperty("viewContentType").GetString());
		var report = await app.InvokeAsync("od.profiler.report");
		Assert.Equal("cpu", report.GetProperty("kind").GetString());

		// The Profiling Sessions window lists the session and can delete it, capture file included.
		var id = recorded.GetProperty("id").GetString()!;
		try
		{
			var window = await app.InvokeAsync("od.profiler.sessions.window");
			var row = window.GetProperty("sessions").EnumerateArray().Single(r => r.GetProperty("id").GetString() == id);
			Assert.Equal("CPU", row.GetProperty("kind").GetString());
			Assert.True(row.GetProperty("size").GetInt64() > 0);
			var deleted = await app.InvokeAsync("od.profiler.sessions.delete", id);
			Assert.True(deleted.GetProperty("success").GetBoolean(), deleted.ToString());
			Assert.DoesNotContain(deleted.GetProperty("sessions").EnumerateArray(), r => r.GetProperty("id").GetString() == id);
		}
		finally
		{
			// The window is modeless: left open it would stay on screen for the rest of the run.
			await app.InvokeAsync("od.profiler.sessions.close");
		}
		Assert.False(File.Exists(path));
	}

	[Fact]
	public async Task LaunchedProgram_IsCapturedFromItsFirstInstruction()
	{
		// "startup" does its hot work in the first 0.6 s, before it prints READY. A capture that attached to the
		// running process could only ever see it asleep; this one holds the runtime until recording has begun.
		var launched = await app.InvokeAsync("od.profiler.launch-cpu", LocateFixtureDll(), "startup 60", 3);
		Assert.True(launched.GetProperty("success").GetBoolean(), launched.ToString());

		var report = await app.InvokeAsync("od.profiler.report");
		Assert.Equal("cpu", report.GetProperty("kind").GetString());
		var state = report.GetProperty("state");
		Assert.True(state.GetProperty("samples").GetInt32() > 40, state.ToString());
		await app.InvokeAsync("od.profiler.cpu.set-mode", "Functions");
		var functions = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("functions");
		Assert.Contains("HotLeaf", functions[0].GetProperty("name").GetString());
	}

	[Fact]
	public async Task ProfileCurrentProject_OpensTheProjectBuildsItLaunchesItAndAnalysesTheRun()
	{
		// The whole user journey, with nothing handed to the profiler but the open project: open the solution, build it
		// with the IDE's own build, then profile the current project the way Run would start it.
		await app.InvokeAsync("od.open-solution", LocateFixtureFile("ProfilerFixture.slnx"));
		var build = await app.InvokeAsync("od.build-solution");
		Assert.True(build.GetProperty("success").GetBoolean(), build.ToString());
		Assert.Equal(0, build.GetProperty("errorCount").GetInt32());

		var profiled = await app.InvokeAsync("od.profiler.profile-project", 3);
		Assert.True(profiled.GetProperty("success").GetBoolean(), profiled.ToString());

		// The report is the project's own run: the hot method it was written to spin in, called from its caller.
		var report = await app.InvokeAsync("od.profiler.report");
		Assert.Equal("cpu", report.GetProperty("kind").GetString());
		Assert.True(report.GetProperty("state").GetProperty("samples").GetInt32() > 100);
		await app.InvokeAsync("od.profiler.cpu.set-mode", "Functions");
		var functions = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("functions");
		Assert.Contains("HotLeaf", functions[0].GetProperty("name").GetString());
		Assert.True((await app.InvokeAsync("od.profiler.cpu.show-caller-callee", "HotLeaf")).GetProperty("result").GetProperty("found").GetBoolean());
		var callers = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("callerCallee").GetProperty("callers");
		Assert.Contains("Outer", callers[0].GetString());

		// The session is recorded against the project, and the program the profiler started does not outlive the capture.
		var sessions = (await app.InvokeAsync("od.profiler.sessions")).GetProperty("sessions").EnumerateArray().ToList();
		Assert.Contains(sessions, s => s.GetProperty("name").GetString() == "ProfilerFixture" && s.GetProperty("status").GetString() == "Completed");
		// The profiler stops the program when the capture ends, but that exit is asynchronous: poll for
		// it rather than assuming a fixed delay.
		var exited = await OpenDevelopAppFixture.PollUntilAsync(
			() => Task.FromResult(Process.GetProcessesByName("ProfilerFixture").Length == 0), TimeSpan.FromSeconds(10));
		Assert.True(exited, "The profiled program outlived its capture.");
	}

	[Fact]
	public async Task ProfileSelectedTests_SamplesTheTestHostAndOpensTheReport()
	{
		await app.EnsureSolutionOpenAsync(app.FixtureSolutionPath);
		var discovered = await OpenDevelopAppFixture.PollUntilAsync(async () =>
		{
			var tree = await app.InvokeAsync("od.unit-test.tree");
			return tree.GetProperty("tests").GetArrayLength() > 0 && tree.ToString().Contains("AlwaysPasses");
		}, TimeSpan.FromSeconds(60));
		Assert.True(discovered, "The sample tests were not discovered.");

		// The test host is started held at startup, sampled while the test runs, and the report opens when it exits.
		var profiled = await app.InvokeAsync("od.profiler.profile-test", "AlwaysPasses");
		Assert.True(profiled.GetProperty("success").GetBoolean(), profiled.ToString());
		Assert.EndsWith("cpu.nettrace", profiled.GetProperty("path").GetString());

		var report = await app.InvokeAsync("od.profiler.report");
		Assert.Equal("cpu", report.GetProperty("kind").GetString());
		Assert.True(report.GetProperty("state").GetProperty("durationMs").GetDouble() >= 0);
		var sessions = (await app.InvokeAsync("od.profiler.sessions")).GetProperty("sessions").EnumerateArray();
		Assert.Contains(sessions, session => session.GetProperty("name").GetString()!.Contains("SampleTestProject")
			&& session.GetProperty("status").GetString() == "Completed");
	}

	[Fact]
	public async Task GoToSource_FindsTheDeclarationOfTheHotMethodInTheOpenSolution()
	{
		await app.InvokeAsync("od.open-solution", LocateFixtureFile("ProfilerFixture.slnx"));
		var fixture = await StartFixtureAsync("cpu", 90);
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 2);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());
		await app.InvokeAsync("od.profiler.report");

		// The language service loads the project in the background, so allow it time to answer.
		JsonElement source = default;
		for (var attempt = 0; attempt < 45; attempt++)
		{
			source = await app.InvokeAsync("od.profiler.cpu.find-source", "HotLeaf");
			if (source.GetProperty("found").GetBoolean())
				break;
			await Task.Delay(2000);
		}

		Assert.True(source.GetProperty("found").GetBoolean(), "Go to Source never found HotLeaf: " + source);
		Assert.EndsWith("Program.cs", source.GetProperty("file").GetString());
		Assert.True(source.GetProperty("line").GetInt32() > 1);
	}

	[Fact]
	public async Task AspNetCoreService_UnderRequestLoad_ShowsTheHandlerUnderTheFrameworkPipeline()
	{
		var (service, ready) = await StartProgramAsync("ProfilerWebFixture");
		var url = ready["READY ".Length..].Split(',')[0];
		using var http = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(30) };

		// Keep four requests in flight for longer than the capture runs, so the sampler always finds work.
		using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
		var load = Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
		{
			while (!stop.IsCancellationRequested)
			{
				try { await http.GetStringAsync("/work", stop.Token); }
				catch (OperationCanceledException) { }
			}
		}));
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", service.Id, 3);
		await load;
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());

		var report = await app.InvokeAsync("od.profiler.report");
		Assert.Equal("cpu", report.GetProperty("kind").GetString());
		Assert.True(report.GetProperty("state").GetProperty("samples").GetInt32() > 100, report.ToString());
		// Requests are served on several threads, not just the one that started the host.
		Assert.True(report.GetProperty("state").GetProperty("threadChoices").GetInt32() >= 3, report.ToString());
		await app.InvokeAsync("od.profiler.cpu.set-mode", "Functions");
		var functions = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("functions");
		// The handler's loop is among the three functions doing the most work; the rest is the framework folded into
		// [External Code], which legitimately takes a share of a service this small.
		Assert.Contains(functions.EnumerateArray().Take(3), f => f.GetProperty("name").GetString()!.Contains("WebWork.Spin"));
		Assert.True((await app.InvokeAsync("od.profiler.cpu.show-caller-callee", "WebWork.Spin")).GetProperty("result").GetProperty("found").GetBoolean());
		var spinCallers = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("callerCallee").GetProperty("callers");
		Assert.Contains("WebWork.Handle", spinCallers[0].GetString());

		// Just My Code: the handler is shown, the Kestrel and routing frames above it are folded away...
		Assert.True((await app.InvokeAsync("od.profiler.cpu.find", "WebWork.Handle")).GetProperty("result").GetProperty("total").GetInt32() >= 1);
		Assert.Equal(0, (await app.InvokeAsync("od.profiler.cpu.find", "Microsoft.AspNetCore")).GetProperty("result").GetProperty("total").GetInt32());
		Assert.True((await app.InvokeAsync("od.profiler.cpu.find", "[External Code]")).GetProperty("result").GetProperty("total").GetInt32() >= 1);
		// ...and turning it off reveals them.
		await app.InvokeAsync("od.profiler.cpu.just-my-code", false);
		Assert.True((await app.InvokeAsync("od.profiler.cpu.find", "Microsoft.AspNetCore")).GetProperty("result").GetProperty("total").GetInt32() >= 1);
	}

	[Fact]
	public async Task WpfApplication_ShowsTheBusyUiThreadWithTheDispatcherAboveIt()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "The WPF fixture needs the Windows Desktop runtime.");
		var (wpf, _) = await StartProgramAsync("ProfilerWpfFixture");

		var capture = await app.InvokeAsync("od.profiler.capture-cpu", wpf.Id, 3);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());

		var report = await app.InvokeAsync("od.profiler.report");
		Assert.Equal("cpu", report.GetProperty("kind").GetString());
		var state = report.GetProperty("state");
		Assert.True(state.GetProperty("samples").GetInt32() > 100, report.ToString());
		// The UI thread and the runtime's own threads: more than one thread to filter by.
		Assert.True(state.GetProperty("threadChoices").GetInt32() >= 2, report.ToString());
		await app.InvokeAsync("od.profiler.cpu.set-mode", "Functions");
		var functions = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("functions");
		Assert.Contains("UiWork.Spin", functions[0].GetProperty("name").GetString());

		// Just My Code hides WPF's dispatcher frames; turning it off shows the message loop the timer runs on.
		Assert.True((await app.InvokeAsync("od.profiler.cpu.find", "UiWork.Spin")).GetProperty("result").GetProperty("total").GetInt32() >= 1);
		Assert.Equal(0, (await app.InvokeAsync("od.profiler.cpu.find", "System.Windows.Threading")).GetProperty("result").GetProperty("total").GetInt32());
		await app.InvokeAsync("od.profiler.cpu.just-my-code", false);
		Assert.True((await app.InvokeAsync("od.profiler.cpu.find", "System.Windows.Threading.Dispatcher")).GetProperty("result").GetProperty("total").GetInt32() >= 1);
	}

	[Fact]
	public async Task AFileThatIsNotACapture_ShowsTheReasonInsteadOfAReport()
	{
		var path = Path.Combine(Path.GetTempPath(), "od-not-a-capture-" + Guid.NewGuid().ToString("N") + ".nettrace");
		await File.WriteAllTextAsync(path, "this is not an EventPipe file");
		try
		{
			await app.InvokeAsync("od.open-file", path);
			var report = await app.InvokeAsync("od.profiler.report");
			Assert.Equal("message", report.GetProperty("kind").GetString());
			Assert.Contains("is not a CPU or heap capture", report.GetProperty("text").GetString());
		}
		finally
		{
			File.Delete(path);
		}
	}

	/// <summary>Starts a fixture program (<c>dotnet exec</c>) and waits for its first output line, which says it is ready.</summary>
	async Task<(Process Process, string ReadyLine)> StartProgramAsync(string fixture, params string[] arguments)
	{
		var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
		info.ArgumentList.Add("exec");
		info.ArgumentList.Add(LocateFixtureDll(fixture));
		foreach (var argument in arguments)
			info.ArgumentList.Add(argument);
		var process = Process.Start(info)!;
		started.Add(process);
		var output = new List<string>();
		var ready = await Task.Run(async () =>
		{
			// A framework may print its own lines (ASP.NET Core logs) before the fixture says it is ready.
			while (await process.StandardOutput.ReadLineAsync() is { } line)
			{
				if (line.StartsWith("READY", StringComparison.Ordinal))
					return line;
				output.Add(line);
			}
			return null;
		}).WaitAsync(TimeSpan.FromSeconds(90));
		Assert.True(ready is not null, $"{fixture} ended without printing READY (exit code {(process.HasExited ? process.ExitCode : null)}). Output:\n{string.Join('\n', output)}");

		// Keep reading what the program writes. A redirected pipe nobody empties fills up, and a program that logs
		// to the console (ASP.NET Core logs every request) then blocks on its next write: the service would stall
		// instead of serving the load the test puts on it.
		_ = Task.Run(async () =>
		{
			while (await process.StandardOutput.ReadLineAsync() is not null)
			{
			}
		});
		return (process, ready!);
	}

	// What a user does with the drawn CPU report: point at a box, a slice, a bar or a chart reading and read what the pointer
	// shows. The positions come from the report's own geometry (od.profiler.report), and the hover/click actions run the
	// same methods the mouse handlers call, so each assertion is about the element under that point.
	[Fact]
	public async Task CpuReport_PointingAtTheDrawnElementsShowsTheDetailsUnderThePointer()
	{
		var fixture = await StartFixtureAsync("cpu", 60);
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 4);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());

		// Flame graph: the box of the hot method says it is where the time goes.
		await app.InvokeAsync("od.profiler.cpu.set-mode", "FlameGraph");
		var flame = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("flame");
		var boxes = flame.GetProperty("boxes").EnumerateArray().ToList();
		var hot = boxes.First(box => box.GetProperty("name").GetString()!.Contains("HotLeaf"));
		var hovered = await HoverAsync("flame", hot.GetProperty("x").GetDouble() + hot.GetProperty("width").GetDouble() / 2,
			hot.GetProperty("y").GetDouble() + hot.GetProperty("height").GetDouble() / 2);
		Assert.True(hovered.GetProperty("hit").GetBoolean(), hovered.ToString());
		var tooltip = hovered.GetProperty("text").GetString()!;
		Assert.Contains("HotLeaf", tooltip);
		Assert.True(SelfPercent(tooltip) > 70, tooltip);
		var below = await HoverAsync("flame", 5, flame.GetProperty("height").GetDouble() + 200);
		Assert.False(below.GetProperty("hit").GetBoolean(), below.ToString());

		// A click on the caller zooms into it; the hot method's box then fills the width.
		var outer = boxes.First(box => box.GetProperty("name").GetString()!.Contains("Outer"));
		await app.InvokeAsync("od.profiler.cpu.click", "flame", outer.GetProperty("x").GetDouble() + 5, outer.GetProperty("y").GetDouble() + 5, 1);
		var zoomed = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("flame");
		Assert.Contains("Outer", zoomed.GetProperty("zoom").GetString());

		// Ring diagram: the slice of the hot method, and a click on its parent focuses the parent.
		await app.InvokeAsync("od.profiler.cpu.set-mode", "RingDiagram");
		var ring = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("ring");
		var marks = ring.GetProperty("marks").EnumerateArray().ToList();
		var slice = marks.First(mark => mark.GetProperty("name").GetString()!.Contains("HotLeaf"));
		var sliceHover = await HoverAsync("ring", slice.GetProperty("x").GetDouble(), slice.GetProperty("y").GetDouble());
		Assert.Contains("HotLeaf", sliceHover.GetProperty("text").GetString());
		var parent = marks.First(mark => mark.GetProperty("name").GetString()!.Contains("Outer"));
		await app.InvokeAsync("od.profiler.cpu.click", "ring", parent.GetProperty("x").GetDouble(), parent.GetProperty("y").GetDouble(), 1);
		var focused = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("ring");
		Assert.Contains("Outer", focused.GetProperty("focus").GetString());

		// Timeline: the tallest bar's tooltip carries its own sample count.
		var timeline = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("timeline");
		var bins = timeline.GetProperty("bins").EnumerateArray().Select(bin => bin.GetDouble()).ToList();
		var tallest = bins.IndexOf(bins.Max());
		var bar = await HoverAsync("timeline", (tallest + 0.5) / bins.Count * timeline.GetProperty("width").GetDouble(), 10);
		Assert.StartsWith($"{bins[tallest]:0} samples", bar.GetProperty("text").GetString());
		Assert.Contains(" s to ", bar.GetProperty("text").GetString());
	}

	[Fact]
	public async Task CounterChart_ShowsTheReadingUnderThePointer()
	{
		var fixture = await StartFixtureAsync("cpu", 60);
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 4);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());
		await app.InvokeAsync("od.profiler.cpu.set-mode", "Counters");

		var cpu = await CounterPlotAsync("cpu-usage");
		var points = cpu.GetProperty("points").EnumerateArray().ToList();
		Assert.True(points.Count >= 2, cpu.ToString());
		Assert.True(cpu.GetProperty("peak").GetDouble() > 0, "a program spinning one thread uses some CPU");
		var peak = points.OrderByDescending(point => point.GetProperty("value").GetDouble()).First();
		var hovered = await HoverAsync("counter:cpu-usage", peak.GetProperty("x").GetDouble(), peak.GetProperty("y").GetDouble());
		Assert.True(hovered.GetProperty("hit").GetBoolean(), hovered.ToString());
		Assert.Contains(" at ", hovered.GetProperty("text").GetString());
		var marked = (await CounterPlotAsync("cpu-usage")).GetProperty("hover");
		Assert.Equal(peak.GetProperty("value").GetDouble(), marked.GetProperty("value").GetDouble());
	}

	[Fact]
	public async Task HeapDiff_OfAGrowingLeak_ColoursTheLeakedTypeAsGrown()
	{
		var fixture = await StartFixtureAsync("leak", 120);
		var first = await app.InvokeAsync("od.profiler.capture-heap", fixture.Id);
		Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
		await Task.Delay(TimeSpan.FromSeconds(3));
		var second = await app.InvokeAsync("od.profiler.capture-heap", fixture.Id);
		Assert.True(second.GetProperty("success").GetBoolean(), second.ToString());

		var compared = await app.InvokeAsync("od.profiler.heap.compare", first.GetProperty("path").GetString()!);
		Assert.True(compared.GetProperty("success").GetBoolean(), compared.ToString());
		var diff = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.True(diff.GetProperty("comparing").GetBoolean());
		var rows = diff.GetProperty("rows").EnumerateArray().ToList();
		var leaked = rows.Single(row => row.GetProperty("name").GetString() == "LeakedItem");
		Assert.True(leaked.GetProperty("countDiff").GetInt64() >= 1000, leaked.ToString());
		Assert.Equal("Grew", leaked.GetProperty("countTrend").GetString());
		Assert.Equal("Grew", leaked.GetProperty("sizeTrend").GetString());
		// The colour always agrees with the sign of the number it colours.
		Assert.All(rows, row =>
		{
			var change = row.GetProperty("countDiff").GetInt64();
			Assert.Equal(change > 0 ? "Grew" : change < 0 ? "Shrank" : "Same", row.GetProperty("countTrend").GetString());
		});

		// The leaked type is held from a root through the growing list.
		var selected = await app.InvokeAsync("od.profiler.heap.select-type", "LeakedItem");
		Assert.True(selected.GetProperty("result").GetProperty("selected").GetBoolean(), selected.ToString());
		var path = selected.GetProperty("result").GetProperty("details").GetProperty("path").EnumerateArray()
			.Select(item => item.GetString()).ToList();
		Assert.StartsWith("GC root", path[0]);
		Assert.Contains(path, line => line!.EndsWith("→ LeakedItem[]"));
		Assert.EndsWith("→ LeakedItem", path[^1]);
	}

	[Fact]
	public async Task CpuReport_OfSeveralBusyThreads_ShowsTheThreadsAndMoreThanOneCoreOfCpu()
	{
		var fixture = await StartFixtureAsync("threads", 60);
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 4);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());
		var state = (await app.InvokeAsync("od.profiler.report")).GetProperty("state");
		Assert.True(state.GetProperty("threadChoices").GetInt32() >= 4, state.ToString());

		await app.InvokeAsync("od.profiler.cpu.set-mode", "Counters");
		var cpu = await CounterPlotAsync("cpu-usage");
		// cpu-usage is a share of every core, so four spinning threads use more than one core's worth.
		Assert.True(cpu.GetProperty("peak").GetDouble() > 100.0 / Environment.ProcessorCount * 1.5, cpu.ToString());
		await app.InvokeAsync("od.profiler.cpu.set-mode", "Functions");
		var functions = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("functions").EnumerateArray().ToList();
		Assert.Contains("HotLeaf", functions[0].GetProperty("name").GetString());
	}

	[Fact]
	public async Task CpuReport_OfBlockedThreadPoolWork_ShowsThePoolAddingThreads()
	{
		var fixture = await StartFixtureAsync("starve", 60);
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 8);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());
		await app.InvokeAsync("od.profiler.cpu.set-mode", "Counters");

		var threads = await CounterPlotAsync("threadpool-thread-count");
		var values = threads.GetProperty("points").EnumerateArray().Select(point => point.GetProperty("value").GetDouble()).ToList();
		Assert.True(values.Max() > Environment.ProcessorCount, threads.ToString());
		Assert.True(values[^1] > values[0], "the pool keeps adding threads while the work stays blocked: " + string.Join(", ", values));
	}

	[Fact]
	public async Task CpuReport_OfAllocationPressure_ShowsGarbageCollectionsInEveryInterval()
	{
		var fixture = await StartFixtureAsync("alloc", 60);
		var capture = await app.InvokeAsync("od.profiler.capture-cpu", fixture.Id, 5);
		Assert.True(capture.GetProperty("success").GetBoolean(), capture.ToString());
		await app.InvokeAsync("od.profiler.cpu.set-mode", "Counters");

		var gen0 = await CounterPlotAsync("gen-0-gc-count");
		var values = gen0.GetProperty("points").EnumerateArray().Select(point => point.GetProperty("value").GetDouble()).ToList();
		Assert.True(values.Count >= 2, gen0.ToString());
		// The counter is the number of collections in each interval, so a program that allocates all the time never reads 0.
		// The rate depends on the machine (a hosted runner read 84-88 per interval), so only the never-zero property is asserted.
		Assert.All(values, value => Assert.True(value > 0, "generation 0 collections per interval: " + string.Join(", ", values)));
		var last = gen0.GetProperty("points").EnumerateArray().Last();
		var hovered = await HoverAsync("counter:gen-0-gc-count", last.GetProperty("x").GetDouble(), last.GetProperty("y").GetDouble());
		Assert.True(hovered.GetProperty("hit").GetBoolean(), hovered.ToString());
	}

	async Task<JsonElement> HoverAsync(string surface, double x, double y)
	{
		var result = await app.InvokeAsync("od.profiler.cpu.hover", surface, x, y);
		Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
		return result.GetProperty("result");
	}

	async Task<JsonElement> CounterPlotAsync(string name)
	{
		var plots = (await app.InvokeAsync("od.profiler.report")).GetProperty("state").GetProperty("counters").GetProperty("plots");
		return plots.EnumerateArray().Single(plot => plot.GetProperty("name").GetString() == name);
	}

	// "Self 3,210 ms (88.4%)" -> 88.4
	static double SelfPercent(string tooltip)
	{
		var match = System.Text.RegularExpressions.Regex.Match(tooltip, @"Self[^(]*\(([\d.,]+)");
		Assert.True(match.Success, tooltip);
		return double.Parse(match.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
	}

	async Task<Process> StartFixtureAsync(string mode, int seconds)
	{
		var dll = LocateFixtureDll();
		var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
		info.ArgumentList.Add("exec");
		info.ArgumentList.Add(dll);
		info.ArgumentList.Add(mode);
		info.ArgumentList.Add(seconds.ToString());
		var process = Process.Start(info)!;
		started.Add(process);
		// The fixture prints READY once it holds its objects (heap) or is about to spin (cpu).
		var ready = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));
		Assert.Equal("READY", ready);
		return process;
	}

	static string LocateFixtureFile(string name)
	{
		var dir = AppContext.BaseDirectory;
		while (dir is not null)
		{
			var candidate = Path.Combine(dir, "tests", "fixtures", "ProfilerFixture", name);
			if (File.Exists(candidate))
				return candidate;
			dir = Path.GetDirectoryName(dir);
		}
		throw new FileNotFoundException($"Could not find tests/fixtures/ProfilerFixture/{name}.");
	}

	static string LocateFixtureDll(string fixture = "ProfilerFixture")
	{
		var dir = AppContext.BaseDirectory;
		while (dir is not null)
		{
			var project = Path.Combine(dir, "tests", "fixtures", fixture);
			foreach (var configuration in new[] { "Debug", "Release" })
			{
				var dll = Path.Combine(project, "bin", configuration, fixture == "ProfilerWpfFixture" ? "net10.0-windows" : "net10.0", fixture + ".dll");
				if (File.Exists(dll))
					return dll;
			}
			dir = Path.GetDirectoryName(dir);
		}
		throw new FileNotFoundException(fixture + " was not built; build tests/fixtures/" + fixture + " first.");
	}
}
