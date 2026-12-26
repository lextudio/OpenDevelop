using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>
/// `dotnet SharpDbg.Cli.dll`: speaks the debug adapter protocol with the IDE's debugger as SharpDbg does, for a program in the same worker. The program
/// debugs itself: <see cref="Weaver"/> changes its assemblies, and <see cref="Execution"/> stops it.
/// </summary>
static class DebugAdapter
{
	/// <summary>What the IDE's debugger starts.</summary>
	public const string FileName = "SharpDbg.Cli.dll";
	/// <summary>MSBuild's 50 ms would be felt in every step.</summary>
	static readonly TimeSpan pauseOfAnswers = TimeSpan.FromMilliseconds(1);

	const int NotDebugged = 150;
	static readonly BlockingCollection<JsonObject> requests = [];
	static readonly Lock sending = new();
	static readonly ProgramOutput programOutput = new();
	static int run, lastSequence;
	static JsonObject launch = [];

	/// <summary>Takes requests until the IDE disconnects or the program ends.</summary>
	public static void Run(int id)
	{
		run = id;
		Worker.PauseOfAnswers = pauseOfAnswers;
		ProgramRun.Connect(id, new DebuggedProgram());
		foreach (JsonObject request in requests.GetConsumingEnumerable()) {
			if ((string?)request["command"] == "disconnect") {
				Respond(request, []);
				ProgramRun.End(0);
			}
			if (!Execution.TryHandOver(request))
				Handle(request);
		}
	}

	public static void Receive(string message)
	{
		if (JsonNode.Parse(message) is JsonObject request && (string?)request["type"] == "request")
			Receive(request);
	}

	public static void Receive(JsonObject request) => requests.Add(request);

	#region The program

	sealed class DebuggedProgram : IProgramHost
	{
		public Assembly Load(string file) => Modules.Load(file);

		public void Print(bool isError, string text) => programOutput.Add(isError, text);

		public void BeforeRead() => programOutput.Flush();

		public void End(int exitCode)
		{
			Execution.End();
			string name = Path.GetFileNameWithoutExtension((string?)launch["program"] ?? "");
			SendEvent("output", new JsonObject { ["category"] = "console", ["output"] = $"The program '{name}' has exited with code {exitCode}.\n" });
			SendEvent("exited", new JsonObject { ["exitCode"] = exitCode });
			SendEvent("terminated", []);
		}
	}

	static void Launch(JsonObject arguments)
	{
		launch = arguments;
		string program = (string)arguments["program"]!;
		if (!File.Exists(program))
			throw new EvaluationException($"{program} does not exist.");
		if (ProgramWindowsReader.Read(program) == ProgramWindows.None)
			Modules.LoadProgram(program);
	}

	/// <summary>The IDE has set its breakpoints.</summary>
	static void StartProgram()
	{
		string program = (string)launch["program"]!, folder = (string?)launch["cwd"] ?? Path.GetDirectoryName(program)!;
		string[] arguments = [.. (launch["args"] as JsonArray ?? []).Select(argument => (string)argument!)];
		string[] environment = [.. (launch["env"] as JsonObject ?? []).Select(variable => $"{variable.Key}={variable.Value}")];
		Worker.StartThread(() => {
			if (ProgramWindowsReader.Read(program) != ProgramWindows.None) {
				// Not as the answer to "launch": the IDE goes on after an error there.
				SendMessage(isError: true, $"{Path.GetFileNameWithoutExtension(program)} has windows. In a browser only console programs can be debugged. Run Without Debugging (Ctrl+F5) opens a WPF program in a tab.\n");
				ProgramRun.End(NotDebugged);
			}
			Execution.Start(stopsAtEntry: (bool?)launch["stopAtEntry"] == true);
			ProgramRun.Run(program, arguments, folder, environment);
		});
	}

	#endregion

	#region Sending

