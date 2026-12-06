using System;
using System.Collections.Generic;

namespace OpenDevelop.Extensibility
{
	/// <summary>
	/// A condition on the IDE's state that decides whether a contribution is enabled or visible
	/// (<see cref="Commands.CommandConfiguration.EnabledWhen"/>, <see cref="Commands.CommandConfiguration.VisibleWhen"/>).
	/// Like VisualStudio.Extensibility's constraints it is data, not code: the build writes it into the extension's
	/// manifest and the IDE evaluates it without loading the extension.
	/// </summary>
	public sealed class ActivationConstraint
	{
		ActivationConstraint(ActivationConstraintKind kind, string? key, string? pattern, IReadOnlyList<ActivationConstraint> operands)
		{
			Kind = kind;
			Key = key;
			Pattern = pattern;
			Operands = operands;
		}

		public ActivationConstraintKind Kind { get; }

		/// <summary>For <see cref="ActivationConstraintKind.ClientContext"/>: the <see cref="ClientContextKey"/>.</summary>
		public string? Key { get; }

		/// <summary>For <see cref="ActivationConstraintKind.ClientContext"/>: the regular expression the key's value must match.</summary>
		public string? Pattern { get; }

		/// <summary>For And, Or and Not: the constraints combined.</summary>
		public IReadOnlyList<ActivationConstraint> Operands { get; }

		/// <summary>True when the value of <paramref name="key"/> matches <paramref name="pattern"/> (case-insensitive).</summary>
		public static ActivationConstraint ClientContext(string key, string pattern)
		{
			if (string.IsNullOrEmpty(key))
				throw new ArgumentException("A client context key is required.", nameof(key));
			if (pattern == null)
				throw new ArgumentNullException(nameof(pattern));
			_ = new System.Text.RegularExpressions.Regex(pattern); // fail at the declaration, not in the IDE
			return new ActivationConstraint(ActivationConstraintKind.ClientContext, key, pattern, Array.Empty<ActivationConstraint>());
		}

		/// <summary>True when the solution is in <paramref name="state"/>.</summary>
		public static ActivationConstraint SolutionState(SolutionState state) => state switch {
			Extensibility.SolutionState.Exists or Extensibility.SolutionState.FullyLoaded =>
				new ActivationConstraint(ActivationConstraintKind.SolutionExists, null, null, Array.Empty<ActivationConstraint>()),
			Extensibility.SolutionState.Building => ClientContext(ClientContextKey.Solution.IsBuilding, "^true$"),
			Extensibility.SolutionState.Empty => ClientContext(ClientContextKey.Solution.ProjectCount, "^0$"),
			Extensibility.SolutionState.SingleProject => ClientContext(ClientContextKey.Solution.ProjectCount, "^1$"),
			Extensibility.SolutionState.MultipleProject => ClientContext(ClientContextKey.Solution.ProjectCount, "^([2-9]|[1-9][0-9]+)$"),
			_ => throw new ArgumentOutOfRangeException(nameof(state)),
		};

		/// <summary>
		/// True when the project (as <see cref="ClientContextKey.Project"/> keys pick it) has an item whose full path matches
		/// <paramref name="pattern"/> (case-insensitive), such as <c>\.xaml$</c>.
		/// </summary>
		public static ActivationConstraint ProjectAddedItem(string pattern) => ClientContext(ClientContextKey.Project.ItemPaths, pattern);

		public static ActivationConstraint And(params ActivationConstraint[] constraints) => Combine(ActivationConstraintKind.And, constraints);

		public static ActivationConstraint Or(params ActivationConstraint[] constraints) => Combine(ActivationConstraintKind.Or, constraints);

		public static ActivationConstraint Not(ActivationConstraint constraint) =>
			new ActivationConstraint(ActivationConstraintKind.Not, null, null, new[] { constraint ?? throw new ArgumentNullException(nameof(constraint)) });

		public static ActivationConstraint operator &(ActivationConstraint left, ActivationConstraint right) => And(left, right);

		public static ActivationConstraint operator |(ActivationConstraint left, ActivationConstraint right) => Or(left, right);

		public static ActivationConstraint operator !(ActivationConstraint constraint) => Not(constraint);

		static ActivationConstraint Combine(ActivationConstraintKind kind, ActivationConstraint[] constraints)
		{
			if (constraints == null || constraints.Length == 0)
				throw new ArgumentException("At least one constraint is required.", nameof(constraints));
			foreach (var c in constraints)
				if (c == null)
					throw new ArgumentNullException(nameof(constraints));
			return new ActivationConstraint(kind, null, null, (ActivationConstraint[])constraints.Clone());
		}
	}

	public enum ActivationConstraintKind
	{
		ClientContext,
		SolutionExists,
		And,
		Or,
		Not,
	}

	/// <summary>Solution states for <see cref="ActivationConstraint.SolutionState"/>.</summary>
	public enum SolutionState
	{
		/// <summary>A solution is open.</summary>
		Exists,
		/// <summary>A solution is open and loaded; the IDE loads a solution before it reports it open, so this is <see cref="Exists"/>.</summary>
		FullyLoaded,
		/// <summary>A build is running.</summary>
		Building,
		/// <summary>A solution with no projects is open.</summary>
		Empty,
		/// <summary>A solution with exactly one project is open.</summary>
		SingleProject,
		/// <summary>A solution with more than one project is open.</summary>
		MultipleProject,
	}

