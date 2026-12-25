// This file is NEW glue code written for OpenDevelop (not linked from the ILSpy submodule).
//
// Dedicated ILSpy toolbar buttons, so the hosted ILSpy strip carries more than just
// "Open Assembly..." and lines up with real ILSpy's own toolbar. Real ILSpy builds its toolbar from
// [ExportToolbarCommand] attributes (ILSpy/Controls/MainToolBar.xaml composes the categories); the
// commands behind the buttons mirrored here are:
//
//   Navigation  Back            Commands/BrowseBackCommand.cs      -> AssemblyTreeModel.NavigateHistory(false)
//   Navigation  Forward         Commands/BrowseForwardCommand.cs   -> AssemblyTreeModel.NavigateHistory(true)
//   Open        Open            Commands/OpenCommand.cs            -> (OpenAssemblyCommand.cs here)
//   Open        Reload          Commands/RefreshCommand.cs         -> AssemblyTreeModel.Refresh()
//   View        Search          Search/ShowSearchCommand.cs        -> show/focus the Search pane
//   View        Sort            Commands/SortAssemblyListCommand.cs-> AssemblyTreeModel.SortAssemblyList()
//   View        Collapse nodes  Commands/SortAssemblyListCommand.cs-> AssemblyTreeModel.CollapseAll()
//
// Every one of those ILSpy commands does nothing but delegate to an AssemblyTreeModel method, so
// these call the same model methods directly rather than resolving ILSpy's own MEF command objects
// (which are `internal sealed` and bound to ILSpy's composition/DockWorkspace anyway). Same
// behavior, no dependency on ILSpy's command plumbing.
//
// Reload, Manage Assembly Lists, Sort, Collapse and Search are OpenDevelop.Extensibility Commands
// (IlSpyHostCommand) showing VS Image Library glyphs (ImageMoniker.KnownValues). Back and Forward
// stay AddInTree type="Custom" items: ILSpy's navigation history raises no change event, so they
// re-read it on each toolbar status update (IStatusUpdate). They and the visibility toggles keep
// the VS2017 vector icons this addin embeds under Icons/, loaded through VsIconLoader.
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using OpenDevelop.AssemblyProjects;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.ILSpyAddIn.Commands
{
	/// <summary>
	/// Base for the hosted-ILSpy toolbar buttons: renders one of this addin's embedded VS2017 Image
	/// Library vector icons and runs <see cref="Execute"/> on click. <see cref="CanExecute"/> drives
	/// the button's enabled state, refreshed by the shell's own
	/// <see cref="ToolBarService.UpdateStatus(System.Collections.IEnumerable)"/> pass via
	/// <see cref="IStatusUpdate"/>.
	/// </summary>
	public abstract class IlSpyToolBarButtonBase : Button, ICustomToolBarItem, IStatusUpdate
	{
		/// <summary>Name of the embedded icon, without the "Icons." prefix or ".xaml" suffix.</summary>
		protected abstract string IconName { get; }

		/// <summary>Tooltip text; mirrors the wording of the corresponding real ILSpy command.</summary>
		protected abstract string ToolTipText { get; }

		protected abstract void Execute();

		/// <summary>Defaults to "enabled once the hosted ILSpy has actually been initialized".</summary>
		protected virtual bool CanExecute()
		{
			return IlSpyWorkspaceHost.IsInitialized;
		}

		public void Initialize(UIElement inputBindingOwner, Codon codon, object caller)
		{
			// Match the shell's own toolbar buttons: 16px image, shared toolbar image style (which is
			// what dims the icon when the button is disabled).
			var image = new Image {
				Source = VsIconLoader.Load(IconName),
				Height = 16,
				Width = 16
			};
			image.SetResourceReference(FrameworkElement.StyleProperty, ToolBarService.ImageStyleKey);
			Content = image;
			ToolTip = ToolTipText;
			// A Button placed inside a ToolBar does NOT pick up the flat toolbar chrome on its own -
			// it keeps the default Button style, borders and all. The shell's own ToolBarButton sets
			// this explicitly (ToolBarButton.cs), and so must this; the sibling CheckBox-based
			// toggles below do the same with ToolBar.CheckBoxStyleKey.
			SetResourceReference(FrameworkElement.StyleProperty, ToolBar.ButtonStyleKey);
			Click += (_, _) => {
				try {
					Execute();
				} catch (Exception ex) {
					SD.MessageService.ShowException(ex);
				}
			};
			UpdateStatus();
		}

		public void UpdateStatus()
		{
			// Never call CanExecute before the addin exists - every IlSpyWorkspaceHost member except
			// IsInitialized initializes the whole hosted ILSpy as a side effect, and a toolbar status
			// refresh must not be what boots it.
			IsEnabled = IlSpyWorkspaceHost.IsInitialized && CanExecute();
		}

		public void UpdateText()
		{
		}
	}

	/// <summary>Mirrors ILSpy's Navigation/Back toolbar command (BrowseBackCommand.cs).</summary>
	public sealed class IlSpyBrowseBackToolBarButton : IlSpyToolBarButtonBase
	{
		protected override string IconName => "Backward_16x";
		protected override string ToolTipText => ResourceService.GetString("ILSpy.Toolbar.Back");
		protected override bool CanExecute() => IlSpyWorkspaceHost.AssemblyTreeModel.CanNavigateBack;
		protected override void Execute() => IlSpyWorkspaceHost.AssemblyTreeModel.NavigateHistory(forward: false);
	}

	/// <summary>Mirrors ILSpy's Navigation/Forward toolbar command (BrowseForwardCommand.cs).</summary>
	public sealed class IlSpyBrowseForwardToolBarButton : IlSpyToolBarButtonBase
	{
		protected override string IconName => "Forward_16x";
		protected override string ToolTipText => ResourceService.GetString("ILSpy.Toolbar.Forward");
		protected override bool CanExecute() => IlSpyWorkspaceHost.AssemblyTreeModel.CanNavigateForward;
		protected override void Execute() => IlSpyWorkspaceHost.AssemblyTreeModel.NavigateHistory(forward: true);
	}

	/// <summary>
	/// An ILSpy toolbar command that only works on the hosted ILSpy, so it stays disabled until that host is initialized
	/// (by the ILSpy layout or the first ILSpy document): a VisualStudio.Extensibility command that sets its own state.
	/// </summary>
	public abstract class IlSpyHostCommand : Command
	{
		public override Task InitializeAsync(CancellationToken cancellationToken)
		{
			IlSpyWorkspaceHost.Initialized += OnHostInitialized;
			// Checked after subscribing, so an initialization in between is not missed.
			SetEnabledState(IlSpyWorkspaceHost.IsInitialized ? null : false);
			return Task.CompletedTask;
		}

		void OnHostInitialized(object sender, EventArgs e) => SetEnabledState(null);

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing)
				IlSpyWorkspaceHost.Initialized -= OnHostInitialized;
			base.Dispose(isDisposing);
		}

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				// A click queued before the host went away, or a shortcut, must not be what initializes ILSpy.
				if (IlSpyWorkspaceHost.IsInitialized)
					Execute();
			});

		/// <summary>Runs on the main thread.</summary>
		protected abstract void Execute();
	}

	/// <summary>Mirrors ILSpy's Open/Reload toolbar command (RefreshCommand.cs).</summary>
	[Contribution]
	public sealed class IlSpyRefreshCommand : IlSpyHostCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.Toolbar.ReloadAssemblies}") {
			Placements = [ILSpyExtension.Toolbar],
			Icon = ImageMoniker.KnownValues.Refresh,
			Order = 40,
		};

		protected override void Execute()
		{
			if (IlSpyMainMenus.Shown)
				IlSpyWorkspaceHost.AssemblyTreeModel.Refresh();
			else
				OpenAssemblies.ReloadAsync().FireAndForget();
		}
	}

	/// <summary>Opens ILSpy's own Manage Assembly Lists dialog (Views/ManageAssemblyListsDialog).</summary>
	[Contribution]
	public sealed class IlSpyManageAssemblyListsCommand : IlSpyHostCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.Toolbar.ManageAssemblyLists}") {
			Placements = [ILSpyExtension.Toolbar],
			Icon = ImageMoniker.KnownValues.Library,
			Order = 60,
		};

		protected override void Execute()
		{
			// What ILSpy's ManageAssemblyListsCommand does, minus its SimpleCommand/MEF wrapper: the
			// dialog is linked source in this addin (see ILSpyAddIn.csproj's Views/** items plus the
			// ManageAssemblyListsDialog.xaml Page), so it can simply be constructed.
			var dialog = new ICSharpCode.ILSpy.ManageAssemblyListsDialog(IlSpyWorkspaceHost.SettingsService) {
				Owner = System.Windows.Application.Current?.MainWindow
			};
			dialog.ShowDialog();
		}
	}

	/// <summary>Mirrors ILSpy's View/Sort toolbar command (SortAssemblyListCommand.cs).</summary>
	[Contribution]
	public sealed class IlSpySortAssemblyListCommand : IlSpyHostCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.Toolbar.SortAssemblies}") {
			// The Projects pad sorts the assemblies by itself.
			Placements = IlSpyMainMenus.Shown ? [ILSpyExtension.Toolbar] : [],
			Icon = ImageMoniker.KnownValues.SortAscending,
			SeparatorBefore = true,
			Order = 120,
		};

		protected override void Execute() => IlSpyWorkspaceHost.AssemblyTreeModel.SortAssemblyList();
	}

	/// <summary>Mirrors ILSpy's View/Collapse toolbar command (CollapseAllCommand in SortAssemblyListCommand.cs).</summary>
	[Contribution]
	public sealed class IlSpyCollapseAllCommand : IlSpyHostCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.Toolbar.CollapseTreeNodes}") {
			// The Projects pad has a button of its own for it.
			Placements = IlSpyMainMenus.Shown ? [ILSpyExtension.Toolbar] : [],
			Icon = ImageMoniker.KnownValues.CollapseAll,
			Order = 130,
		};

		protected override void Execute() => IlSpyWorkspaceHost.AssemblyTreeModel.CollapseAll();
	}

	/// <summary>
	/// Mirrors ILSpy's View/Search toolbar command (Search/ShowSearchCommand.cs). Uses the
	/// non-destructive activation path - see IlSpyWorkspaceHost.ActivatePane's own note on why
	/// re-registering an anchorable (od.ilspy.show-pane) must not be used for this.
	/// </summary>
	[Contribution]
	public sealed class IlSpyShowSearchCommand : IlSpyHostCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.Toolbar.SearchAssemblies}") {
			Placements = [ILSpyExtension.Toolbar],
			Icon = ImageMoniker.KnownValues.Search,
			Order = 140,
		};

		protected override void Execute() => IlSpyWorkspaceHost.ActivatePane("Search");
	}

	/// <summary>
	/// ILSpy's own options: every switch of the decompiler and how ILSpy's documents look. The standalone decompiler has them in its menu.
	/// The IDE keeps the switches in its own options, for its files too, so they go into the dialog and come back from it.
	/// </summary>
	[Contribution]
	public sealed class IlSpyOptionsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.Toolbar.Options}") {
			Placements = IlSpyMainMenus.Shown ? [] : [ILSpyExtension.Toolbar],
			Icon = ImageMoniker.KnownValues.Settings,
			SeparatorBefore = true,
			Order = 150,
		};

		// Not only once ILSpy runs: the switches hold for the files in the Projects pad too.
		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(ShowOptions);

		static void ShowOptions()
		{
			IlSpyWorkspaceHost.EnsureInitialized();
			var service = IlSpyWorkspaceHost.SettingsService;
			var settings = service.GetSettings<ICSharpCode.ILSpyX.Settings.DecompilerSettings>();
			DecompilerOptions.Current.CopyTo(settings);
			if (new ICSharpCode.ILSpy.Options.OptionsDialog(service) { Owner = Application.Current.MainWindow }.ShowDialog() != true)
				return;
			DecompilerOptions.Current = DecompilerOptions.Current.WithAll(settings);
			OpenAssemblies.ReloadAsync().FireAndForget();
		}
	}

	/// <summary>
	/// Base for the three API-visibility toggles, mirroring the CheckBoxes real ILSpy hardcodes in
	/// ILSpy/Controls/MainToolBar.xaml (bound to SessionSettings.LanguageSettings.ApiVisPublicOnly /
	/// ApiVisPublicAndInternal / ApiVisAll). Those three bools are a radio group over one enum,
	/// <c>LanguageSettings.ShowApiLevel</c> (<c>ApiVisibility</c>: PublicOnly / PublicAndInternal /
	/// All) - setting any of them switches the enum - so these are mutually exclusive by
	/// construction, and each one re-reads the enum to decide whether it is the checked one.
	///
	/// Changing the level needs no explicit refresh: AssemblyTreeModel already subscribes to
	/// LanguageSettings' PropertyChanged and calls Refresh() for any property other than
	/// LanguageId/LanguageVersionId (AssemblyTreeModel.cs's settings handler), which re-filters the
	/// assembly tree.
	///
	/// A CheckBox rather than a Button because that is what ILSpy uses and what conveys a sticky
	/// on/off state; styled with ToolBar.CheckBoxStyleKey exactly as the shell's own
	/// ToolBarCheckBox does, so it gets flat toolbar chrome instead of a stock check box.
	/// </summary>
	public abstract class IlSpyApiVisibilityToggleBase : CheckBox, ICustomToolBarItem, IStatusUpdate
	{
		protected abstract string IconName { get; }
		protected abstract string ToolTipText { get; }

		/// <summary>The level this toggle selects when checked.</summary>
		protected abstract ICSharpCode.ILSpyX.ApiVisibility Level { get; }

		public void Initialize(UIElement inputBindingOwner, Codon codon, object caller)
		{
			var image = new Image {
				Source = VsIconLoader.Load(IconName),
				Height = 16,
				Width = 16
			};
			image.SetResourceReference(FrameworkElement.StyleProperty, ToolBarService.ImageStyleKey);
			Content = image;
			ToolTip = ToolTipText;
			SetResourceReference(FrameworkElement.StyleProperty, ToolBar.CheckBoxStyleKey);
			Checked += OnChecked;
			UpdateStatus();
		}

		void OnChecked(object sender, RoutedEventArgs e)
		{
			if (!IlSpyWorkspaceHost.IsInitialized)
				return;
			IlSpyWorkspaceHost.SetApiVisibility(Level);
			// The other two toggles read the same enum, so refresh the whole strip's state rather
			// than only this one.
			IlSpyApiVisibilityToggles.UpdateAll();
		}

		public void UpdateStatus()
		{
			// Must not touch any other IlSpyWorkspaceHost member first: everything except
			// IsInitialized boots the whole hosted ILSpy as a side effect, and a toolbar status
			// refresh must not be what does that.
			if (!IlSpyWorkspaceHost.IsInitialized) {
				IsEnabled = false;
				return;
			}
			IsEnabled = true;
			bool isCurrent = IlSpyWorkspaceHost.GetApiVisibility() == Level;
			if (IsChecked != isCurrent) {
				// Assign without re-entering OnChecked (which would be a no-op set anyway, but this
				// keeps the intent explicit).
				Checked -= OnChecked;
				IsChecked = isCurrent;
				Checked += OnChecked;
			}
		}

		public void UpdateText()
		{
		}
	}

	/// <summary>Tracks the live API-visibility toggles so selecting one can refresh the others.</summary>
	public static class IlSpyApiVisibilityToggles
	{
		static readonly System.Collections.Generic.List<System.WeakReference<IlSpyApiVisibilityToggleBase>> toggles = new();

		public static void Register(IlSpyApiVisibilityToggleBase toggle)
		{
			toggles.Add(new System.WeakReference<IlSpyApiVisibilityToggleBase>(toggle));
		}

		public static void UpdateAll()
		{
			foreach (var reference in toggles.ToArray()) {
				if (reference.TryGetTarget(out var toggle))
					toggle.UpdateStatus();
				else
					toggles.Remove(reference);
			}
		}
	}

	/// <summary>Show public types and members only (ILSpy: ShowPublicOnlyTypesMembers).</summary>
	public sealed class IlSpyShowPublicOnlyToggle : IlSpyApiVisibilityToggleBase
	{
		public IlSpyShowPublicOnlyToggle() => IlSpyApiVisibilityToggles.Register(this);
		// Plain (unadorned) VS2017 member icon - in VS iconography that means public.
		protected override string IconName => "Method_16x";
		protected override string ToolTipText => ResourceService.GetString("ILSpy.Toolbar.ShowPublicOnly");
		protected override ICSharpCode.ILSpyX.ApiVisibility Level => ICSharpCode.ILSpyX.ApiVisibility.PublicOnly;
	}

	/// <summary>Show public and internal types and members (ILSpy: ShowInternalTypesMembers).</summary>
	public sealed class IlSpyShowPublicAndInternalToggle : IlSpyApiVisibilityToggleBase
	{
		public IlSpyShowPublicAndInternalToggle() => IlSpyApiVisibilityToggles.Register(this);
		// "Friend" is VS iconography's name for internal - the lowest visibility this level includes.
		protected override string IconName => "MethodFriend_16x";
		protected override string ToolTipText => ResourceService.GetString("ILSpy.Toolbar.ShowPublicAndInternal");
		protected override ICSharpCode.ILSpyX.ApiVisibility Level => ICSharpCode.ILSpyX.ApiVisibility.PublicAndInternal;
	}

	/// <summary>Show all types and members, private included (ILSpy: ShowAllTypesAndMembers).</summary>
	public sealed class IlSpyShowAllToggle : IlSpyApiVisibilityToggleBase
	{
		public IlSpyShowAllToggle() => IlSpyApiVisibilityToggles.Register(this);
		// Private is the lowest visibility this level includes.
		protected override string IconName => "MethodPrivate_16x";
		protected override string ToolTipText => ResourceService.GetString("ILSpy.Toolbar.ShowAll");
		protected override ICSharpCode.ILSpyX.ApiVisibility Level => ICSharpCode.ILSpyX.ApiVisibility.All;
	}
}
