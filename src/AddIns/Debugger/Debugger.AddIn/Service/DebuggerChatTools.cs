using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Services;
using Debugger.AddIn.Service;
using Debugger.AddIn.Service.Dap;
using OpenDevelop.Extensibility;

namespace Debugger.AddIn
{
	/// <summary>
	/// Lets the coding agents in the Chat window read where the debugged program stopped: the call stack and the variables, of
	/// the managed debugger or of an external session (a debug adapter, Node or a browser). It never runs or changes the program.
	/// </summary>
	public sealed class DebuggerChatTools : IChatToolSource
	{
		[Contribution]
		public static BrokeredServiceConfiguration Configuration { get; } =
			new(ChatToolService.Name, ChatToolService.Version, typeof(IChatToolSource), typeof(DebuggerChatTools));

		const int MaxFrames = 60;
		const int MaxVariables = 200;
		const int MaxValue = 2000;

		const string VariablesArguments = """{"type":"object","properties":{"frame":{"type":"integer","description":"The index of the frame in debug_state's callStack; by default the one the IDE shows."},"path":{"type":"string","description":"A variable whose members to list, such as order, or order/Items/[0] for a deeper one. By default the frame's own variables."}}}""";

		static Task<T> OnMainThread<T>(Func<Task<T>> read, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(read, DispatcherPriority.Normal, cancellationToken).Unwrap();

		public Task<string> GetInstructionsAsync(CancellationToken cancellationToken)
			=> OnMainThread(() => {
				var state = Stopped.Find();
				return Task.FromResult(state != null ? "The program being debugged is stopped: 'debug_state' has the reason and the call stack, 'debug_variables' the variables."
					: SD.Debugger.IsDebugging || ExternalDebugSessions.Current != null ? "A program is being debugged and runs now." : null);
			}, cancellationToken);

		public Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken)
			=> Task.FromResult<IReadOnlyList<ChatTool>>(new[] {
				new ChatTool("debug_state", "The program being debugged: whether it runs or is stopped, why it stopped, the exception, and the call stack.", ChatToolService.NoArguments),
				new ChatTool("debug_variables", "The parameters and locals of a frame of the stopped program, or the members of one of them.", VariablesArguments),
			});

