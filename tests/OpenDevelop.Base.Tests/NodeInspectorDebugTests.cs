using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using ICSharpCode.AspNetCore;
using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Debugs a real Node process through its inspector with the CDP client the Blazor session already uses.</summary>
public sealed class NodeInspectorDebugTests : IDisposable
{
	static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
	// A cold Windows runner has taken over 20 s, the IDE's default, just to start Node with --inspect-brk.
	static readonly TimeSpan Launch = TimeSpan.FromSeconds(60);
	readonly string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "NodeDebug-" + Guid.NewGuid().ToString("N")));

	public NodeInspectorDebugTests() => Directory.CreateDirectory(root);

	public void Dispose()
	{
		try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
	}

	string WriteScript()
	{
		string file = Path.Combine(root, "app.js");
		File.WriteAllText(file, string.Join("\n",
			"function add(a, b) {",
			"  const sum = a + b;",
			"  return sum;",
			"}",
			"console.log('result ' + add(2, 3));",
			""));
		return file;
	}

	/// <summary>
	/// Waits for the next pause after <paramref name="afterVersion"/> and returns its top frame's line. Polls the client's
	/// state rather than listening for the event: with --inspect-brk the first pause can arrive while attaching, before any
	/// handler of the test could be subscribed. The script can resume between the reads of that state; the frames are gone
	/// then, and that is not a pause: keep waiting.
	/// </summary>
	static async Task<(int Line, long Version)> NextPauseAsync(BlazorDebugClient client, long afterVersion)
	{
		var deadline = DateTime.UtcNow + Wait;
		while (DateTime.UtcNow < deadline) {
			long version = client.PauseVersion;
			if (client.IsPaused && version > afterVersion) {
				var frames = client.GetPausedCallFrames();
				if (frames.GetArrayLength() > 0 && client.PauseVersion == version)
					return (frames[0].GetProperty("location").GetProperty("lineNumber").GetInt32() + 1, version);
			}
			await Task.Delay(25);
		}
		throw new TimeoutException("The script did not pause.");
	}

	static async Task<BlazorDebugClient> AttachAsync(BrowserDebugSession session)
	{
		var client = await BlazorDebugClient.AttachAsync(session);
		client.UrlPatternFactory = BlazorDebugClient.V8SourceUrlPattern;
		return client;
	}

	[Fact]
	public async Task BreakpointStopsTheScript_ShowsItsLocals_AndContinueRunsItToTheEnd()
	{
		string node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is not installed.");
		string file = WriteScript();
		var laps = new System.Text.StringBuilder();
		var watch = System.Diagnostics.Stopwatch.StartNew();
		void Lap(string name) => laps.Append(name).Append('=').Append(watch.ElapsedMilliseconds).Append("ms ");
		var lines = new ConcurrentQueue<string>();
		await using var process = await NodeInspectorLauncher.LaunchAsync(node, new[] { file }, root, lines.Enqueue, Launch);
		await using var session = await BrowserDebugSession.ConnectAsync(process.InspectUri);
		await using var client = await AttachAsync(session);
		Lap("attached");
		// The budget covers the debugging only: starting Node and attaching took 16 s on a busy Windows runner.
		long attachedAt = watch.ElapsedMilliseconds;

		await client.SetBreakpointsAsync(file, new[] { 3 });
		await session.Domains.RunIfWaitingForDebuggerAsync();
		Lap("run");

		// --inspect-brk stops before the first statement of the program (a function declaration is not one), ahead of any breakpoint.
		var start = await NextPauseAsync(client, 0);
		Assert.Equal(5, start.Line);
		await client.ResumeAsync();

		var hit = await NextPauseAsync(client, start.Version);
		Assert.Equal(3, hit.Line);

		string frameId = client.GetPausedCallFrames().EnumerateArray().First().GetProperty("callFrameId").GetString();
		var evaluated = await client.EvaluateOnCallFrameAsync(frameId, "sum");
		Assert.Equal(5, evaluated.GetProperty("result").GetProperty("value").GetInt32());

		Lap("hit");
		// Node does not exit while a debugger is attached: it waits for the disconnect once the program is done, and says
		// so with Runtime.executionContextDestroyed. A session ends the connection on that event.
		var contextDestroyed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		session.EventReceived += (method, _) => { if (method == "Runtime.executionContextDestroyed") contextDestroyed.TrySetResult(); };
		await client.ResumeAsync();
		Lap("resumed");
		await contextDestroyed.Task.WaitAsync(TimeSpan.FromSeconds(10));
		await session.DisposeAsync();
		Assert.Equal(0, await process.Exited.WaitAsync(Wait));
		Lap("exited");
		Assert.Contains("result 5", lines);
		Assert.True(watch.ElapsedMilliseconds - attachedAt < 15000, laps.ToString());
	}

	/// <summary>
	/// A pause longer than 30 s keeps the debugger. .NET's WebSocket keep-alive (an unsolicited pong every 30 s) made Node's
	/// inspector drop the connection, so the session ended and the program ran on while the user looked at it.
	/// </summary>
	[Fact]
	public async Task APauseLongerThanTheWebSocketKeepAlive_KeepsTheConnection()
	{
		string node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is not installed.");
		string file = WriteScript();
		await using var process = await NodeInspectorLauncher.LaunchAsync(node, new[] { file }, root, _ => { }, Launch);
		await using var session = await BrowserDebugSession.ConnectAsync(process.InspectUri);
		await using var client = await AttachAsync(session);
		await client.SetBreakpointsAsync(file, new[] { 2 });
		await session.Domains.RunIfWaitingForDebuggerAsync();
		var start = await NextPauseAsync(client, 0);
		await client.ResumeAsync();
		var hit = await NextPauseAsync(client, start.Version);
		Assert.Equal(2, hit.Line);

		var closed = await Task.WhenAny(session.Closed, Task.Delay(TimeSpan.FromSeconds(35)));

		Assert.NotSame(session.Closed, closed);
		Assert.True(client.IsPaused, "The script did not stay paused at the breakpoint.");
		await client.StepOverAsync();
		Assert.Equal(3, (await NextPauseAsync(client, hit.Version)).Line);
		process.Kill();
	}

	[Fact]
	public async Task StepOver_MovesToTheNextLine()
	{
		string node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is not installed.");
		string file = WriteScript();
		await using var process = await NodeInspectorLauncher.LaunchAsync(node, new[] { file }, root, _ => { }, Launch);
		await using var session = await BrowserDebugSession.ConnectAsync(process.InspectUri);
		await using var client = await AttachAsync(session);
		await client.SetBreakpointsAsync(file, new[] { 2 });
		await session.Domains.RunIfWaitingForDebuggerAsync();
		var start = await NextPauseAsync(client, 0);
		await client.ResumeAsync();
		var hit = await NextPauseAsync(client, start.Version);
		Assert.Equal(2, hit.Line);

		await client.StepOverAsync();

		var next = await NextPauseAsync(client, hit.Version);
		Assert.Equal(3, next.Line);
		process.Kill();
	}

	[Fact]
	public async Task Launch_WithABadOption_FailsInsteadOfHanging()
	{
		string node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is not installed.");
		await Assert.ThrowsAnyAsync<Exception>(() => NodeInspectorLauncher.LaunchAsync(node, new[] { "--definitely-not-an-option" }, root, _ => { }, TimeSpan.FromSeconds(10)));
	}

	[Theory]
	[InlineData("/home/me/my app/a.js")]
	[InlineData("C:\\work\\a-b.js")]
	public void V8Pattern_IsAValidJavaScriptRegex_AnchoredOnTheWholePath(string file)
	{
		string pattern = BlazorDebugClient.V8SourceUrlPattern(file);
		Assert.DoesNotContain("(?i)", pattern);
		Assert.EndsWith("$", pattern);
		Assert.StartsWith(".*/", pattern);
	}

	[Fact]
	public async Task BreakpointInTypeScript_StopsInTheCompiledScript_AndMapsBackToTheOriginalLine()
	{
		string node = NodeRuntimeLocator.TryFindNode();
		Assert.SkipUnless(node != null, "Node is not installed.");
		Directory.CreateDirectory(Path.Combine(root, "src"));
		Directory.CreateDirectory(Path.Combine(root, "dist"));
		string source = Path.Combine(root, "src", "app.ts");
		string generated = Path.Combine(root, "dist", "app.js");
		File.WriteAllText(source, "interface Pair { a: number; b: number }\n\nfunction add(p: Pair): number {\n  const sum = p.a + p.b;\n  return sum;\n}\n\nconsole.log(add({ a: 1, b: 2 }));\n");
		File.WriteAllText(generated, "\"use strict\";\nfunction add(p) {\n    const sum = p.a + p.b;\n    return sum;\n}\nconsole.log(add({ a: 1, b: 2 }));\n//# sourceMappingURL=app.js.map");
		File.WriteAllText(generated + ".map", "{\"version\":3,\"file\":\"app.js\",\"sourceRoot\":\"\",\"sources\":[\"../src/app.ts\"],\"names\":[],\"mappings\":\";AAEA,SAAS,GAAG,CAAC,CAAO;IAClB,MAAM,GAAG,GAAG,CAAC,CAAC,CAAC,GAAG,CAAC,CAAC,CAAC,CAAC;IACtB,OAAO,GAAG,CAAC;AACb,CAAC;AAED,OAAO,CAAC,GAAG,CAAC,GAAG,CAAC,EAAE,CAAC,EAAE,CAAC,EAAE,CAAC,EAAE,CAAC,EAAE,CAAC,CAAC,CAAC\"}");
		var map = Assert.Single(NodeSourceMap.Discover(root));
		Assert.True(map.TryGetGeneratedLine(source, 3, out int generatedLine, out _));

		var lines = new ConcurrentQueue<string>();
		await using var process = await NodeInspectorLauncher.LaunchAsync(node, new[] { generated }, root, lines.Enqueue, Launch);
		await using var session = await BrowserDebugSession.ConnectAsync(process.InspectUri);
		await using var client = await AttachAsync(session);
		await client.SetBreakpointsAsync(source, new[] { generatedLine + 1 }, default, map.GeneratedFile);
		await session.Domains.RunIfWaitingForDebuggerAsync();
		var start = await NextPauseAsync(client, 0);
		await client.ResumeAsync();
		var hit = await NextPauseAsync(client, start.Version);

		Assert.Equal(generatedLine + 1, hit.Line);
		Assert.True(map.TryGetOriginal(hit.Line - 1, 0, out string file, out int originalLine, out _));
		Assert.Equal(source, file);
		Assert.Equal(4, originalLine + 1);
		await client.ResumeAsync();
	}
}
