using System.Text.Json.Nodes;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

static class Breakpoints
{
	sealed record Breakpoint(string? File, int Line, int Column, string? Function, string? Condition, string? HitCondition, string? LogMessage)
	{
		int hits;

		public int Id { get; set; }
		public int Hits => hits;
		/// <summary>Where the IDE shows it; null when no loaded code is there.</summary>
		public Statement? Place { get; set; }
		public int[] StatementIds { get; set; } = [];

		public int CountHit() => Interlocked.Increment(ref hits);

		/// <summary>The IDE sends all of a file again when one changes: the others go on counting.</summary>
		public void Continue(Breakpoint old) => (Id, hits) = (old.Id, old.Hits);

		public bool IsSame(Breakpoint other)
			=> (Line, Column, Function, Condition, HitCondition) == (other.Line, other.Column, other.Function, other.Condition, other.HitCondition);
	}

	static readonly Lock changing = new();
	static readonly List<Breakpoint> all = [];
	static int lastId;
	/// <summary>By the numbers of statements. Replaced, never changed.</summary>
	static Dictionary<int, Breakpoint[]> byStatement = [];

	#region Setting

	public static JsonObject SetInFile(JsonObject arguments)
	{
		string file = (string)arguments["source"]!["path"]!;
		return Replace(breakpoint => breakpoint.File == file, ReadAll(arguments, item => new Breakpoint(file, (int)item["line"]!, (int?)item["column"] ?? 0,
			Function: null, (string?)item["condition"], (string?)item["hitCondition"], (string?)item["logMessage"])));
	}

	public static JsonObject SetForFunctions(JsonObject arguments)
		=> Replace(breakpoint => breakpoint.Function != null, ReadAll(arguments, item => new Breakpoint(File: null, 0, 0,
			((string)item["name"]!).Split('(')[0].Trim(), (string?)item["condition"], (string?)item["hitCondition"], LogMessage: null)));

	static List<Breakpoint> ReadAll(JsonObject arguments, Func<JsonNode, Breakpoint> read) => [.. (arguments["breakpoints"] as JsonArray ?? []).Select(item => read(item!))];

	static JsonObject Replace(Predicate<Breakpoint> isReplaced, List<Breakpoint> wanted)
	{
		lock (changing) {
			List<Breakpoint> before = all.FindAll(isReplaced);
			all.RemoveAll(isReplaced);
			foreach (Breakpoint breakpoint in wanted) {
				if (before.Find(breakpoint.IsSame) is { } same) {
					breakpoint.Continue(same);
					before.Remove(same);
				} else {
					breakpoint.Id = ++lastId;
				}
				Bind(breakpoint);
				all.Add(breakpoint);
			}
			Publish();
			return new JsonObject { ["breakpoints"] = DebugAdapter.ToArray(wanted.Select(Describe)) };
		}
	}

	static JsonObject Describe(Breakpoint breakpoint)
	{
		JsonObject result = breakpoint.Place != null ? DebugAdapter.DescribePlace(breakpoint.Place) : new JsonObject { ["line"] = breakpoint.Line };
		result["id"] = breakpoint.Id;
		result["verified"] = breakpoint.Place != null;
		if (breakpoint.Place == null)
			result["message"] = breakpoint.Function != null ? "No loaded method has this name." : "No code of a loaded assembly is here.";
		else if (breakpoint.File != null)
			result["source"] = new JsonObject { ["path"] = breakpoint.File };
		return result;
	}

	#endregion

	#region Places

	/// <summary>Another assembly was woven.</summary>
	public static void BindToNewStatements()
	{
		lock (changing) {
			foreach (Breakpoint breakpoint in all.Where(breakpoint => breakpoint.Place == null || breakpoint.Function != null)) {
				Bind(breakpoint);
				if (breakpoint.Place != null)
					DebugAdapter.SendEvent("breakpoint", new JsonObject { ["reason"] = "changed", ["breakpoint"] = Describe(breakpoint) });
			}
			Publish();
		}
	}

	static void Bind(Breakpoint breakpoint)
	{
		Statement[] statements;
		if (breakpoint.Function is { } function) {
			statements = [.. Weaver.Methods.Where(method => method.StatementCount > 0 && IsNamed(method, function)).Select(method => Weaver.Statements[method.FirstStatement])];
			breakpoint.Place = statements.FirstOrDefault();
		} else {
			Statement[] ofFile = [.. Weaver.Statements.Where(statement => statement.File == breakpoint.File)];
			breakpoint.Place = FindPlace(ofFile, breakpoint.Line, breakpoint.Column);
			// A line may be in several methods, such as the initializer of a field in each constructor.
			statements = [.. ofFile.Where(statement => (statement.Line, statement.Column) == (breakpoint.Place?.Line, breakpoint.Place?.Column))];
		}
		breakpoint.StatementIds = [.. statements.Select(statement => statement.Id)];
	}