		public async Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken)
		{
			try {
				switch (name) {
					case "debug_state":
						return await OnMainThread(StateAsync, cancellationToken).ConfigureAwait(false);
					case "debug_variables":
						using (var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments)) {
							int? frame = ChatToolService.Number(document.RootElement, "frame");
							string path = ChatToolService.Text(document.RootElement, "path");
							return await OnMainThread(() => VariablesAsync(frame, path), cancellationToken).ConfigureAwait(false);
						}
					default:
						return ChatToolService.Unknown(name);
				}
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				// The program may go on or end while it is read; the adapter then answers with an error.
				return ChatToolService.Error(ex.Message);
			}
		}

		static async Task<ChatToolResult> StateAsync()
		{
			var stopped = Stopped.Find();
			if (stopped == null)
				return ChatToolService.Json(new { state = SD.Debugger.IsDebugging || ExternalDebugSessions.Current != null ? "running" : "not debugging" });
			var frames = await stopped.FramesAsync().ConfigureAwait(true);
			var exception = stopped.Exception;
			return ChatToolService.Json(new {
				state = "stopped",
				program = stopped.Program,
				reason = stopped.Reason,
				exception = exception == null ? null : new { type = exception.FullTypeName ?? exception.ExceptionId, message = exception.Message ?? exception.Description, unhandled = exception.IsUnhandled },
				shownFrame = stopped.ShownFrame(frames),
				leftOut = frames.Count > MaxFrames ? frames.Count - MaxFrames : (int?)null,
				callStack = frames.Take(MaxFrames).Select((frame, index) => new { index, method = frame.Name, file = frame.File, line = frame.Line > 0 ? frame.Line : (int?)null }).ToArray(),
			});
		}

		static async Task<ChatToolResult> VariablesAsync(int? frameIndex, string path)
		{
			var stopped = Stopped.Find();
			if (stopped == null)
				return ChatToolService.Error("No program being debugged is stopped.");
			var frames = await stopped.FramesAsync().ConfigureAwait(true);
			int index = frameIndex ?? stopped.ShownFrame(frames);
			if (index < 0 || index >= frames.Count)
				return ChatToolService.Error("There is no frame " + index + "; the call stack has " + frames.Count + ".");
			var variables = await stopped.LocalsAsync(frames[index]).ConfigureAwait(true);
			foreach (string part in (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries)) {
				var parent = variables.FirstOrDefault(variable => variable.Name == part);
				if (parent == null)
					return ChatToolService.Error("There is no variable " + part + " in " + path + ".");
				variables = parent.CanExpand ? await stopped.MembersAsync(parent).ConfigureAwait(true) : Array.Empty<Variable>();
			}
			return ChatToolService.Json(new {
				frame = frames[index].Name,
				path,
				leftOut = variables.Count > MaxVariables ? variables.Count - MaxVariables : (int?)null,
				variables = variables.Take(MaxVariables).Select(variable => new {
					name = variable.Name,
					type = variable.Type,
					value = variable.Value?.Length > MaxValue ? variable.Value.Substring(0, MaxValue) + "..." : variable.Value,
					hasMembers = variable.CanExpand ? true : (bool?)null,
				}).ToArray(),
			});
		}

		sealed record Frame(string Id, string Name, string File, int Line);

		sealed record Variable(string Name, string Type, string Value, string Reference)
		{
			public bool CanExpand => !string.IsNullOrEmpty(Reference) && Reference != "0";
		}

		/// <summary>The program that is stopped, whichever debugger runs it.</summary>
		abstract class Stopped
		{
			/// <summary>The one the debugger windows show; null when none is stopped.</summary>
			public static Stopped Find()
			{
				var external = ExternalDebugSessions.Current is { IsPaused: true } and IExternalDebugInspection inspection ? new ExternalStop(inspection) : null;
				var managed = WindowsDebugger.CurrentTarget is { Session.IsPaused: true } target ? new ManagedStop(target) : null;
				return ExternalDebugSessions.BrowserFocused ? (Stopped)external ?? managed : (Stopped)managed ?? external;
			}

			public virtual string Program => null;
			public virtual string Reason => null;
			public virtual DapExceptionInfo Exception => null;
			protected abstract string ShownFrameId { get; }
			public int ShownFrame(IReadOnlyList<Frame> frames)
			{
				for (int i = 0; i < frames.Count; i++) {
					if (frames[i].Id == ShownFrameId)
						return i;
				}
				return 0;
			}
			public abstract Task<IReadOnlyList<Frame>> FramesAsync();
			public abstract Task<IReadOnlyList<Variable>> LocalsAsync(Frame frame);
			public abstract Task<IReadOnlyList<Variable>> MembersAsync(Variable variable);
		}

		sealed class ManagedStop(DebugTarget target) : Stopped
		{
			public override string Program => target.Name;
			public override string Reason => target.StopReason;
			public override DapExceptionInfo Exception => target.IsExceptionStop ? target.PendingException : null;
			protected override string ShownFrameId => target.Frame?.Id.ToString();

			public override async Task<IReadOnlyList<Frame>> FramesAsync()
				=> (await target.Session.GetStackFramesAsync(target.Thread?.Id ?? target.Session.ActiveThreadId).ConfigureAwait(true))
					.Select(frame => new Frame(frame.Id.ToString(), frame.Name, frame.FilePath, frame.Line)).ToArray();

			public override async Task<IReadOnlyList<Variable>> LocalsAsync(Frame frame)
			{
				var variables = new List<Variable>();
				foreach (var scope in await target.Session.GetScopesAsync(int.Parse(frame.Id)).ConfigureAwait(true)) {
					if (!scope.Expensive && !scope.IsRegisters)
						variables.AddRange(await ReadAsync(scope.VariablesReference).ConfigureAwait(true));
				}
				return variables;
			}

			public override Task<IReadOnlyList<Variable>> MembersAsync(Variable variable) => ReadAsync(int.Parse(variable.Reference));

			async Task<IReadOnlyList<Variable>> ReadAsync(int reference)
				=> (await target.Session.GetVariablesAsync(reference).ConfigureAwait(true))
					.Select(variable => new Variable(variable.Name, variable.Type, variable.Value, variable.VariablesReference.ToString())).ToArray();
		}

		sealed class ExternalStop(IExternalDebugInspection inspection) : Stopped
		{
			protected override string ShownFrameId => ExternalDebugSessions.SelectedFrameId;

			public override Task<IReadOnlyList<Frame>> FramesAsync()
				=> Task.FromResult<IReadOnlyList<Frame>>(inspection.GetStackFrames().Select(frame => new Frame(frame.Id, frame.Name, frame.FilePath, frame.Line)).ToArray());

			public override async Task<IReadOnlyList<Variable>> LocalsAsync(Frame frame)
				=> Convert(await inspection.GetLocalsAsync(frame.Id, default).ConfigureAwait(true));

			public override async Task<IReadOnlyList<Variable>> MembersAsync(Variable variable)
				=> Convert(await inspection.GetChildrenAsync(variable.Reference, default).ConfigureAwait(true));

			static IReadOnlyList<Variable> Convert(IReadOnlyList<ExternalDebugValue> values)
				=> values.Select(value => new Variable(value.Name, value.Type, value.Value, value.ObjectId)).ToArray();
		}
	}
}
