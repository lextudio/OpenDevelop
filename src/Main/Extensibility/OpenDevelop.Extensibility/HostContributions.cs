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

		/// <summary>A class implementing the interface of one of the IDE's services that add-ins provide
		/// (<see cref="HostContribution.Service"/>), such as navigating to a decompiled entity.</summary>
		ServiceProvider,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.Parser.IParser</c>, for the files whose names
		/// match <see cref="HostContribution.FileNamePattern"/>.</summary>
		Parser,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.Editor.ITextEditorExtension</c>, attached to each
		/// text editor of a file with <see cref="HostContribution.Extensions"/> (code actions, adorners, and the like).</summary>
		TextEditorExtension,

		/// <summary>A class implementing <c>System.Windows.Input.ICommand</c> (such as the IDE's
		/// <c>ICSharpCode.Core.SimpleCommand</c>) that a project template runs after creating its projects
		/// (<c>&lt;RunCommand path="..."/&gt;</c>), with the template's result as its parameter.</summary>
		ProjectTemplateCommand,

		/// <summary>The IDE's own file and project templates (<c>.xft</c> and <c>.xpt</c>) embedded in the extension's assembly under
		/// <see cref="HostContribution.TemplatesResourceNamespace"/>, for an extension without a project language of its own.
		/// <c>dotnet new</c> templates are a <see cref="Documents.Templates"/> instead.</summary>
		EmbeddedTemplates,

		/// <summary>One of the IDE's own commands (<see cref="HostContribution.Command"/>), such as Cut or Paste, shown in
		/// <see cref="HostContribution.Menu"/> with the IDE's label, icon and shortcut; it acts on the focused view as the
		/// IDE's Edit menu does.</summary>
		HostCommand,

		/// <summary>A menu item running a WPF <c>RoutedCommand</c> held in a public static property of
		/// <see cref="HostContribution.Type"/> (<see cref="HostContribution.CommandName"/>), such as one of the text editor's
		/// commands; the command acts on the focused element.</summary>
		RoutedCommand,

		/// <summary>
		/// A service the extension offers to other in-process extensions: a public interface of its own
		/// (<see cref="HostContribution.Contract"/>) and the class implementing it, created once on first use. Others reference the
		/// extension's assembly for the interface and get the service from the IDE (<c>SD.GetRequiredService&lt;T&gt;()</c>), the
		/// in-process counterpart of a VisualStudio.Extensibility brokered service.
		/// </summary>
		ServiceContract,

		/// <summary>
		/// One implementation of a contract interface that an in-process extension publishes and discovers
		/// (<see cref="HostContribution.Contract"/>), such as a test framework for the unit testing extension: the owner gets
		/// every extension's implementations from the IDE's AddInTree at <see cref="HostContribution.ContractImplementationsPath"/>,
		/// each created by its own extension.
		/// </summary>
		ContractImplementation,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.Dom.ITreeNodeFactory</c>, which supplies the tree
		/// nodes of the IDE's model trees for the objects it knows (such as tests).</summary>
		TreeNodeFactory,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.Project.ILaunchTargetDeviceSource</c>: the
		/// devices (simulators, phones) the launch target drop-down lists for a platform.</summary>
		LaunchTargetDeviceSource,

		/// <summary>A class implementing the IDE's <c>ICSharpCode.SharpDevelop.Editor.ITextAreaToolTipProvider</c>: asked, in
		/// order, for the tooltip at the mouse in a text editor; the first that handles the request wins.</summary>
		TextEditorToolTipProvider,
	}

	/// <summary>The IDE's own commands a <see cref="HostContributionKind.HostCommand"/> item shows.</summary>
	public enum HostCommand
	{
		Cut,
		Copy,
		Paste,
		Delete,
		/// <summary>Debug &gt; Toggle Breakpoint, on the active editor's caret line.</summary>
		ToggleBreakpoint,
	}

	/// <summary>The IDE services a <see cref="HostContributionKind.ServiceProvider"/> implements.</summary>
	public enum HostService
	{
		/// <summary><c>ICSharpCode.SharpDevelop.INavigateToEntityService</c>: opens an entity that has no source file.</summary>
		NavigateToEntity,
		/// <summary><c>ICSharpCode.SharpDevelop.Debugging.IDecompiledSourceNavigator</c>: shows the debugger's position in decompiled code.</summary>
		DecompiledSourceNavigator,
		/// <summary><c>ICSharpCode.SharpDevelop.Debugging.IDecompiledSymbolProvider</c>: decompiled sources and symbols for modules without them.</summary>
		DecompiledSymbolProvider,
		/// <summary><c>ICSharpCode.SharpDevelop.Workbench.ILayoutTemplateProvider</c>: named window layouts.</summary>
		LayoutTemplate,
		/// <summary><c>ICSharpCode.SharpDevelop.Project.IReadOnlyNodeProvider</c>: nodes below an opened assembly in the Projects pad.</summary>
		ReadOnlyNodes,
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
			if (kind is not (HostContributionKind.HostCommand or HostContributionKind.RoutedCommand) && (type.IsAbstract || !type.IsClass))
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
		/// <param name="placement">Where it first docks; <see cref="ToolWindows.ToolWindowPlacement.DocumentWell"/> is not a pad.</param>
		/// <param name="icon">The name of an IDE image resource, such as <c>Icons.16x16.Console</c>.</param>
		/// <param name="category">The pad's category; <c>Main</c> lists it in the View menu's pad list.</param>
		/// <param name="hidden">Whether the pad starts hidden until it is first shown.</param>
		/// <param name="toolPane">A class deriving from the IDE's <c>ICSharpCode.ILSpy.ViewModels.ToolPaneModel</c> that docks the pad
		/// as one of the IDE's own panes (persisted in layouts like them); the IDE creates it when it first lays the pad out.</param>
		[Obsolete("Write a [Contribution] ToolWindow instead; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
		public static HostContribution Pad(Type type, string title, ToolWindows.ToolWindowPlacement placement, ImageMoniker? icon = null, string category = "Main", bool hidden = false,
			Type? toolPane = null)
		{
			if (toolPane != null && (toolPane.IsAbstract || !toolPane.IsClass))
				throw new ArgumentException("A tool pane is a concrete class: " + toolPane.FullName, nameof(toolPane));
			if (placement == ToolWindows.ToolWindowPlacement.DocumentWell)
				throw new ArgumentException("A pad docks; a document window is a ToolWindow with the DocumentWell placement.", nameof(placement));
			if (string.IsNullOrWhiteSpace(category))
				throw new ArgumentException("A pad needs a category.", nameof(category));
			return new(HostContributionKind.Pad, type, title, null) {
				Placement = placement, Icon = icon, Category = category, Hidden = hidden, ToolPane = toolPane,
			};
		}

		/// <param name="displayName">The page's name in the Options tree.</param>
		/// <param name="category">The node it is listed under.</param>
		[Obsolete("Write a [Contribution] OptionsPage, Setting or ExternalSettingsProvider instead; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
		public static HostContribution OptionsPanel(Type type, string displayName, OptionsCategory category)
			=> new(HostContributionKind.OptionsPanel, type, displayName, null) { OptionsCategory = category };

		/// <param name="displayName">The page's name in the Options tree.</param>
		/// <param name="group">The name of a top-level node the page is listed under, created when absent; the extension's
		/// pages with the same group share it, as <see cref="Settings.OptionsPageConfiguration.Category"/> does.</param>
		[Obsolete("Write a [Contribution] OptionsPage, Setting or ExternalSettingsProvider instead; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
		public static HostContribution OptionsPanel(Type type, string displayName, string group)
		{
			if (string.IsNullOrWhiteSpace(group))
				throw new ArgumentException("An options group needs a name.", nameof(group));
			return new(HostContributionKind.OptionsPanel, type, displayName, null) { OptionsGroup = group };
		}

		/// <param name="extensions">The file name extensions, with their dot, such as ".cs".</param>
		[Obsolete("Write a [Contribution] TextViewExtension instead; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
		public static HostContribution TextEditorExtension(Type type, params string[] extensions)
			=> new(HostContributionKind.TextEditorExtension, type, null, null, CheckExtensions(extensions));

		/// <param name="addInTreePath">The path project templates name in their <c>RunCommand</c>, such as
		/// <c>/AddIns/PackageManagement/TemplateCommands/InstallPackages</c>.</param>
		public static HostContribution ProjectTemplateCommand(Type type, string addInTreePath)
		{
			int slash = addInTreePath?.LastIndexOf('/') ?? -1;
			if (slash <= 0 || slash == addInTreePath!.Length - 1 || addInTreePath[0] != '/')
				throw new ArgumentException("A template command's path is /Parent/Path/Id: " + addInTreePath, nameof(addInTreePath));
			return new(HostContributionKind.ProjectTemplateCommand, type, null, null) { TemplateCommandPath = addInTreePath };
		}

		/// <param name="type">A class of the assembly the templates are embedded in, such as the <see cref="Extension"/> itself.</param>
		/// <param name="resourceNamespace">The resource names' common prefix, without the last dot, such as
		/// <c>ICSharpCode.Reporting.Addin.Templates</c>.</param>
		public static HostContribution EmbeddedTemplates(Type type, string resourceNamespace)
		{
			if (string.IsNullOrWhiteSpace(resourceNamespace))
				throw new ArgumentException("Embedded templates need their resource namespace.", nameof(resourceNamespace));
			return new(HostContributionKind.EmbeddedTemplates, type, null, null) { TemplatesResourceNamespace = resourceNamespace };
		}

		/// <param name="toolBar">A toolbar placement, such as <see cref="Commands.CommandPlacement.PadToolBar"/>.</param>
		/// <param name="insertBefore">The id of an item the control comes before (a command's id is its type's full name).</param>
		/// <param name="insertAfter">The id of an item the control comes after.</param>
		/// <param name="separatorBefore">Whether a separator line precedes the control.</param>
		/// <param name="order">Its place on the toolbar among the extension's own items, sorted with the
		/// <see cref="Commands.CommandConfiguration.Order"/> of its commands there (lower first).</param>
		public static HostContribution ToolBarControl(Type type, Commands.CommandPlacement toolBar, string? insertBefore = null, string? insertAfter = null, bool separatorBefore = false, int order = 0)
		{
			if (toolBar == null)
				throw new ArgumentNullException(nameof(toolBar));
			if (!toolBar.IsToolBar)
				throw new ArgumentException("A toolbar control goes on a toolbar: " + toolBar.AddInTreePath, nameof(toolBar));
			return new(HostContributionKind.ToolBarControl, type, null, null) {
				ToolBar = toolBar, InsertBefore = insertBefore, InsertAfter = insertAfter, SeparatorBefore = separatorBefore, Order = order,
			};
		}

		/// <param name="contract">The public interface the extension offers, declared in its own assembly, or an IDE service
		/// interface the extension implements (such as <c>IEditorControlService</c>).</param>
		/// <param name="implementation">The class implementing it, with a public parameterless constructor.</param>
		public static HostContribution ServiceContract(Type contract, Type implementation)
		{
			if (contract == null)
				throw new ArgumentNullException(nameof(contract));
			if (!contract.IsInterface || !contract.IsVisible)
				throw new ArgumentException("A service contract is a public interface: " + contract.FullName, nameof(contract));
			if (implementation != null && !contract.IsAssignableFrom(implementation))
				throw new ArgumentException(implementation.FullName + " does not implement " + contract.FullName, nameof(implementation));
			return new(HostContributionKind.ServiceContract, implementation!, null, null) { Contract = contract };
		}

		/// <param name="contract">A public interface of the extension that owns it (this one or another, whose assembly it references).</param>
		/// <param name="implementation">The class implementing it, with a public parameterless constructor.</param>
		public static HostContribution ContractImplementation(Type contract, Type implementation)
		{
			if (contract == null)
				throw new ArgumentNullException(nameof(contract));
			if (!contract.IsInterface || !contract.IsVisible)
				throw new ArgumentException("A contract is a public interface: " + contract.FullName, nameof(contract));
			if (implementation != null && !contract.IsAssignableFrom(implementation))
				throw new ArgumentException(implementation.FullName + " does not implement " + contract.FullName, nameof(implementation));
			return new(HostContributionKind.ContractImplementation, implementation!, null, null) { Contract = contract };
		}

		/// <summary>The AddInTree path holding the implementations of <paramref name="contract"/> that extensions contribute;
		/// its owner builds them with <c>SD.AddInTree.BuildItems&lt;T&gt;(path, null)</c>.</summary>
		public static string ContractImplementationsPath(Type contract)
			=> "/OpenDevelop/Extensibility/Contracts/" + (contract ?? throw new ArgumentNullException(nameof(contract))).FullName;

		public static HostContribution TreeNodeFactory(Type type)
			=> new(HostContributionKind.TreeNodeFactory, type, null, null);

		public static HostContribution LaunchTargetDeviceSource(Type type)
			=> new(HostContributionKind.LaunchTargetDeviceSource, type, null, null);

		/// <param name="type">The tooltip provider.</param>
		/// <param name="insertAfter">The id of a provider asked before this one, such as the debugger's
		/// <c>DefaultDebuggerToolTips</c>.</param>
		[Obsolete("Write a [Contribution] QuickInfoSource instead; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
		public static HostContribution TextEditorToolTipProvider(Type type, string? insertAfter = null)
			=> new(HostContributionKind.TextEditorToolTipProvider, type, null, null) { InsertAfter = insertAfter };

		/// <param name="owner">The class holding the command, which may be in an assembly the extension imports (its
		/// manifest's <c>OpenDevelopAddInImports</c>), such as <c>ICSharpCode.AvalonEdit.AvalonEditCommands</c>.</param>
		/// <param name="commandName">The name of the public static property or field holding the <c>RoutedCommand</c>.</param>
		/// <param name="menu">A menu, not a toolbar.</param>
		public static HostContribution RoutedCommandItem(Type owner, string commandName, string displayName, Commands.CommandPlacement menu,
			ImageMoniker? icon = null, bool separatorBefore = false, int order = 0, ActivationConstraint? enabledWhen = null,
			string? insertBefore = null, string? insertAfter = null, Commands.CommandShortcut? shortcut = null)
		{
			if (owner == null)
				throw new ArgumentNullException(nameof(owner));
			if (string.IsNullOrWhiteSpace(commandName))
				throw new ArgumentException("A routed command item needs the command's name.", nameof(commandName));
			if (string.IsNullOrWhiteSpace(displayName))
				throw new ArgumentException("A menu command needs a label.", nameof(displayName));
			return new(HostContributionKind.RoutedCommand, owner, displayName, enabledWhen) {
				CommandName = commandName, Menu = CheckMenu(menu), Icon = icon, SeparatorBefore = separatorBefore, Order = order,
				InsertBefore = insertBefore, InsertAfter = insertAfter, Shortcut = shortcut,
			};
		}

		/// <param name="command">The IDE command.</param>
		/// <param name="menu">A menu, not a toolbar.</param>
		/// <param name="separatorBefore">Whether a separator line precedes the item.</param>
		/// <param name="order">Its place among the extension's own items in the menu.</param>
		public static HostContribution HostCommandItem(HostCommand command, Commands.CommandPlacement menu, bool separatorBefore = false, int order = 0)
		{
			if (!Enum.IsDefined(command))
				throw new ArgumentOutOfRangeException(nameof(command));
			// The item names no class of the extension; Type records the enum so every contribution has one.
			return new(HostContributionKind.HostCommand, typeof(HostCommand), null, null) {
				Command = command, Menu = CheckMenu(menu), SeparatorBefore = separatorBefore, Order = order,
			};
		}

		static Commands.CommandPlacement CheckMenu(Commands.CommandPlacement menu)
		{
			if (menu == null)
				throw new ArgumentNullException(nameof(menu));
			if (menu.IsToolBar)
				throw new ArgumentException("A menu item goes in a menu, not on a toolbar: " + menu.AddInTreePath, nameof(menu));
			return menu;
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
		/// <param name="title">Its name in the Open With dialog; the class name when omitted.</param>
		/// <param name="insertBefore">The id of a binding this one is asked before, such as <c>ShellExecute</c>.</param>
		/// <param name="id">The binding's id, which other bindings name to be asked before it; its class's full name when
		/// omitted. The text editor's bindings keep their ids <c>Text</c> and <c>TextWithEncoding</c>.</param>
		[Obsolete("Write a [Contribution] DocumentEditor, or a static Designer property, instead; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
		public static HostContribution DisplayBinding(Type type, string fileNamePattern, bool secondary, string? title = null, string? insertBefore = null,
			string? id = null)
			=> new(HostContributionKind.DisplayBinding, type, title, null) {
				FileNamePattern = CheckPattern(fileNamePattern), Secondary = secondary, InsertBefore = insertBefore, Id = id,
			};

		/// <summary>A display binding for documents named by a URL rather than a file, such as <c>ilspy://</c> ones.</summary>
		/// <param name="urlPattern">A regular expression the URL must match, such as <c>^ilspy://</c>.</param>
		public static HostContribution UrlDisplayBinding(Type type, string urlPattern, string? title = null)
			=> new(HostContributionKind.DisplayBinding, type, title, null) { FileNamePattern = CheckPattern(urlPattern), UrlBased = true };

		/// <param name="fileNamePattern">A regular expression the file name (or URL) must match, such as <c>^ilspy://</c>.</param>
		public static HostContribution Parser(Type type, string fileNamePattern)
			=> new(HostContributionKind.Parser, type, null, null) { FileNamePattern = CheckPattern(fileNamePattern) };

		public static HostContribution Service(Type type, HostService service)
			=> new(HostContributionKind.ServiceProvider, type, null, null) { ProvidedService = service };

		static string CheckPattern(string pattern)
		{
			if (string.IsNullOrEmpty(pattern))
				throw new ArgumentException("A file name pattern is required.", nameof(pattern));
			_ = new System.Text.RegularExpressions.Regex(pattern); // reject an invalid pattern at build time
			return pattern;
		}

		/// <param name="extensions">The file name extensions, with their dot, such as ".ui".</param>
		[Obsolete("Write a [Contribution] CompletionSource, or a FileType with UsesLanguageServer, instead; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
		public static HostContribution CodeCompletionBinding(Type type, params string[] extensions)
			=> new(HostContributionKind.CodeCompletionBinding, type, null, null, CheckExtensions(extensions));

		/// <summary>A completion binding asked in every file, whatever its extension.</summary>
		[Obsolete("Write a [Contribution] CompletionSource instead; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
		public static HostContribution CodeCompletionBindingForAllFiles(Type type)
			=> new(HostContributionKind.CodeCompletionBinding, type, null, null);

		static string[] CheckExtensions(string[] extensions)
		{
			if (extensions == null || extensions.Length == 0 || Array.Exists(extensions, e => string.IsNullOrEmpty(e) || e[0] != '.' || e.IndexOf(';') >= 0))
				throw new ArgumentException("File name extensions start with a dot, such as \".xaml\".", nameof(extensions));
			return (string[])extensions.Clone();
		}

		public static HostContribution HotReloadAdapter(Type type)
			=> new(HostContributionKind.HotReloadAdapter, type, null, null);

		/// <summary>
		/// This contribution with an id of its own instead of its class's full name. A pad's id is the key of the shortcut the user
		/// gave it, and the id is what other items name to be placed before or after this one. Not for a service or a contract
		/// implementation, which are found by their interface, nor for <see cref="EmbeddedTemplates"/>.
		/// </summary>
		public HostContribution WithId(string id)
		{
			if (string.IsNullOrWhiteSpace(id) || id.Contains('/'))
				throw new ArgumentException("An id is a name without slashes: " + id, nameof(id));
			if (Kind is HostContributionKind.ServiceContract or HostContributionKind.ServiceProvider or HostContributionKind.ContractImplementation
				or HostContributionKind.EmbeddedTemplates or HostContributionKind.ProjectTemplateCommand)
				throw new InvalidOperationException("The id of a " + Kind + " is fixed.");
			HostContribution copy = Copy();
			copy.Id = id;
			return copy;
		}

		/// <summary>This contribution with its place among the extension's own items of the same list or toolbar: lower first, then by
		/// the name of the property that declares it.</summary>
		public HostContribution WithOrder(int order)
		{
			HostContribution copy = Copy();
			copy.Order = order;
			return copy;
		}

		/// <summary>This contribution with its place among the items others list there: before the item with id
		/// <paramref name="insertBefore"/>, after the one with id <paramref name="insertAfter"/>, or between the two.</summary>
		public HostContribution WithInsertPosition(string? insertBefore = null, string? insertAfter = null)
		{
			if (string.IsNullOrEmpty(insertBefore) && string.IsNullOrEmpty(insertAfter))
				throw new ArgumentException("An insert position needs insertBefore, insertAfter or both.");
			HostContribution copy = Copy();
			copy.InsertBefore = insertBefore;
			copy.InsertAfter = insertAfter;
			return copy;
		}

		/// <summary>This pad with the default shortcut that shows it.</summary>
		public HostContribution WithShortcut(Commands.CommandShortcut shortcut)
		{
			if (Kind != HostContributionKind.Pad)
				throw new InvalidOperationException("Only a pad takes a shortcut here; a " + Kind + " does not.");
			HostContribution copy = Copy();
			copy.Shortcut = shortcut ?? throw new ArgumentNullException(nameof(shortcut));
			return copy;
		}

		HostContribution Copy() => (HostContribution)MemberwiseClone();

		public HostContributionKind Kind { get; }

		/// <summary>For a <see cref="HostContributionKind.DisplayBinding"/>: whether it opens URLs rather than files.</summary>
		public bool UrlBased { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.ServiceProvider"/>: the service it implements.</summary>
		public HostService ProvidedService { get; private init; }

		/// <summary>Its place among the extension's own items there (<see cref="WithOrder"/>).</summary>
		public int Order { get; private set; }

		/// <summary>For a <see cref="HostContributionKind.ToolBarControl"/>: whether a separator precedes it.</summary>
		public bool SeparatorBefore { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.DisplayBinding"/> and a <see cref="HostContributionKind.Parser"/>: the file names it serves.</summary>
		public string? FileNamePattern { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.DisplayBinding"/>: whether it is a secondary binding.</summary>
		public bool Secondary { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.LanguageBinding"/>, a <see cref="HostContributionKind.CodeCompletionBinding"/> and a
		/// <see cref="HostContributionKind.TextEditorExtension"/>:
		/// the file name extensions it serves.</summary>
		public System.Collections.Generic.IReadOnlyList<string> Extensions { get; }

		/// <summary>The contributed class, in the extension's assembly.</summary>
		public Type Type { get; }

		/// <summary>For a <see cref="HostContributionKind.Pad"/>: where it first docks.</summary>
		public ToolWindows.ToolWindowPlacement Placement { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.Pad"/>: its icon, if any.</summary>
		public ImageMoniker? Icon { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.Pad"/>: its category.</summary>
		public string? Category { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.Pad"/>: whether it starts hidden.</summary>
		public bool Hidden { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.OptionsPanel"/>: the top-level node of its own it is listed under, if any.</summary>
		public string? OptionsGroup { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.ProjectTemplateCommand"/>: the path templates run it by.</summary>
		public string? TemplateCommandPath { get; private init; }

		/// <summary>For <see cref="HostContributionKind.EmbeddedTemplates"/>: the prefix of their resource names.</summary>
		public string? TemplatesResourceNamespace { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.OptionsPanel"/>: the node it is listed under.</summary>
		public OptionsCategory OptionsCategory { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.ToolBarControl"/>: its toolbar.</summary>
		public Commands.CommandPlacement? ToolBar { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.RoutedCommand"/>
		/// or <see cref="HostContributionKind.HostCommand"/>: the menu its items go in.</summary>
		public Commands.CommandPlacement? Menu { get; private init; }

		/// <summary>Its id when not its class's full name (<see cref="WithId"/>).</summary>
		public string? Id { get; private set; }

		/// <summary>For a <see cref="HostContributionKind.RoutedCommand"/>: the static property holding the command.</summary>
		public string? CommandName { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.HostCommand"/>: the IDE command.</summary>
		public HostCommand Command { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.Pad"/>: its tool pane class, or null.</summary>
		public Type? ToolPane { get; private init; }

		/// <summary>For a <see cref="HostContributionKind.ServiceContract"/> or <see cref="HostContributionKind.ContractImplementation"/>:
		/// the interface.</summary>
		public Type? Contract { get; private init; }

		/// <summary>The id of the item it comes before, if any (<see cref="WithInsertPosition"/>).</summary>
		public string? InsertBefore { get; private set; }

		/// <summary>The id of the item it comes after, if any (<see cref="WithInsertPosition"/>).</summary>
		public string? InsertAfter { get; private set; }

		/// <summary>For a <see cref="HostContributionKind.RoutedCommand"/> and a <see cref="HostContributionKind.Pad"/>: its default keyboard shortcut.</summary>
		public Commands.CommandShortcut? Shortcut { get; private set; }

		/// <summary>For a <see cref="HostContributionKind.ProjectOptionsPanel"/>, a <see cref="HostContributionKind.Pad"/>, an
		/// <see cref="HostContributionKind.OptionsPanel"/> and a <see cref="HostContributionKind.DisplayBinding"/>: its title.</summary>
		public string? DisplayName { get; }

		/// <summary>
		/// For a project behavior or a project options panel: when set, the contribution applies only while the constraint
		/// holds, evaluated for the project concerned (the project being loaded, or whose options are shown); see
		/// <see cref="ClientContextKey.Project"/>.
		/// </summary>
		public ActivationConstraint? When { get; }
	}
}