	static void Send(JsonObject message)
	{
		lock (sending) {
			message["seq"] = ++lastSequence;
			string json = message.ToJsonString();
			Worker.Send(run, RunMessage.Output, $"Content-Length: {Encoding.UTF8.GetByteCount(json)}\r\n\r\n{json}");
		}
	}

	/// <summary>After what the program has printed until now.</summary>
	public static void SendEvent(string name, JsonObject body)
	{
		programOutput.Flush();
		Send(new JsonObject { ["type"] = "event", ["event"] = name, ["body"] = body });
	}

	/// <summary>The debugger's own words, which belong to the IDE's output also when the program has a terminal.</summary>
	public static void SendMessage(bool isError, string text)
		=> SendEvent("output", new JsonObject { ["category"] = isError ? "stderr" : "stdout", ["output"] = text });

	static void Respond(JsonObject request, JsonObject body, string? error = null)
	{
		var response = new JsonObject {
			["type"] = "response",
			["request_seq"] = (int)request["seq"]!,
			["success"] = error == null,
			["command"] = (string)request["command"]!,
			["body"] = body,
		};
		if (error != null)
			response["message"] = error;
		Send(response);
	}

	public static JsonArray ToArray(IEnumerable<JsonNode?> items) => new([.. items]);

	public static JsonObject DescribePlace(Statement statement) => new() {
		["line"] = statement.Line,
		["column"] = statement.Column,
		["endLine"] = statement.EndLine,
		["endColumn"] = statement.EndColumn,
	};

	/// <summary>Collects what the program prints: a message for each piece would keep the IDE busy.</summary>
	sealed class ProgramOutput
	{
		const int LongestPiece = 1 << 16;
		static readonly TimeSpan delay = TimeSpan.FromMilliseconds(40);

		readonly StringBuilder waiting = new();
		readonly Timer timer;
		bool isWaitingError;

		public ProgramOutput() => timer = new Timer(_ => Flush());

		public void Add(bool isError, string text)
		{
			lock (waiting) {
				if (isError != isWaitingError)
					Flush();
				isWaitingError = isError;
				if (waiting.Length == 0)
					timer.Change(delay, Timeout.InfiniteTimeSpan);
				waiting.Append(text);
				if (waiting.Length > LongestPiece)
					Flush();
			}
		}

		public void Flush()
		{
			lock (waiting) {
				if (waiting.Length == 0)
					return;
				string text = waiting.ToString();
				waiting.Clear();
				if (ProgramRun.HasTerminal)
					Worker.Send(run, isWaitingError ? RunMessage.ProgramError : RunMessage.ProgramOutput, text);
				else
					Send(new JsonObject { ["type"] = "event", ["event"] = "output", ["body"] = new JsonObject { ["category"] = isWaitingError ? "stderr" : "stdout", ["output"] = text } });
			}
		}
	}

	#endregion

	#region Requests

	/// <summary>Called on this adapter's thread, or on the one that has stopped.</summary>
	public static void Handle(JsonObject request)
	{
		string command = (string)request["command"]!;
		JsonObject arguments = request["arguments"] as JsonObject ?? [];
		try {
			switch (command) {
				case "initialize":
					Respond(request, GetCapabilities());
					SendEvent("initialized", []);
					break;
				// These answer first: the program goes on at once.
				case "configurationDone":
					Respond(request, []);
					StartProgram();
					break;
				case "continue":
					GetStoppedThread();
					Respond(request, new JsonObject { ["allThreadsContinued"] = true });
					StoppedProgram.Forget();
					Execution.Continue();
					break;
				case "next" or "stepIn" or "stepOut":
					ProgramThread thread = Execution.Threads.FirstOrDefault(thread => thread.Id == (int?)arguments["threadId"]) ?? GetStoppedThread();
					GetStoppedThread();
					Respond(request, []);
					StoppedProgram.Forget();
					Execution.StartStep(command switch { "next" => StepKind.Over, "stepIn" => StepKind.Into, _ => StepKind.Out }, thread);
					break;
				default:
					Respond(request, GetAnswer(command, arguments));
					break;
			}
		} catch (EvaluationException e) {
			Respond(request, [], e.Message);
		} catch (Exception e) {
			Respond(request, [], $"{e.GetType().Name}: {e.Message}");
		}
	}

