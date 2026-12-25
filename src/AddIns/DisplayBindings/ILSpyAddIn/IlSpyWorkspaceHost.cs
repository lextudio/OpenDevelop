// This file is NEW glue code written for OpenDevelop (not linked from the ILSpy submodule).
//
// Bridges real ILSpy panes (AssemblyTreeModel/AssemblyListPane, SearchPaneModel/SearchPane,
// AnalyzerTreeViewModel/AnalyzerTreeView) into OpenDevelop's own pads (DockWorkspace.ToolPanes),
// and renders decompiled output through a real ILSpy DecompilerTextView hosted as a plain
// OpenDevelop document tab (DecompiledCodeViewContent) - i.e. the decompile result opens like a
// read-only, virtual file, exactly as the legacy ILSpy integration presented it, instead of
// standing up ILSpy's own separate DockWorkspace/DockingManager. ILSpy's own document/tab system
// (Docking.DockWorkspace, TabPageModel) is intentionally NOT used here -
// AssemblyTreeModel.DecompileSelectedNodes() calls into it, so instead of reusing that call,
// selection changes are observed directly via MessageBus<AssemblyTreeSelectionChangedEventArgs>
// and decompiled straight into one dedicated DecompilerTextView hosted as an OpenDevelop
// document, mirroring what TabPageModelExtensions.CreateDecompilationOptions()/
// DecompilerTextView.DecompileAsync() do internally.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

using ICSharpCode.Core;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.Analyzers;
using ICSharpCode.ILSpy.AssemblyTree;
using ICSharpCode.ILSpy.Search;
using ICSharpCode.ILSpy.TextView;
using ICSharpCode.ILSpy.Themes;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.ILSpy.ViewModels;
using ICSharpCode.ILSpyX;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;

using TomsToolbox.Wpf.Composition;

namespace ICSharpCode.ILSpyAddIn
{
	/// <summary>
	/// Lazily creates the real ILSpy panes on first use and keeps them registered as OpenDevelop
	/// pads for the lifetime of the process.
	/// </summary>
	public static class IlSpyWorkspaceHost
	{
		private static AssemblyTreeModel assemblyTreeModel;
		private static DecompilerTextView decompilerTextView;
		// AssemblyTreeModel derives directly from OpenDevelop's ToolPaneModel now too (see
		// doc/technotes/ilspy.md "Immediate next actions" #3) - no adapter needed for any of the
		// three ILSpy panes anymore.
		private static AssemblyTreeModel assembliesPane;
		private static SearchPaneModel searchPane;
		// AnalyzerTreeViewModel derives directly from OpenDevelop's ToolPaneModel now too (see
		// doc/technotes/ilspy.md "Immediate next actions" #3) - no adapter needed for this pane.
		private static AnalyzerTreeViewModel analyzerPane;
		private static DecompiledCodeViewContent decompiledCodeView;
		private static bool initialized;
		private static bool initializing;

		/// <summary>
		/// Whether <see cref="EnsureInitialized"/> has already run, WITHOUT triggering it as a side
		/// effect (unlike every other member here, including <see cref="Panes"/>) - lets a test
		/// distinguish "the ILSpy layout's activation hook already initialized this" from "my own
		/// diagnostic call just initialized it," which every other status-reading DevFlow action
		/// can't do since they all call <see cref="EnsureInitialized"/> themselves.
		/// </summary>
		public static bool IsInitialized => initialized;

		/// <summary>Raised on the main thread once <see cref="EnsureInitialized"/> has made the host usable.</summary>
		public static event EventHandler Initialized;

		public static AssemblyTreeModel AssemblyTreeModel {
			get {
				EnsureInitialized();
				return assemblyTreeModel;
			}
		}

		public static DecompilerTextView DecompilerTextView {
			get {
				EnsureInitialized();
				return decompilerTextView;
			}
		}

		public static SearchPaneModel SearchPane {
			get {
				EnsureInitialized();
				return searchPane;
			}
		}

		public static AnalyzerTreeViewModel AnalyzerPane {
			get {
				EnsureInitialized();
				return analyzerPane;
			}
		}

		/// <summary>
		/// ILSpy's own settings service - source of <c>AssemblyListManager.AssemblyLists</c> and
		/// <c>SessionSettings.ActiveAssemblyList</c> for the toolbar's assembly-list dropdown.
		/// </summary>
		public static SettingsService SettingsService {
			get {
				EnsureInitialized();
				return App.ExportProvider.GetExportedValue<SettingsService>();
			}
		}

		/// <summary>
		/// ILSpy's own language service - source of <c>AllLanguages</c>/<c>Language</c>/
		/// <c>LanguageVersion</c> for the toolbar's language and language-version dropdowns.
		/// </summary>
		public static LanguageService LanguageService {
			get {
				EnsureInitialized();
				return App.ExportProvider.GetExportedValue<LanguageService>();
			}
		}

