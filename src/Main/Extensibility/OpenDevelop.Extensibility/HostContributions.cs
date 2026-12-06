using System;

namespace OpenDevelop.Extensibility
{
	/// <summary>Where a <see cref="HostContribution"/> plugs into the IDE.</summary>
	public enum HostContributionKind
	{
		/// <summary>A class deriving from the IDE's <c>ICSharpCode.SharpDevelop.Project.ProjectBehavior</c>, put in front of the
		/// behavior chain of each project its <see cref="HostContribution.When"/> holds for (how the project runs and debugs).</summary>
		ProjectBehavior,

		/// <summary>A class deriving from the IDE's <c>ICSharpCode.SharpDevelop.Gui.OptionPanels.ProjectOptionPanel</c>, shown as a
		/// tab of Project Options for the managed projects its <see cref="HostContribution.When"/> holds for.</summary>
		ProjectOptionsPanel,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.ILanguageBinding</c>, for the files with
		/// <see cref="HostContribution.Extensions"/> (formatting, bracket search, and the like in the text editor).</summary>
		LanguageBinding,

		/// <summary>A class deriving from the IDE's <c>ICSharpCode.SharpDevelop.AbstractPadContent</c>: a pad (tool window) with
		/// the IDE's own controls, for content a <see cref="ToolWindows.RemoteUserControl"/> cannot describe.</summary>
		Pad,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.IOptionPanel</c>, shown in Tools &gt; Options under
		/// <see cref="HostContribution.OptionsCategory"/>.</summary>
		OptionsPanel,

		/// <summary>A WPF control (implementing the IDE's <c>ICSharpCode.Core.Presentation.ICustomToolBarItem</c> when it needs the
		/// toolbar's owner) shown on the toolbar of <see cref="HostContribution.ToolBar"/>, among its commands.</summary>
		ToolBarControl,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.Workbench.IDisplayBinding</c> or, when
		/// <see cref="HostContribution.Secondary"/>, <c>ISecondaryDisplayBinding</c>, for the files whose names match
		/// <see cref="HostContribution.FileNamePattern"/>: a view the IDE's own controls draw, such as a visual designer.</summary>
		DisplayBinding,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.Editor.CodeCompletion.ICodeCompletionBinding</c>,
		/// for the files with <see cref="HostContribution.Extensions"/>: completion from the extension's own code rather than
		/// a language server.</summary>
		CodeCompletionBinding,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.HotReload.IApplicationHotReloadAdapter</c>: Hot
		/// Reload for the applications of one UI framework while they run under the debugger.</summary>
		HotReloadAdapter,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.Project.IMSBuildLoggerFilter</c>, which sees a
		/// build's events while the MSBuild task <see cref="HostContribution.TaskName"/> runs (to fix up a compiler's output, say).</summary>
		MSBuildLoggerFilter,
	}

	/// <summary>The top-level nodes of Tools &gt; Options a <see cref="HostContribution.OptionsPanel"/> is listed under.</summary>
	public enum OptionsCategory
	{
		/// <summary>"OpenDevelop Options": the IDE's general settings.</summary>
		General,
		/// <summary>Coding: code generation and the standard header.</summary>
		Coding,
		/// <summary>Text Editor.</summary>
		TextEditor,
		/// <summary>Tools: external tools and the like.</summary>
		Tools,
	}

	/// <summary>
	/// A class of the IDE's own extension model contributed by an in-process extension ([Contribution] on a static
	/// property): for the few IDE extension points that act on the IDE's objects directly and that this API does not
	/// describe, such as a project's run and debug behavior. Only an extension with
	/// <see cref="ExtensionConfiguration.RequiresInProcessHosting"/> may contribute one, and only at the points of
	/// <see cref="HostContributionKind"/>; the class is the extension's own and builds against the IDE's assemblies. Like
	/// every contribution it is declared in the generated manifest, so the IDE has it before any project loads.
	/// </summary>
	public sealed class HostContribution
	{
		HostContribution(HostContributionKind kind, Type type, string? displayName, ActivationConstraint? when, string[]? extensions = null)
		{
			if (string.IsNullOrWhiteSpace(displayName) && kind is HostContributionKind.ProjectOptionsPanel or HostContributionKind.Pad or HostContributionKind.OptionsPanel)
				throw new ArgumentException("A " + kind + " needs a title.", nameof(displayName));
			When = when;
			Extensions = extensions ?? Array.Empty<string>();
			Kind = kind;
			Type = type ?? throw new ArgumentNullException(nameof(type));
			if (type.IsAbstract || !type.IsClass)
				throw new ArgumentException("A host contribution is a concrete class: " + type.FullName, nameof(type));
			DisplayName = displayName;
		}

