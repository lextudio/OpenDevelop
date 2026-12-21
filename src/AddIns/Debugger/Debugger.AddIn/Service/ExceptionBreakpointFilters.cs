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

		ExceptionBreakpointFilters(string[] filters, string allCondition, bool conditionIgnored, IReadOnlyList<(string Condition, string Modules)> moduleOptions = null)
		{
			Filters = filters;
			AllCondition = allCondition;
			ConditionIgnored = conditionIgnored;
			ModuleOptions = moduleOptions ?? Array.Empty<(string, string)>();
		}

		/// <summary>The filters without a condition.</summary>
		public IReadOnlyList<string> Filters { get; }

		/// <summary>The exception types the "all" filter is limited to, sent in <c>filterOptions</c>; null when it has no condition.</summary>
		public string AllCondition { get; }

		/// <summary>Further options of the "all" filter: exception types that stop only when thrown in some modules. Each decides for
		/// itself; <see cref="AllCondition"/> leaves their types out.</summary>
		public IReadOnlyList<(string Condition, string Modules)> ModuleOptions { get; }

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
			var inModules = chosen.Where(e => e.IsActive && !string.IsNullOrWhiteSpace(e.Modules)).ToArray();
			var plain = chosen.Except(inModules).ToArray();
			var moduleOptions = inModules.Select(e => (Condition: string.Join(",", Names(new[] { e })), Modules: e.Modules.Trim()))
				.Where(o => o.Condition.Length > 0).ToArray();
			var included = Names(plain.Where(e => e.IsActive));
			// The adapter compares whole type names, so the root class would match only itself. Here it stands for every exception.
			bool everything = chosen.Length == 0 || included.Contains(RootException);
			if (!everything && included.Length == 0 && moduleOptions.Length == 0)
				return new(new[] { UserUnhandled }, null, false);
			if (everything)
				included = Array.Empty<string>();

			var excluded = Names(plain.Where(e => !e.IsActive)).Concat(Names(inModules)).Where(name => name != RootException).Distinct(StringComparer.Ordinal).Select(name => "!" + name);
			// Only types for some modules: nothing else stops
			string condition = !everything && included.Length == 0 ? null : string.Join(",", included.Concat(excluded));
			if (everything && condition.Length == 0 && moduleOptions.Length == 0)
				return new(new[] { All, UserUnhandled }, null, false);
			return supportsConditions
				? new(new[] { UserUnhandled }, condition, false, moduleOptions)
				: new(new[] { All, UserUnhandled }, null, true);
		}

		static string[] Names(IEnumerable<ExceptionFilterEntry> entries)
			=> entries.SelectMany(e => e.Expression.Split(separators, StringSplitOptions.RemoveEmptyEntries))
				.Select(name => name.TrimStart('!')).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
	}
}