		/// <summary>
		/// The hosted ILSpy's API-visibility level (which types/members the assembly tree shows) -
		/// real ILSpy's three toolbar CheckBoxes are a radio group over this one enum. Changing it
		/// needs no explicit refresh: AssemblyTreeModel subscribes to LanguageSettings'
		/// PropertyChanged and calls Refresh() for any property other than the language ones.
		/// </summary>
		public static ICSharpCode.ILSpyX.ApiVisibility GetApiVisibility()
		{
			EnsureInitialized();
			return App.ExportProvider.GetExportedValue<SettingsService>()
				.SessionSettings.LanguageSettings.ShowApiLevel;
		}

		public static void SetApiVisibility(ICSharpCode.ILSpyX.ApiVisibility level)
		{
			EnsureInitialized();
			App.ExportProvider.GetExportedValue<SettingsService>()
				.SessionSettings.LanguageSettings.ShowApiLevel = level;
		}

		/// <summary>
		/// Activates one of this addin's tool panes by title WITHOUT re-registering its anchorable.
		/// Deliberately not the remove-then-re-add that od.ilspy.show-pane does: that was needed back
		/// when runtime-added panes didn't reliably dock, but is destructive now that the ILSpy layout
		/// template actually restores - measured, after one such re-registration, activating a
		/// *different* pane fails to materialize it at all, and repeated churn leaves none of the
		/// three rendered (see doc/technotes/ilspy.md).
		/// </summary>
		public static void ActivatePane(string title)
		{
			var pane = FindPane(title);
			if (pane == null)
				return;
			DockWorkspaceExtensibility.ShowToolPane(pane);
			pane.IsActive = true;
		}

		// The panes' English names, kept as stable aliases: the titles themselves are now
		// localized (ILSpy's own Resources), so "Search" no longer matches a zh-Hant title.
		static readonly Dictionary<string, string> paneAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
			{ "Assemblies", ICSharpCode.ILSpy.AssemblyTree.AssemblyTreeModel.PaneContentId },
			{ "Search", ICSharpCode.ILSpy.Search.SearchPaneModel.PaneContentId },
			{ "Analyze", ICSharpCode.ILSpy.Analyzers.AnalyzerTreeViewModel.PaneContentId },
			{ "Debug Steps", ICSharpCode.ILSpy.ViewModels.DebugStepsPaneModel.PaneContentId },
		};

		/// <summary>
		/// Re-reads the hosted panes' strings in the new UI language: their titles, the views' {ilspy:IlSpyText}
		/// texts, the search modes, and the text of every tree node already created (node texts are read from
		/// ILSpy's Resources on each get, so a change notification is enough).
		/// </summary>
		static void Relocalize()
		{
			if (assemblyTreeModel == null)
				return;
			assemblyTreeModel.Title = ICSharpCode.ILSpy.Properties.Resources.Assemblies;
			if (searchPane is SearchPaneModel search) {
				search.Title = ICSharpCode.ILSpy.Properties.Resources.SearchPane_Search;
				search.RelocalizeSearchModes();
			}
			if (analyzerPane is AnalyzerTreeViewModel analyzer) {
				analyzer.Title = ICSharpCode.ILSpy.Properties.Resources.Analyze;
				RaiseTextChanged(analyzer.Root);
			}
			IlSpyLocalization.RefreshTexts();
			RaiseTextChanged(assemblyTreeModel.Root);
		}

		static void RaiseTextChanged(SharpTreeNode node)
		{
			if (node == null)
				return;
			node.RaisePropertyChanged(nameof(SharpTreeNode.Text));
			// Only the children that exist: lazy ones are created later, already in the new language.
			foreach (var child in node.Children)
				RaiseTextChanged(child);
		}

