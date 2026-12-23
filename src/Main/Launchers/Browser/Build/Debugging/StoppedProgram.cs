using System.Text.Json.Nodes;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>Answers questions about the program that need it to stand still.</summary>
static class StoppedProgram
{
	static readonly string[] formats = [",nq", ",raw", ",h", ",x", ",d"];

	#region Numbers for the IDE

	/// <summary>Frames and expandable values (Func&lt;List&lt;Variable>>), by the numbers that the IDE got.</summary>
	static readonly List<object> known = [];
	/// <summary>Those of earlier stops are not used again.</summary>
	static int forgotten;

	static int Remember(object item)
	{
		lock (known) {
			known.Add(item);
			return forgotten + known.Count;
		}
	}

	static T Recall<T>(JsonNode? number)
	{
		lock (known) {
			int index = (int)number! - forgotten - 1;
			return index >= 0 && index < known.Count && known[index] is T item ? item : throw new EvaluationException("The program went on since: this belongs to an earlier stop.");
		}
	}

	/// <summary>The program goes on.</summary>
	public static void Forget()
	{
		lock (known) {
			forgotten += known.Count;
			known.Clear();
		}
	}

	#endregion

	/// <summary>Runs code of the program on this thread.</summary>
	static T RunQuietly<T>(Func<T> function)
	{
		T result = default!;
		Hook.CurrentThread.RunQuietly(() => result = function());
		return result;
	}

	#region Stack

	public static JsonObject GetStackTrace(JsonObject arguments)
	{
		ProgramThread? thread = Execution.Threads.FirstOrDefault(thread => thread.Id == (int?)arguments["threadId"]);
		ProgramFrame[] frames = thread?.Frames.ToArray() ?? [];
		int first = (int?)arguments["startFrame"] ?? 0;
		IEnumerable<ProgramFrame> wanted = frames.Skip(first).Take((int?)arguments["levels"] is > 0 and int levels ? levels : frames.Length);
		return new JsonObject { ["totalFrames"] = frames.Length, ["stackFrames"] = DebugAdapter.ToArray(wanted.Select(DescribeFrame)) };
	}

	static JsonObject DescribeFrame(ProgramFrame frame)
	{
		JsonObject result = DebugAdapter.DescribePlace(frame.Statement);
		result["id"] = Remember(frame);
		result["name"] = ValueFormat.GetName(frame);
		result["source"] = DescribeSource(frame.Statement.File);
		result["moduleId"] = frame.Method.Module;
		return result;
	}

	public static JsonObject DescribeSource(string file) => new() { ["name"] = Path.GetFileName(file), ["path"] = file };

	public static JsonObject GetExceptionInfo(ProgramThread stopped)
	{
		Exception exception = Execution.CurrentException ?? throw new EvaluationException("The program did not stop at an exception.");
		return new JsonObject {
			["exceptionId"] = exception.GetType().FullName,
			["description"] = ValueFormat.GetTextOrError(() => exception.Message),
			["breakMode"] = Execution.IsCurrentExceptionUnhandled ? "unhandled" : "always",
			["details"] = DescribeException(exception, stopped),
		};
	}

	static JsonObject DescribeException(Exception exception, ProgramThread stopped)
	{
		// It has no trace yet where it is thrown.
		string trace = exception.StackTrace
			?? string.Join('\n', stopped.Frames.Select(frame => $"   at {ValueFormat.GetName(frame)} in {frame.Statement.File}:line {frame.Statement.Line}"));
		var result = new JsonObject {
			["message"] = ValueFormat.GetTextOrError(() => exception.Message),
			["typeName"] = ValueFormat.GetName(exception.GetType()),
			["fullTypeName"] = exception.GetType().FullName,
			["stackTrace"] = trace,
		};
		if (exception.InnerException != null)
			result["innerException"] = DebugAdapter.ToArray([DescribeException(exception.InnerException, stopped)]);
		return result;
	}

	#endregion

	#region Values