		/// <param name="when">When set, the behavior is given only to the projects the constraint holds for.</param>
		public static HostContribution ProjectBehavior(Type type, ActivationConstraint? when = null)
			=> new(HostContributionKind.ProjectBehavior, type, null, when);

		/// <param name="displayName">The tab's title.</param>
		/// <param name="when">When set, the tab is shown only for the projects the constraint holds for.</param>
		public static HostContribution ProjectOptionsPanel(Type type, string displayName, ActivationConstraint? when = null)
			=> new(HostContributionKind.ProjectOptionsPanel, type, displayName, when);

		/// <param name="title">The pad's title (a <c>${res:...}</c> reference is resolved by the IDE).</param>
		/// <param name="placement">Where it first docks; <see cref="ToolWindows.ToolWindowPlacement.Document"/> is not a pad.</param>
		/// <param name="icon">The name of an IDE image resource, such as <c>Icons.16x16.Console</c>.</param>
		/// <param name="category">The pad's category; <c>Main</c> lists it in the View menu's pad list.</param>
		/// <param name="hidden">Whether the pad starts hidden until it is first shown.</param>
		public static HostContribution Pad(Type type, string title, ToolWindows.ToolWindowPlacement placement, string? icon = null, string category = "Main", bool hidden = false)
		{
			if (placement == ToolWindows.ToolWindowPlacement.Document)
				throw new ArgumentException("A pad docks; a document window is a ToolWindow with the Document placement.", nameof(placement));
			if (string.IsNullOrWhiteSpace(category))
				throw new ArgumentException("A pad needs a category.", nameof(category));
			return new(HostContributionKind.Pad, type, title, null) {
				Placement = placement, Icon = icon, Category = category, Hidden = hidden,
			};
		}

		/// <param name="displayName">The page's name in the Options tree.</param>
		/// <param name="category">The node it is listed under.</param>
		public static HostContribution OptionsPanel(Type type, string displayName, OptionsCategory category)
			=> new(HostContributionKind.OptionsPanel, type, displayName, null) { OptionsCategory = category };

		/// <param name="toolBar">A toolbar placement, such as <see cref="Commands.CommandPlacement.PadToolBar"/>.</param>
		/// <param name="insertBefore">The id of an item the control comes before (a command's id is its type's full name).</param>
		/// <param name="insertAfter">The id of an item the control comes after.</param>
		public static HostContribution ToolBarControl(Type type, Commands.CommandPlacement toolBar, string? insertBefore = null, string? insertAfter = null)
		{
			if (toolBar == null)
				throw new ArgumentNullException(nameof(toolBar));
			if (!toolBar.IsToolBar)
				throw new ArgumentException("A toolbar control goes on a toolbar: " + toolBar.AddInTreePath, nameof(toolBar));
			return new(HostContributionKind.ToolBarControl, type, null, null) {
				ToolBar = toolBar, InsertBefore = insertBefore, InsertAfter = insertAfter,
			};
		}

		/// <param name="extensions">The file name extensions, with their dot, such as ".xaml".</param>
		public static HostContribution LanguageBinding(Type type, params string[] extensions)
		{
			if (extensions == null || extensions.Length == 0 || Array.Exists(extensions, e => string.IsNullOrEmpty(e) || e[0] != '.' || e.IndexOf(';') >= 0))
				throw new ArgumentException("A language binding needs file name extensions that start with a dot, such as \".xaml\".", nameof(extensions));
			return new(HostContributionKind.LanguageBinding, type, null, null, (string[])extensions.Clone());
		}

