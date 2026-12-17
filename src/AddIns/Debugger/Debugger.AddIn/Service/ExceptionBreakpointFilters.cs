using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.SharpDevelop.Debugging;

namespace Debugger.AddIn.Service
{
	/// <summary>
	/// What Tools &gt; Options &gt; Debugging says about exceptions, as the filters of DAP's <c>setExceptionBreakpoints</c>.
	/// An exception the user's code does not handle always stops.
	/// </summary>
	public sealed class ExceptionBreakpointFilters
	{
		const string All = "all";
		const string UserUnhandled = "user-unhandled";
		const string RootException = "System.Exception";
		static readonly char[] separators = { ',', ' ', '\t', '\r', '\n' };

		ExceptionBreakpointFilters(string[] filters, string allCondition, bool conditionIgnored)
		{
			Filters = filters;
			AllCondition = allCondition;
			ConditionIgnored = conditionIgnored;
		}

		/// <summary>The filters without a condition.</summary>
		public IReadOnlyList<string> Filters { get; }

		/// <summary>The exception types the "all" filter is limited to, sent in <c>filterOptions</c>; null when it has no condition.</summary>
		public string AllCondition { get; }

		/// <summary>The user chose exception types, but this adapter cannot limit a filter to them: every exception stops.</summary>
		public bool ConditionIgnored { get; }

		/// <param name="pauseOnHandled">Whether handled exceptions stop too.</param>
		/// <param name="entries">The chosen exceptions: an active one stops, a cleared one does not. None means every exception.</param>
		/// <param name="supportsConditions">Whether the adapter takes <c>filterOptions</c>.</param>
		public static ExceptionBreakpointFilters Create(bool pauseOnHandled, IEnumerable<ExceptionFilterEntry> entries, bool supportsConditions)
		{
			if (!pauseOnHandled)
				return new(new[] { UserUnhandled }, null, false);

			var chosen = (entries ?? Array.Empty<ExceptionFilterEntry>()).Where(e => !string.IsNullOrWhiteSpace(e?.Expression)).ToArray();
			var included = Names(chosen.Where(e => e.IsActive));
			if (chosen.Length > 0 && included.Length == 0)
				return new(new[] { UserUnhandled }, null, false);

			// The adapter compares whole type names, so the root class would match only itself. Here it stands for every exception.
			if (included.Contains(RootException))
				included = Array.Empty<string>();
			var excluded = Names(chosen.Where(e => !e.IsActive)).Where(name => name != RootException).Select(name => "!" + name);
			var condition = string.Join(",", included.Concat(excluded));
			if (condition.Length == 0)
				return new(new[] { All, UserUnhandled }, null, false);
			return supportsConditions
				? new(new[] { UserUnhandled }, condition, false)
				: new(new[] { All, UserUnhandled }, null, true);
		}

		static string[] Names(IEnumerable<ExceptionFilterEntry> entries)
			=> entries.SelectMany(e => e.Expression.Split(separators, StringSplitOptions.RemoveEmptyEntries))
				.Select(name => name.TrimStart('!')).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
	}
}