	public static JsonObject GetScopes(JsonObject arguments)
	{
		var frame = Recall<ProgramFrame>(arguments["frameId"]);
		var locals = new JsonObject { ["name"] = "Locals", ["variablesReference"] = Remember(() => FrameVariables.GetVariablesInOrder(frame)), ["expensive"] = false };
		return new JsonObject { ["scopes"] = DebugAdapter.ToArray([locals]) };
	}

	static int Remember(Func<List<Variable>> getChildren) => Remember((object)getChildren);

	static List<Variable> GetChildren(JsonObject arguments) => RunQuietly(Recall<Func<List<Variable>>>(arguments["variablesReference"]));

	public static JsonObject GetVariables(JsonObject arguments) => new() {
		["variables"] = DebugAdapter.ToArray(GetChildren(arguments).Select(variable => {
			JsonObject result = Describe(variable);
			result["name"] = variable.Name;
			if (variable.Path != null)
				result["evaluateName"] = variable.Path;
			return result;
		})),
	};

	/// <summary>value, type and variablesReference</summary>
	static JsonObject Describe(Variable variable)
	{
		if (variable.Children != null)
			return new JsonObject { ["value"] = "", ["type"] = "", ["variablesReference"] = Remember(variable.Children) };
		var result = new JsonObject {
			["value"] = variable.Error ?? RunQuietly(() => ValueFormat.Format(variable.Value, variable.Type)),
			["type"] = DescribeType(variable),
			["variablesReference"] = 0,
		};
		if (variable is { Error: null, Value: { } value } && !ValueFormat.IsSimple(value.GetType()))
			result["variablesReference"] = Remember(() => new ObjectMembers(value, variable.Path, variable.Set).Get());
		return result;
	}

	/// <summary>The declared type, and that of the value in braces when it is another one.</summary>
	static string DescribeType(Variable variable)
	{
		Type? declared = variable.Type, actual = variable.Value?.GetType();
		if (declared == null)
			return ValueFormat.GetName(actual ?? typeof(object));
		bool isOther = actual != null && !declared.IsValueType && actual != declared;
		return ValueFormat.GetName(declared) + (isOther ? $" {{{ValueFormat.GetName(actual!)}}}" : "");
	}

	public static JsonObject Evaluate(JsonObject arguments, ProgramThread stopped)
	{
		string text = ((string)arguments["expression"]!).Trim().TrimEnd(';');
		string? format = formats.FirstOrDefault(text.EndsWith);
		if (format != null)
			text = text[..^format.Length];
		if (format is ",h" or ",x")
			ValueFormat.IsHexadecimal = true;
		ProgramFrame? frame = (int?)arguments["frameId"] is > 0 ? Recall<ProgramFrame>(arguments["frameId"]) : stopped.Frames.FirstOrDefault();
		Operand value = RunQuietly(() => Expression.Parse(text).Evaluate(FrameVariables.GetScope(frame)));
		if (value.Type == typeof(void))
			return new JsonObject { ["result"] = "Expression has been evaluated and has no value", ["variablesReference"] = 0 };
		JsonObject result = Describe(new Variable("", value.Value, value.Type, value.Set, Path: text));
		result["result"] = format == ",nq" && value.Value is string unquoted ? unquoted : result["value"]!.DeepClone();
		result.Remove("value");
		return result;
	}

	/// <summary>As an assignment, so that the value becomes one of the variable's type.</summary>
	public static JsonObject SetVariable(JsonObject arguments, ProgramThread stopped)
	{
		const string Target = "$target";
		string name = (string)arguments["name"]!;
		Variable variable = Find();
		if (variable.Set == null)
			throw new EvaluationException($"'{name}' cannot be changed.");
		EvaluationScope scope = FrameVariables.GetScope(stopped.Frames.FirstOrDefault());
		scope = scope with { Variables = [variable with { Name = Target }, .. scope.Variables] };
		RunQuietly(() => Expression.Parse($"{Target} = ({(string)arguments["value"]!})").Evaluate(scope));
		return Describe(Find());

		Variable Find() => GetChildren(arguments).FirstOrDefault(variable => variable.Name == name) ?? throw new EvaluationException($"There is no '{name}'.");
	}

	#endregion
}
