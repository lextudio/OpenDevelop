using System.Diagnostics;
using System.Linq;
using System.Text.Json;

using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// Integration coverage for the debugger features the shell now drives end to end: Set Next
/// Statement (goto/gotoTargets), restart, loaded sources and breakpoint locations. These are the
/// user-visible parts of the debug-adapter features exercised by the adapter's own conformance
/// tests; here they are driven through the real IDE via the od.debug.* actions.
/// </summary>
[Collection("50 Debugger fixture")]
public sealed class DebuggerFeatureIntegrationTests
{
    readonly OpenDevelopAppFixture _app;

    public DebuggerFeatureIntegrationTests(OpenDevelopAppFixture app)
    {
        _app = app;
    }

    // The debugger extension's text editor context menu items come from its generated manifest: Insert Logpoint and the
    // Debug menu's Toggle Breakpoint always, Enable or Disable breakpoint by Debugger.BreakpointAtCaret, and Run to cursor
    // only while debugging.
    [Fact]
    public async Task EditorContextMenu_ShowsTheBreakpointItemsForTheCaretLine()
    {
        var program = ProgramPath;
        var line = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        try
        {
            async Task<string[]> Headers()
            {
                var menu = await _app.InvokeAsync("od.editor.context-menu", program, line, 1);
                Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
                return menu.GetProperty("headers").EnumerateArray().Select(h => h.GetString()!).ToArray();
            }

            var headers = await Headers();
            Assert.Contains("Insert Logpoint", headers);
            Assert.DoesNotContain("Disable breakpoint", headers);
            Assert.DoesNotContain("Enable breakpoint", headers);
            Assert.DoesNotContain("Run to cursor", headers);

            await _app.InvokeAsync("od.debug.set-breakpoint", program, line);
            headers = await Headers();
            Assert.Contains("Disable breakpoint", headers);
            Assert.DoesNotContain("Enable breakpoint", headers);

            await _app.InvokeAsync("od.debug.set-all-breakpoints-enabled", false);
            headers = await Headers();
            Assert.Contains("Enable breakpoint", headers);
            Assert.DoesNotContain("Disable breakpoint", headers);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    [Fact]
    public async Task SetNextStatement_MovesTheInstructionPointer()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");
        var targetLine = FindLine(program, "var greeting = \"Hello, Debugger!\";");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.Equal(breakpointLine, start.GetProperty("currentLine").GetInt32());

            var moved = await _app.InvokeAsync("od.debug.set-next-statement", program, targetLine);
            Assert.Equal(targetLine, moved.GetProperty("currentLine").GetInt32());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task StepIntoSpecific_EntersTheChosenCall()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "Console.WriteLine(Add(Twice(1), Twice(2)));");
        async Task<System.Text.Json.JsonElement> OpenMenuAsync()
        {
            var ran = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "Debugger.AddIn.Service.StepIntoSpecificCommand");
            Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await _app.InvokeAsync("od.debug.step-into-menu")).GetProperty("open").GetBoolean(), TimeSpan.FromSeconds(10)),
                "Step Into Specific does not list the statement's calls.");
            return await _app.InvokeAsync("od.debug.step-into-menu");
        }

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            var menu = await OpenMenuAsync();
            Assert.Equal(new[] { "Program.Twice", "Program.Twice", "Program.Add" }, menu.GetProperty("items").EnumerateArray().Select(x => x.GetString()));

            // The second of two calls to one method: only its argument tells which one the step entered.
            await _app.InvokeAsync("od.debug.step-into-menu", 1);
            var callee = FindLine(program, "static int Twice(int value)");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await _app.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32() is var line && line > callee && line <= callee + 2,
                TimeSpan.FromSeconds(10)), "The step did not end in Twice.");
            Assert.Equal("2", (await _app.InvokeAsync("od.debug.evaluate", "value")).GetProperty("Value").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    async Task StartAtAsync(string line)
    {
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", ProgramPath);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", ProgramPath, FindLine(ProgramPath, line));
        var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
        Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
    }

    async Task<System.Text.Json.JsonElement[]> PadItemsAsync(string pad)
        => (await _app.InvokeAsync("od.debug.pad-snapshot", pad)).GetProperty("items").EnumerateArray().ToArray();

    [Fact]
    public async Task Disassembly_ShowsTheMethodOfTheSelectedFrame_WithItsSource()
    {
        try
        {
            await StartAtAsync("return left + right;");
            await _app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.Pads.DisassemblyPad");
            var rows = await PadItemsAsync("DisassemblyPad");
            Assert.Contains("Add", rows[0].GetProperty("Text").GetString());
            int current = Array.FindIndex(rows, r => r.GetProperty("IsCurrent").GetBoolean());
            Assert.StartsWith("0x", rows[current].GetProperty("Address").GetString());
            var source = rows.Take(current).Last(r => r.GetProperty("IsSource").GetBoolean()).GetProperty("Text").GetString();
            Assert.EndsWith("return left + right;", source);
            Assert.Contains(rows, r => r.GetProperty("Text").GetString()!.StartsWith("add", StringComparison.Ordinal));
            Assert.Contains(rows, r => r.GetProperty("Text").GetString()!.StartsWith("ret", StringComparison.Ordinal));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task Disassembly_StepsByInstruction_AndStopsAtABreakpointOnOne()
    {
        async Task<string> CurrentAsync()
        {
            // The window follows the stop by itself; the snapshot refreshes it
            return Assert.Single(await PadItemsAsync("DisassemblyPad"), r => r.GetProperty("IsCurrent").GetBoolean()).GetProperty("Address").GetString()!;
        }

        try
        {
            await StartAtAsync("return left + right;");
            await _app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.Pads.DisassemblyPad");
            var code = (await PadItemsAsync("DisassemblyPad")).Where(r => !r.GetProperty("IsSource").GetBoolean()).ToArray();
            string[] addresses = code.Select(r => r.GetProperty("Address").GetString()!).ToArray();
            string first = await CurrentAsync();
            Assert.True((await _app.InvokeAsync("od.debug.disassembly")).GetProperty("inUse").GetBoolean());

            // Twice: the source shown at the first stop must not take the steps by instruction away
            for (int i = 1; i <= 2; i++)
            {
                await _app.InvokeAsync("od.debug.step-over");
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await _app.InvokeAsync("od.debug.disassembly", "state")).GetProperty("inUse").GetBoolean(), TimeSpan.FromSeconds(5)), "after step " + i);
                Assert.Equal(addresses[Array.IndexOf(addresses, first) + i], await CurrentAsync());
            }

            // The key of Toggle Breakpoint is for the selected instruction
            string last = code.Last(r => r.GetProperty("Text").GetString()!.StartsWith("ret", StringComparison.Ordinal)).GetProperty("Address").GetString()!;
            Assert.True((await _app.InvokeAsync("od.debug.disassembly", "focus", last)).GetProperty("inUse").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.keybindings.invoke", "F9")).GetProperty("executed").GetBoolean());
            await WaitForBreakpointAsync(last);
            await _app.InvokeAsync("od.debug.continue", true, 30);
            Assert.Equal(last, await CurrentAsync());
            await _app.InvokeAsync("od.debug.disassembly", "press-margin", last);
            await WaitForBreakpointAsync(null);

            // Out of the window, a step goes by statement again
            await _app.InvokeAsync("od.open-file", ProgramPath);
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !(await _app.InvokeAsync("od.debug.disassembly", "state")).GetProperty("inUse").GetBoolean(), TimeSpan.FromSeconds(5)));
            await _app.InvokeAsync("od.debug.step-over");
            // In the caller, where the rest of the statement has more than one instruction
            string returned = await CurrentAsync();
            Assert.DoesNotContain(returned, addresses);
            var caller = (await PadItemsAsync("DisassemblyPad")).Where(r => !r.GetProperty("IsSource").GetBoolean()).Select(r => r.GetProperty("Address").GetString()!).ToList();
            await _app.InvokeAsync("od.debug.step-over");
            string next = await CurrentAsync();
            Assert.True(caller.IndexOf(next) > caller.IndexOf(returned) + 1, $"From {returned} to {next} in: {string.Join(", ", caller)}");
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }

        async Task WaitForBreakpointAsync(string? address)
        {
            string?[] set = [];
            for (int i = 0; i < 20; i++)
            {
                set = (await PadItemsAsync("DisassemblyPad")).Where(r => r.GetProperty("HasBreakpoint").GetBoolean()).Select(r => r.GetProperty("Address").GetString()).ToArray();
                if (set.SequenceEqual(address == null ? [] : [address])) return;
                await Task.Delay(100);
            }
            Assert.Fail("Breakpoints: " + string.Join(", ", set));
        }
    }

    [Fact]
    public async Task ASnapshotPoint_RecordsTheVariables_AndContinues()
    {
        try
        {
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await _app.InvokeAsync("od.open-file", ProgramPath);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            int line = FindLine(ProgramPath, "Console.WriteLine(answer);");
            Assert.True((await _app.InvokeAsync("od.debug.add-logpoint", ProgramPath, line, "")).GetProperty("success").GetBoolean());
            // An expression it records besides the variables, shown first
            Assert.True((await _app.InvokeAsync("od.debug.breakpoint-rules", ProgramPath, line, "snapshotExpressions", "answer * 2")).GetProperty("success").GetBoolean());
            await _app.InvokeAsync("od.debug.set-breakpoint", ProgramPath, line + 1);
            await _app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.Pads.SnapshotsPad");
            var stop = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.Contains((line + 1).ToString(), stop.ToString());

            var snapshot = Assert.Single(await PadItemsAsync("SnapshotsPad"));
            Assert.Contains("Main", snapshot.GetProperty("Function").GetString());
            Assert.Equal("Program.cs:" + line, snapshot.GetProperty("Location").GetString());
            var variables = snapshot.GetProperty("Variables").EnumerateArray().ToDictionary(v => v.GetProperty("Name").GetString()!);
            Assert.Equal("42", variables["answer"].GetProperty("Value").GetString());
            Assert.Equal(2, variables["numbers"].GetProperty("Children").GetInt32());
            Assert.Equal("answer * 2", snapshot.GetProperty("Variables")[0].GetProperty("Name").GetString());
            Assert.Equal("84", variables["answer * 2"].GetProperty("Value").GetString());
            // The last node is the call stack
            Assert.True(snapshot.GetProperty("Variables").EnumerateArray().Last().GetProperty("Children").GetInt32() > 0);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    [Fact]
    public async Task MemoryAndRegisters_ShowTheProgramsState_AndMemoryCanBeChanged()
    {
        try
        {
            await StartAtAsync("Console.WriteLine(numbers.Length);");
            foreach (string pad in new[] { "MemoryPad", "RegistersPad" })
                await _app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.Pads." + pad);

            // The array: its type, its length and the elements 7 and 11.
            Assert.Equal("", (await _app.InvokeAsync("od.debug.memory", "numbers")).GetProperty("message").GetString());
            var rows = await PadItemsAsync("MemoryPad");
            // Fewer when the memory after the array ends
            Assert.InRange(rows.Length, 2, 256);
            Assert.EndsWith("  02 00 00 00 00 00 00 00", rows[0].GetProperty("Hex").GetString());
            Assert.StartsWith("07 00 00 00 0B 00 00 00", rows[1].GetProperty("Hex").GetString());

            // Entered as an address, the elements are the first row. An edit reaches the program and its variables.
            string address = rows[1].GetProperty("Address").GetString()!, hex = rows[1].GetProperty("Hex").GetString()!;
            var changed = await _app.InvokeAsync("od.debug.memory", address, "2A" + hex[2..]);
            Assert.Equal("", changed.GetProperty("message").GetString());
            Assert.Equal("42", (await _app.InvokeAsync("od.debug.evaluate", "numbers[0]")).GetProperty("Value").GetString());
            Assert.StartsWith("2A 00", (await PadItemsAsync("MemoryPad"))[0].GetProperty("Hex").GetString());

            Assert.Contains("16", (await _app.InvokeAsync("od.debug.memory", address, "2A")).GetProperty("message").GetString());
            Assert.Contains("0x10", (await _app.InvokeAsync("od.debug.memory", "0x10")).GetProperty("message").GetString());
            Assert.NotEqual("", (await _app.InvokeAsync("od.debug.memory", "noSuchVariable")).GetProperty("message").GetString());
            Assert.Empty(await PadItemsAsync("MemoryPad"));

            var registers = (await PadItemsAsync("RegistersPad")).ToDictionary(r => r.GetProperty("Name").GetString()!, r => r.GetProperty("Value").GetString()!);
            string instruction = registers.Keys.Single(name => name is "PC" or "RIP" or "EIP");
            // The vector registers too, as numbers in the tooltip
            if (instruction is not "EIP")
            {
                var vector = (await PadItemsAsync("RegistersPad")).Single(r => r.GetProperty("Name").GetString() is "V0" or "XMM0");
                Assert.Equal(34, vector.GetProperty("Value").GetString()!.Length);
                Assert.StartsWith("double: ", vector.GetProperty("Numbers").GetString());
            }
            Assert.StartsWith("0x", registers[instruction]);
            await _app.InvokeAsync("od.debug.step-over");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await PadItemsAsync("RegistersPad")).FirstOrDefault(r => r.GetProperty("Name").GetString() == instruction) is { ValueKind: System.Text.Json.JsonValueKind.Object } r
                    && r.GetProperty("Value").GetString() != registers[instruction], TimeSpan.FromSeconds(10)), "The step did not change " + instruction);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task ReturnValueAndObjectId_ShowInTheLocalsWindow()
    {
        try
        {
            await StartAtAsync("var message = ComputeGreeting(\"World\");");
            await _app.InvokeAsync("od.debug.step-over");
            System.Text.Json.JsonElement first = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                first = (await PadItemsAsync("LocalVarPad")).FirstOrDefault();
                return first.ValueKind != System.Text.Json.JsonValueKind.Undefined && first.GetProperty("Name").GetString() == "Program.ComputeGreeting returned";
            }, TimeSpan.FromSeconds(10)), "The step's return value is not the first local: " + first);
            Assert.Contains("Hello, World!", first.GetProperty("Value").GetString());

            async Task<string> ValueAsync() => (await PadItemsAsync("LocalVarPad")).Single(x => x.GetProperty("Name").GetString() == "numbers").GetProperty("Value").GetString()!;
            async Task<string[]> MenuAsync(string item, string choose = "")
            {
                var menu = await _app.InvokeAsync("od.debug.context-menu", "LocalVarPad", item, choose);
                Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
                return menu.GetProperty("items").EnumerateArray().Select(x => x.GetString()!).ToArray();
            }
            // A number is not an object to name.
            Assert.DoesNotContain("Make Object ID", await MenuAsync("answer"));

            Assert.Contains("Make Object ID", await MenuAsync("numbers", "Make Object ID"));
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await ValueAsync()).EndsWith(" {$1}"), TimeSpan.FromSeconds(10)), await ValueAsync());
            Assert.Equal("11", (await _app.InvokeAsync("od.debug.evaluate", "$1[1]")).GetProperty("Value").GetString());

            Assert.Contains("Delete Object ID", await MenuAsync("numbers", "Delete Object ID"));
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !(await ValueAsync()).Contains('$'), TimeSpan.FromSeconds(10)), await ValueAsync());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task ParallelWatch_EvaluatesInEveryCallOfTheCurrentMethod()
    {
        const string pad = "ICSharpCode.SharpDevelop.Gui.Pads.ParallelWatchPad";
        try
        {
            await StartAtAsync("finish.Set();");
            await _app.InvokeAsync("od.show-pad", pad);
            async Task<bool> RunAsync(string command, string expression, int index = 0)
                => (await _app.InvokeAsync("od.debug.parallel-watch", command, expression, index)).GetProperty("success").GetBoolean();
            static string[] Texts(System.Text.Json.JsonElement row, string property) => row.GetProperty(property).EnumerateArray().Select(v => v.GetString()!).ToArray();
            await RunAsync("add", "number * 10");

            // The main thread is the only one in RunWorkers, which has no "number".
            var row = Assert.Single(await PadItemsAsync("ParallelWatchPad"));
            Assert.True(row.GetProperty("IsCurrent").GetBoolean());
            Assert.Equal(1, row.GetProperty("Errors").GetInt32());

            // In a worker's WaitFor, both workers show their own value.
            var stacks = await PadItemsAsync("ParallelStacksPad");
            var shared = stacks.Single(b => Texts(b, "Frames").Any(f => f.Contains("WaitFor")));
            int[] workers = shared.GetProperty("Threads").EnumerateArray().Select(t => t.GetInt32()).Order().ToArray();
            string waitFor = Texts(shared, "Frames").Single(f => f.Contains("WaitFor") && !f.Contains("RunWorkers"));
            Assert.True((await _app.InvokeAsync("od.debug.switch-thread", workers[0], waitFor)).GetProperty("success").GetBoolean());
            var rows = await PadItemsAsync("ParallelWatchPad");
            Assert.Equal(workers, rows.Select(r => r.GetProperty("ThreadId").GetInt32()).Order());
            Assert.Equal(new[] { "10", "20" }, rows.Select(r => Texts(r, "Values").Single()).Order());
            Assert.All(rows, r => Assert.Contains("worker " + Texts(r, "Values")[0][..1], r.GetProperty("Thread").GetString()));
            Assert.Equal(workers[0], rows.Single(r => r.GetProperty("IsCurrent").GetBoolean()).GetProperty("ThreadId").GetInt32());

            // A double click goes to the other worker's call; the columns stay.
            int other = Array.FindIndex(rows.ToArray(), r => !r.GetProperty("IsCurrent").GetBoolean());
            Assert.True(await RunAsync("open", "", other));
            await RunAsync("add", "number > 1");
            rows = await PadItemsAsync("ParallelWatchPad");
            Assert.Equal(workers[1], rows.Single(r => r.GetProperty("IsCurrent").GetBoolean()).GetProperty("ThreadId").GetInt32());
            Assert.All(rows, r => Assert.Equal(new[] { "number * 10", "number > 1" }, Texts(r, "Columns")));
            Assert.Equal(new[] { "10 false", "20 true" }, rows.Select(r => string.Join(" ", Texts(r, "Values"))).Order());

            Assert.True(await RunAsync("remove", "number * 10"));
            Assert.All(await PadItemsAsync("ParallelWatchPad"), r => Assert.Equal(new[] { "number > 1" }, Texts(r, "Columns")));
            Assert.True(await RunAsync("remove", "number > 1"));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    // The Tasks window: the async methods that wait at their awaits, and the task a pool thread runs, which a double click goes to.
    [Fact]
    public async Task Tasks_ListTheAwaitingAsyncMethods_AndTheRunningTask()
    {
        try
        {
            await StartAtAsync("Console.WriteLine(\"Tasks started\");");
            var tasks = await PadItemsAsync("TasksPad");
            System.Text.Json.JsonElement Named(string name) => tasks.Single(t => t.GetProperty("Name").GetString()!.EndsWith(name));

            var outer = Named("Program.OuterAsync");
            Assert.Equal(("awaiting", FindLine(ProgramPath, "await InnerAsync(gate);")), (outer.GetProperty("Status").GetString(), outer.GetProperty("Line").GetInt32()));
            Assert.Equal("Program.cs:" + FindLine(ProgramPath, "await InnerAsync(gate);"), outer.GetProperty("Location").GetString());
            var inner = Named("Program.InnerAsync");
            Assert.Equal(("awaiting", FindLine(ProgramPath, "await gate;")), (inner.GetProperty("Status").GetString(), inner.GetProperty("Line").GetInt32()));

            // Task.Run's task, on a pool thread in Spin
            var running = tasks.Single(t => t.GetProperty("Status").GetString() == "active");
            Assert.Equal(FindLine(ProgramPath, "release.Wait();"), running.GetProperty("Line").GetInt32());
            var threadId = running.GetProperty("ThreadId").GetInt32();
            Assert.StartsWith(threadId.ToString(), running.GetProperty("Thread").GetString());
            Assert.Contains((await PadItemsAsync("ThreadsPad")), t => t.GetProperty("ID").GetInt32() == threadId);

            Assert.True((await _app.InvokeAsync("od.debug.task-open", running.GetProperty("Name").GetString()!)).GetProperty("success").GetBoolean());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await _app.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32() == FindLine(ProgramPath, "release.Wait();"), TimeSpan.FromSeconds(10)),
                "The double click did not go to the task's thread.");

            // Parallel Stacks by task: InnerAsync with OuterAsync, which waits for it, in one chain (OuterAsync has no box of its own),
            // and the running task with its thread's stack
            Assert.Equal("tasks", (await _app.InvokeAsync("od.debug.parallel-stacks-view", "tasks")).GetProperty("view").GetString());
            var boxes = await PadItemsAsync("ParallelStacksPad");
            static string[] Frames(System.Text.Json.JsonElement box) => box.GetProperty("Frames").EnumerateArray().Select(f => f.GetString()!).ToArray();
            var chain = boxes.Single(b => Frames(b).Any(f => f.Contains("Program.InnerAsync")));
            var chainFrames = Frames(chain);
            Assert.True(Array.FindIndex(chainFrames, f => f.Contains("Program.InnerAsync")) < Array.FindIndex(chainFrames, f => f.Contains("Program.OuterAsync")), string.Join(" | ", chainFrames));
            Assert.Single(boxes, b => Frames(b).Any(f => f.Contains("Program.OuterAsync")));
            Assert.Contains(boxes, b => Frames(b).Any(f => f.Contains("Program.Spin")));
            Assert.StartsWith("Task", chain.GetProperty("Title").GetString());

            // A double click on the awaiting method goes to its await
            Assert.True((await _app.InvokeAsync("od.debug.parallel-stacks-open", chainFrames.First(f => f.Contains("Program.InnerAsync")))).GetProperty("success").GetBoolean());
            Assert.Equal("threads", (await _app.InvokeAsync("od.debug.parallel-stacks-view", "threads")).GetProperty("view").GetString());
            Assert.DoesNotContain(await PadItemsAsync("ParallelStacksPad"), b => Frames(b).Any(f => f.Contains("Program.InnerAsync")));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.parallel-stacks-view", "threads");
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task ParallelStacks_GroupThreads_AndAThreadCanBeFrozenAndSwitchedTo()
    {
        try
        {
            await StartAtAsync("finish.Set();");
            var threads = await PadItemsAsync("ThreadsPad");
            int[] workers = threads.Where(t => t.GetProperty("Name").GetString()!.StartsWith("worker ")).Select(t => t.GetProperty("ID").GetInt32()).ToArray();
            Assert.Equal(2, workers.Length);

            // The window lays the boxes out next to each other.
            await _app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.Pads.ParallelStacksPad");
            double[][] bounds = [];
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                bounds = (await PadItemsAsync("ParallelStacksPad")).Select(b => b.GetProperty("Bounds").EnumerateArray().Select(n => n.GetDouble()).ToArray()).ToArray();
                return bounds.Length >= 2 && bounds.All(b => b[2] > 20 && b[3] > 20);
            }, TimeSpan.FromSeconds(10)), "The boxes have no size.");
            foreach (var a in bounds)
                Assert.DoesNotContain(bounds, b => b != a && a[0] < b[0] + b[2] && b[0] < a[0] + a[2] && a[1] < b[1] + b[3] && b[1] < a[1] + a[3]);

            // The threads in the same calls share a box; the box of the main thread has the current frame.
            var boxes = await PadItemsAsync("ParallelStacksPad");
            static string[] Frames(System.Text.Json.JsonElement box) => box.GetProperty("Frames").EnumerateArray().Select(f => f.GetString()!).ToArray();
            var shared = boxes.Single(b => Frames(b).Any(f => f.Contains("WaitFor")));
            Assert.Equal(workers.Order(), shared.GetProperty("Threads").EnumerateArray().Select(t => t.GetInt32()).Order());
            Assert.Equal("Threads: 2", shared.GetProperty("Title").GetString());
            var current = boxes.Single(b => b.GetProperty("Current").GetString() != null);
            Assert.Contains("RunWorkers", current.GetProperty("Current").GetString());

            async Task<bool> IsFrozenAsync() => (await PadItemsAsync("ThreadsPad")).Single(t => t.GetProperty("ID").GetInt32() == workers[1]).GetProperty("IsFrozen").GetBoolean();
            async Task ChooseAsync(string entry)
            {
                var menu = await _app.InvokeAsync("od.debug.context-menu", "ThreadsPad", workers[1].ToString(), entry);
                Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
            }
            await ChooseAsync("Freeze");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(IsFrozenAsync, TimeSpan.FromSeconds(10)), "The thread is not frozen.");
            await ChooseAsync("Thaw");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !await IsFrozenAsync(), TimeSpan.FromSeconds(10)), "The thread is still frozen.");

            // A double click on a worker's frame goes there, and the next step is that thread's.
            string waitFor = Frames(shared).Single(f => f.Contains("WaitFor") && !f.Contains("RunWorkers"));
            Assert.True((await _app.InvokeAsync("od.debug.switch-thread", workers[0], waitFor)).GetProperty("success").GetBoolean());
            var location = await _app.InvokeAsync("od.debug.location");
            Assert.InRange(location.GetProperty("currentLine").GetInt32(), FindLine(ProgramPath, "started.Signal();"), FindLine(ProgramPath, "started.Signal();") + 1);
            current = (await PadItemsAsync("ParallelStacksPad")).Single(b => b.GetProperty("Current").GetString() != null);
            Assert.Equal(waitFor, current.GetProperty("Current").GetString());
            Assert.Equal(new[] { "started", "finish", "number" }, (await PadItemsAsync("LocalVarPad")).Select(l => l.GetProperty("Name").GetString()));

            // Back in the main thread from the Threads window, the step runs finish.Set().
            int main = threads.Select(t => t.GetProperty("ID").GetInt32()).Single(id => boxes.Single(b => b.GetProperty("Current").GetString() != null).GetProperty("Threads")[0].GetInt32() == id);
            Assert.True((await _app.InvokeAsync("od.debug.switch-thread", main)).GetProperty("success").GetBoolean());
            Assert.Equal(FindLine(ProgramPath, "finish.Set();"), (await _app.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32());
            await _app.InvokeAsync("od.debug.step-over");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await _app.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32() == FindLine(ProgramPath, "finish.Set();") + 1, TimeSpan.FromSeconds(10)),
                "The step was not the main thread's.");
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task FlaggedThreads_StayFlagged_AndCanBeShownAlone()
    {
        try
        {
            await StartAtAsync("finish.Set();");
            var threads = await PadItemsAsync("ThreadsPad");
            int[] workers = threads.Where(t => t.GetProperty("Name").GetString()!.StartsWith("worker ")).Select(t => t.GetProperty("ID").GetInt32()).Order().ToArray();
            Assert.Equal(2, workers.Length);
            Assert.All(threads, t => Assert.False(t.GetProperty("IsFlagged").GetBoolean()));

            async Task ChooseAsync(int thread, string entry)
            {
                var menu = await _app.InvokeAsync("od.debug.context-menu", "ThreadsPad", thread.ToString(), entry);
                Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
            }
            async Task<int[]> FlaggedAsync() => (await PadItemsAsync("ThreadsPad")).Where(t => t.GetProperty("IsFlagged").GetBoolean()).Select(t => t.GetProperty("ID").GetInt32()).Order().ToArray();
            static int[] Ids(System.Text.Json.JsonElement result) => result.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("ID").GetInt32()).Order().ToArray();

            // Flag both workers from the context menu, then take one flag away again.
            await ChooseAsync(workers[0], "Flag");
            await ChooseAsync(workers[1], "Flag");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await FlaggedAsync()).SequenceEqual(workers), TimeSpan.FromSeconds(10)), "The workers are not flagged.");
            await ChooseAsync(workers[1], "Unflag");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await FlaggedAsync()).SequenceEqual(new[] { workers[0] }), TimeSpan.FromSeconds(10)), "The flag stayed.");

            // Show Flagged Threads Only lists the flagged worker alone, and every thread again once it is cleared.
            var only = await _app.InvokeAsync("od.debug.threads-pad.flagged-only", true);
            Assert.Equal(new[] { workers[0] }, Ids(only));
            var all = await _app.InvokeAsync("od.debug.threads-pad.flagged-only", false);
            // The list can have grown meanwhile.
            Assert.Subset(Ids(all).ToHashSet(), threads.Select(t => t.GetProperty("ID").GetInt32()).ToHashSet());

            // A flag stays when the program stops again: the main thread's, which goes on after the step.
            int main = (await PadItemsAsync("ParallelStacksPad")).Single(b => b.GetProperty("Current").GetString() != null).GetProperty("Threads")[0].GetInt32();
            await ChooseAsync(main, "Flag");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await FlaggedAsync()).Contains(main), TimeSpan.FromSeconds(10)), "The main thread is not flagged.");
            await _app.InvokeAsync("od.debug.step-over");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await _app.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32() == FindLine(ProgramPath, "finish.Set();") + 1, TimeSpan.FromSeconds(10)),
                "The step did not stop.");
            var flagged = await FlaggedAsync();
            Assert.Contains(main, flagged);
            Assert.DoesNotContain(workers[1], flagged);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.threads-pad.flagged-only", false);
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task Restart_KeepsTheSessionRunning()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            // Restart relaunches the debuggee and attaches again asynchronously, so the action returns while the
            // old session may still be the one debugging (slow Windows ARM64 runner). Wait for the stop of the
            // relaunched debuggee at the same breakpoint: a stop that happens after the restart began.
            // Twice: the second restart starts from what the first one started.
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                var restart = await _app.InvokeAsync("od.debug.restart", 45);
                Assert.True(restart.GetProperty("success").GetBoolean(), $"restart {attempt}: {restart}");
                Assert.True(restart.GetProperty("stopped").GetBoolean(), $"restart {attempt}: {restart}");
                Assert.True(restart.GetProperty("isDebugging").GetBoolean(), $"restart {attempt}: {restart}");
                var location = await _app.InvokeAsync("od.debug.location");
                Assert.Equal(breakpointLine, location.GetProperty("currentLine").GetInt32());
            }
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task LoadedSources_ListTheDebuggeeSources()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            var sources = await _app.InvokeAsync("od.debug.loaded-sources");
            Assert.Contains(sources.EnumerateArray(), s => Normalize(s.GetString()).EndsWith("Program.cs"));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task BreakpointLocations_ListsValidPositions()
    {
        var program = ProgramPath;
        var breakpointLine = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, breakpointLine);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            var locations = await _app.InvokeAsync("od.debug.breakpoint-locations", program, breakpointLine);
            Assert.NotEmpty(locations.EnumerateArray());
            Assert.Contains(locations.EnumerateArray(), l => l.GetProperty("Line").GetInt32() == breakpointLine);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task RunWithoutDebugging_StartsTheProjectWithoutADebugger()
    {
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);

        // Run Without Debugging starts the program and forgets it, as SharpDevelop did. It used to
        // run through a DAP noDebug session, which put the workbench into the debugging state
        // until the program exited (closing a GTK app left the toolbar looking like a live debug
        // session), and before that attached a full debugger.
        var result = await _app.InvokeAsync("od.debug.run-without-debugging", _app.DebugTestProjectPath, 45);
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.False(result.GetProperty("isDebugging").GetBoolean(), "Run Without Debugging must not start a debug session: " + result);
        Assert.Equal(0, result.GetProperty("exitCode").GetInt32());

        var info = await _app.InvokeAsync("od.debug.service-info");
        Assert.False(info.GetProperty("isDebugging").GetBoolean(), info.ToString());
    }

    /// <summary>With UseAppHost=false the SDK writes no launcher: the program is its .dll, which starts with "dotnet".</summary>
    [Fact]
    public async Task RunWithoutDebugging_StartsAProjectWithoutALauncher()
    {
        var work = Path.Combine(Path.GetTempPath(), "od-no-launcher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var project = Path.Combine(work, "NoLauncher.csproj");
            await File.WriteAllTextAsync(project, "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n"
                + "    <TargetFramework>net11.0</TargetFramework>\n    <UseAppHost>false</UseAppHost>\n  </PropertyGroup>\n</Project>\n");
            await File.WriteAllTextAsync(Path.Combine(work, "Program.cs"), "return 7;\n");
            using var build = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet")
            {
                ArgumentList = { "build", project, "-c", "Debug" },
                RedirectStandardOutput = true,
                UseShellExecute = false,
            })!;
            var output = await build.StandardOutput.ReadToEndAsync();
            await build.WaitForExitAsync();
            Assert.True(build.ExitCode == 0, output);
            Assert.False(File.Exists(Path.Combine(work, "bin", "Debug", "net11.0", OperatingSystem.IsWindows() ? "NoLauncher.exe" : "NoLauncher")));

            await _app.InvokeAsync("od.open-solution", project);
            var result = await _app.InvokeAsync("od.debug.run-without-debugging", project, 45);

            Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
            Assert.Equal(7, result.GetProperty("exitCode").GetInt32());
        }
        finally
        {
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath); // let go of the folder
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task Logpoint_LogsItsMessageAndContinues()
    {
        var program = ProgramPath;
        var line = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        var added = await _app.InvokeAsync("od.debug.add-logpoint", program, line, "logpoint {answer}");
        Assert.True(added.GetProperty("success").GetBoolean(), added.ToString());

        try
        {
            // The logpoint continues rather than stopping, so start without waiting for a stop.
            await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, false, 45);
            var logged = await OpenDevelopAppFixture.PollUntilAsync(async () => {
                var output = await _app.InvokeAsync("od.debug.output");
                return (output.GetProperty("text").GetString() ?? string.Empty).Contains("logpoint 42", StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(30));
            Assert.True(logged, "the logpoint should have written its interpolated message to the Debug output");
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    /// <summary>Where the IDE keeps decompiled assemblies: DecompiledCache.DefaultRoot, which needs the decompiler to be compiled here.</summary>
    static string DecompiledFolder => Path.Combine(
        OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        : OperatingSystem.IsMacOS() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches")
        : Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } caches && Path.IsPathRooted(caches) ? caches
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"), "OpenDevelop", "Decompiled");

    // doc/technotes/debugging.md, "Opening an external (decompiled) stack frame".
    [Fact]
    public async Task ExternalFrame_OpensDecompiledSource()
    {
        var program = ProgramPath;
        // Inside the System.Linq Select lambda: the frames below it are System.Linq code with no PDB.
        var line = FindLine(program, "var twice = n * 2;");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, line);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            Assert.Equal(line, start.GetProperty("currentLine").GetInt32());

            // The same path a double-click on the first sourceless call-stack frame takes.
            var opened = await _app.InvokeAsync("od.debug.open-frame", "external");
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            Assert.True(opened.GetProperty("resolved").GetBoolean(), opened.ToString());
            var document = opened.GetProperty("activeDocument").GetString()!;
            // The file in the folder of decompiled assemblies (doc/technotes/decompiled-debugging.md), with the caret on the paused statement.
            Assert.True(document.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                && Path.GetFullPath(document).StartsWith(Path.Combine(DecompiledFolder, "System.Linq-"), StringComparison.OrdinalIgnoreCase), opened.ToString());
            Assert.Contains("System.Linq", document, StringComparison.OrdinalIgnoreCase);
            var caretLine = opened.GetProperty("caretLine").GetInt32();
            Assert.InRange(caretLine, 1, opened.GetProperty("lineCount").GetInt32());
            // IL offset -> sequence point -> caret: ArraySelectIterator.Fill invokes the selector, and the
            // frame is paused inside that call. A missed token or offset match leaves the caret on line 1.
            var caretText = opened.GetProperty("caretLineText").GetString()!;
            Assert.Contains("func(", caretText, StringComparison.Ordinal);
            Assert.True(caretLine > 1, opened.ToString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    // A breakpoint in a decompiled file stops in each iteration of its loop, and again in the next session, where nothing has
    // asked for the module's symbols yet; the stop is shown in that file, with the variables of the frame.
    [Fact]
    public async Task DecompiledSource_BreakpointIsHit_NowAndInTheNextSession()
    {
        var program = ProgramPath;
        var line = FindLine(program, "var twice = n * 2;");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, line);
        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            var opened = await _app.InvokeAsync("od.debug.open-frame", "external");
            var document = opened.GetProperty("activeDocument").GetString()!;
            Assert.StartsWith(DecompiledFolder, Path.GetFullPath(document), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("func(", opened.GetProperty("caretLineText").GetString()!, StringComparison.Ordinal);
            var loopLine = opened.GetProperty("caretLine").GetInt32();
            await _app.InvokeAsync("od.debug.set-breakpoint", document, loopLine);
            // It is sent to the adapter in the background, with the symbols of the module before it: slow on a busy machine
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await _app.InvokeAsync("od.debug.pad-snapshot", "BreakPointsPad")).GetProperty("items").EnumerateArray()
                    .Any(b => Normalize(b.GetProperty("File").GetString()!).Equals(Normalize(document), StringComparison.OrdinalIgnoreCase) && b.GetProperty("IsBound").GetBoolean()), TimeSpan.FromSeconds(30)),
                "the breakpoint in the decompiled file should be bound");
            await _app.InvokeAsync("od.debug.continue");
            await AssertStoppedInTheLoopAsync(document, loopLine);
            await _app.InvokeAsync("od.debug.stop");

            var restarted = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(restarted.GetProperty("stopped").GetBoolean(), restarted.ToString());
            await AssertStoppedInTheLoopAsync(document, loopLine);
            var locals = (await _app.InvokeAsync("od.debug.locals")).EnumerateArray().Select(l => l.GetProperty("Name").GetString()).ToArray();
            Assert.Contains("source", locals);
            Assert.Contains("func", locals);
            // Its caller is in the user's code, and the frame itself is listed although Show External Code is off
            var callStack = (await _app.InvokeAsync("od.debug.pad-snapshot", "CallStackPad")).GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(loopLine, callStack[0].GetProperty("Line").GetInt32());
            Assert.Equal(Normalize(program), Normalize(callStack[1].GetProperty("FilePath").GetString()!), ignoreCase: true);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    async Task AssertStoppedInTheLoopAsync(string document, int line)
    {
        var location = await _app.InvokeAsync("od.debug.location");
        Assert.True(location.GetProperty("stopped").GetBoolean(), location.ToString());
        Assert.Equal(Normalize(document), Normalize(location.GetProperty("currentFile").GetString()!), ignoreCase: true);
        Assert.Equal(line, location.GetProperty("currentLine").GetInt32());
    }

    // Tools > Options > Debugging > Symbols: a server on this machine has the PDB of System.Linq and, by its SourceLink, the source.
    [Fact]
    public async Task ExternalFrame_OpensTheOriginalSource_WithSymbolsFromAServer()
    {
        Assert.SkipUnless(await AdapterTakesTheIdesSymbolsAsync(), "The SharpDbg the application loads does not support decompileExternalCode.");
        const string options = "Debugger.AddIn.Options.DebuggingSymbolsProvider";
        using var server = new System.Net.HttpListener();
        string address = "";
        for (int attempt = 0; address.Length == 0; attempt++)
        {
            string prefix = $"http://127.0.0.1:{Random.Shared.Next(20000, 60000)}/";
            server.Prefixes.Clear();
            server.Prefixes.Add(prefix);
            try { server.Start(); address = prefix; }
            catch (System.Net.HttpListenerException) when (attempt < 20) { }
        }

        var files = new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>();
        var asked = new System.Collections.Concurrent.ConcurrentBag<string>();
        var serving = Task.Run(async () =>
        {
            while (true)
            {
                System.Net.HttpListenerContext context;
                try { context = await server.GetContextAsync(); }
                // The end of the test closes the server, which Windows reports before the server says that it no longer listens
                catch (Exception e) when (e is System.Net.HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                string path = context.Request.Url!.AbsolutePath;
                asked.Add(path);
                if (files.TryGetValue(path, out var content))
                    await context.Response.OutputStream.WriteAsync(content);
                else
                    context.Response.StatusCode = 404;
                context.Response.Close();
            }
        });
        string? document = null;
        try
        {
            foreach (var (setting, value) in new[] { ("useServers", "True"), ("servers", address + "symbols") })
            {
                var saved = await _app.InvokeAsync("od.options.extension-page-save", options, setting, value);
                Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
                Assert.Equal(value, saved.GetProperty("values").GetProperty(setting).GetString());
            }
            await StartAtAsync("var twice = n * 2;");
            var linq = (await PadItemsAsync("LoadedModulesPad")).Select(m => m.GetProperty("Path").GetString()!).Single(p => Path.GetFileName(p) == "System.Linq.dll");
            var (pdb, serverPath) = OpenDevelop.Base.Tests.SyntheticPdb.Create(linq, "/_/src/Original.cs", 3, "{\"documents\":{\"/_/*\":\"" + address + "source/*\"}}");
            files["/symbols/" + serverPath] = pdb;
            files["/source/src/Original.cs"] = System.Text.Encoding.UTF8.GetBytes("// one\n// two\n// the original source\n");

            var opened = await _app.InvokeAsync("od.debug.open-frame", "external");
            Assert.True(opened.GetProperty("success").GetBoolean(), opened + " asked: " + string.Join(", ", asked));
            document = opened.GetProperty("activeDocument").GetString();
            Assert.True(document!.EndsWith("Original.cs"), opened + " asked: " + string.Join(", ", asked));
            Assert.Equal("// the original source", opened.GetProperty("caretLineText").GetString());
            Assert.Null(opened.GetProperty("decompiledType").GetString());
            Assert.Equal(2, asked.Count);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.options.extension-page-save", options, "useServers", "False");
            server.Stop();
            await serving;
            // The copy of the source is kept per user, not in this run's configuration directory.
            if (document != null && document.EndsWith("Original.cs"))
            {
                File.SetAttributes(document, FileAttributes.Normal);
                File.Delete(document);
            }
        }
    }

    // doc/technotes/decompiled-debugging.md: with the option of the decompiler off NOTHING is decompiled while debugging, by anyone (neither the add-in nor
    // the adapter). It needs a SharpDbg that takes the IDE's symbols (decompileExternalCode): an older one decompiles by itself.
    [Fact]
    public async Task ExternalFrame_WithDecompilingWhileDebuggingOff_DecompilesNothing()
    {
        Assert.SkipUnless(await AdapterTakesTheIdesSymbolsAsync(), "The SharpDbg the application loads does not support decompileExternalCode; it decompiles by itself.");

        const string DecompilerOptions = "OpenDevelop.AssemblyProjects.DecompilerOptionsPage";
        var started = DateTime.UtcNow;
        var saved = await _app.InvokeAsync("od.options.extension-page-save", DecompilerOptions, "decompileWhileDebugging", "False");
        Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
        try
        {
            await AssertTheFirstExternalFrameIsNotDecompiledAsync(started);
        }
        finally
        {
            // The application is shared by the tests that follow.
            await _app.InvokeAsync("od.options.extension-page-save", DecompilerOptions, "decompileWhileDebugging", "True");
        }
    }

    /// <summary>
    /// Stops in the System.Linq lambda of DebugTestApp and opens the first external frame the way a call-stack double-click does: the adapter asks the IDE for
    /// symbols and nobody supplies any. Nothing may be resolved or opened, and nothing may be written by the add-in or by the adapter itself.
    /// </summary>
    async Task AssertTheFirstExternalFrameIsNotDecompiledAsync(DateTime started)
    {
        var program = ProgramPath;
        var line = FindLine(program, "var twice = n * 2;");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, line);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            var opened = await _app.InvokeAsync("od.debug.open-frame", "external");
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            var resolvedFile = opened.GetProperty("resolvedFilePath");
            // An adapter that decompiles by itself would have returned its virtual decompiled/... path here
            Assert.True(resolvedFile.ValueKind == JsonValueKind.Null || string.IsNullOrEmpty(resolvedFile.GetString()), opened.ToString());
            var document = opened.GetProperty("activeDocument").GetString()!;
			// The test runner and the unpacked IDE workspace may live on different Windows drives.
			// The active source must still be the ordinary DebugTestApp Program.cs, not a virtual
			// decompiled document; its absolute checkout prefix is intentionally not an invariant.
            var status = await _app.InvokeAsync("od.status-bar.message");
            Assert.Contains("Decompile code without symbols while debugging", status.GetProperty("message").GetString());
			Assert.EndsWith("/tests/fixtures/DebugTestApp/Program.cs", Normalize(document), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ilspy:", document, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
        // The message was about that frame, and goes with it.
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await _app.InvokeAsync("od.status-bar.message")).GetProperty("message").GetString()
            is not { } message || !message.Contains("There is no source"), TimeSpan.FromSeconds(10)), "The status bar still speaks of the frame.");

        // The add-in wrote no symbols for the module during this test. The folder is the user's, so an earlier run may have written some.
        var cache = DecompiledFolder;
        if (Directory.Exists(cache))
            Assert.DoesNotContain(Directory.EnumerateDirectories(cache, "System.Linq-*").SelectMany(folder => Directory.EnumerateFiles(folder, "symbols-*")), f => File.GetLastWriteTimeUtc(f) >= started);
        // ...and the adapter did not write to its own cache either. The path is the adapter's own formula (sharpdbg ManagedDebugger_FrameSourceInfo.cs:
        // LocalApplicationData/Temp/SharpIdeSymbolCache; on macOS ~/Library/Application Support/Temp/...), computed here with the same call by the same user.
        // Not existing at all also means nothing was written, so the guard is not a way to skip the claim.
        var adapterCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "SharpIdeSymbolCache");
        if (Directory.Exists(adapterCache))
            Assert.DoesNotContain(Directory.EnumerateFiles(adapterCache, "*", SearchOption.AllDirectories), f => File.GetLastWriteTimeUtc(f) >= started);
    }

    /// <summary>
    /// True when the SharpDbg the RUNNING application loads advertises <c>supportsClientSymbols</c> (takes the IDE's symbols). The location is asked
    /// of the application, not guessed: the Debugger add-in's manifest directory (od.addins) is where its SharpDbg.Application.dll sits, whether
    /// the application runs from the source tree's AddIns folder or from an installed build (OPENDEVELOP_APP_PATH).
    /// </summary>
    async Task<bool> AdapterTakesTheIdesSymbolsAsync()
    {
        var addins = await _app.InvokeAsync("od.addins");
        var debugger = addins.GetProperty("addins").EnumerateArray()
            .FirstOrDefault(a => a.GetProperty("fileName").GetString()!.EndsWith("Debugger.AddIn.addin", StringComparison.OrdinalIgnoreCase));
        if (debugger.ValueKind != JsonValueKind.Object)
            return false;
        var adapter = Path.Combine(Path.GetDirectoryName(debugger.GetProperty("fileName").GetString()!)!, "SharpDbg.Application.dll");
        if (!File.Exists(adapter))
            return false;
        // A C# string literal is stored as UTF-16 in the assembly
        return File.ReadAllBytes(adapter).AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes("supportsClientSymbols")) >= 0;
    }

    // doc/technotes/debugging.md, "Eval window": dot-completion keeps working once an external frame is open.
    [Fact]
    public async Task ExternalFrame_ConsoleCompletionResolvesInTheNearestUserFrame()
    {
        var program = ProgramPath;
        var line = FindLine(program, "var twice = n * 2;");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, line);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            // A frame with real source is its own completion context, and `numbers.` (an int[] local of
            // Main, captured by the lambda) completes to array members.
            // The labels come from the language service, which may still be loading the project when the
            // breakpoint is hit on a slow machine; until it has, it answers from the namespace scope
            // instead, so wait for the member itself rather than for any label at all.
            JsonElement own = default;
            var ownCompleted = await OpenDevelopAppFixture.PollUntilAsync(async () => {
                own = await _app.InvokeAsync("od.debug.console-completions", "numbers.");
                return own.GetProperty("labels").EnumerateArray().Any(l => l.GetString() == "Length");
            }, TimeSpan.FromSeconds(60));
            Assert.True(ownCompleted, own.ToString());
            Assert.True(own.GetProperty("hasContext").GetBoolean(), own.ToString());
            Assert.EndsWith("Program.cs", own.GetProperty("file").GetString());
            Assert.Equal(line, own.GetProperty("line").GetInt32());

            // Open the sourceless System.Linq frame (what a double-click does): the context becomes
            // the nearest user-code caller instead of nothing, and the same expression still completes.
            var opened = await _app.InvokeAsync("od.debug.open-frame", "external");
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            JsonElement inherited = default;
            var inheritedCompleted = await OpenDevelopAppFixture.PollUntilAsync(async () => {
                inherited = await _app.InvokeAsync("od.debug.console-completions", "numbers.");
                return inherited.GetProperty("labels").EnumerateArray().Any(l => l.GetString() == "Length");
            }, TimeSpan.FromSeconds(60));
            Assert.True(inheritedCompleted, inherited.ToString());
            Assert.True(inherited.GetProperty("hasContext").GetBoolean(), inherited.ToString());
            Assert.EndsWith("Program.cs", inherited.GetProperty("file").GetString());
            Assert.Contains("Main", inherited.GetProperty("frame").GetString());
            Assert.NotEqual(line, inherited.GetProperty("line").GetInt32());

            // The real path: typing '.' into the console shows the completion popup with the items. The
            // result labels above would pass even if the console editor showed nothing, so check it.
            var typed = await _app.InvokeAsync("od.debug.console-type-dot", "numbers.");
            Assert.True(typed.GetProperty("popupShown").GetBoolean(), typed.ToString());
            Assert.False(string.IsNullOrEmpty(typed.GetProperty("selected").GetString()), typed.ToString());

            // The source document the completion borrowed was put back: the editor text is unchanged.
            var fileText = File.ReadAllText(program);
            Assert.DoesNotContain("numbers.;", fileText);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    // doc/technotes/debugging.md, "Eval window".
    [Fact]
    public async Task DebugConsole_HighlightsAndEvaluates()
    {
        var program = ProgramPath;
        var line = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, line);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            var before = await _app.InvokeAsync("od.debug.console-state");
            Assert.True(before.GetProperty("hasHighlighting").GetBoolean(), before.ToString());
            Assert.Equal("C#", before.GetProperty("highlightingName").GetString());

            // Through the console's own AcceptCommand, i.e. the DAP "repl" evaluate path.
            var evaluated = await _app.InvokeAsync("od.debug.console-eval", "answer + 1");
            Assert.True(evaluated.GetProperty("success").GetBoolean(), evaluated.ToString());
            Assert.Contains("43", evaluated.GetProperty("text").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task BreakAll_StopsARunningProgram()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture"));
        var dll = Path.Combine(dir, "bin", "Debug", "net10.0", "AttachFixture.dll");
        Assert.True(File.Exists(dll), "AttachFixture was not built: " + dll);

        using var process = Process.Start(new ProcessStartInfo(OpenDevelopAppFixture.ResolveDotNetHost())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { dll }
        })!;
        try
        {
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await _app.InvokeAsync("od.debug.clear-breakpoints");

            // Without a session there is nothing to break; it says so at once instead of waiting for a stop.
            var refused = await _app.InvokeAsync("od.debug.break");
            Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());

            var attach = await _app.InvokeAsync("od.debug.attach", process.Id);
            Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());
            // No breakpoint is set. The program sleeps nearly all the time, so it stops in the framework, called from Main.
            // The second round comes after a stop, when the session knows its thread.
            for (int round = 0; round < 2; round++)
            {
                await _app.InvokeAsync("od.debug.continue", false, 0);
                // Continue answers before the program runs again; until then there is nothing to break.
                Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await _app.InvokeAsync("od.debug.location")).GetProperty("isProcessRunning").GetBoolean(),
                    TimeSpan.FromSeconds(30)), "The program did not run again.");
                var broken = await _app.InvokeAsync("od.debug.break", 30);
                Assert.True(broken.GetProperty("stopped").GetBoolean(), broken.ToString());
                Assert.False(broken.GetProperty("isProcessRunning").GetBoolean(), broken.ToString());
                Assert.NotEqual(0, broken.GetProperty("threadId").GetInt32());
                var stack = await _app.InvokeAsync("od.debug.call-stack");
                Assert.Contains("Program.Main", stack.ToString());
            }

            refused = await _app.InvokeAsync("od.debug.break");
            Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [Fact]
    public async Task StepOnlyCurrentThread_KeepsTheOtherThreadsSuspended()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture"));
        var program = Path.Combine(dir, "Program.cs");
        var dll = Path.Combine(dir, "bin", "Debug", "net10.0", "AttachFixture.dll");
        Assert.True(File.Exists(dll), "AttachFixture was not built: " + dll);
        var line = FindLine(program, "var attachMarker = 7;");
        const string options = "Debugger.AddIn.Options.DebuggingOptionsProvider";

        // A second thread of the program counts without pause, so the count tells whether it ran during a step.
        using var process = Process.Start(new ProcessStartInfo(OpenDevelopAppFixture.ResolveDotNetHost())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { dll, "--count" }
        })!;
        try
        {
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await _app.InvokeAsync("od.open-file", program);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            var attach = await _app.InvokeAsync("od.debug.attach", process.Id);
            Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());
            await _app.InvokeAsync("od.debug.set-breakpoint", program, line);
            var continued = await _app.InvokeAsync("od.debug.continue", true, 30);
            Assert.Equal(line, continued.GetProperty("currentLine").GetInt32());
            await _app.InvokeAsync("od.debug.clear-breakpoints");

            async Task<long> CountAsync()
            {
                var value = await _app.InvokeAsync("od.debug.evaluate", "Program.Counter");
                Assert.True(long.TryParse(value.GetProperty("Value").GetString(), out long count), value.ToString());
                return count;
            }

            // Tools > Options > Debugging: with the option on, a step leaves the counting thread where it was.
            var saved = await _app.InvokeAsync("od.options.extension-page-save", options, "stepOnlyCurrentThread", "True");
            Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
            long before = await CountAsync();
            var stepped = await _app.InvokeAsync("od.debug.step-over");
            Assert.Equal(line + 1, stepped.GetProperty("currentLine").GetInt32());
            long afterSingle = await CountAsync();
            Assert.Equal(before, afterSingle);

            // With it off, the other threads run during a step as before. One step can end before a busy machine gives
            // the counting thread a processor, so step on, at most one pass of the loop: that includes its 200 ms sleep.
            saved = await _app.InvokeAsync("od.options.extension-page-save", options, "stepOnlyCurrentThread", "False");
            Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
            bool counted = false;
            for (int step = 0; step < 10 && !counted; step++)
            {
                await _app.InvokeAsync("od.debug.step-over");
                counted = await CountAsync() > afterSingle;
            }
            Assert.True(counted, "The other thread did not run during ordinary steps.");
        }
        finally
        {
            await _app.InvokeAsync("od.options.extension-page-save", options, "stepOnlyCurrentThread", "False");
            await _app.InvokeAsync("od.debug.stop");
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [Fact]
    public async Task ExceptionHelper_ShowsTheException_AndStopsBreakingOnItsType()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture"));
        var program = Path.Combine(dir, "Program.cs");
        var dll = Path.Combine(dir, "bin", "Debug", "net10.0", "AttachFixture.dll");
        Assert.True(File.Exists(dll), "AttachFixture was not built: " + dll);
        var throwLine = FindLine(program, "// fixture-throw-line");
        const string options = "Debugger.AddIn.Options.DebuggingOptionsProvider";
        var flag = Path.Combine(Path.GetTempPath(), "od-exception-helper-" + Guid.NewGuid().ToString("N"));

        // Once the flag file exists, each pass of the program throws an InvalidOperationException and handles it.
        using var process = Process.Start(new ProcessStartInfo(OpenDevelopAppFixture.ResolveDotNetHost())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { dll, "--throw-when", flag }
        })!;
        try
        {
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await _app.InvokeAsync("od.open-file", program);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            var saved = await _app.InvokeAsync("od.options.extension-page-save", options, "pauseOnHandledExceptions", "True");
            Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
            var attach = await _app.InvokeAsync("od.debug.attach", process.Id);
            Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());

            // The program stops where it threw; the card, not a dialog, says what and leaves it stopped there.
            await _app.InvokeAsync("od.debug.continue", false, 0);
            File.WriteAllText(flag, string.Empty);
            JsonElement card = default;
            for (int i = 0; i < 60; i++)
            {
                card = await _app.InvokeAsync("od.debug.exception-card");
                if (card.GetProperty("open").GetBoolean())
                    break;
                await Task.Delay(500);
            }
            Assert.True(card.GetProperty("open").GetBoolean(), card.ToString());
            Assert.Equal("System.InvalidOperationException", card.GetProperty("type").GetString());
            Assert.Equal("The fixture failed on purpose.", card.GetProperty("message").GetString());
            Assert.False(card.GetProperty("IsUnhandled").GetBoolean());
            Assert.True(card.GetProperty("breakOnHandled").GetBoolean());
            Assert.False(card.GetProperty("detailsShown").GetBoolean());
            Assert.StartsWith("System.InvalidOperationException: The fixture failed on purpose.", card.GetProperty("copyText").GetString());
            var location = await _app.InvokeAsync("od.debug.location");
            Assert.Equal(throwLine, location.GetProperty("currentLine").GetInt32());

            card = await _app.InvokeAsync("od.debug.exception-card", "details");
            Assert.True(card.GetProperty("detailsShown").GetBoolean(), card.ToString());

            // Clearing "Break on handled" lists the type as one that does not stop; the program then runs on past it.
            card = await _app.InvokeAsync("od.debug.exception-card", "break-on-handled", "False");
            Assert.True(card.GetProperty("success").GetBoolean(), card.ToString());
            Assert.Equal(new[] { "System.Exception", "!System.InvalidOperationException" },
                card.GetProperty("filters").EnumerateArray().Select(f => f.GetString()).ToArray());
            var running = await _app.InvokeAsync("od.debug.continue", true, 4);
            Assert.False(running.GetProperty("stopped").GetBoolean(), running.ToString());
            card = await _app.InvokeAsync("od.debug.exception-card");
            Assert.False(card.GetProperty("open").GetBoolean(), card.ToString());
        }
        finally
        {
            await _app.InvokeAsync("od.options.extension-page-save", options, "pauseOnHandledExceptions", "False");
            await _app.InvokeAsync("od.debug.exception-card", "close");
            await _app.InvokeAsync("od.debug.stop");
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            try { File.Delete(flag); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task ADump_IsDebugged_ButDoesNotRun()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture"));
        var program = Path.Combine(dir, "Program.cs");
        var dll = Path.Combine(dir, "bin", "Debug", "net10.0", "AttachFixture.dll");
        Assert.True(File.Exists(dll), "AttachFixture was not built: " + dll);
        var dump = Path.Combine(Path.GetTempPath(), "od-dump-" + Guid.NewGuid().ToString("N") + ".dmp");
        try
        {
            var start = new ProcessStartInfo(OpenDevelopAppFixture.ResolveDotNetHost())
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { dll, "--crash" }
            };
            start.Environment["DOTNET_DbgEnableMiniDump"] = "1";
            start.Environment["DOTNET_DbgMiniDumpType"] = "2"; // with the heap
            start.Environment["DOTNET_DbgMiniDumpName"] = dump;
            using (var process = Process.Start(start)!)
            {
                var output = await Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
                Assert.True(File.Exists(dump), string.Concat(output));
            }

            var opened = await _app.InvokeAsync("od.debug.open-dump", dump);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            var location = await _app.InvokeAsync("od.debug.location");
            Assert.Equal(FindLine(program, "// fixture-throw-line"), location.GetProperty("currentLine").GetInt32());
            Assert.False(location.GetProperty("isProcessRunning").GetBoolean());
            var card = await _app.InvokeAsync("od.debug.exception-card");
            for (int i = 0; i < 20 && !card.GetProperty("open").GetBoolean(); i++)
            {
                await Task.Delay(250);
                card = await _app.InvokeAsync("od.debug.exception-card");
            }
            Assert.True(card.GetProperty("open").GetBoolean(), card.ToString());
            Assert.Equal("The fixture failed on purpose.", card.GetProperty("message").GetString());
            Assert.True(card.GetProperty("IsUnhandled").GetBoolean());
            Assert.Contains(await PadItemsAsync("CallStackPad"), f => f.ToString().Contains("Main"));
            Assert.NotEmpty(await PadItemsAsync("ThreadsPad"));

            // Nothing runs, and the session stays where it is.
            var stepped = await _app.InvokeAsync("od.debug.continue", true, 3);
            Assert.False(stepped.GetProperty("stopped").GetBoolean(), stepped.ToString());
            location = await _app.InvokeAsync("od.debug.location");
            Assert.True(location.GetProperty("isDebugging").GetBoolean(), location.ToString());
            Assert.False(location.GetProperty("isProcessRunning").GetBoolean(), location.ToString());

            await _app.InvokeAsync("od.debug.stop");
            // A file that is no dump ends the session again.
            opened = await _app.InvokeAsync("od.debug.open-dump", dll);
            Assert.False(opened.GetProperty("success").GetBoolean(), opened.ToString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.exception-card", "close");
            await _app.InvokeAsync("od.debug.stop");
            File.Delete(dump);
        }
    }

    [Fact]
    public async Task EmbeddedSource_IsShownWhenTheRecordedPathIsMissing()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "EmbeddedSourceFixture"));
        var dll = Path.Combine(dir, "bin", "Debug", "net10.0", "EmbeddedSourceFixture.dll");
        Assert.True(File.Exists(dll), "EmbeddedSourceFixture was not built: " + dll);
        var source = File.ReadAllText(Path.Combine(dir, "Program.cs"));
        var markerLine = FindLine(Path.Combine(dir, "Program.cs"), "var embeddedMarker = 11;");
        const string toolbar = "/SharpDevelop/Pads/BreakpointPad/Toolbar";

        // Its PDB records Program.cs under a folder that does not exist here, and embeds the text.
        using var process = Process.Start(new ProcessStartInfo(OpenDevelopAppFixture.ResolveDotNetHost())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { dll }
        })!;
        try
        {
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            var attach = await _app.InvokeAsync("od.debug.attach", process.Id);
            Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());

            // No file to put a line breakpoint in: a function breakpoint on the method stops in it.
            await _app.InvokeAsync("od.test.queue-dialog-answer", "input", "[\"Work\"]");
            var added = await _app.InvokeAsync("od.menu.invoke-path", toolbar, "Debugger.AddIn.NewFunctionBreakpointCommand");
            Assert.True(added.GetProperty("ran").GetBoolean(), added.ToString());
            var stopped = await _app.InvokeAsync("od.debug.continue", true, 30);
            Assert.True(stopped.GetProperty("stopped").GetBoolean(), stopped.ToString());

            // The editor shows a read-only copy of the embedded text, at the method.
            var shown = stopped.GetProperty("currentFile").GetString();
            Assert.False(string.IsNullOrEmpty(shown), stopped.ToString());
            Assert.Equal("Program.cs", Path.GetFileName(shown));
            Assert.DoesNotContain("NotOnThisMachine", shown);
            Assert.True(File.Exists(shown), shown);
            Assert.Equal(source.ReplaceLineEndings(), File.ReadAllText(shown).ReplaceLineEndings());
            Assert.True(new FileInfo(shown).IsReadOnly, shown);
            Assert.InRange(stopped.GetProperty("currentLine").GetInt32(), markerLine - 1, markerLine);
        }
        finally
        {
            await _app.InvokeAsync("od.menu.invoke-path", toolbar, "Debugger.AddIn.DeleteAllBreakpointsCommand");
            await _app.InvokeAsync("od.debug.stop");
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [Fact]
    public async Task Attach_ToRunningProcess_StopsAtBreakpoint()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture"));
        var program = Path.Combine(dir, "Program.cs");
        var dll = Path.Combine(dir, "bin", "Debug", "net10.0", "AttachFixture.dll");
        Assert.True(File.Exists(dll), "AttachFixture was not built: " + dll);
        var line = FindLine(program, "var attachMarker = 7;");

        using var process = Process.Start(new ProcessStartInfo(OpenDevelopAppFixture.ResolveDotNetHost())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { dll }
        })!;
        try
        {
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await _app.InvokeAsync("od.open-file", program);
            await _app.InvokeAsync("od.debug.clear-breakpoints");

            var attach = await _app.InvokeAsync("od.debug.attach", process.Id);
            Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());

            await _app.InvokeAsync("od.debug.set-breakpoint", program, line);
            var continued = await _app.InvokeAsync("od.debug.continue", true, 30);
            Assert.Equal(line, continued.GetProperty("currentLine").GetInt32());

            // Disabled or deleted with the pad's buttons, the breakpoint no longer stops the loop it is in; enabled again, it does.
            async Task PressAsync(string command)
                => Assert.True((await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Pads/BreakpointPad/Toolbar", "Debugger.AddIn." + command)).GetProperty("ran").GetBoolean(), command);
            async Task AssertRunsOnAsync(string after)
            {
                await _app.InvokeAsync("od.debug.continue");
                await Task.Delay(1500, TestContext.Current.CancellationToken);
                var info = await _app.InvokeAsync("od.debug.service-info");
                Assert.True(info.GetProperty("isProcessRunning").GetBoolean(), "Stopped again after " + after + ": " + info);
            }
            await PressAsync("DisableAllBreakpointsCommand");
            await AssertRunsOnAsync("Disable All");
            await PressAsync("EnableAllBreakpointsCommand");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                !(await _app.InvokeAsync("od.debug.service-info")).GetProperty("isProcessRunning").GetBoolean(), TimeSpan.FromSeconds(15)), "Enable All did not reach the program.");
            await PressAsync("DeleteAllBreakpointsCommand");
            await AssertRunsOnAsync("Delete All");
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    /// <summary>
    /// A program of the open solution, started by itself with the runtime's switch for changed code: attached to, it takes an edit
    /// that is not saved. It is started through its own executable, which is also what the project names as its output.
    /// </summary>
    [Fact]
    public async Task Attach_ToAProgramStartedForHotReload_AppliesAnEdit()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture"));
        var source = Path.Combine(dir, "Program.cs");
        const string before = "\"echo: \"";
        var token = TestContext.Current.CancellationToken;
        Assert.True((await _app.InvokeAsync("od.open-solution", Path.Combine(dir, "AttachFixture.csproj"))).GetProperty("success").GetBoolean());
        var built = await _app.InvokeAsync("od.build-solution");
        Assert.True(built.GetProperty("success").GetBoolean(), built.ToString());

        using var process = Process.Start(new ProcessStartInfo(Path.Combine(dir, "bin", "Debug", "net10.0", "AttachFixture" + (OperatingSystem.IsWindows() ? ".exe" : "")))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            Environment = {
                ["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug",
                ["DOTNET_ROOT"] = Path.GetDirectoryName(OpenDevelopAppFixture.ResolveDotNetHost())
            }
        })!;
        async Task<string?> AskAsync()
        {
            await process.StandardInput.WriteLineAsync("hello");
            await process.StandardInput.FlushAsync(token);
            return await process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(30), token);
        }
        try
        {
            Assert.Equal("echo: hello", await AskAsync());
            // Attached to at once, before the project is loaded
            Assert.True((await _app.InvokeAsync("od.open-solution", Path.Combine(dir, "AttachFixture.csproj"))).GetProperty("success").GetBoolean());
            var attach = await _app.InvokeAsync("od.debug.attach", process.Id);
            Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                var session = await _app.InvokeAsync("od.hot-reload.session");
                return session.GetProperty("active").GetBoolean() && session.GetProperty("state").GetString() == "Ready";
            }, TimeSpan.FromSeconds(60)), "No Hot Reload: " + await _app.InvokeAsync("od.hot-reload.session") + await _app.InvokeAsync("od.debug.output"));

            await _app.InvokeAsync("od.open-file", source);
            await _app.InvokeAsync("od.file.replace-text", source, before, "\"changed: \"");
            // Refused, to be tried again, until the project's references are known.
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
                await _app.InvokeAsync("od.hot-reload.apply-command");
                return await AskAsync() == "changed: hello";
            }, TimeSpan.FromSeconds(90)), "The edit was not applied: " + await _app.InvokeAsync("od.hot-reload.session"));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.close-all-document-views");
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    /// <summary>The same program without the switch cannot take edits, and the IDE says so when it attaches.</summary>
    [Fact]
    public async Task Attach_ToAProgramNotStartedForHotReload_SaysSo()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture"));
        Assert.True((await _app.InvokeAsync("od.open-solution", Path.Combine(dir, "AttachFixture.csproj"))).GetProperty("success").GetBoolean());
        var built = await _app.InvokeAsync("od.build-solution");
        Assert.True(built.GetProperty("success").GetBoolean(), built.ToString());
        var start = new ProcessStartInfo(Path.Combine(dir, "bin", "Debug", "net10.0", "AttachFixture" + (OperatingSystem.IsWindows() ? ".exe" : "")))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            Environment = { ["DOTNET_ROOT"] = Path.GetDirectoryName(OpenDevelopAppFixture.ResolveDotNetHost()) }
        };
        start.Environment.Remove("DOTNET_MODIFIABLE_ASSEMBLIES");
        using var process = Process.Start(start)!;
        try
        {
            await process.StandardInput.WriteLineAsync("hello");
            await process.StandardInput.FlushAsync(TestContext.Current.CancellationToken);
            Assert.Equal("echo: hello", await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(30)));
            var attach = await _app.InvokeAsync("od.debug.attach", process.Id);
            Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());
            string output = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (output = (await _app.InvokeAsync("od.debug.output")).ToString()).Contains("Attached to process " + process.Id), TimeSpan.FromSeconds(60)), output);
            Assert.Contains("No Hot Reload: the program was not started with DOTNET_MODIFIABLE_ASSEMBLIES=debug", output);
            Assert.DoesNotContain("Hot Reload enabled for", output);
            Assert.False((await _app.InvokeAsync("od.hot-reload.session")).GetProperty("active").GetBoolean());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    /// <summary>Each program has an adapter of its own: both stop, the pads follow one, and Continue moves on to the other.</summary>
    [Fact]
    public async Task TwoPrograms_AreDebuggedAtOnce_AndTheWindowsFollowOne()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture"));
        var program = Path.Combine(dir, "Program.cs");
        var dll = Path.Combine(dir, "bin", "Debug", "net10.0", "AttachFixture.dll");
        Assert.True(File.Exists(dll), "AttachFixture was not built: " + dll);
        var line = FindLine(program, "var attachMarker = 7;");
        Process Start() => Process.Start(new ProcessStartInfo(OpenDevelopAppFixture.ResolveDotNetHost()) { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { dll } })!;
        async Task<System.Text.Json.JsonElement[]> ProcessesAsync()
            => (await _app.InvokeAsync("od.debug.pad-snapshot", "ProcessesPad")).GetProperty("items").EnumerateArray().ToArray();
        async Task<int> CurrentAsync()
            => int.Parse((await ProcessesAsync()).Single(p => p.GetProperty("IsCurrent").GetBoolean()).GetProperty("ID").GetString()!);
        async Task WaitForBothStoppedAsync()
        {
            var stopped = await OpenDevelopAppFixture.PollUntilAsync(async () => {
                var all = await ProcessesAsync();
                return all.Length == 2 && all.All(p => p.GetProperty("IsStopped").GetBoolean());
            }, TimeSpan.FromSeconds(30));
            Assert.True(stopped, "Both programs should have stopped: " + string.Join(", ", await ProcessesAsync()));
        }
        // A program that stops while another is shown is announced, each time it does: the only sign of a new stop at the same line.
        async Task<int> AnnouncedStopsAsync()
            => (await _app.InvokeAsync("od.debug.output")).GetProperty("text").GetString()!.Split(". It is shown when ").Length - 1;
        async Task WaitForAnnouncedStopAsync(int count)
            => Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => await AnnouncedStopsAsync() >= count, TimeSpan.FromSeconds(30)),
                "The program that is not shown did not stop: " + await _app.InvokeAsync("od.debug.output"));

        const string options = "Debugger.AddIn.Options.DebuggingOptionsProvider";
        using var first = Start();
        using var second = Start();
        try
        {
            // Otherwise the first to stop pauses the other one wherever it is, also between two breakpoints
            await _app.InvokeAsync("od.options.extension-page-save", options, "breakAllProcesses", "False");
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await _app.InvokeAsync("od.open-file", program);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            foreach (var process in new[] { first, second })
            {
                var attach = await _app.InvokeAsync("od.debug.attach", process.Id);
                Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());
            }
            Assert.Equal(new[] { first.Id, second.Id }, (await ProcessesAsync()).Select(p => int.Parse(p.GetProperty("ID").GetString()!)));

            int announced = await AnnouncedStopsAsync();
            await _app.InvokeAsync("od.debug.set-breakpoint", program, line);
            await WaitForBothStoppedAsync();
            await WaitForAnnouncedStopAsync(announced + 1);
            Assert.Equal(line, (await _app.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32());

            // The one shown runs on and the other, which has waited, is shown.
            int shown = await CurrentAsync(), other = shown == first.Id ? second.Id : first.Id;
            await _app.InvokeAsync("od.debug.continue");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => await CurrentAsync() == other, TimeSpan.FromSeconds(15)), "The other program was not shown.");
            // Until its adapter reports that it runs, the program counts as stopped where it was; it has to stop again before it is chosen.
            await WaitForAnnouncedStopAsync(announced + 2);
            await WaitForBothStoppedAsync();

            // The other windows follow the program chosen.
            var selected = await _app.InvokeAsync("od.debug.select-process", shown);
            Assert.Equal(shown, selected.GetProperty("current").GetInt32());
            var stack = (await _app.InvokeAsync("od.debug.pad-snapshot", "CallStackPad")).GetProperty("items").EnumerateArray().ToArray();
            Assert.Contains("Work", stack[0].GetProperty("Name").GetString());
            Assert.Equal(line, (await _app.InvokeAsync("od.debug.location")).GetProperty("currentLine").GetInt32());

            // The toolbar's list shows the same program, and choosing there works as in the window.
            var list = await _app.InvokeAsync("od.debug.process-list");
            Assert.True(list.GetProperty("visible").GetBoolean(), list.ToString());
            Assert.Equal(2, list.GetProperty("items").GetArrayLength());
            Assert.Equal(shown, list.GetProperty("selected").GetInt32());
            await _app.InvokeAsync("od.debug.process-list", other);
            Assert.Equal(other, await CurrentAsync());
            list = await _app.InvokeAsync("od.debug.process-list", shown);
            Assert.Equal(shown, list.GetProperty("selected").GetInt32());
            Assert.Equal(shown, await CurrentAsync());

            // One program ends; the other is still debugged.
            (shown == first.Id ? first : second).Kill();
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await ProcessesAsync()).Length == 1, TimeSpan.FromSeconds(15)), "The ended program is still listed.");
            Assert.Equal(other, await CurrentAsync());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !(await _app.InvokeAsync("od.debug.process-list")).GetProperty("visible").GetBoolean(),
                TimeSpan.FromSeconds(15)), "One program needs no list.");
            Assert.True((await _app.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean());

            await _app.InvokeAsync("od.debug.stop");
            Assert.False((await _app.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean());
            Assert.Empty(await ProcessesAsync());
        }
        finally
        {
            await _app.InvokeAsync("od.options.extension-page-save", options, "breakAllProcesses", "True");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            await _app.InvokeAsync("od.debug.stop");
            foreach (var process in new[] { first, second })
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
    }

    [Fact]
    public async Task ShowExternalCode_Toggles()
    {
        var hidden = await _app.InvokeAsync("od.debug.show-external-code", false);
        Assert.False(hidden.GetProperty("showExternalCode").GetBoolean(), hidden.ToString());
        var shown = await _app.InvokeAsync("od.debug.show-external-code", true);
        Assert.True(shown.GetProperty("showExternalCode").GetBoolean(), shown.ToString());
        await _app.InvokeAsync("od.debug.show-external-code", false); // restore the default
    }

    // The margin (no column) and the Toggle Breakpoint command (the caret's column) both refuse a line without code.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task BlankLine_TakesNoBreakpoint(int column)
    {
        var program = ProgramPath;
        var lines = File.ReadAllLines(program);
        var blank = Array.FindIndex(lines, string.IsNullOrWhiteSpace) + 1;
        Assert.True(blank > 0, "The fixture has no blank line: " + program);

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");

        var refused = await _app.InvokeAsync("od.debug.set-breakpoint", program, blank, column);
        Assert.Empty(refused.GetProperty("lines").EnumerateArray());
        if (column == 0) Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());
    }

    [Fact]
    public async Task Breakpoints_EnableDisableAndDeleteAll()
    {
        var program = ProgramPath;
        var first = FindLine(program, "var greeting = \"Hello, Debugger!\";");
        var second = FindLine(program, "var answer = 42;");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, first);
        await _app.InvokeAsync("od.debug.set-breakpoint", program, second);

        var disabled = await _app.InvokeAsync("od.debug.set-all-breakpoints-enabled", false);
        Assert.Equal(2, disabled.GetProperty("count").GetInt32());
        var enabled = await _app.InvokeAsync("od.debug.set-all-breakpoints-enabled", true);
        Assert.Equal(2, enabled.GetProperty("count").GetInt32());

        var pad = await _app.InvokeAsync("od.debug.pad-snapshot", "BreakPointsPad");
        Assert.Equal(2, pad.GetProperty("items").GetArrayLength());

        var deleted = await _app.InvokeAsync("od.debug.delete-all-breakpoints");
        Assert.Equal(2, deleted.GetProperty("count").GetInt32());
        pad = await _app.InvokeAsync("od.debug.pad-snapshot", "BreakPointsPad");
        Assert.Equal(0, pad.GetProperty("items").GetArrayLength());
    }

    // Breakpoint groups, as in Visual Studio: the Breakpoints window groups the breakpoints by label or by file, and a group's check
    // box enables or disables all of its breakpoints.
    [Fact]
    public async Task BreakpointGroups_GroupByLabelOrFile_AndToggleAGroup()
    {
        var program = ProgramPath;
        var lambda = FindLine(program, "var twice = n * 2;");
        var twice = FindLine(program, "return value * 2;");
        var add = FindLine(program, "return left + right;");
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        foreach (var line in new[] { lambda, twice, add })
            await _app.InvokeAsync("od.debug.set-breakpoint", program, line);
        await _app.InvokeAsync("od.debug.breakpoint-rules", program, add, "labels", "sum, first");
        await _app.InvokeAsync("od.debug.breakpoint-rules", program, twice, "labels", "sum");
        static JsonElement Group(JsonElement result, string name)
            => result.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("name").GetString() == name);
        static int[] Lines(JsonElement group) => group.GetProperty("lines").EnumerateArray().Select(l => l.GetInt32()).Order().ToArray();
        try
        {
            var byLabel = await _app.InvokeAsync("od.debug.breakpoint-groups", "Label");
            Assert.True(byLabel.GetProperty("success").GetBoolean(), byLabel.ToString());
            Assert.Equal(3, byLabel.GetProperty("groups").GetArrayLength());
            Assert.Equal(new[] { twice, add }.Order(), Lines(Group(byLabel, "sum")));
            Assert.Equal(new[] { add }, Lines(Group(byLabel, "first")));
            Assert.Equal(new[] { lambda }, Lines(Group(byLabel, "(no label)")));
            Assert.True(Group(byLabel, "sum").GetProperty("enabled").GetBoolean());

            // The group's check box disables both of its breakpoints; "first" shares one of them.
            var toggled = await _app.InvokeAsync("od.debug.breakpoint-groups", "", "sum");
            Assert.False(Group(toggled, "sum").GetProperty("enabled").GetBoolean());
            Assert.False(Group(toggled, "first").GetProperty("enabled").GetBoolean());
            Assert.True(Group(toggled, "(no label)").GetProperty("enabled").GetBoolean());

            // By file: one group, partly enabled.
            var byFile = await _app.InvokeAsync("od.debug.breakpoint-groups", "File");
            var file = byFile.GetProperty("groups").EnumerateArray().Single();
            Assert.Equal(program, file.GetProperty("name").GetString());
            Assert.Equal(JsonValueKind.Null, file.GetProperty("enabled").ValueKind);
            // Clicking a partly enabled group enables all of it.
            var enabled = await _app.InvokeAsync("od.debug.breakpoint-groups", "", "Program.cs");
            Assert.True(enabled.GetProperty("groups")[0].GetProperty("enabled").GetBoolean());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.breakpoint-groups", "None");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    // A temporary breakpoint goes after its stop, one that waits for another is passed until that one is hit, and a filter limits
    // one to a thread. All of it survives an export and an import; the window's search finds a breakpoint by its label.
    [Fact]
    public async Task Breakpoints_TemporaryWaitingAndFiltered_SurviveExportAndImport()
    {
        var program = ProgramPath;
        var lambda = FindLine(program, "var twice = n * 2;");
        var twice = FindLine(program, "return value * 2;");
        var add = FindLine(program, "return left + right;");
        var signal = FindLine(program, "started.Signal();");
        // Beside the program, so the file names it by a relative path
        var file = Path.Combine(Path.GetDirectoryName(program)!, "od-breakpoints-" + Guid.NewGuid().ToString("N") + ".json");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        foreach (var line in new[] { lambda, twice, add, signal })
            await _app.InvokeAsync("od.debug.set-breakpoint", program, line);
        async Task RuleAsync(int line, string rule, string value)
        {
            var set = await _app.InvokeAsync("od.debug.breakpoint-rules", program, line, rule, value);
            Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());
        }
        await RuleAsync(lambda, "temporary", "true");
        // Twice runs before Add, which it waits for: it never stops
        await RuleAsync(twice, "waitFor", add.ToString());
        await RuleAsync(signal, "filter", "ThreadName = \"worker 2\"");
        await RuleAsync(add, "labels", "sum, first");

        try
        {
            var exported = await _app.InvokeAsync("od.debug.breakpoints-file", "export", file);
            Assert.True(exported.GetProperty("success").GetBoolean(), exported.ToString());
            var text = exported.GetProperty("text").GetString()!;
            Assert.Contains("\"file\": \"Program.cs\"", text, StringComparison.Ordinal);
            Assert.Contains("\"temporary\": true", text, StringComparison.Ordinal);
            Assert.Contains("\"waitFor\"", text, StringComparison.Ordinal);
            await _app.InvokeAsync("od.debug.delete-all-breakpoints");
            var imported = await _app.InvokeAsync("od.debug.breakpoints-file", "import", file);
            Assert.Equal(4, imported.GetProperty("added").GetInt32());
            Assert.Equal(0, (await _app.InvokeAsync("od.debug.breakpoints-file", "import", file)).GetProperty("added").GetInt32());

            await _app.InvokeAsync("od.debug.breakpoints-search", "first");
            var found = (await _app.InvokeAsync("od.debug.pad-snapshot", "BreakPointsPad")).GetProperty("items");
            Assert.Equal(1, found.GetArrayLength());
            Assert.Equal(add, found[0].GetProperty("Line").GetInt32());
            await _app.InvokeAsync("od.debug.breakpoints-search", "");
            var all = (await _app.InvokeAsync("od.debug.pad-snapshot", "BreakPointsPad")).GetProperty("items");
            Assert.Equal(4, all.GetArrayLength());
            Assert.Contains(all.EnumerateArray(), item => item.GetProperty("Line").GetInt32() == twice
                && item.GetProperty("Behaviour").GetString()!.EndsWith("Program.cs @line " + add, StringComparison.Ordinal));

            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.Equal(lambda, start.GetProperty("currentLine").GetInt32());
            Assert.Equal("7", (await _app.InvokeAsync("od.debug.evaluate", "n")).GetProperty("Value").GetString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await _app.InvokeAsync("od.debug.pad-snapshot", "BreakPointsPad")).GetProperty("items").GetArrayLength() == 3, TimeSpan.FromSeconds(10)),
                "the temporary breakpoint should have gone after its stop");

            var next = await _app.InvokeAsync("od.debug.continue", true, 30);
            Assert.Equal(add, next.GetProperty("currentLine").GetInt32());
            next = await _app.InvokeAsync("od.debug.continue", true, 30);
            Assert.Equal(signal, next.GetProperty("currentLine").GetInt32());
            Assert.Equal("2", (await _app.InvokeAsync("od.debug.evaluate", "number")).GetProperty("Value").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            if (File.Exists(file)) File.Delete(file);
        }
    }

    // The Breakpoints pad's toolbar buttons and the Call Stack's Show External Code are VS-shaped Commands: run through
    // their generated codons (CommandWrapper and the extension command factory), they change the breakpoints, and the
    // check box follows the setting.
    [Fact]
    public async Task DebuggerCommands_RunThroughTheirMenuCodons()
    {
        const string toolbar = "/SharpDevelop/Pads/BreakpointPad/Toolbar";
        async Task InvokeAsync(string path, string id)
        {
            var result = await _app.InvokeAsync("od.menu.invoke-path", path, id);
            Assert.True(result.GetProperty("ran").GetBoolean(), result.ToString());
            Assert.Equal("extension", result.GetProperty("kind").GetString());
        }
        async Task<bool[]> EnabledStatesAsync()
        {
            var pad = await _app.InvokeAsync("od.debug.pad-snapshot", "BreakPointsPad");
            return pad.GetProperty("items").EnumerateArray()
                .Select(i => (i.TryGetProperty("isEnabled", out var e) ? e : i.GetProperty("IsEnabled")).GetBoolean()).ToArray();
        }

        var program = ProgramPath;
        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, FindLine(program, "var greeting = \"Hello, Debugger!\";"));
        await _app.InvokeAsync("od.debug.set-breakpoint", program, FindLine(program, "var answer = 42;"));

        await InvokeAsync(toolbar, "Debugger.AddIn.DisableAllBreakpointsCommand");
        Assert.Equal(new[] { false, false }, await EnabledStatesAsync());
        await InvokeAsync(toolbar, "Debugger.AddIn.EnableAllBreakpointsCommand");
        Assert.Equal(new[] { true, true }, await EnabledStatesAsync());
        await InvokeAsync(toolbar, "Debugger.AddIn.DeleteAllBreakpointsCommand");
        Assert.Empty(await EnabledStatesAsync());

        const string callStack = "/OpenDevelop/Extensibility/ContextMenus/Debugger.CallStack";
        async Task<bool> ShowExternalCodeCheckedAsync()
        {
            var menu = await _app.InvokeAsync("od.menu.describe-path", callStack);
            return menu.GetProperty("items").EnumerateArray().Single().GetProperty("isChecked").GetBoolean();
        }
        await _app.InvokeAsync("od.debug.show-external-code", false);
        try {
            await InvokeAsync(callStack, "Debugger.AddIn.ToggleShowExternalCodeCommand");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(ShowExternalCodeCheckedAsync, TimeSpan.FromSeconds(10)),
                "Show External Code is not checked after the command turned it on");
            // The setting changed elsewhere (od.debug.show-external-code) also moves the check box.
            await _app.InvokeAsync("od.debug.show-external-code", false);
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !await ShowExternalCodeCheckedAsync(), TimeSpan.FromSeconds(10)),
                "Show External Code is still checked after the setting was turned off");
        } finally {
            await _app.InvokeAsync("od.debug.show-external-code", false);
        }
    }

    [Fact]
    public async Task Modules_CarrySymbolStatus()
    {
        var program = ProgramPath;
        var line = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, line);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            var modules = await _app.InvokeAsync("od.debug.modules");
            Assert.Contains(modules.EnumerateArray(), m =>
                (m.GetProperty("Name").GetString() ?? string.Empty) == "DebugTestApp.dll"
                && (m.GetProperty("SymbolStatus").GetString() ?? string.Empty) == "Symbols loaded.");

            var pad = await _app.InvokeAsync("od.debug.pad-snapshot", "LoadedModulesPad");
            Assert.True(pad.GetProperty("found").GetBoolean());
            Assert.Contains(pad.GetProperty("items").EnumerateArray(), i =>
                (i.GetProperty("Name").GetString() ?? string.Empty) == "DebugTestApp.dll"
                && (i.GetProperty("Symbols").GetString() ?? string.Empty) == "Symbols loaded.");
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    [Fact]
    public async Task Evaluate_ExposesDapExpressionFeatures()
    {
        var program = ProgramPath;
        var line = FindLine(program, "var message = ComputeGreeting(\"World\");");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await _app.InvokeAsync("od.debug.set-breakpoint", program, line);

        try
        {
            var start = await _app.InvokeAsync("od.debug.start", _app.DebugTestProjectPath, true, 45);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());

            Assert.Equal("42", (await _app.InvokeAsync("od.debug.evaluate", "answer")).GetProperty("Value").GetString());
            // Member access on a string value ("Hello, Debugger!" is 16 characters).
            Assert.Equal("16", (await _app.InvokeAsync("od.debug.evaluate", "greeting.Length")).GetProperty("Value").GetString());
            // DAP evaluate returns the debugger's display value. The Visual Studio-only ,nq
            // formatter is not part of the DAP contract, so string results retain their quotes.
            Assert.Equal("\"Hello, Debugger!\"", (await _app.InvokeAsync("od.debug.evaluate", "greeting")).GetProperty("Value").GetString());
            // The $pid pseudo-variable.
            Assert.True(int.TryParse((await _app.InvokeAsync("od.debug.evaluate", "$pid")).GetProperty("Value").GetString(), out var pid) && pid > 0);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
        }
    }

    /// <summary>
    /// A real click on an empty line of the Icon Bar adds a breakpoint, hovering it shows its popup,
    /// moving away closes it, and a second click removes it - SharpDevelop's gutter behaviour.
    /// On LibreWPF the empty gutter was not hittable (the margin draws nothing there and relies on a
    /// HitTestCore override), so the click reached the Grid behind it and nothing happened; the
    /// breakpoint popup then threw "No portable popup host accepted this owner" on hover, and moving
    /// away threw from PointFromScreen on the never-shown popup. Only real pointer input reaches
    /// these paths: od.debug.set-breakpoint does not.
    /// </summary>
    [Fact]
    public async Task IconBarClick_AddsAndRemovesABreakpointOnAnEmptyLine()
    {
        var program = ProgramPath;
        // A plain statement: no declaration (outline) bookmark shares the line.
        var line = FindLine(program, "var greeting = \"Hello, Debugger!\";");

        await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        await _app.InvokeAsync("od.open-file", program);
        await _app.InvokeAsync("od.debug.clear-breakpoints");
        await using var editorArea = await _app.GiveTheEditorTheWindowAsync();
        try
        {
            async Task<bool> HasBreakpointAsync()
            {
                var snapshot = await _app.InvokeAsync("od.editor.icon-bar-bookmarks");
                return snapshot.GetProperty("bookmarks").EnumerateArray().Any(bookmark =>
                    bookmark.GetProperty("type").GetString() == "BreakpointBookmark"
                    && bookmark.GetProperty("line").GetInt32() == line);
            }

            // The editor can still be scrolling to the caret an earlier test left (measured: the same gutter line moved
            // 148 px, eight lines, after the point was read, so the press landed on line 2). Aim only once the point has
            // stopped moving across several reads.
            async Task<(double x, double y)> GutterPointAsync()
            {
                (double x, double y) last = default;
                var stableReads = 0;
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
                while (true)
                {
                    var point = await _app.InvokeAsync("od.editor.icon-bar-line-point", line);
                    Assert.True(point.GetProperty("success").GetBoolean(), point.ToString());
                    // mappedLine is null while the visual line under the point is not laid out yet (seen on the
                    // Windows runners mid-scroll): that is "not settled", not a wrong line, so read again.
                    var mapped = point.GetProperty("mappedLine");
                    var current = (x: point.GetProperty("x").GetDouble(), y: point.GetProperty("y").GetDouble());
                    if (mapped.ValueKind == System.Text.Json.JsonValueKind.Null)
                        stableReads = 0;
                    else
                    {
                        Assert.Equal(line, mapped.GetInt32());
                        stableReads = stableReads > 0 && current == last ? stableReads + 1 : 1;
                    }
                    last = current;
                    if (stableReads >= 5)
                        return current;
                    Assert.True(DateTime.UtcNow < deadline, $"The Icon Bar point for line {line} never settled; last read {current}.");
                    await Task.Delay(200);
                }
            }

            // One real click, and the breakpoint state it has to bring about. A failure tells a lost press or release from
            // a click on another line: what the window got, what lies under the point, where the line is now, every bookmark.
            async Task<(double x, double y)> ClickAsync(bool breakpointExpected)
            {
                var (x, y) = await GutterPointAsync();
                var reset = await _app.InvokeAsync("od.pointer-events", true);
                Assert.True(reset.GetProperty("success").GetBoolean(), reset.ToString());

                // The system delivers an event after the call has returned, on a busy machine noticeably later.
                async Task<(int presses, int releases)> DeliveredAsync()
                {
                    var delivery = await _app.InvokeAsync("od.pointer-events", false);
                    return (delivery.GetProperty("count").GetInt32(), delivery.GetProperty("releases").GetArrayLength());
                }

                var pressed = await _app.PressPointerAsync(x, y);
                Assert.True(pressed.GetProperty("ok").GetBoolean(), pressed.ToString());
                await OpenDevelopAppFixture.PollUntilAsync(async () => (await DeliveredAsync()).presses > 0, TimeSpan.FromSeconds(5));
                // Always let the button go, also when the press did not arrive.
                var released = await _app.ReleasePointerAsync(x, y);
                Assert.True(released.GetProperty("ok").GetBoolean(), released.ToString());

                var changed = await OpenDevelopAppFixture.PollUntilAsync(
                    async () => await HasBreakpointAsync() == breakpointExpected, TimeSpan.FromSeconds(10));
                if (!changed || await DeliveredAsync() != (1, 1))
                {
                    var delivery = await _app.InvokeAsync("od.pointer-events", false);
                    // What lay over the Icon Bar there (the Windows runners got a Border, on a 1024x768 screen).
                    var under = await _app.InvokeAsync("od.ui.hit-test-screen", x, y);
                    var linePoint = await _app.InvokeAsync("od.editor.icon-bar-line-point", line);
                    var bookmarks = await _app.InvokeAsync("od.editor.icon-bar-bookmarks");
                    Assert.Fail($"The click on the Icon Bar at line {line} ({x},{y}) had to {(breakpointExpected ? "add" : "remove")} the breakpoint "
                        + $"(done: {changed}) with one press and one release. The window got: {delivery}; under the point: {under}; "
                        + $"the line is now at: {linePoint}; bookmarks: {bookmarks}");
                }
                return (x, y);
            }

            Assert.False(await HasBreakpointAsync());
            var (x, y) = await ClickAsync(breakpointExpected: true);

            // Stay on the breakpoint long enough for its popup, then leave the gutter: both used to throw.
            await Task.Delay(TimeSpan.FromSeconds(2));
            await _app.MovePointerAsync(x + 400, y + 200);
            await Task.Delay(TimeSpan.FromSeconds(1));

            await ClickAsync(breakpointExpected: false);
        }
        finally
        {
            await _app.MovePointerAsync(0, 0);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    [Fact]
    public async Task ForceRunToCursor_PassesTheBreakpointsOnTheWay()
    {
        var twice = FindLine(ProgramPath, "return value * 2;");
        var workers = FindLine(ProgramPath, "RunWorkers();");
        try
        {
            await StartAtAsync("var greeting = ");
            await _app.InvokeAsync("od.debug.set-breakpoint", ProgramPath, twice);

            // Run to Cursor stops at a breakpoint on the way, as Visual Studio's does
            var plain = await _app.InvokeAsync("od.debug.run-to-cursor", workers, false, 30);
            Assert.True(plain.GetProperty("success").GetBoolean(), plain.ToString());
            Assert.Equal(twice, plain.GetProperty("line").GetInt32());

            // Forced, it passes the second call's stop at the same breakpoint and stops at the line
            var forced = await _app.InvokeAsync("od.debug.run-to-cursor", workers, true, 30);
            Assert.True(forced.GetProperty("success").GetBoolean(), forced.ToString());
            Assert.Equal(workers, forced.GetProperty("line").GetInt32());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
        }
    }

    [Fact]
    public async Task SaveDump_WritesTheStoppedProgram_WhichStaysStopped()
    {
        var dump = Path.Combine(Path.GetTempPath(), "od-dump-" + Guid.NewGuid().ToString("N") + ".dmp");
        try
        {
            await StartAtAsync("var answer = 42;");
            var saved = await _app.InvokeAsync("od.debug.save-dump", dump);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            // A heap dump of a running .NET program is megabytes, never a stub
            Assert.True(saved.GetProperty("bytes").GetInt64() > 1_000_000, saved.ToString());

            var target = (await _app.InvokeAsync("od.debug.targets")).GetProperty("targets").EnumerateArray().Single();
            Assert.True(target.GetProperty("stopped").GetBoolean(), target.ToString());
            var step = await _app.InvokeAsync("od.debug.step-over", 30);
            Assert.True(step.GetProperty("stopped").GetBoolean(), "The program no longer stepped after the dump: " + step);

            await _app.InvokeAsync("od.debug.stop");
            var opened = await _app.InvokeAsync("od.debug.open-dump", dump);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened + "\n" + await _app.InvokeAsync("od.debug.output"));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            File.Delete(dump);
        }
    }

    [Fact]
    public async Task Reattach_FindsTheProgramAgain_OnceItRunsAgain()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture", "bin", "Debug", "net10.0"));
        var exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "AttachFixture.exe" : "AttachFixture");
        Assert.True(File.Exists(exe), "AttachFixture was not built with its program file: " + exe);
        // The program file, not the dotnet host, gives the process its own name
        Process Run()
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
            // On Windows the program file finds the runtime of its own architecture by itself, unless a DOTNET_ROOT sends it to
            // another one: the ARM64 runner's names the ARM64 install, whose hostfxr the shared x64 build's program file cannot load
            if (OperatingSystem.IsWindows())
                foreach (var name in new[] { "DOTNET_ROOT", "DOTNET_ROOT(x86)", "DOTNET_ROOT_X86", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64" })
                    info.Environment.Remove(name);
            else
                info.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(OpenDevelopAppFixture.ResolveDotNetHost());
            return Process.Start(info)!;
        }
        async Task<JsonElement> StateAsync() => await _app.InvokeAsync("od.debug.reattach", "state");
        int[] Candidates(JsonElement state) => state.GetProperty("candidates").EnumerateArray().Select(c => c.GetInt32()).ToArray();

        var first = Run();
        Process? second = null;
        try
        {
            Assert.False(first.WaitForExit(1000), "AttachFixture ended at once" + (first.HasExited ? ", exit code " + first.ExitCode : string.Empty));
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            var attach = await _app.InvokeAsync("od.debug.attach", first.Id);
            Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());
            await _app.InvokeAsync("od.debug.stop");
            if (!first.HasExited)
                first.Kill();
            first.WaitForExit(10_000);

            var state = await StateAsync();
            Assert.Equal("AttachFixture", state.GetProperty("name").GetString());
            Assert.Empty(Candidates(state));

            // Started again, it is another process with the same name and program file
            second = Run();
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => Candidates(await StateAsync()).SequenceEqual(new[] { second.Id }), TimeSpan.FromSeconds(10)),
                "Reattach did not find the program run again: " + await StateAsync());
            await _app.InvokeAsync("od.debug.reattach", "run");
            JsonElement targets = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (targets = (await _app.InvokeAsync("od.debug.targets")).GetProperty("targets")).EnumerateArray().Any(t => t.GetProperty("processId") is { ValueKind: JsonValueKind.Number } id && id.GetInt32() == second.Id), TimeSpan.FromSeconds(30)),
                "Reattach did not attach to the program run again: " + targets + "\n" + await _app.InvokeAsync("od.debug.output"));
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            foreach (var process in new[] { first, second })
            {
                if (process == null)
                    continue;
                if (!process.HasExited)
                    process.Kill();
                process.Dispose();
            }
        }
    }

    /// <summary>
    /// Stop lets a program go on that was only attached to, and Debug &gt; Detach one that the IDE started too, each from a
    /// stop at a breakpoint: the breakpoint must be out of its code again.
    /// </summary>
    [Fact]
    public async Task StopAfterAttach_AndDetach_LetTheProgramGoOn()
    {
        var dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture"));
        var source = Path.Combine(dir, "Program.cs");
        var line = FindLine(source, "var attachMarker = 7;");
        var token = TestContext.Current.CancellationToken;
        async Task DetachAsync()
        {
            var detach = await _app.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Debug", "Detach");
            Assert.True(detach.TryGetProperty("ran", out var ran) && ran.GetBoolean(), detach.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !(await _app.InvokeAsync("od.debug.location")).GetProperty("isDebugging").GetBoolean(),
                TimeSpan.FromSeconds(20)), "Detach did not end debugging.");
        }

        using var running = Process.Start(new ProcessStartInfo(OpenDevelopAppFixture.ResolveDotNetHost())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { Path.Combine(dir, "bin", "Debug", "net10.0", "AttachFixture.dll") }
        })!;
        async Task AttachAndStopAtTheBreakpointAsync()
        {
            var attach = await _app.InvokeAsync("od.debug.attach", running.Id, true, 30);
            Assert.True(attach.GetProperty("stopped").GetBoolean(), attach + "\n" + await _app.InvokeAsync("od.debug.output"));
        }
        // It passes the line of the breakpoint several times a second.
        async Task AssertGoesOnAsync(string after)
        {
            Assert.False(running.WaitForExit(2000), "The program ended after " + after + (running.HasExited ? ", exit code " + running.ExitCode : string.Empty));
            await running.StandardInput.WriteLineAsync(after);
            await running.StandardInput.FlushAsync(token);
            Assert.Equal("echo: " + after, await running.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(20), token));
        }

        Process? started = null;
        try
        {
            await _app.InvokeAsync("od.open-solution", Path.Combine(dir, "AttachFixture.csproj"));
            await _app.InvokeAsync("od.open-file", source);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            await _app.InvokeAsync("od.debug.set-breakpoint", source, line);

            await AttachAndStopAtTheBreakpointAsync();
            await _app.InvokeAsync("od.debug.stop");
            await AssertGoesOnAsync("Stop");

            await AttachAndStopAtTheBreakpointAsync();
            await DetachAsync();
            await AssertGoesOnAsync("Detach");

            var start = await _app.InvokeAsync("od.debug.start", Path.Combine(dir, "AttachFixture.csproj"), true, 90);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            var target = (await _app.InvokeAsync("od.debug.targets")).GetProperty("targets").EnumerateArray().Single();
            started = Process.GetProcessById(target.GetProperty("processId").GetInt32());
            await DetachAsync();
            Assert.False(started.WaitForExit(3000), "The program that the IDE started ended after Detach.");
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            foreach (var process in new[] { running, started })
                if (process is { HasExited: false })
                    process.Kill();
            started?.Dispose();
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        }
    }

    [Fact]
    public async Task StepIntoNewInstance_StopsAtItsEntry_AndPausesTheOtherProgram()
    {
        var dll = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture", "bin", "Debug", "net10.0", "AttachFixture.dll"));
        Assert.True(File.Exists(dll), "AttachFixture was not built: " + dll);
        using var running = Process.Start(new ProcessStartInfo(OpenDevelopAppFixture.ResolveDotNetHost())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { dll }
        })!;
        JsonElement targets = default;
        int Id(JsonElement t) => t.GetProperty("processId") is { ValueKind: JsonValueKind.Number } id ? id.GetInt32() : 0;
        async Task<bool> TargetsAsync(Func<JsonElement[], bool> fits)
            => fits((targets = (await _app.InvokeAsync("od.debug.targets")).GetProperty("targets")).EnumerateArray().ToArray());
        try
        {
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            var attach = await _app.InvokeAsync("od.debug.attach", running.Id);
            Assert.True(attach.GetProperty("attached").GetBoolean(), attach.ToString());

            // The project's Debug > Step Into New Instance, while another program runs under the debugger
            var started = await _app.InvokeAsync("od.debug.new-instance", _app.DebugTestProjectPath, true);
            Assert.True(started.GetProperty("success").GetBoolean(), started.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => TargetsAsync(all => all.Length == 2
                    && all.Any(t => Id(t) != running.Id && t.GetProperty("stopped").GetBoolean() && t.GetProperty("reason").GetString() == "entry")
                    && all.Any(t => Id(t) == running.Id && t.GetProperty("stopped").GetBoolean() && t.GetProperty("pausedWithOthers").GetBoolean())),
                    TimeSpan.FromSeconds(120)),
                "The new instance did not stop at its entry with the other program paused beside it: " + targets);

            // Continue goes on with both
            await _app.InvokeAsync("od.debug.continue", false, 5);
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => TargetsAsync(all => all.Any(t => Id(t) == running.Id
                    && !t.GetProperty("stopped").GetBoolean() && !t.GetProperty("pausedWithOthers").GetBoolean())), TimeSpan.FromSeconds(30)),
                "The program paused beside it did not go on: " + targets);
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            if (!running.HasExited)
                running.Kill();
        }
    }

    [Fact]
    public async Task AConsoleProgram_RunsInTheTerminal_WhichTakesItsInput()
    {
        const string options = "Debugger.AddIn.Options.DebuggingOptionsProvider";
        var project = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "..", "AttachFixture", "AttachFixture.csproj"));
        var program = Path.Combine(Path.GetDirectoryName(project)!, "Program.cs");
        try
        {
            var saved = await _app.InvokeAsync("od.options.extension-page-save", options, "runConsoleProgramsInTerminal", "True");
            Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            await _app.InvokeAsync("od.open-solution", Path.ChangeExtension(project, ".slnx"));
            await _app.InvokeAsync("od.open-file", program);
            await _app.InvokeAsync("od.debug.set-breakpoint", program, FindLine(program, "var attachMarker = 7;"));

            // It is debugged: it stops at the breakpoint
            var start = await _app.InvokeAsync("od.debug.start", project, true, 90);
            Assert.True(start.GetProperty("stopped").GetBoolean(), start.ToString());
            var target = (await _app.InvokeAsync("od.debug.targets")).GetProperty("targets").EnumerateArray().Single();
            var terminals = (await _app.InvokeAsync("od.terminal.list")).GetProperty("sessions").EnumerateArray().ToArray();
            Assert.Contains(terminals, t => t.GetProperty("pid").GetInt32() == target.GetProperty("processId").GetInt32());

            // And what is typed in the terminal reaches it
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            await _app.InvokeAsync("od.debug.continue", false, 5);
            await _app.InvokeAsync("od.terminal.send", "typed in the terminal\r");
            string screen = "";
            if (!await OpenDevelopAppFixture.PollUntilAsync(async () =>
                    (screen = (await _app.InvokeAsync("od.terminal.text")).GetProperty("text").GetString() ?? "").Contains("echo: typed in the terminal", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(20)))
            {
                // Whether the program was running or stopped again, and in which thread, tells an input problem from a debugger one.
                var location = await _app.InvokeAsync("od.debug.location");
                var threads = await _app.InvokeAsync("od.debug.threads");
                Assert.Fail($"The program in the terminal did not answer its input: {screen}\nDebugger: {location}\nThreads: {threads}");
            }

            // The program's own output stays in view, not the Debug output: while it runs and, in the layout from before, once it ended.
            Assert.True(await IsInFrontAsync("TerminalPad"), "The Terminal is not in front while the program runs.");
            await _app.InvokeAsync("od.debug.stop");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
                (await _app.InvokeAsync("od.layout.current-name")).ToString().Contains("Default", StringComparison.Ordinal) && await IsInFrontAsync("TerminalPad"),
                TimeSpan.FromSeconds(10)), "The Terminal is not in front after the program ended.");
            await Task.Delay(500);
            Assert.True(await IsInFrontAsync("TerminalPad"), "Another window came over the Terminal after the program ended.");
            Assert.Contains("echo: typed in the terminal", (await _app.InvokeAsync("od.terminal.text")).GetProperty("text").GetString());
        }
        finally
        {
            await _app.InvokeAsync("od.debug.stop");
            await _app.InvokeAsync("od.debug.clear-breakpoints");
            await _app.InvokeAsync("od.options.extension-page-save", options, "runConsoleProgramsInTerminal", "False");
            await _app.InvokeAsync("od.open-solution", _app.DebugTestProjectPath);
        }
    }

    /// <summary>Whether the pad with this class is shown and the selected one of its group.</summary>
    async Task<bool> IsInFrontAsync(string padClass) =>
        (await _app.InvokeAsync("od.layout.anchorables")).GetProperty("items").EnumerateArray().Any(item =>
            (item.GetProperty("ContentId").GetString() ?? "").EndsWith(padClass, StringComparison.Ordinal)
            && item.GetProperty("visible").GetBoolean() && item.GetProperty("selected").GetBoolean());

    string ProgramPath => Path.Combine(Path.GetDirectoryName(_app.DebugTestProjectPath)!, "Program.cs");
    static int FindLine(string path, string marker)
    {
        var lines = File.ReadAllLines(path);
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(marker, StringComparison.Ordinal))
                return i + 1;
        }
        throw new InvalidOperationException($"Marker '{marker}' not found in {path}");
    }

    static string Normalize(string? path) => (path ?? string.Empty).Replace('\\', '/');
}