		/// <param name="fileNamePattern">A regular expression the file name must match, such as <c>\.ui$</c>.</param>
		/// <param name="secondary">Whether it adds a view (a designer tab) to files another binding opens.</param>
		public static HostContribution DisplayBinding(Type type, string fileNamePattern, bool secondary)
		{
			if (string.IsNullOrEmpty(fileNamePattern))
				throw new ArgumentException("A display binding needs a file name pattern.", nameof(fileNamePattern));
			_ = new System.Text.RegularExpressions.Regex(fileNamePattern); // reject an invalid pattern at build time
			return new(HostContributionKind.DisplayBinding, type, null, null) { FileNamePattern = fileNamePattern, Secondary = secondary };
		}

		/// <param name="extensions">The file name extensions, with their dot, such as ".ui".</param>
		public static HostContribution CodeCompletionBinding(Type type, params string[] extensions)
			=> new(HostContributionKind.CodeCompletionBinding, type, null, null, CheckExtensions(extensions));

		static string[] CheckExtensions(string[] extensions)
		{
			if (extensions == null || extensions.Length == 0 || Array.Exists(extensions, e => string.IsNullOrEmpty(e) || e[0] != '.' || e.IndexOf(';') >= 0))
				throw new ArgumentException("File name extensions start with a dot, such as \".xaml\".", nameof(extensions));
			return (string[])extensions.Clone();
		}

		public static HostContribution HotReloadAdapter(Type type)
			=> new(HostContributionKind.HotReloadAdapter, type, null, null);

		/// <param name="taskName">The MSBuild task while which the filter sees the build's events, such as <c>vbc</c>.</param>
		public static HostContribution MSBuildLoggerFilter(Type type, string taskName)
		{
			if (string.IsNullOrWhiteSpace(taskName))
				throw new ArgumentException("A logger filter needs its MSBuild task's name.", nameof(taskName));
			return new(HostContributionKind.MSBuildLoggerFilter, type, null, null) { TaskName = taskName };
		}

		public HostContributionKind Kind { get; }

		/// <summary>For a <see cref="HostContributionKind.MSBuildLoggerFilter"/>: the MSBuild task it is bound to.</summary>
		public string? TaskName { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.DisplayBinding"/>: the file names it serves.</summary>
		public string? FileNamePattern { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.DisplayBinding"/>: whether it is a secondary binding.</summary>
		public bool Secondary { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.LanguageBinding"/> and a <see cref="HostContributionKind.CodeCompletionBinding"/>:
		/// the file name extensions it serves.</summary>
		public System.Collections.Generic.IReadOnlyList<string> Extensions { get; }

		/// <summary>The contributed class, in the extension's assembly.</summary>
		public Type Type { get; }

		/// <summary>For a <see cref="HostContributionKind.Pad"/>: where it first docks.</summary>
		public ToolWindows.ToolWindowPlacement Placement { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.Pad"/>: its icon, if any.</summary>
		public string? Icon { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.Pad"/>: its category.</summary>
		public string? Category { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.Pad"/>: whether it starts hidden.</summary>
		public bool Hidden { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.OptionsPanel"/>: the node it is listed under.</summary>
		public OptionsCategory OptionsCategory { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.ToolBarControl"/>: its toolbar.</summary>
		public Commands.CommandPlacement? ToolBar { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.ToolBarControl"/>: the item it comes before, if any.</summary>
		public string? InsertBefore { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.ToolBarControl"/>: the item it comes after, if any.</summary>
		public string? InsertAfter { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.ProjectOptionsPanel"/>, a <see cref="HostContributionKind.Pad"/> and an
		/// <see cref="HostContributionKind.OptionsPanel"/>: its title.</summary>
		public string? DisplayName { get; }

		/// <summary>
		/// For a project behavior or a project options panel: when set, the contribution applies only while the constraint
		/// holds, evaluated for the project concerned (the project being loaded, or whose options are shown); see
		/// <see cref="ClientContextKey.Project"/>.
		/// </summary>
		public ActivationConstraint? When { get; }
	}
}