	static ProgramThread GetStoppedThread() => Execution.StoppedThread ?? throw new EvaluationException("The program runs.");

	static JsonObject GetAnswer(string command, JsonObject arguments)
	{
		switch (command) {
			case "launch":
				Launch(arguments);
				return [];
			case "setBreakpoints":
				return Breakpoints.SetInFile(arguments);
			case "setFunctionBreakpoints":
				return Breakpoints.SetForFunctions(arguments);
			case "setExceptionBreakpoints":
				ExceptionFilters.Set(arguments);
				return [];
			case "breakpointLocations":
				return GetBreakpointLocations(arguments);
			case "threads":
				return new JsonObject { ["threads"] = ToArray(GetThreads()) };
			case "modules":
				return new JsonObject { ["modules"] = ToArray(Modules.Descriptions), ["totalModules"] = Modules.Descriptions.Length };
			case "loadedSources":
				return new JsonObject { ["sources"] = ToArray(Weaver.Statements.Select(statement => statement.File).Distinct().Select(StoppedProgram.DescribeSource)) };
			case "pause":
				Execution.Pause();
				return [];
		}
		ProgramThread stopped = GetStoppedThread();
		ValueFormat.IsHexadecimal = (bool?)arguments["format"]?["hex"] == true;
		return command switch {
			"stackTrace" => StoppedProgram.GetStackTrace(arguments),
			"scopes" => StoppedProgram.GetScopes(arguments),
			"variables" => StoppedProgram.GetVariables(arguments),
			"evaluate" => StoppedProgram.Evaluate(arguments, stopped),
			"setVariable" => StoppedProgram.SetVariable(arguments, stopped),
			"exceptionInfo" => StoppedProgram.GetExceptionInfo(stopped),
			_ => throw new EvaluationException($"This debugger does not support '{command}'."),
		};
	}

	static JsonObject GetCapabilities() => new() {
		["supportsConfigurationDoneRequest"] = true,
		["supportsConditionalBreakpoints"] = true,
		["supportsHitConditionalBreakpoints"] = true,
		["supportsLogPoints"] = true,
		["supportsFunctionBreakpoints"] = true,
		["supportsSetVariable"] = true,
		["supportsEvaluateForHovers"] = true,
		["supportsExceptionInfoRequest"] = true,
		["supportsExceptionFilterOptions"] = true,
		["supportsBreakpointLocationsRequest"] = true,
		["supportsModulesRequest"] = true,
		["supportsLoadedSourcesRequest"] = true,
		["supportsValueFormattingOptions"] = true,
	};

	static JsonObject GetBreakpointLocations(JsonObject arguments)
	{
		string file = (string)arguments["source"]!["path"]!;
		int first = (int)arguments["line"]!, last = (int?)arguments["endLine"] ?? first;
		IEnumerable<Statement> statements = Weaver.Statements.Where(statement => statement.File == file && statement.Line >= first && statement.Line <= last)
			.DistinctBy(statement => (statement.Line, statement.Column)).OrderBy(statement => (statement.Line, statement.Column));
		return new JsonObject { ["breakpoints"] = ToArray(statements.Select(DescribePlace)) };
	}

	static IEnumerable<JsonObject> GetThreads()
	{
		if (Execution.MainThread == null) // The IDE asks for one to pause, also before the program runs.
			return [new JsonObject { ["id"] = 1, ["name"] = "Main Thread" }];
		return Execution.Threads.Select(thread => new JsonObject {
			["id"] = thread.Id,
			["name"] = thread == Execution.MainThread ? "Main Thread" : thread.Thread.Name ?? (thread.Thread.IsThreadPoolThread ? ".NET TP Worker" : "Thread"),
		});
	}

	#endregion
}