	/// <summary>Keys for <see cref="ActivationConstraint.ClientContext"/>.</summary>
	public static class ClientContextKey
	{
		public static class Shell
		{
			/// <summary>The full path of the active editor's file; empty when no file is active.</summary>
			public const string ActiveEditorFileName = "Shell.ActiveEditorFileName";

			/// <summary>
			/// The full type name of the active document view, such as an in-process extension's designer view (one of a
			/// file's views, a <see cref="HostContributionKind.DisplayBinding"/>'s); empty when no document is active.
			/// </summary>
			public const string ActiveViewType = "Shell.ActiveViewType";

			/// <summary>
			/// The content type of the active text editor's document: its language id (the TextMate/language service id, such
			/// as <c>XML</c> or <c>C#</c>); empty when no text editor is active.
			/// </summary>
			public const string ActiveEditorContentType = "Shell.ActiveEditorContentType";

			/// <summary>
			/// The full path of the selected item: the Solution Explorer node a context menu was opened on, else the active
			/// editor's file; empty when there is none.
			/// </summary>
			public const string ActiveSelectionPath = "Shell.ActiveSelectionPath";

			/// <summary>The file name (without folder) of <see cref="ActiveSelectionPath"/>; empty when there is none.</summary>
			public const string ActiveSelectionFileName = "Shell.ActiveSelectionFileName";

			/// <summary><c>true</c> while the active document view is a text editor, else <c>false</c>.</summary>
			public const string TextEditorActive = "Shell.TextEditorActive";

			/// <summary>
			/// The kind of symbol a context menu was opened on, or the symbol at the active editor's caret: <c>type</c>,
			/// <c>member</c>, <c>namespace</c> or <c>local</c>; empty when there is none.
			/// </summary>
			public const string SymbolKindAtCaret = "Shell.SymbolKindAtCaret";

			/// <summary><c>true</c> while the active text editor has a selection, else <c>false</c>.</summary>
			public const string IsTextSelected = "Shell.IsTextSelected";

			/// <summary>The operating system the IDE runs on: <c>windows</c>, <c>macos</c> or <c>linux</c>.</summary>
			public const string OperatingSystem = "Shell.OperatingSystem";
		}

		/// <summary>Keys of the debugger.</summary>
		public static class Debugger
		{
			/// <summary><c>true</c> while a debugging session is going, else <c>false</c>.</summary>
			public const string IsDebugging = "Debugger.IsDebugging";

			/// <summary><c>true</c> while the debuggee runs (it is not paused), else <c>false</c>.</summary>
			public const string IsProcessRunning = "Debugger.IsProcessRunning";

			/// <summary>
			/// The breakpoint on the active text editor's caret line: <c>enabled</c> when one there is enabled, else
			/// <c>disabled</c>; empty when there is none.
			/// </summary>
			public const string BreakpointAtCaret = "Debugger.BreakpointAtCaret";
		}

		/// <summary>
		/// Keys of a project: the project a context menu was opened on, the project a <see cref="HostContribution"/> is
		/// evaluated for, otherwise the current project; empty when there is none.
		/// </summary>
		public static class Project
		{
			/// <summary>The project's MSBuild SDKs (its <c>Sdk</c> attribute and <c>&lt;Sdk&gt;</c> elements), separated by ';'.</summary>
			public const string Sdks = "Project.Sdks";

			/// <summary>The ids of the project's <c>PackageReference</c> items, separated by ';'.</summary>
			public const string PackageReferences = "Project.PackageReferences";

			/// <summary>The project's language, the id of its <see cref="Projects.ProjectLanguage"/> (such as <c>C#</c> or <c>F#</c>).</summary>
			public const string Language = "Project.Language";

			/// <summary><c>true</c> when the project cannot be changed, <c>false</c> when it can; empty without a project.</summary>
			public const string IsReadOnly = "Project.IsReadOnly";

			/// <summary>The project's target frameworks (such as <c>net11.0-ios</c>), separated by ';'.</summary>
			public const string TargetFrameworks = "Project.TargetFrameworks";

			/// <summary>
			/// The full paths of the project's items. This key has many values: a constraint on it is true when the pattern
			/// matches any one of them (see <see cref="ActivationConstraint.ProjectAddedItem"/>).
			/// </summary>
			public const string ItemPaths = "Project.ItemPaths";
		}

		public static class Solution
		{
			/// <summary><c>true</c> when the open solution cannot be changed, <c>false</c> when it can; empty without one.</summary>
			public const string IsReadOnly = "Solution.IsReadOnly";

			/// <summary>The startup project's target frameworks, separated by ';'; empty without one.</summary>
			public const string StartupProjectTargetFrameworks = "Solution.StartupProjectTargetFrameworks";

			/// <summary><c>true</c> while a build runs, else <c>false</c>.</summary>
			public const string IsBuilding = "Solution.IsBuilding";

			/// <summary>The number of projects in the open solution; empty without one.</summary>
			public const string ProjectCount = "Solution.ProjectCount";
		}
	}
}
