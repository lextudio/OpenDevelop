using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.Encodings.Web;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class RemoteDapSessionTests
{
	[Fact]
	public void LaunchArguments_IncludeTheExplicitEditAndContinueOptIn()
	{
		var build = typeof(DapSession).GetMethod("CreateLaunchArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
		var enabled = (JsonObject)build.Invoke(null, new object[] { "app.dll", new JsonArray(), "/tmp", new JsonObject(), true, false, true, true })!;
		var disabled = (JsonObject)build.Invoke(null, new object[] { "app.dll", new JsonArray(), "/tmp", new JsonObject(), true, false, false, true })!;

		Assert.True(enabled["enableEditAndContinue"]!.GetValue<bool>());
		Assert.Null(disabled["enableEditAndContinue"]);
	}

	[Fact]
	public async Task AnAdapterElsewhere_ThatDoesNotStart_FailsWithWhatItsCommandSaid()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The command is a shell script.");
		using var adapterFile = new AdapterFileFolder();
		using var session = new DapSession(sharpDbgArtifactsPathFromRepoRoot: adapterFile.Path);
		string? folder = null, file = null;
		var error = await Assert.ThrowsAnyAsync<Exception>(() => session.StartElsewhereAsync("/bin/sh", (f, a) => {
			(folder, file) = (f, a);
			return new[] { "-c", "echo no such image >&2; exit 125" };
		}, "dotnet", "/app/App.dll", null, null, null, false, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
		Assert.Contains("no such image", error.Message);
		Assert.Contains("125", error.Message);
		Assert.Equal("SharpDbg.Cli.dll", file);
		Assert.True(File.Exists(Path.Combine(folder!, file!)));
		Assert.True(session.RunsElsewhere);
	}

	[Fact]
	public void AttachingElsewhere_AsksToLeaveTheProgramRunningWhenTheIdeIsLost()
	{
		var build = typeof(DapSession).GetMethod("CreateElsewhereAttachArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
		var arguments = (JsonObject)build.Invoke(null, new object[] { 7, true, false })!;
		Assert.Equal(7, arguments["processId"]!.GetValue<int>());
		Assert.True(arguments["detachOnClientLoss"]!.GetValue<bool>());
		Assert.True(arguments["enableEditAndContinue"]!.GetValue<bool>());
		Assert.False(arguments["justMyCode"]!.GetValue<bool>());
	}

	[Fact]
	public async Task AttachingElsewhere_ThatDoesNotStart_FailsWithWhatItsCommandSaid()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The command is a shell script.");
		using var adapterFile = new AdapterFileFolder();
		using var session = new DapSession(sharpDbgArtifactsPathFromRepoRoot: adapterFile.Path);
		var error = await Assert.ThrowsAnyAsync<Exception>(() => session.AttachElsewhereAsync("/bin/sh", (_, _) => new[] { "-c", "echo container is not running >&2; exit 1" },
			7, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
		Assert.Contains("container is not running", error.Message);
		Assert.True(session.RunsElsewhere && session.DetachesOnStop);
	}

	[Fact]
	public void LaunchAndAttachArguments_CarryTheJustMyCodeOption()
	{
		var launch = typeof(DapSession).GetMethod("CreateLaunchArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
		var attach = typeof(DapSession).GetMethod("CreateSuspendedAttachArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
		foreach (bool justMyCode in new[] { true, false }) {
			var launched = (JsonObject)launch.Invoke(null, new object[] { "app.dll", new JsonArray(), "/tmp", new JsonObject(), false, false, false, justMyCode })!;
			var attached = (JsonObject)attach.Invoke(null, new object[] { 42, false, justMyCode, false })!;
			Assert.Equal(justMyCode, launched["justMyCode"]!.GetValue<bool>());
			Assert.Equal(justMyCode, attached["justMyCode"]!.GetValue<bool>());
		}
	}

	[Theory]
	[InlineData("count", true)]
	[InlineData("_größe2", true)]
	[InlineData("[0]", true)]
	[InlineData("[1, 2]", true)]
	[InlineData("this", false)]
	[InlineData("Raw View", false)]
	[InlineData("Static members", false)]
	[InlineData("[0..99]", false)]
	[InlineData("2nd", false)]
	[InlineData("", false)]
	[InlineData(null, false)]
	public void OnlyIdentifiersAndArrayIndexes_CanBeGivenAValue(string? name, bool expected)
	{
		var assignable = typeof(global::Debugger.AddIn.TreeModel.ValueNode).GetMethod("IsAssignableName", BindingFlags.Static | BindingFlags.NonPublic)!;
		Assert.Equal(expected, assignable.Invoke(null, new object?[] { name }));
	}

	[Fact]
	public void ControlArguments_AskForSingleThreadExecutionOnlyWhenWanted()
	{
		var build = typeof(DapSession).GetMethod("CreateControlArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
		var single = (JsonObject)build.Invoke(null, new object?[] { 7, true, null, true })!;
		var all = (JsonObject)build.Invoke(null, new object?[] { 7, false, null, false })!;

		Assert.Equal(7, single["threadId"]!.GetValue<int>());
		Assert.True(single["singleThread"]!.GetValue<bool>());
		Assert.Equal("instruction", single["granularity"]!.GetValue<string>());
		Assert.False(all.ContainsKey("granularity"));
		Assert.Equal(7, all["threadId"]!.GetValue<int>());
		Assert.False(all.ContainsKey("singleThread"));
	}

	[Fact]
	public void StepIntoSpecific_ReadsTheTargetsAndNamesTheChosenOne()
	{
		var parse = typeof(DapSession).GetMethod("ParseStepInTargets", BindingFlags.Static | BindingFlags.NonPublic)!;
		IReadOnlyList<DapStepInTarget> Parse(string? json) => (IReadOnlyList<DapStepInTarget>)parse.Invoke(null, new object?[] { json == null ? null : JsonNode.Parse(json) })!;

		Assert.Equal(new[] { new DapStepInTarget(3, "Program.Twice"), new DapStepInTarget(4, "") },
			Parse("""{"success":true,"body":{"targets":[{"id":3,"label":"Program.Twice"},{"id":4},{"label":"no id"}]}}"""));
		Assert.Empty(Parse("""{"success":false,"message":"not stopped"}"""));
		Assert.Empty(Parse(null));

		var build = typeof(DapSession).GetMethod("CreateControlArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
		Assert.Equal(3, ((JsonObject)build.Invoke(null, new object?[] { 7, false, 3, false })!)["targetId"]!.GetValue<int>());
		Assert.False(((JsonObject)build.Invoke(null, new object?[] { 7, false, null, false })!).ContainsKey("targetId"));
	}

	[Fact]
	public void FrozenThreadsAndErrorAnswers_AreRead()
	{
		object? Invoke(string name, string? json) => typeof(DapSession).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!
			.Invoke(null, new object?[] { json == null ? null : JsonNode.Parse(json) });

		Assert.Equal(new[] { 3, 5 }, ((IReadOnlyCollection<int>)Invoke("ParseFrozenThreads", """{"frozenThreadIds":[3,5]}""")!).Order());
		Assert.Empty((IReadOnlyCollection<int>)Invoke("ParseFrozenThreads", null)!);

		Assert.Equal("frozen", Invoke("ErrorMessage", """{"success":false,"message":"frozen"}"""));
		Assert.NotNull(Invoke("ErrorMessage", """{"success":false}"""));
		Assert.Null(Invoke("ErrorMessage", """{"success":true,"message":"done"}"""));
		Assert.Null(Invoke("ErrorMessage", null));
	}

	[Fact]
	public void TerminalEnvironment_SetsWhatDiffersAndEmptiesWhatTheProgramMustNotHave()
	{
		var build = typeof(DapSession).GetMethod("TerminalEnvironment", BindingFlags.Static | BindingFlags.NonPublic)!;
		var wanted = new Dictionary<string, string> { ["SAME"] = "1", ["CHANGED"] = "new", ["ADDED"] = "yes" };
		var inherited = new System.Collections.Hashtable { ["SAME"] = "1", ["CHANGED"] = "old", ["REMOVED"] = "x" };

		var result = (IReadOnlyDictionary<string, string>)build.Invoke(null, new object[] { wanted, inherited })!;

		Assert.Equal(new Dictionary<string, string> { ["CHANGED"] = "new", ["ADDED"] = "yes", ["REMOVED"] = "" },
			result.OrderBy(pair => pair.Key).ToDictionary(pair => pair.Key, pair => pair.Value));
	}

	[Fact]
	public void SuspendedAttachArguments_CarryTheEditAndContinueGate()
	{
		var build = typeof(DapSession).GetMethod("CreateSuspendedAttachArguments", BindingFlags.Static | BindingFlags.NonPublic)!;
		var enabled = (JsonObject)build.Invoke(null, new object[] { 42, true, true, false })!;
		var disabled = (JsonObject)build.Invoke(null, new object[] { 42, false, true, true })!;

		Assert.True(enabled["enableEditAndContinue"]!.GetValue<bool>());
		Assert.False(disabled["enableEditAndContinue"]!.GetValue<bool>());
		// Break at Beginning reaches an attach to a program started suspended
		Assert.False(enabled["stopAtEntry"]!.GetValue<bool>());
		Assert.True(disabled["stopAtEntry"]!.GetValue<bool>());
	}

	[Theory]
	[InlineData("    for (int i = 0;", 5)]
	[InlineData("\t\treturn sum;", 3)]
	[InlineData("}", 1)]
	[InlineData("   ", 1)]
	public void ALineWithoutAColumn_IsMarkedFromItsText(string line, int column) =>
		Assert.Equal(column, ICSharpCode.SharpDevelop.Debugging.CurrentLineBookmark.FirstTextColumn(line));

	[Fact]
	public void EditAndContinueGate_IsPerLaunchAndRequiresTheWpfPipe()
	{
		var gate = typeof(WindowsDebugger).GetMethod("ShouldEnableEditAndContinue", BindingFlags.Static | BindingFlags.NonPublic)!;
		var hotReload = new ProcessStartInfo(); hotReload.Environment["WPF_HOTRELOAD_PIPE"] = "pipe";
		var plain = new ProcessStartInfo();

		Assert.True((bool)gate.Invoke(null, new object[] { hotReload })!);
		Assert.False((bool)gate.Invoke(null, new object[] { plain })!);
		hotReload.Environment[ICSharpCode.SharpDevelop.Project.DotNetStartBehavior.NativeDebuggingVariable] = "1";
		Assert.False((bool)gate.Invoke(null, new object[] { hotReload })!, "code cannot be changed while native code is debugged");
	}

	[Fact]
	public async Task RemoteSession_SendsSharpDbgApplyDeltasPayload()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		JsonObject? delta = null;
		var server = Task.Run(async () => {
			using var peer = await listener.AcceptTcpClientAsync(); using var stream = peer.GetStream();
			using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
			for (var i = 0; i < 3; i++) {
				var header = (await reader.ReadLineAsync())!; var length = int.Parse(header["Content-Length:".Length..].Trim());
				Assert.Equal("", await reader.ReadLineAsync()); var chars = new char[length]; Assert.Equal(length, await reader.ReadBlockAsync(chars, 0, length));
				var request = JsonNode.Parse(new string(chars))!.AsObject();
				if (request["command"]!.GetValue<string>() == "sharpdbg/applyDeltas") delta = request;
				var response = new JsonObject { ["seq"] = i + 1, ["type"] = "response", ["request_seq"] = request["seq"]!.GetValue<int>(), ["success"] = true, ["command"] = request["command"]!.GetValue<string>(), ["body"] = new JsonObject { ["applied"] = true } };
				var bytes = Encoding.UTF8.GetBytes(response.ToJsonString()); await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n")); await stream.WriteAsync(bytes);
			}
		});
		using var session = new DapSession(); await session.StartRemoteAsync("127.0.0.1", port, null!);
		var mvid = Guid.NewGuid(); await session.ApplyDeltasAsync(mvid, new byte[] { 1, 2 }, new byte[] { 3 }, new byte[] { 4 }, new[] { 0x06000001 }); await server;
		Assert.NotNull(delta); Assert.Equal(mvid.ToString("D"), delta!["arguments"]!["mvid"]!.GetValue<string>());
		Assert.Equal(new byte[] { 1, 2 }, Convert.FromBase64String(delta["arguments"]!["metadata"]!.GetValue<string>()));
		Assert.Equal(new byte[] { 3 }, Convert.FromBase64String(delta["arguments"]!["il"]!.GetValue<string>()));
		Assert.Equal(new byte[] { 4 }, Convert.FromBase64String(delta["arguments"]!["pdb"]!.GetValue<string>()));
		Assert.Equal(0x06000001, delta["arguments"]!["updatedMethodTokens"]!.AsArray()[0]!.GetValue<int>());
	}

	[Fact]
	public async Task RemoteSession_ReportsUnexpectedConnectionLoss()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var server = Task.Run(async () => {
			using var peer = await listener.AcceptTcpClientAsync();
			using var stream = peer.GetStream();
			using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
			for (int i = 0; i < 2; i++) {
				string header = (await reader.ReadLineAsync())!;
				int length = int.Parse(header["Content-Length:".Length..].Trim());
				await reader.ReadLineAsync();
				var chars = new char[length];
				Assert.Equal(length, await reader.ReadBlockAsync(chars, 0, length));
				var request = JsonNode.Parse(new string(chars))!.AsObject();
				var response = new JsonObject { ["seq"] = i + 1, ["type"] = "response", ["request_seq"] = request["seq"]!.GetValue<int>(), ["success"] = true, ["command"] = request["command"]!.GetValue<string>(), ["body"] = new JsonObject() };
				var bytes = Encoding.UTF8.GetBytes(response.ToJsonString());
				await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"));
				await stream.WriteAsync(bytes);
			}
			await close.Task;
		});
		using var session = new DapSession();
		var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		session.Exited += () => exited.TrySetResult();
		await session.StartRemoteAsync("127.0.0.1", port, null!);
		Assert.True(session.IsRunning);
		close.SetResult();
		await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.False(session.IsRunning);
		await server;
	}

	[Fact]
	public async Task RemoteSession_ConfiguresBreakpointsAndDisconnectsWithoutTerminatingDebuggee()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		var requests = new List<JsonObject>();
		var server = Task.Run(async () => {
			using var peer = await listener.AcceptTcpClientAsync();
			using var stream = peer.GetStream();
			using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
			while (true) {
				string? header = await reader.ReadLineAsync();
				if (header == null) return;
				int length = int.Parse(header["Content-Length:".Length..].Trim());
				Assert.Equal("", await reader.ReadLineAsync());
				var chars = new char[length];
				Assert.Equal(length, await reader.ReadBlockAsync(chars, 0, length));
				var request = JsonNode.Parse(new string(chars))!.AsObject();
				requests.Add(request);
				string command = request["command"]!.GetValue<string>();
				var response = new JsonObject {
					["seq"] = requests.Count, ["type"] = "response", ["request_seq"] = request["seq"]!.GetValue<int>(),
					["success"] = true, ["command"] = command,
					["body"] = command == "setBreakpoints" ? new JsonObject { ["breakpoints"] = new JsonArray(new JsonObject { ["line"] = 12, ["verified"] = true }) } : new JsonObject { ["description"] = "启动" }
				};
				byte[] body = Encoding.UTF8.GetBytes(response.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
				await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
				await stream.WriteAsync(body);
				if (command == "disconnect") return;
			}
		});
		using var session = new DapSession();
		await session.StartRemoteAsync("127.0.0.1", port, new JsonObject { ["sessionToken"] = "token" });
		Assert.True(session.IsRunning);
		var results = await session.SetBreakpointsAsync("/src/MainActivity.cs", new[] { (12, (string)null!, (string)null!, (string)null!) });
		Assert.True(Assert.Single(results).Verified);
		await session.ConfigurationDoneAsync();
		session.Stop();
		await server.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.False(session.IsRunning);
		Assert.Equal(new[] { "initialize", "attach", "setBreakpoints", "configurationDone", "disconnect" }, requests.Select(r => r["command"]!.GetValue<string>()));
		Assert.Equal("token", requests[1]["arguments"]!["sessionToken"]!.GetValue<string>());
		Assert.Equal("/src/MainActivity.cs", requests[2]["arguments"]!["source"]!["path"]!.GetValue<string>());
		Assert.False(requests[4]["arguments"]!["terminateDebuggee"]!.GetValue<bool>());
	}

	[Fact]
	public async Task RemoteSession_ReportsRejectedSessionTokenAndStops()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		var commands = new List<string>();
		var server = Task.Run(async () => {
			using var peer = await listener.AcceptTcpClientAsync();
			using var stream = peer.GetStream();
			using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
			while (true) {
				string? header = await reader.ReadLineAsync();
				if (header == null) return;
				int length = int.Parse(header["Content-Length:".Length..].Trim());
				Assert.Equal("", await reader.ReadLineAsync());
				var chars = new char[length];
				Assert.Equal(length, await reader.ReadBlockAsync(chars, 0, length));
				var request = JsonNode.Parse(new string(chars))!.AsObject();
				string command = request["command"]!.GetValue<string>();
				commands.Add(command);
				// Like the device agent: initialize is fine, attach with the wrong token is refused.
				bool reject = command == "attach";
				var response = new JsonObject {
					["seq"] = commands.Count, ["type"] = "response", ["request_seq"] = request["seq"]!.GetValue<int>(),
					["success"] = !reject, ["command"] = command
				};
				if (reject) response["message"] = "Invalid debug session token.";
				else response["body"] = new JsonObject();
				byte[] body = Encoding.UTF8.GetBytes(response.ToJsonString());
				await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
				await stream.WriteAsync(body);
			}
		});
		using var session = new DapSession();
		var error = await Assert.ThrowsAnyAsync<Exception>(() => session.StartRemoteAsync("127.0.0.1", port, new JsonObject { ["sessionToken"] = "wrong" }));
		Assert.Contains("Invalid debug session token", error.Message);
		session.Stop();
		Assert.False(session.IsRunning);
		await server.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.Equal(new[] { "initialize", "attach" }, commands.Take(2));
		Assert.DoesNotContain("configurationDone", commands);
	}
}
