using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.ILSpyAddIn.Commands;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;

namespace ICSharpCode.ILSpyAddIn
{
	/// <summary>
	/// The hosted ILSpy decompiler, written against OpenDevelop.Extensibility. It runs in the IDE's process: it opens
	/// assemblies and <c>ilspy://</c> documents, decompiles for navigation and debugging, and adds ILSpy's own toolbar.
	/// </summary>
	[Contribution]
	public sealed class ILSpyExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.ILSpyAddIn", new Version(1, 0), "Daniel Grunwald", "ILSpy AddIn",
				"Can open ILSpy on a selected class or member."),
			RequiresInProcessHosting = true,
		};

		/// <summary>The ILSpy toolbar strip, ordered like real ILSpy's own toolbar (ILSpy/Controls/MainToolBar.xaml).</summary>
		internal static CommandPlacement Toolbar { get; } = CommandPlacement.ToolBar("ILSpy");

		// File > Open's filters, as real ILSpy's own open dialog lists them.
		[Contribution]
		public static FileType Assemblies { get; } = new("ILSpy.Assemblies", ".NET assemblies", ".dll", ".exe", ".winmd", ".wasm");
		[Contribution]
		public static FileType NuGetPackages { get; } = new("ILSpy.NuGetPackages", "NuGet Packages", ".nupkg");
		[Contribution]
		public static FileType Pdb { get; } = new("ILSpy.Pdb", "Portable Program Database", ".pdb");

		[Contribution]
		public static HostContribution NavigateToEntity { get; } = HostContribution.Service(typeof(NavigateToDecompiledEntityService), HostService.NavigateToEntity);
		[Contribution]
		public static HostContribution SourceNavigator { get; } = HostContribution.Service(typeof(DecompiledSourceNavigator), HostService.DecompiledSourceNavigator);
		/// <summary>Decompiled debugging: disabling the extension removes it, so nothing is decompiled while debugging.</summary>
		[Contribution]
		public static HostContribution SymbolProvider { get; } = HostContribution.Service(typeof(DecompiledSymbolProvider), HostService.DecompiledSymbolProvider);
		/// <summary>The "ILSpy" named layout.</summary>
		[Contribution]
		public static HostContribution LayoutTemplate { get; } = HostContribution.Service(typeof(IlSpyLayoutTemplateProvider), HostService.LayoutTemplate);

		[Contribution]
		public static HostContribution Parser { get; } = HostContribution.Parser(typeof(ILSpyParser), "^ilspy\\://");
		[Contribution]
		public static HostContribution DecompiledView { get; } = HostContribution.UrlDisplayBinding(typeof(ILSpyDisplayBinding), "^ilspy://", "ILSpy Decompiler View");
		/// <summary>Assemblies and packages open in the hosted ILSpy instead of failing with "no display binding".</summary>
#pragma warning disable OD0001 // Not an editor: it hands the file to the hosted ILSpy, which opens its own tab.
		[Contribution]
		public static HostContribution AssemblyView { get; } = HostContribution.DisplayBinding(typeof(AssemblyDisplayBinding),
			@"\.(dll|exe|winmd|wasm|nupkg|pdb)$", secondary: false, "ILSpy Assembly");
#pragma warning restore OD0001

		// The toolbar, in real ILSpy's order: navigation, open (OpenAssemblyToolBarCommand, order 30) and refresh, the
		// assembly list and language dropdowns, the API-visibility toggles, and last the View category, which real ILSpy
		// appends to the end. Buttons that are plain commands are Commands (IlSpyHostCommand); Back and Forward stay
		// controls because ILSpy's navigation history raises no change the IDE could follow, so they re-read it on each
		// toolbar status update, and the toggles and dropdowns are controls by nature.
		[Contribution]
		public static HostContribution BrowseBack { get; } = HostContribution.ToolBarControl(typeof(IlSpyBrowseBackToolBarButton), Toolbar, order: 10);
		[Contribution]
		public static HostContribution BrowseForward { get; } = HostContribution.ToolBarControl(typeof(IlSpyBrowseForwardToolBarButton), Toolbar, order: 20);
		[Contribution]
		public static HostContribution AssemblyList { get; } = HostContribution.ToolBarControl(typeof(IlSpyAssemblyListComboBox), Toolbar, separatorBefore: true, order: 50);
		[Contribution]
		public static HostContribution ShowPublicOnly { get; } = HostContribution.ToolBarControl(typeof(IlSpyShowPublicOnlyToggle), Toolbar, separatorBefore: true, order: 70);
		[Contribution]
		public static HostContribution ShowPublicAndInternal { get; } = HostContribution.ToolBarControl(typeof(IlSpyShowPublicAndInternalToggle), Toolbar, order: 80);
		[Contribution]
		public static HostContribution ShowAll { get; } = HostContribution.ToolBarControl(typeof(IlSpyShowAllToggle), Toolbar, order: 90);
		[Contribution]
		public static HostContribution Language { get; } = HostContribution.ToolBarControl(typeof(IlSpyLanguageComboBox), Toolbar, separatorBefore: true, order: 100);
		[Contribution]
		public static HostContribution LanguageVersion { get; } = HostContribution.ToolBarControl(typeof(IlSpyLanguageVersionComboBox), Toolbar, order: 110);
	}

	/// <summary>File &gt; Open &gt; Assembly: loads an assembly into the hosted ILSpy.</summary>
	[Contribution]
	public sealed class OpenAssemblyMenuCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:File.Open.Assembly}") {
			Placements = [CommandPlacement.KnownPlacements.FileOpenMenu],
			InsertAfter = "Project",
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> OpenAssemblyCommand.RunAsync(Extensibility, cancellationToken);
	}

	/// <summary>The ILSpy toolbar's Open button. Kept on a toolbar because LibreWPF cannot open nested menu popups.</summary>
	[Contribution]
	public sealed class OpenAssemblyToolBarCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.Toolbar.OpenAssembly}") {
			Placements = [ILSpyExtension.Toolbar],
			Icon = "Assembly",
			SeparatorBefore = true,
			Order = 30,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> OpenAssemblyCommand.RunAsync(Extensibility, cancellationToken);
	}

	/// <summary>Opens the selected module of the debugger's Loaded Modules pad in ILSpy.</summary>
	[Contribution]
	public sealed class OpenLoadedModuleInILSpyExtensionCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpyAddIn.OpenILSpyCommand}") {
			Placements = [CommandPlacement.KnownPlacements.DebuggerModuleContextMenu],
			Icon = "ILSpy",
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? path = await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false);
			if (!string.IsNullOrEmpty(path))
				await Extensibility.Documents().OpenDocumentAsync(OpenLoadedModuleInILSpyCommand.DecompiledPath(path), cancellationToken);
		}
	}

	/// <summary>
	/// Loads ILSpyAddIn.dll at startup: DevFlow finds the od.ilspy.* actions only in assemblies already loaded when it looks for
	/// them, and this one otherwise loads when something of it is first used. The standalone decompiler also starts in the ILSpy layout.
	/// </summary>
	[Contribution]
	public sealed class ILSpyStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load ILSpy") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> IlSpyMainMenus.Shown ? SD.MainThread.InvokeAsync(ShowLayout) : Task.CompletedTask;

		// The ILSpy layout opens the panes (IlSpyLayoutTemplateProvider). The product's own first layout has none of them:
		// switching to the ILSpy layout while another layout already shows them broke the assembly tree.
		static void ShowLayout() => ICSharpCode.SharpDevelop.Workbench.LayoutConfiguration.CurrentLayoutName = "ILSpy";
	}
}