	static bool IsNamed(WovenMethod method, string name)
	{
		string fullName = ValueFormat.GetSourceName(method).Name;
		return fullName == name || fullName.EndsWith("." + name);
	}

	/// <summary>The statement at the column or that starts in the line, else the shortest that spans the line, else the next one of the same method, or a very near one.</summary>
	static Statement? FindPlace(Statement[] ofFile, int line, int column)
	{
		Statement[] later = [.. ofFile.Where(statement => statement.Line > line).OrderBy(statement => (statement.Line, statement.Column))];
		return ofFile.FirstOrDefault(statement => column > 0 && (statement.Line, statement.Column) == (line, column))
			?? ofFile.Where(statement => statement.Line == line).MinBy(statement => statement.Column)
			?? ofFile.Where(statement => statement.Line < line && statement.EndLine >= line).MinBy(statement => statement.EndLine - statement.Line)
			?? later.FirstOrDefault(statement => Weaver.Methods[statement.Method].Statements.Any(other => other.Line <= line))
			?? later.FirstOrDefault(statement => statement.Line <= line + 2);
	}

	static void Publish()
	{
		byStatement = all.SelectMany(breakpoint => breakpoint.StatementIds.Select(id => (id, breakpoint)))
			.GroupBy(pair => pair.id, pair => pair.breakpoint).ToDictionary(group => group.Key, group => group.ToArray());
		var stops = new bool[Weaver.Statements.Length];
		foreach (int id in byStatement.Keys)
			stops[id] = true;
		Hook.Stops = stops;
	}

	#endregion

	#region Hits

	/// <returns>The numbers of the breakpoints that stop the program here.</returns>
	public static List<int> Hit(ProgramFrame frame)
	{
		List<int> ids = [];
		if (byStatement.TryGetValue(frame.StatementId, out Breakpoint[]? breakpoints))
			frame.Thread.RunQuietly(() => ids.AddRange(breakpoints.Where(breakpoint => StopsAt(breakpoint, frame)).Select(breakpoint => breakpoint.Id)));
		return ids;
	}

	static bool StopsAt(Breakpoint breakpoint, ProgramFrame frame)
	{
		if (!string.IsNullOrWhiteSpace(breakpoint.Condition) && !IsTrue(breakpoint.Condition, frame))
			return false;
		int hits = breakpoint.CountHit();
		if (!string.IsNullOrWhiteSpace(breakpoint.HitCondition) && !IsReached(breakpoint.HitCondition.Trim(), hits))
			return false;
		if (breakpoint.LogMessage == null)
			return true;
		try {
			string message = Expression.Interpolate(breakpoint.LogMessage, FrameVariables.GetScope(frame), showsForDebugger: false);
			DebugAdapter.SendMessage(isError: false, message + "\n");
		} catch (Exception e) {
			DebugAdapter.SendMessage(isError: true, $"{breakpoint.LogMessage}: {e.Message}\n");
		}
		return false;
	}

	/// <summary>A condition that fails stops the program, as in other debuggers.</summary>
	static bool IsTrue(string condition, ProgramFrame frame)
	{
		try {
			return Expression.Parse(condition).Evaluate(FrameVariables.GetScope(frame)).Value as bool? ?? throw new EvaluationException("it is not true or false");
		} catch (Exception e) {
			DebugAdapter.SendMessage(isError: true, $"The condition '{condition}' of the breakpoint in line {frame.Statement.Line} fails: {e.Message}\n");
			return true;
		}
	}

	/// <param name="condition">A number after =, >, >=, &lt;, &lt;= or %, or alone. One that is none of these does not count.</param>
	static bool IsReached(string condition, int hits)
	{
		string comparison = string.Concat(condition.TakeWhile(character => character is '=' or '>' or '<' or '%'));
		if (!int.TryParse(condition[comparison.Length..], out int number))
			return true;
		return comparison switch {
			"%" => number > 0 && hits % number == 0,
			">=" => hits >= number,
			"<=" => hits <= number,
			">" => hits > number,
			"<" => hits < number,
			_ => hits == number,
		};
	}

	#endregion
}
