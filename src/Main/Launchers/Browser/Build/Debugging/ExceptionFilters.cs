using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

/// <summary>Which exceptions stop the program.</summary>
static partial class ExceptionFilters
{
	static bool stopsAtAll, stopsAtUnhandled;
	static TypeFilter[] types = [];

	/// <param name="Only">Empty: any type.</param>
	sealed record TypeFilter(string[] Only, string[] Except)
	{
		public bool Matches(string type) => (Only.Length == 0 || Only.Contains(type)) && !Except.Contains(type);
	}

	public static void Set(JsonObject arguments)
	{
		string[] filters = [.. (arguments["filters"] as JsonArray ?? []).Select(filter => (string)filter!)];
		stopsAtAll = filters.Contains("all");
		stopsAtUnhandled = filters.Contains("user-unhandled") || filters.Contains("unhandled");
		// The program's modules are not told apart, so a filter for some of them does nothing.
		types = [.. (arguments["filterOptions"] as JsonArray ?? []).OfType<JsonObject>()
			.Where(option => (string?)option["filterId"] == "all" && option["modules"] == null)
			.Select(option => ReadTypes((string?)option["condition"] ?? ""))];
	}

	/// <param name="condition">Names of types; an exclamation mark excludes one.</param>
	static TypeFilter ReadTypes(string condition)
	{
		string[] names = condition.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
		return new TypeFilter([.. names.Where(name => name[0] != '!')], [.. names.Where(name => name[0] == '!').Select(name => name[1..])]);
	}

	public static bool Matches(Exception exception, bool isUnhandled)
		=> stopsAtAll || isUnhandled && stopsAtUnhandled || types.Any(filter => filter.Matches(exception.GetType().FullName!));

	/// <summary>No method of the program on this thread's stack catches it. A filter counts as one that does.</summary>
	public static bool IsUnhandled(ProgramThread thread, Exception exception)
	{
		foreach (ProgramFrame frame in thread.Frames) {
			int offset = frame.Statement.Offset;
			foreach (TryBlock block in frame.Method.TryBlocks.Where(block => offset >= block.Start && offset < block.End)) {
				if (block.IsOfTask) // Whoever waits for the task gets it; for that of Main nobody does.
					return AsynchronousMain().IsMatch(frame.Method.Type);
				if (block.CaughtType == null || MemberLookup.WithBaseTypes(exception.GetType()).Any(type => type.FullName == block.CaughtType))
					return false;
			}
		}
		return thread == Execution.MainThread || !thread.Thread.IsThreadPoolThread;
	}

	[GeneratedRegex(@"/<(Main|<Main>\$)>d__\d+$")]
	private static partial Regex AsynchronousMain();
}