		/// <summary>A pane by its content id, its English name, or its (localized) title.</summary>
		public static ICSharpCode.ILSpy.ViewModels.ToolPaneModel FindPane(string nameOrId)
		{
			if (string.IsNullOrEmpty(nameOrId))
				return null;
			var contentId = paneAliases.TryGetValue(nameOrId, out var alias) ? alias : nameOrId;
			return Panes.FirstOrDefault(p => string.Equals(p.ContentId, contentId, StringComparison.OrdinalIgnoreCase))
				?? Panes.FirstOrDefault(p => string.Equals(p.Title, nameOrId, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>
		/// Re-activates the decompiled-code document tab. Activating any tool pane (e.g. via
		/// od.ilspy.show-pane) makes that pane the dock's ActiveContent, which leaves the workbench
		/// with no active *document* at all - so a test that inspects a pad needs a way to put things
		/// back for whatever runs next against the same shared app instance.
		/// </summary>
		public static void ActivateDecompiledDocument()
		{
			EnsureInitialized();
			decompiledCodeView?.WorkbenchWindow?.SelectWindow();
		}

		/// <summary>
		/// The pads of ILSpy. Its Assemblies pane is one of them only in the standalone decompiler: the IDE shows the
		/// open assemblies in the Projects pad, and there ILSpy's tree is the model behind them (OpenAssembliesInILSpy).
		/// </summary>
		public static IEnumerable<ICSharpCode.ILSpy.ViewModels.ToolPaneModel> Panes {
			get {
				EnsureInitialized();
				return IlSpyMainMenus.Shown ? [assembliesPane, searchPane, analyzerPane] : [searchPane, analyzerPane];
			}
		}

		// Maps OpenDevelop's IdeThemeService theme names to one of ThemeManager.AllThemes
		// ("Light", "Dark", "VS Code Light+", "VS Code Dark+", "R# Light", "R# Dark"). OpenDevelop
		// doesn't have a VS-Code/R# equivalent concept, so only Light/Dark carry across; "Blue"
		// (OpenDevelop's third built-in dock theme) has no ILSpy analog and falls back to Light -
		// same "Light/Dark only, initially" scope as the rest of the theming work this pass.
		static string ToIlSpyTheme(string ideTheme)
		{
			return ideTheme == ICSharpCode.SharpDevelop.Workbench.IdeThemeService.Dark ? "Dark" : "Light";
		}

		private static bool panesShown;

		/// <summary>Shows ILSpy's panes too in the standalone decompiler. In the IDE each comes when a command asks for it.</summary>
		public static void EnsureInitialized()
		{
			if (initialized)
				return;
			Initialize();
			OpenAssembliesInILSpy.Connect(assemblyTreeModel);
			if (IlSpyMainMenus.Shown)
				ShowPanes();
		}

		static void Initialize()
		{
			if (initializing)
				throw new InvalidOperationException("ILSpy initialization re-entered before its panes were ready.");
			initializing = true;
			try {

			var exportProvider = App.Initialize();

			// TomsToolbox.Wpf.Composition.ExportProviderLocator.GetExportProvider(DependencyObject)
			// walks up the visual tree looking for an ancestor with the ExportProvider attached
			// property set, falling back to whatever was registered via Register() (real
			// App.xaml.cs calls this too). Our panes' visual tree ancestor is OpenDevelop's own
			// workbench window, which never sets that attached property - register the fallback
			// so lookups like ContextMenuProvider's (used by DecompilerTextView's constructor)
			// succeed regardless of where in the tree they end up.
			ExportProviderLocator.Register(exportProvider);

			// ILSpy's real views (AssemblyListPane, SearchPane, AnalyzerTreeView, ...) are never
			// constructed directly - they're registered via [DataTemplate(typeof(TheViewModel))]
			// and resolved by WPF's implicit DataTemplate lookup when a ContentPresenter's
			// content is the view-model instance itself. Real ILSpy wires this up once in
			// App.xaml.cs via `Resources.MergedDictionaries.Add(DataTemplateManager.
			// CreateDynamicDataTemplates(ExportProvider))`; since we don't link App.xaml.cs,
			// merge the same dynamic templates into OpenDevelop's own Application.Resources so
			// the adapters below (which just set Content = the raw view-model) resolve the same
			// way real ILSpy does.
			Application.Current.Resources.MergedDictionaries.Add(DataTemplateManager.CreateDynamicDataTemplates(exportProvider));

			// Theme resources (ICSharpCode.ILSpy.Themes.ResourceKeys.* - brushes/pens that
			// DecompilerTextView's BracketHighlightRenderer looks up via FindResource) are never
			// merged anywhere since we don't link App.xaml/ThemeManager's own theme-switching.
			// Tried loading a XAML resource dictionary (Themes/HostedTheme.Light.xaml) for this,
			// but its "urn:TomsToolbox.Wpf.Styles" xmlns forces WPF to eagerly load *every*
			// assembly registered under that XML namespace via [XmlnsDefinition] across the whole
			// process - including ICSharpCode.WpfDesign.Designer (also registered there), which
			// isn't present in this addin's own folder and isn't needed here at all. Register just
			// the two ResourceKeys BracketHighlightRenderer actually reads directly in code
			// instead, sidestepping XAML/xmlns resolution entirely.
			Application.Current.Resources[ResourceKeys.BracketHighlightBackgroundBrush] =
				new SolidColorBrush(Color.FromArgb(0x16, 0x00, 0x00, 0xFF));
			Application.Current.Resources[ResourceKeys.BracketHighlightBorderPen] =
				new Pen(new SolidColorBrush(Color.FromArgb(0x34, 0x00, 0x00, 0xFF)), 1);

			// What real ILSpy's App ctor does after InitializeComponent/DI (App.xaml.cs):
			// tree node icons + the ILSpy theme (which also pulls in Themes/generic.xaml's default
			// control styles through ThemeManager's "/themes/Theme.*.xaml" load, whose resources
			// are now linked at the assembly root - see ILSpyAddIn.csproj). Without the images
			// provider, SharpTreeView nodes render no icons; without the theme, the pane controls
			// fall back to unstyled rendering.
			SharpTreeNode.SetImagesProvider(new WpfWindowsTreeNodeImagesProvider());

			// ThemeManager.UpdateTheme's relative-pack-URI resolution bug (see
			// Themes/ThemeManager.cs) is fixed at its source now - see the assembly-qualified
			// pack URI there instead of trying to force Application.ResourceAssembly here (WPF
			// throws InvalidOperationException on any attempt to set it after the framework has
			// already set it once, which happens before this addin ever loads - confirmed at
			// runtime, not just theoretical).
			// Theme bridge (doc/technotes/ilspy.md "Full application theming" / "Immediate next
			// actions" #5 follow-up, 2026-08-02): ILSpy's own ThemeManager drives real, functional
			// behavior - DecompilerTextView.cs applies ThemeManager.Current's syntax colors on every
			// decompile, and ThemeAwareHighlightingColorizer reads ThemeManager.Current.IsDarkTheme
			// to pick a fallback text color - so leaving it seeded once from ILSpy's own
			// (unrelated, independently persisted) SessionSettings.Theme and never touched again
			// would leave decompiled code in the wrong colors whenever the user switches
			// OpenDevelop's own IDE theme (IdeThemeService). Seed from OpenDevelop's current theme
			// instead, and keep them in sync via IdeThemeService.ThemeChanged for the rest of the
			// process, rather than running two independent, unsynchronized theme authorities.
			ThemeManager.Current.Theme = ToIlSpyTheme(ICSharpCode.SharpDevelop.Workbench.IdeThemeService.CurrentTheme);
			ICSharpCode.SharpDevelop.Workbench.IdeThemeService.ThemeChanged += (_, theme) => ThemeManager.Current.Theme = ToIlSpyTheme(theme);

			// ILSpy's control style dictionaries (SearchBox, ZoomScrollViewer, SortableGridViewColumn,
			// ...) are compiled into this assembly's theme dictionary (themes/generic.xaml), but the
			// per-assembly theme lookup does not resolve them in this host (LibreWPF): controls end
			// up style-less (the SearchBox input box rendered as a blank gap, and ZoomScrollViewer
			// silently fell back to its base ScrollViewer template). Loading the dictionary into
			// Application.Resources makes the {x:Type ...} implicit styles reachable through the
			// ordinary resource lookup instead.
			Application.Current.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary {
				Source = new Uri("pack://application:,,,/OpenDevelop.AssemblyProjects;component/themes/generic.xaml", UriKind.Absolute)
			});

			assemblyTreeModel = exportProvider.GetExportedValue<AssemblyTreeModel>();
			var searchPaneModel = exportProvider.GetExportedValue<SearchPaneModel>();
			var analyzerTreeViewModel = exportProvider.GetExportedValue<AnalyzerTreeViewModel>();

			// AssemblyTreeModel.TreeView_SelectionChanged (fired the moment OpenFiles() below
			// selects a node) unconditionally reads ILSpy's own Docking.DockWorkspace.
			// ActiveTabPage.GetState() - even though we don't use ILSpy's tab/document hosting at
			// all (see file header), that dependency isn't optional/skippable. Give it one real,
			// otherwise-unused TabPageModel so that read doesn't NRE; its content is never shown
			// anywhere (we render decompiled output through our own DecompiledCodeViewContent
			// document tab instead).
			var ilSpyDockWorkspace = exportProvider.GetExportedValue<ICSharpCode.ILSpy.Docking.DockWorkspace>();
			ilSpyDockWorkspace.ActiveTabPage = ilSpyDockWorkspace.AddTabPage();

			// Real ILSpy calls AssemblyTreeModel.Initialize() from a MessageBus<
			// MainWindowLoadedEventArgs> subscription wired up in its constructor, fired by the
			// excluded MainWindow's Loaded event. Without it, AssemblyTreeModel's internal
			// assemblyListTreeNode/AssemblyList never get set up, so OpenFiles() below silently
			// finds no tree node to select and nothing ever decompiles. Call it directly instead
			// of faking a MainWindowLoadedEventArgs message.
			assemblyTreeModel.Initialize();

			decompilerTextView = new DecompilerTextView(exportProvider);
			// What commands write (Save Code, Generate PDB, the reports of other commands) goes to the decompiled-code
			// document; ILSpy would write it to its own tab page, which is never on screen here.
			TabPageModelExtensions.HostedOutputView = ShowOutputView;

			// All four titles come from ILSpy's own localized Resources (Properties/Resources.<culture>.resx),
			// like SearchPaneModel/AnalyzerTreeViewModel set theirs. Code that looks a pane up goes
			// through FindPane (content id or English alias), never through the displayed title.
			assemblyTreeModel.Title = ICSharpCode.ILSpy.Properties.Resources.Assemblies;
			assembliesPane = assemblyTreeModel;
			searchPane = searchPaneModel;
			analyzerPane = analyzerTreeViewModel;

			// The bespoke decompiled-code document is opened lazily (RefreshDecompiledViewAsync),
			// not here: opening it eagerly put an empty "Decompiling" tab on screen the moment the
			// layout was activated, before anything had been selected to decompile.

			// A switch of the IDE's UI language must reach the panes that are already open (IlSpyLocalization.cs).
			SD.ResourceService.LanguageChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(Relocalize);

			MessageBus<AssemblyTreeSelectionChangedEventArgs>.Subscribers += (sender, e) => lastDecompile = OnSelectionChangedAsync();

			// Language / language-version changes need their own subscription, for the same reason
			// the selection one above exists: upstream handles them in AssemblyTreeModel's settings
			// handler by calling RefreshDecompiledView(), which decompiles into
			// DockWorkspace.ActiveTabPage's text view - ILSpy's own tab system, which this host
			// deliberately does not render (see the file header; it only gets one dummy TabPageModel
			// so upstream reads of ActiveTabPage don't NRE). So without this, picking IL in the
			// toolbar's language dropdown left the visible document still showing the previous C#
			// output while the dropdown said IL - user-reported, then reproduced by
			// IlSpyAddInTests' multi-pad workflow coverage.
			var languageService = exportProvider.GetExportedValue<LanguageService>();
			languageService.PropertyChanged += (_, e) => {
				// OnSelectionChangedAsync, not RefreshDecompiledViewAsync directly: the latter
				// always writes into the bespoke pane regardless of what's selected, which is wrong
				// now that single-type/whole-module/multi-node/member-node/namespace-node selections
				// route to their own native documents (see OnSelectionChangedAsync's dispatch) -
				// re-running that same dispatch on a language change keeps whichever document is
				// actually showing the current selection in sync, the same way re-selecting it would.
				if (e.PropertyName is nameof(LanguageService.Language) or nameof(LanguageService.LanguageVersion))
					lastDecompile = OnSelectionChangedAsync();
				// The language writes the names of types and members.
				if (e.PropertyName is nameof(LanguageService.Language))
					ICSharpCode.SharpDevelop.Project.ReadOnlyProjects.NotifyNodesChanged();
			};
				// Do not publish a usable host until every pane and its dependencies exist. A failed
				// first launch previously left initialized=true with null panes, turning the original
				// cause into unrelated NullReferenceExceptions from DevFlow and File > Open.
				initialized = true;
			}
			finally {
				initializing = false;
			}
			Initialized?.Invoke(null, EventArgs.Empty);
		}

		/// <summary>Adds all of ILSpy's panes to the workbench, for the ILSpy layout, if they are not there yet.</summary>
		internal static void ShowPanes()
		{
			EnsureInitialized();
			if (panesShown)
				return;
			panesShown = true;
			foreach (var pane in Panes)
				DockWorkspaceExtensibility.AddToolPane(pane);

			// "Switching to the ILSpy layout": make the hosted pads visible/active as a group
			// rather than leaving them registered-but-hidden.
			// Assemblies is the entry point of the layout, so it ends up in front: showing the other
			// two after it would otherwise leave whichever was shown last active.
			searchPane.Show();
			analyzerPane.Show();
			if (IlSpyMainMenus.Shown) {
				assembliesPane.Show();
				assembliesPane.IsActive = true;
			}
		}

		/// <summary>Shows a node in a document, also when it is selected already and its document was closed.</summary>
		internal static void ShowNode(SharpTreeNode node)
		{
			if (assemblyTreeModel.SelectedItem == node)
				ShowSelection();
			else
				assemblyTreeModel.SelectNode(node);
		}

		/// <summary>Shows what is selected in ILSpy's tree again, in the documents of ILSpy's active tab page.</summary>
		internal static void ShowSelection() => lastDecompile = OnSelectionChangedAsync();

		/// <summary>The documents that stand for one of ILSpy's tab pages: "Decompile to new tab" makes a page active that has none yet.</summary>
		sealed class PageDocuments
		{
			public NodeViewContent NodeView;
			public DecompiledSelectionViewContent Selection;
		}

		static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ICSharpCode.ILSpy.ViewModels.TabPageModel, PageDocuments> pageDocuments = new();

		static ICSharpCode.ILSpy.ViewModels.TabPageModel ActiveTabPage => App.ExportProvider.GetExportedValue<ICSharpCode.ILSpy.Docking.DockWorkspace>().ActiveTabPage;

		/// <summary>Whether the node showed itself, as a table or an image, rather than as text.</summary>
		static bool ShowNodeView(ICSharpCode.ILSpy.TreeNodes.ILSpyTreeNode node)
		{
			// ILSpy's active tab page, although it is never on screen: some nodes and commands ask for its content.
			var page = ActiveTabPage;
			page.Content = null;
			if (!node.View(page))
				return false;
			// Without content the node wrote to the output view, which is on screen then.
			if (page.Content != null) {
				var documents = pageDocuments.GetOrCreateValue(page);
				bool isNew = documents.NodeView?.WorkbenchWindow == null;
				if (isNew)
					documents.NodeView = new NodeViewContent();
				documents.NodeView.Show(page);
				if (isNew) // with its title: a tab that is not in front any more does not take a later one
					SD.Workbench.ShowView(documents.NodeView);
				documents.NodeView.WorkbenchWindow?.SelectWindow();
			}
			return true;
		}

		/// <summary>Shows a node that is a table, such as a metadata header, in a tab page of its own. False for any other node.</summary>
		internal static bool ShowTable(ICSharpCode.ILSpy.TreeNodes.ILSpyTreeNode node)
		{
			// Resources write to the output view, of which there is one.
			if (node is ICSharpCode.ILSpy.TreeNodes.ResourceTreeNode or ICSharpCode.ILSpy.TreeNodes.ResourceEntryNode || !ShowNodeView(node))
				return false;
			var dockWorkspace = App.ExportProvider.GetExportedValue<ICSharpCode.ILSpy.Docking.DockWorkspace>();
			dockWorkspace.ActiveTabPage = dockWorkspace.AddTabPage(); // for what comes next
			return true;
		}

		// Phase 1 of "decompiled code as a normal OpenDevelop document" (doc/technotes/ilspy.md
		// "Unify C# document hosting"): a single selected TypeTreeNode now opens/reuses a plain
		// OpenDevelop document (DecompiledViewContent, backed by an ilspy:// FileName and
		// OpenDevelop's own CodeEditor) via the same NavigateToDecompiledEntityService.NavigateTo
		// path "go to definition" already uses - instead of writing into the shared bespoke
		// DecompilerTextView/decompiledCodeView pane. This was previously reverted-but-kept because
		// ILSpyDecompilerService.DecompileType couldn't resolve external references for anything
		// decompiled this way (ResolutionException: "Failed to resolve assembly: System.Runtime");
		// that's now fixed (ILSpyDecompilerService.CreateDecompiler reuses the already-loaded
		// LoadedAssembly's resolver), so this is safe to wire up. Everything else (assembly/module
		// nodes, namespace nodes, member nodes, multi-selection) is intentionally left on the old
		// bespoke-pane path for now - see the technote for why (whole-module native support is a
		// trivial follow-up via DecompiledTypeReference.IsWholeModule; multi-select and reference
		// hyperlink navigation are the genuinely hard remaining pieces).
		private static async Task OnSelectionChangedAsync()
		{
			showingInProject?.Cancel();
			var nodes = assemblyTreeModel.SelectedNodes.ToArray();
			if (nodes.Length == 1 && await ShowInProjectAsync(nodes[0]))
				return;
			await ShowDocumentAsync(nodes);
		}

		static System.Threading.CancellationTokenSource showingInProject;

		/// <summary>The assembly file and metadata token of the type or member a node stands for; null for other nodes and in a package. A base type can be in another assembly than its node.</summary>
		internal static (string File, int Token)? PlaceOf(SharpTreeNode node)
			=> node is ICSharpCode.ILSpy.TreeNodes.IMemberTreeNode { Member: { MetadataToken.IsNil: false, ParentModule.MetadataFile: { } module } entity }
				&& module.GetLoadedAssembly() is var assembly && HasOwnFile(assembly)
				? (assembly.FileName, System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(entity.MetadataToken)) : null;

		/// <summary>
		/// Shows a type or member, such as a result of the search or the analyzers, in its file of the Projects pad. False when it has none there: IL and
		/// the other languages, an assembly in a package, what the compiler generated.
		/// </summary>
		static async Task<bool> ShowInProjectAsync(ICSharpCode.ILSpy.TreeNodes.ILSpyTreeNode node)
		{
			if (IlSpyMainMenus.Shown || App.ExportProvider.GetExportedValue<LanguageService>().Language is not CSharpLanguage
				|| PlaceOf(node) is not var (file, token))
				return false;
			var showing = showingInProject = new System.Threading.CancellationTokenSource();
			try {
				return await Task.Run(() => OpenDevelop.AssemblyProjects.OpenAssemblies.IsAssembly(file))
					&& await OpenDevelop.AssemblyProjects.OpenAssemblies.NavigateToAsync(file, token, cancellationToken: showing.Token)
					|| showing.IsCancellationRequested; // something else was selected meanwhile
			} catch (OperationCanceledException) {
				return true;
			} catch (Exception ex) {
				LoggingService.Warn("Could not show " + node.Text + " in the project of " + file, ex);
				return showing.IsCancellationRequested;
			}
		}

		private static Task ShowDocumentAsync(ICSharpCode.ILSpy.TreeNodes.ILSpyTreeNode[] nodes)
		{
			if (nodes.Length == 1 && nodes[0] is ICSharpCode.ILSpy.TreeNodes.TypeTreeNode typeNode && HasOwnFile(typeNode.ParentAssemblyNode.LoadedAssembly)) {
				var topLevelName = typeNode.TypeDefinition.FullTypeName.TopLevelTypeName.ReflectionName;
				var assemblyFile = FileName.Create(typeNode.ParentAssemblyNode.LoadedAssembly.FileName);
				return NavigateToDecompiledEntityService.NavigateTo(assemblyFile, topLevelName, memberKey: null);
			}
			// Step 3 (doc/technotes/ilspy.md "Unify C# document hosting"): single-AssemblyTreeNode
			// (whole-module) selection now routes here too - re-enabled after being reverted once
			// (see git history / the technote's "Correction" entry): it broke
			// OpenAssembly_ShowsIlSpyPadsWithRealContent's assumption that opening an assembly leaves
			// DecompiledCodeViewContent (the bespoke pane) active with a "Decompiled Code" tab. That
			// test has now been updated deliberately to expect the native path instead
			// (DecompiledViewContent, title "[Module]") - see the test file and the technote entry
			// for this change. NavigateToModule/DecompiledViewContent's whole-module support was
			// already real (od.ilspy.navigate-to-type-style direct exercising used it); this just
			// makes ordinary tree selection reach it too.
			if (nodes.Length == 1 && nodes[0] is ICSharpCode.ILSpy.TreeNodes.AssemblyTreeNode assemblyNode && HasOwnFile(assemblyNode.LoadedAssembly)) {
				var assemblyFile = FileName.Create(assemblyNode.LoadedAssembly.FileName);
				return NavigateToDecompiledEntityService.NavigateToModule(assemblyFile);
			}
			if (nodes.Length == 1 && nodes[0] is ICSharpCode.ILSpy.TreeNodes.ILSpyTreeNode own && ShowNodeView(own))
				return Task.CompletedTask;
			// Multi-select, and now also single member-node/namespace-node selections (the last
			// remaining gap noted above): anything that isn't specifically a TypeTreeNode or
			// AssemblyTreeNode (both handled by dedicated NavigateTo*/NavigateToModule calls above,
			// since those have a stable per-entity document identity worth reusing across
			// selections) routes to the shared DecompiledSelectionViewContent instead, via
			// ILSpyDecompilerService.DecompileNodes (which reuses each node's own
			// ILSpyTreeNode.Decompile, exactly like the bespoke pane's DecompilerTextView.
			// DecompileNodes does, just writing into a reference-tracking ITextOutput instead). This
			// covers MethodTreeNode/FieldTreeNode/PropertyTreeNode/EventTreeNode/NamespaceTreeNode
			// and any other ILSpyTreeNode kind alike - RefreshSelectionDocumentAsync/DecompileNodes
			// were already fully generic over node kind (the multi-select work didn't special-case
			// "more than one"), so no new decompile logic was needed here, just widening which
			// selections reach it.
			if (nodes.Length >= 1 && nodes.All(n => n is ICSharpCode.ILSpy.TreeNodes.ILSpyTreeNode)) {
				return RefreshSelectionDocumentAsync(nodes.Cast<ICSharpCode.ILSpy.TreeNodes.ILSpyTreeNode>().ToArray());
			}
			return RefreshDecompiledViewAsync();
		}

		/// <summary>
		/// Whether <paramref name="assembly"/> is a module file of its own on disk, the identity a
		/// per-type or whole-module document (an ilspy:// path) is built from. A NuGet package or
		/// bundle is not a module, and an assembly inside one is named only by its entry
		/// ("Newtonsoft.Json.dll"), so decompiling them that way failed (BadImageFormatException on
		/// the package, "Could not find assembly file" on a type in it); they go to the selection
		/// document, whose nodes decompile themselves (a package lists its entries).
		/// </summary>
		static bool HasOwnFile(ICSharpCode.ILSpyX.LoadedAssembly assembly)
		{
			string fileName = assembly?.FileName;
			return !string.IsNullOrEmpty(fileName) && System.IO.Path.IsPathRooted(fileName) && System.IO.File.Exists(fileName)
				&& assembly.GetMetadataFileOrNull() != null;
		}

		private static DecompiledSelectionViewContent decompiledSelectionView;

		/// <summary>
		/// The reused multi-/member-/namespace-node selection document (see
		/// <see cref="RefreshSelectionDocumentAsync"/>), for callers that need to read its content
		/// deterministically rather than through <c>SD.Workbench.ActiveViewContent</c> - the latter
		/// is subject to the pre-existing tree-selection "focus loss" quirk documented there, which a
		/// pure diagnostic read (like od.ilspy.status) shouldn't have to fight.
		/// </summary>
		internal static DecompiledSelectionViewContent DecompiledSelectionView => decompiledSelectionView;

		private static Task RefreshSelectionDocumentAsync(ICSharpCode.ILSpy.TreeNodes.ILSpyTreeNode[] nodes)
		{
			var exportProvider = App.ExportProvider;
			var languageService = exportProvider.GetExportedValue<LanguageService>();
			var settingsService = exportProvider.GetExportedValue<SettingsService>();
			var options = new DecompilationOptions(languageService.LanguageVersion, settingsService.DecompilerSettings, settingsService.DisplaySettings);

			var documents = pageDocuments.GetOrCreateValue(ActiveTabPage);
			// Without a window the user has closed it.
			if (documents.Selection?.WorkbenchWindow == null)
				SD.Workbench.ShowView(documents.Selection = new DecompiledSelectionViewContent());
			else
				documents.Selection.WorkbenchWindow.SelectWindow();
			decompiledSelectionView = documents.Selection;

			// This whole method runs synchronously inside the AssemblyTreeSelectionChangedEventArgs
			// subscriber (see EnsureInitialized), which fires *during* the tree control's own
			// selection/focus handling - so ShowView/SelectWindow above race whatever the tree does
			// to AvalonDock's single shared ActiveContent right after, and lose (measured: the
			// selection view never became SD.Workbench.ActiveViewContent for a plain member-node
			// selection, even though this same ShowView call reliably sticks for the single-
			// TypeTreeNode/AssemblyTreeNode NavigateTo path elsewhere - the pre-existing "select-node
			// focus loss" quirk documented on RefreshDecompiledViewAsync's callers, previously
			// invisible here only because member-node selections used to fall through to the bespoke
			// DecompilerTextView pane, which never participates in Workbench.ActiveViewContent at
			// all). Re-assert the selection once more after the current dispatcher operation drains,
			// so it wins the race instead of losing to it.
			var view = decompiledSelectionView;
			var reassertDeadline = DateTime.UtcNow.AddSeconds(1);
			Application.Current.Dispatcher.BeginInvoke(
				System.Windows.Threading.DispatcherPriority.Normal,
				new Action(() => {
					// The re-assert only exists to win the tree's own selection/focus race that
					// runs right after this subscriber fires, so it must run as soon as the
					// current dispatcher operation drains - not at ApplicationIdle. Idle can be
					// seconds away under sustained load (e.g. an integration-test driver issuing
					// actions back to back); a re-assert that lands that late yanks the dock's
					// ActiveContent away from whatever the user (or a test) moved to in the
					// meantime (measured: the OpenAssembly test's reference-click navigation
					// landed on Program, then a stale re-assert queued by the language-switch
					// refresh of the selection document stole activation back to it). The
					// freshness check is a belt-and-braces guard for extreme delays.
					if (DateTime.UtcNow < reassertDeadline)
						view.WorkbenchWindow?.SelectWindow();
				}));

			return decompiledSelectionView.RefreshAsync(nodes, languageService.Language, options);
		}

		// Tracks the in-flight decompile kicked off by the AssemblyTreeSelectionChangedEventArgs
		// subscriber above (fired synchronously from within OpenFiles() below, as soon as it
		// selects the newly opened assembly's node), so OpenAssemblyAsync can await the *same* task
		// instead of starting a second, redundant DecompileAsync call - ILSpy's decompiler
		// cancels an in-progress decompilation when a new one starts, so racing two calls here
		// just cancels one of them (surfaced as an unhandled TaskCanceledException).
		private static Task lastDecompile = Task.CompletedTask;

		/// <summary>Opens an assembly in ILSpy's own tree: what the standalone decompiler does. The IDE opens it in the Projects pad (OpenAssemblyCommand).</summary>
		public static async Task OpenAssemblyAsync(string fileName)
		{
			EnsureInitialized();

			// Opening an assembly in the standalone decompiler means entering the ILSpy workbench layout, whose
			// onActivating hook (IlSpyLayoutTemplateProvider) shows the panes.
			if (IlSpyMainMenus.Shown && LayoutConfiguration.CurrentLayoutName != "ILSpy")
				LayoutConfiguration.CurrentLayoutName = "ILSpy";

			assemblyTreeModel.OpenFiles(new[] { fileName });

			// DecompilerTextView.DecompileAsync's own doc comment: "If the operation is
			// cancelled (by starting another decompilation action), the returned task is marked
			// as cancelled." OpenFiles can trigger more than one selection-changed event (e.g. an
			// initial UnselectAll() before the real node gets selected), each superseding
			// `lastDecompile` - a cancelled task just means a newer one took over, not failure, so
			// swallow it and wait briefly for the text view to actually settle instead of
			// asserting on whichever specific Task instance happened to finish.
			try
			{
				await lastDecompile;
			}
			catch (TaskCanceledException)
			{
				for (int i = 0; i < 20 && string.IsNullOrEmpty(decompilerTextView.textEditor.Text); i++)
					await Task.Delay(50);
			}
			// Opening the decompiled document can select its tab after the layout was restored.
			// Bring the assembly tree forward even when ILSpy was already the current layout.
			ActivatePane(ICSharpCode.ILSpy.AssemblyTree.AssemblyTreeModel.PaneContentId);
		}

		private static Task RefreshDecompiledViewAsync()
		{
			var exportProvider = App.ExportProvider;
			var languageService = exportProvider.GetExportedValue<LanguageService>();
			var settingsService = exportProvider.GetExportedValue<SettingsService>();
			var options = new DecompilationOptions(languageService.LanguageVersion, settingsService.DecompilerSettings, settingsService.DisplaySettings);

			var nodes = assemblyTreeModel.SelectedNodes.ToArray();
			if (nodes.Length == 0)
				return Task.CompletedTask;

			if (decompiledCodeView == null)
				ShowDecompiledCodeView();
			return decompilerTextView.DecompileAsync(languageService.Language, nodes, null, options);
		}

		/// <summary>Opens the decompiled-code document, or brings it to the front; again after it was closed.</summary>
		static void ShowDecompiledCodeView()
		{
			if (decompiledCodeView?.WorkbenchWindow is { } window) {
				window.SelectWindow();
				return;
			}
			// Decompiled output opens as a document tab (a read-only, virtual file), not a pad.
			decompiledCodeView = new DecompiledCodeViewContent(decompilerTextView);
			SD.Workbench.ShowView(decompiledCodeView);
		}

		static DecompilerTextView ShowOutputView()
		{
			ShowDecompiledCodeView();
			return decompilerTextView;
		}
	}
}
