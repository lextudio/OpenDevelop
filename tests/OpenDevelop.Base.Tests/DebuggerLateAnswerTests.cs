using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Debugger.AddIn.Service;
using Debugger.AddIn.Service.Dap;
using Debugger.AddIn.TreeModel;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Editor;
using Debugger.AddIn.Pads.Controls;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the debug adapter answers after the program has gone on is about a stop that is no longer shown.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class DebuggerLateAnswerTests : IDisposable
{
	/// <summary>What happens between a request and its answer.</summary>
	public enum Meanwhile { Nothing, SteppedToTheNextStop, RunsOn, DebuggingEnded }

	readonly CancellationToken cancellation = TestContext.Current.CancellationToken;
	readonly TcpListener listener = new(IPAddress.Loopback, 0);
	readonly DapSession session = new();
	readonly DebugTarget target;
	readonly TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
	readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
	readonly object? instanceBefore = InstanceProperty.GetValue(null);
	/// <summary>The request whose answer waits for <see cref="release"/>.</summary>
	volatile string? held;
	/// <summary>SharpDbg answers with the error as the value.</summary>
	volatile bool notAValue;
	volatile NetworkStream? stream;

	static readonly PropertyInfo InstanceProperty = typeof(WindowsDebugger).GetProperty(nameof(WindowsDebugger.Instance))!;
	static readonly DebugFocus<DebugTarget> Focus = (DebugFocus<DebugTarget>)typeof(WindowsDebugger)
		.GetField("focus", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
	static readonly FieldInfo StopSequence = typeof(WindowsDebugger).GetField("currentStopSequence", BindingFlags.Static | BindingFlags.NonPublic)!;

	public DebuggerLateAnswerTests()
	{
		AddInTestSupport.InitializeServices();
		// Without its constructor, which registers with the whole IDE.
		InstanceProperty.SetValue(null, RuntimeHelpers.GetUninitializedObject(typeof(WindowsDebugger)));
		target = new DebugTarget(session, "App", false, _ => { }) { Frame = new DapStackFrameInfo { Id = 1, Name = "Main" } };
	}

	public void Dispose()
	{
		release.TrySetResult();
		Focus.Remove(target);
		InstanceProperty.SetValue(null, instanceBefore);
		session.Dispose();
		listener.Dispose();
		ICSharpCode.SharpDevelop.SD.TearDownForUnitTests();
	}

	[Theory]
	[InlineData(Meanwhile.Nothing, 1)]
	[InlineData(Meanwhile.SteppedToTheNextStop, 0)]
	[InlineData(Meanwhile.RunsOn, 0)]
	[InlineData(Meanwhile.DebuggingEnded, 0)]
	public async Task TheMembersOfAnExpandedValue(Meanwhile meanwhile, int shown)
	{
		await StartStoppedAsync();
		var node = new ValueNode(null, "customer", "customer");
		Assert.True(await node.Evaluated.WaitAsync(cancellation));
		var row = new SharpTreeNodeAdapter(node);

		held = "variables";
		Task loading = row.LoadAsync();
		await AnswerAfterAsync(meanwhile);
		await loading.WaitAsync(cancellation);
		Assert.Equal(shown, row.Children.Count);
	}

	[Theory]
	[InlineData(Meanwhile.Nothing, 1)]
	[InlineData(Meanwhile.SteppedToTheNextStop, 0)]
	[InlineData(Meanwhile.RunsOn, 0)]
	[InlineData(Meanwhile.DebuggingEnded, 0)]
	public async Task TheLocalVariables(Meanwhile meanwhile, int shown)
	{
		await StartStoppedAsync();
		held = "variables";
		var reading = ValueNode.GetLocalVariablesAsync();
		await AnswerAfterAsync(meanwhile);
		Assert.Equal(shown, (await reading.WaitAsync(cancellation)).Count);
	}

	[Theory]
	[InlineData(Meanwhile.Nothing, true)]
	[InlineData(Meanwhile.SteppedToTheNextStop, false)]
	[InlineData(Meanwhile.RunsOn, false)]
	[InlineData(Meanwhile.DebuggingEnded, false)]
	public async Task AWatchedExpression(Meanwhile meanwhile, bool shown)
	{
		await StartStoppedAsync();
		held = "evaluate";
		var node = new ValueNode(null, "customer", "customer");
		await AnswerAfterAsync(meanwhile);
		Assert.Equal(shown, await node.Evaluated.WaitAsync(cancellation));
		Assert.Equal(shown ? "{Customer}" : string.Empty, node.Value);
		Assert.Equal(shown, node.GetChildren != null);
	}

	[UITheory]
	[InlineData(Meanwhile.Nothing, true)]
	[InlineData(Meanwhile.SteppedToTheNextStop, false)]
	[InlineData(Meanwhile.RunsOn, false)]
	[InlineData(Meanwhile.DebuggingEnded, false)]
	public async Task TheDataTipUnderTheMouse(Meanwhile meanwhile, bool shown)
	{
		await StartStoppedAsync();
		var document = new TextDocument("customer.Save();");
		var editor = FileChangeWatcherTests.Answering<ITextEditor>.Create((name, _) => name == "get_Document" ? document : null);
		var request = new ToolTipRequestEventArgs(editor) { InDocument = true, LogicalPosition = new TextLocation(1, 3) };
		WindowsDebugger.Instance.HandleToolTipRequest(request);
		// Another provider may answer when this one has nothing, but only then.
		Assert.False(request.Handled);
		Assert.True(request.AsyncContentFirst);

		held = "evaluate";
		var content = Assert.Single(request.AsyncContent)(cancellation);
		await AnswerAfterAsync(meanwhile);
		Assert.Equal(shown, await content.WaitAsync(cancellation) != null);
	}

	[UIFact]
	public async Task AWordThatIsNoValue_HasNoDataTip()
	{
		await StartStoppedAsync();
		notAValue = true;
		var document = new TextDocument("Customer.Save();");
		var editor = FileChangeWatcherTests.Answering<ITextEditor>.Create((name, _) => name == "get_Document" ? document : null);
		var request = new ToolTipRequestEventArgs(editor) { InDocument = true, LogicalPosition = new TextLocation(1, 3) };
		request.AddAsyncContent(_ => Task.FromResult<object>("class Customer"));
		WindowsDebugger.Instance.HandleToolTipRequest(request);
		Assert.Equal(2, request.AsyncContent.Count);
		Assert.Null(await request.AsyncContent[0](cancellation).WaitAsync(cancellation));
		Assert.Equal("class Customer", await request.AsyncContent[1](cancellation));
	}

	/// <summary>A data tip in which a value was changed has the keyboard.</summary>
	[Theory]
	[InlineData(System.Windows.Input.Key.F10, System.Windows.Input.ModifierKeys.None, true)]
	[InlineData(System.Windows.Input.Key.F5, System.Windows.Input.ModifierKeys.Shift, true)]
	[InlineData(System.Windows.Input.Key.F10, System.Windows.Input.ModifierKeys.Shift, false)]
	[InlineData(System.Windows.Input.Key.F4, System.Windows.Input.ModifierKeys.Alt, false)]
	[InlineData(System.Windows.Input.Key.D5, System.Windows.Input.ModifierKeys.None, false)]
	public void TheDebuggersKeysGoFromTheDataTipToTheEditor(System.Windows.Input.Key key, System.Windows.Input.ModifierKeys modifiers, bool expected)
		=> Assert.Equal(expected, Debugger.AddIn.Tooltips.DebuggerTooltipControl.IsForTheEditor(key, modifiers));

	async Task AnswerAfterAsync(Meanwhile meanwhile)
	{
		await asked.Task.WaitAsync(cancellation);
		switch (meanwhile) {
			case Meanwhile.SteppedToTheNextStop:
				// The frame keeps its number: adapters may give it again.
				StopSequence.SetValue(null, (int)StopSequence.GetValue(null)! + 1);
				break;
			case Meanwhile.RunsOn:
				await SendAsync(new JsonObject { ["seq"] = 1000, ["type"] = "event", ["event"] = "continued", ["body"] = new JsonObject { ["threadId"] = 1 } });
				await WaitForPausedAsync(false);
				break;
			case Meanwhile.DebuggingEnded:
				Focus.Remove(target);
				break;
		}
		release.SetResult();
	}

	async Task StartStoppedAsync()
	{
		listener.Start();
		_ = Task.Run(ServeAsync, cancellation);
		await session.StartRemoteAsync("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, null!);
		Focus.Add(target);
		await SendAsync(new JsonObject { ["seq"] = 999, ["type"] = "event", ["event"] = "stopped", ["body"] = new JsonObject { ["threadId"] = 1, ["reason"] = "breakpoint" } });
		await WaitForPausedAsync(true);
		Assert.Same(session, WindowsDebugger.CurrentSession);
	}

	async Task WaitForPausedAsync(bool paused)
	{
		while (session.IsPaused != paused)
			await Task.Delay(10, cancellation);
	}

	async Task ServeAsync()
	{
		using var peer = await listener.AcceptTcpClientAsync(cancellation);
		stream = peer.GetStream();
		using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
		while (await reader.ReadLineAsync(cancellation) is { } header) {
			await reader.ReadLineAsync(cancellation);
			var text = new char[int.Parse(header["Content-Length:".Length..])];
			await reader.ReadBlockAsync(text, cancellation);
			var request = JsonNode.Parse(new string(text))!;
			string command = request["command"]!.GetValue<string>();
			if (command == held) {
				asked.TrySetResult();
				await release.Task;
			}
			await SendAsync(new JsonObject {
				["seq"] = 1, ["type"] = "response", ["request_seq"] = request["seq"]!.GetValue<int>(), ["success"] = true, ["command"] = command,
				["body"] = command switch {
					"evaluate" when notAValue => new JsonObject { ["result"] = "error: The name does not exist", ["variablesReference"] = 0,
						["presentationHint"] = new JsonObject { ["attributes"] = new JsonArray("failedEvaluation") } },
					"evaluate" => new JsonObject { ["result"] = "{Customer}", ["type"] = "Customer", ["variablesReference"] = 7 },
					"scopes" => new JsonObject { ["scopes"] = new JsonArray(new JsonObject { ["name"] = "Locals", ["variablesReference"] = 5, ["expensive"] = false }) },
					"variables" => new JsonObject { ["variables"] = new JsonArray(new JsonObject { ["name"] = "Name", ["value"] = "\"Ada\"", ["type"] = "string", ["variablesReference"] = 0 }) },
					_ => new JsonObject(),
				}
			});
		}
	}

	async Task SendAsync(JsonObject message)
	{
		byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
		await stream!.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), .. body], cancellation);
	}
}
