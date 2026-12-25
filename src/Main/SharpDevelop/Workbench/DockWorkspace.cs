using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Xml;

using AvalonDock;
using AvalonDock.Core;
using AvalonDock.Core.Serialization;
using AvalonDock.Layout;
using AvalonDock.Serializer.Xml;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.ViewModels;
using ICSharpCode.ILSpy.ViewModels;

using TomsToolbox.Composition;

namespace ICSharpCode.SharpDevelop.Workbench;

internal sealed class DockWorkspace : ObservableObjectBase, ILayoutUpdateStrategy, IPaneModelHost
{
    // Bumped whenever the persisted layout format changes in a way that's not just "more
    // ToolPaneModel ContentIds" (e.g. if documents start being persisted, or IsVisible semantics
    // change again - see LayoutSerializationCallback below). Stamped onto every layout file we
    // write (SaveLayout) and checked on every restore (RestoreLayout) so a version mismatch is a
    // deliberate, loggable decision rather than however XmlLayoutSerializer happens to react to
    // unrecognized XML (previously: silently caught as FileFormatException, see
    // AvalonDockLayout.TryLoadConfiguration). The shipped data/layouts/*.xml templates carry this
    // same attribute (see doc/technotes/ilspy.md).

    private readonly DockingManager dockingManager;
    private readonly ObservableCollection<AvalonWorkbenchWindow> documents = new ObservableCollection<AvalonWorkbenchWindow>();
    private readonly ObservableCollection<ToolPaneModel> toolPanes = new ObservableCollection<ToolPaneModel>();
    private ReadOnlyObservableCollection<ToolPaneModel> toolPanesView;

    public DockWorkspace(DockingManager dockingManager)
    {
        this.dockingManager = dockingManager;
        Current = this;
        // PaneModel.CloseCommand resolves this to call back into Remove() below - see
        // IPaneModelHost's doc comment (ViewModels/PaneModel.cs) for why this indirection exists
        // (PaneModel now lives in the Base project, reachable from every AddIn; DockWorkspace
        // stays App-project-internal).
        SD.Services.AddService(typeof(IPaneModelHost), this);
    }

    public static DockWorkspace Current { get; private set; }

    /// <summary>
    /// The live AvalonDock layout tree, for callers that need to inspect/mutate it directly (e.g.
    /// <see cref="LayoutSnapshotConverter"/> and its DevFlow test actions) - <c>dockingManager</c>
    /// itself stays private since nothing outside this class should touch AvalonDock APIs other
    /// than the layout tree.
    /// </summary>
    internal LayoutRoot Layout => dockingManager.Layout;

    /// <summary>
    /// MEF-exported tool panes plus any panes added at runtime via <see cref="AddToolPane"/>
    /// (e.g. hosted addin panes that aren't MEF parts of this assembly, such as ILSpy's).
    /// Backed by an ObservableCollection so additions/removals after the initial MEF scan are
    /// picked up live by the AnchorablesSource binding, the same way <see cref="Documents"/>
    /// already reflects <see cref="AddDocument"/>/<see cref="RemoveDocument"/>.
    /// </summary>
    public ReadOnlyObservableCollection<ToolPaneModel> ToolPanes {
        get {
            if (toolPanesView == null) {
                // Constructed one part at a time via GetExports(...).Value rather than in one
                // GetExportedValues() enumeration (doc/technotes/ilspy.md "Docking and layout
                // replacement" item 4, 2026-08-03). The old one-shot form had three real defects,
                // all of which this getter's own laziness turned into silent state corruption:
                //   1. GetExportedValues() is lazy and OrderBy() buffers it, so ANY single part
                //      whose constructor threw aborted the whole enumeration - every remaining
                //      pane silently vanished from the workbench with no error surfaced anywhere
                //      (measured: adding one new pane whose ctor touched SD.Workbench too early
                //      made the entire MEF-backed pane set disappear, leaving only runtime-added
                //      ILSpy panes, no exception logged).
                //   2. `toolPanesView` was assigned only AFTER the loop, so a throw left it null
                //      while `toolPanes` was already partly filled - the next access re-enumerated
                //      and re-added the same panes, duplicating them.
                //   3. That made the failure timing-dependent and therefore nondeterministic: the
                //      same part constructs fine once the service it touches exists, so whether a
                //      pane appeared depended on which code path happened to touch ToolPanes first.
                // Materializing into a local list first, and guarding each part, means one broken
                // pane costs exactly that pane (logged, by type name) instead of the whole set.
                var loaded = new List<ToolPaneModel>();
                if (ShellProduct.Current != null)
                    LoadProductPanes(loaded);
                else foreach (var export in OpenDevelopMefHost.ExportProvider.GetExports<ToolPaneModel, IMetadata>("ToolPane")) {
                    try {
                        var pane = export.Value;
                        if (pane == null) {
                            LoggingService.Error("A ToolPane MEF export produced a null value - skipping it.");
                            continue;
                        }
                        loaded.Add(pane);
                    } catch (Exception ex) {
                        LoggingService.Error("Failed to create tool pane from MEF export - skipping it.", ex);
                    }
                }
                foreach (var pane in loaded.OrderBy(item => item.Title)) {
                    toolPanes.Add(pane);
                    if (pane.IsVisible)
                        visibleByDefault.Add(pane.ContentId);
                }
                toolPanesView = new ReadOnlyObservableCollection<ToolPaneModel>(toolPanes);
            }
            return toolPanesView;
        }
    }

    // A Keystone Shell product has none of the IDE's panes. The output pane is created even when the product does not show
    // it: it registers the output service that extensions write their channels to.
    static void LoadProductPanes(List<ToolPaneModel> loaded)
    {
        var output = OpenDevelopMefHost.ExportProvider.GetExportedValue<ICSharpCode.SharpDevelop.Gui.CompilerMessageViewViewModel>();
        if (ShellProduct.Current.HasPart("output"))
            loaded.Add(output);
        if (ShellProduct.SupportsFolders || ShellProduct.SupportsDecompiledProjects)
            loaded.Add(OpenDevelopMefHost.ExportProvider.GetExportedValue<ICSharpCode.SharpDevelop.Services.ProjectBrowserViewModel>());
    }

    /// <summary>
    /// Adds a tool pane that isn't a MEF part of this assembly (e.g. an adapter wrapping a
    /// hosted addin's own pane view-model) so it shows up alongside the built-in pads.
    /// </summary>
    public void AddToolPane(ToolPaneModel pane)
    {
        _ = ToolPanes; // ensure the MEF-backed panes are loaded first
        if (!toolPanes.Contains(pane)) {
            toolPanes.Add(pane);
            // A pane without a pad, such as ILSpy's, is there because its add-in was used; a new installation does not show it.
            if (pane.LegacyPadClass != null && pane.IsVisible && knownPads.Add(pane.LegacyPadClass))
                visibleByDefault.Add(pane.ContentId);
        }
    }

    // The panes open in a new installation, told by what they ask for when they are first added.
    readonly HashSet<string> visibleByDefault = new HashSet<string>();
    readonly HashSet<string> knownPads = new HashSet<string>();

    internal bool IsVisibleByDefault(ToolPaneModel pane) => visibleByDefault.Contains(pane.ContentId);

    public void RemoveToolPane(ToolPaneModel pane)
    {
        toolPanes.Remove(pane);
    }

    public ReadOnlyObservableCollection<AvalonWorkbenchWindow> Documents { get; private set; }

    public AvalonWorkbenchWindow ActiveDocument {
        get => dockingManager.ActiveContent as AvalonWorkbenchWindow;
        set => dockingManager.ActiveContent = value;
    }

    public void AddDocument(AvalonWorkbenchWindow document, bool activate)
    {
        documents.Add(document);
        document.IsVisible = true;
        if (activate) {
            document.IsSelected = true;
            document.IsActive = true;
            ActiveDocument = document;
        }
    }

    public void RemoveDocument(AvalonWorkbenchWindow document)
    {
        documents.Remove(document);
    }

    public bool ContainsToolPane(string contentId)
    {
        return ToolPanes.Any(pane => pane.ContentId == contentId);
    }


    public bool ShowToolPane(string contentId)
    {
        var pane = ToolPanes.FirstOrDefault(p => p.ContentId == contentId);
        if (pane == null)
            return false;
        pane.Show();
        // pane.Show() only flips the model's IsVisible. The anchorable only follows the model
        // through the LayoutItem's OneWay Visibility sync (LayoutAnchorableItem) - nothing
        // unhides it when the model's IsVisible flips to true, so an anchorable sitting in the
        // Hidden area (a default-hidden pad, or one the user closed: BeforeInsertAnchorable
        // routes IsVisible=false panes there since the incremental-layout change, 2026-08-09)
        // would stay hidden forever. Show() it explicitly - it re-inserts the anchorable at its
        // previous container (BeforeInsertAnchorable opts out for hidden anchorables, whose
        // AddToLayout guard would otherwise throw).
        if (FindAnchorable(pane) is LayoutAnchorable anchorable)
        {
            if (anchorable.IsHidden)
                anchorable.Show();
            (pane as PadPaneModel)?.Place(anchorable);
            // When the pane was re-added on demand (a layout restore keeps exactly the panes a
            // layout file lists, so a re-shown pad's anchorable is freshly docked into an
            // existing group), the anchorable is NOT auto-activated, leaving the requested tab
            // hidden behind whatever shares its group. Select and activate it explicitly - the
            // semantics ActivatePad gives legacy pads.
            anchorable.IsSelected = true;
            anchorable.IsActive = true;
        }
        return true;
    }

    /// <summary>
    /// Shows the panes a restored layout hid, where it says they were, without taking the focus or the selected tab from
    /// the panes the layout shows.
    /// </summary>
    internal void ReopenToolPanes(IEnumerable<ToolPaneModel> panes)
    {
        var hidden = panes.Where(pane => !pane.IsVisible && ToolPanes.Contains(pane)).ToList();
        if (hidden.Count == 0)
            return;
        var selected = Layout.Descendents().OfType<LayoutAnchorablePane>().Select(pane => pane.SelectedContent).Where(content => content != null).ToList();
        var active = dockingManager.ActiveContent;
        foreach (var pane in hidden) {
            pane.IsVisible = true;
            if (FindAnchorable(pane) is { IsHidden: true } anchorable)
                anchorable.Show();
        }
        foreach (var content in selected)
            content.IsSelected = true;
        dockingManager.ActiveContent = active;
    }

    internal LayoutAnchorable FindAnchorable(ToolPaneModel pane)
        => Layout?.Descendents().OfType<LayoutAnchorable>().FirstOrDefault(a => a.ContentId == pane.ContentId);

    public void Remove(PaneModel model)
    {
        if (model is AvalonWorkbenchWindow document) {
            document.CloseWindow(false);
        } else if (model is ToolPaneModel tool) {
            tool.IsVisible = false;
            // The pane's style tells AvalonDock, but only of a pane that has been drawn; the layout is saved from its tree.
            if (FindAnchorable(tool) is { IsHidden: false } anchorable)
                anchorable.Hide();
        }
    }

    /// <summary>
    /// Adds the tool pane an add-in brings. An old pad class adds its own while it is created, which is when the pane it was
    /// given (<see cref="PadPaneModel"/>) is first seen; that pane makes room for it.
    /// </summary>
    public void Add(ToolPaneModel model)
    {
        if (model.LegacyPadClass == null || ToolPanes.OfType<PadPaneModel>().FirstOrDefault(p => p.LegacyPadClass == model.LegacyPadClass) is not { } placeholder) {
            AddToolPane(model);
            return;
        }
        model.IsVisible = placeholder.IsVisible;
        bool active = placeholder.IsActive;
        placeholder.IsReplaced = true;
        if (IsVisibleByDefault(placeholder))
            visibleByDefault.Add(model.ContentId);
        RemoveToolPane(placeholder);
        AddToolPane(model);
        if (active)
            ShowToolPane(model.ContentId);
    }

    public void InitializeLayout()
    {
        Documents = new ReadOnlyObservableCollection<AvalonWorkbenchWindow>(documents);
        dockingManager.DataContext = this;
        dockingManager.LayoutUpdateStrategy = this;
    }

    public void BindSources()
    {
        dockingManager.SetBinding(DockingManager.AnchorablesSourceProperty, new Binding(nameof(ToolPanes)) { Source = this });
        dockingManager.SetBinding(DockingManager.DocumentsSourceProperty, new Binding(nameof(Documents)) { Source = this });
        HookDocumentTabContextMenu();
    }

    // AvalonDock's DockingManager.DocumentContextMenu is a single ContextMenu instance shared by
    // every document tab (see AvalonDock's generic.xaml "DocumentContextMenu" resource and
    // LayoutDocumentTabItem's ControlTemplate: DropDownControlArea swaps DataContext to that tab's
    // LayoutItem.Model and reopens the SAME ContextMenu on every right-click - it is never rebuilt
    // per tab). Before the AvalonDock port (commit 4cb15dbe9f), AvalonWorkbenchWindow.OnApplyTemplate
    // attached a fresh MenuService-built ContextMenu straight to its own tab header element; that
    // code was deleted during the port and nothing replaced it, silently orphaning the
    // "/SharpDevelop/Workbench/OpenFileTab/ContextMenu" addin path (Copy file path/name, Open
    // containing folder, ...) behind AvalonDock's built-in Close/Float/Dock menu. Re-attach it here
    // by appending our addin items to the shared menu on every Opened, keyed off whichever
    // AvalonWorkbenchWindow the menu's DataContext resolves to for that click.
    const string DocumentTabContextMenuPath = "/SharpDevelop/Workbench/OpenFileTab/ContextMenu";
    static readonly object DocumentTabContextMenuItemTag = new object();

    void HookDocumentTabContextMenu()
    {
        if (dockingManager.DocumentContextMenu is ContextMenu menu) {
            menu.Opened += DocumentContextMenu_Opened;
        } else {
            // The default value comes from a Style Setter (AvalonDock's generic.xaml), which is
            // only guaranteed to have been applied once the control has been through layout.
            dockingManager.Loaded += DockingManager_LoadedForDocumentContextMenu;
        }
    }

    void DockingManager_LoadedForDocumentContextMenu(object sender, RoutedEventArgs e)
    {
        dockingManager.Loaded -= DockingManager_LoadedForDocumentContextMenu;
        if (dockingManager.DocumentContextMenu is ContextMenu menu)
            menu.Opened += DocumentContextMenu_Opened;
    }

    void DocumentContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        for (int i = menu.Items.Count - 1; i >= 0; i--) {
            if (menu.Items[i] is FrameworkElement existing && ReferenceEquals(existing.Tag, DocumentTabContextMenuItemTag))
                menu.Items.RemoveAt(i);
        }

        // DropDownControlArea sets DataContext to the tab's LayoutItem wrapper (see
        // LayoutDocumentTabItem's ControlTemplate binding "LayoutItem"), not directly to the
        // AvalonWorkbenchWindow - LayoutItem.Model (set from LayoutContent.Content in
        // AvalonDock.Controls.LayoutItem) is what actually holds it.
        if (menu.DataContext is not AvalonDock.Controls.LayoutItem layoutItem ||
            layoutItem.Model is not AvalonWorkbenchWindow window)
            return;

        IList items;
        try {
            items = MenuService.CreateMenuItems(menu, window, DocumentTabContextMenuPath);
        } catch (Exception ex) {
            LoggingService.Warn("Failed to build document tab context menu extensions", ex);
            return;
        }
        if (items == null || items.Count == 0)
            return;

        menu.Items.Add(new Separator { Tag = DocumentTabContextMenuItemTag });
        foreach (object item in items) {
            if (item is FrameworkElement element)
                element.Tag = DocumentTabContextMenuItemTag;
            menu.Items.Add(item);
        }
    }

    /// <summary>
    /// Restores AvalonDock XML layouts. The former OpenDevelop-owned JSON snapshot format remains
    /// readable only as a one-time migration path and is rewritten to XML immediately after import.
    /// </summary>
    public void RestoreLayout(string fileName) => RestoreLayout(fileName, null);

    /// <param name="visibleWhenAbsent">Whether to show a pane the file does not name; null leaves it as it is.</param>
    internal void RestoreLayout(string fileName, Func<ToolPaneModel, bool> visibleWhenAbsent)
    {
        if (!File.Exists(fileName))
            return;

        foreach (PadPaneModel pad in ToolPanes.OfType<PadPaneModel>())
            pad.IsPlaced = false; // unless the layout shows it somewhere (LayoutSerializationCallback)
        string content = File.ReadAllText(fileName).TrimStart();
        if (content.StartsWith("{", StringComparison.Ordinal)) {
            RestoreLayoutFromSnapshot(fileName, content);
            SaveLayout(fileName);
            return;
        }

        var serializer = new WorkspaceLayoutSerializer(dockingManager);
        if (visibleWhenAbsent != null) {
            serializer.LayoutRead += named => {
                foreach (var pane in ToolPanes.Where(pane => !named.Contains(pane.ContentId)))
                    pane.IsVisible = visibleWhenAbsent(pane);
            };
        }
        // Showing a pane that was hidden puts its tab in front, so what the layout has in front is selected again afterwards.
        HashSet<string> selected = null;
        serializer.SelectionRead += contentIds => selected = contentIds;
        serializer.LayoutSerializationCallback += LayoutSerializationCallback;
        // The new layout takes over the documents, but not which of them is in front.
        var document = Layout.LastFocusedDocument?.Content;
        try {
            serializer.Deserialize(fileName);
        } finally {
            serializer.LayoutSerializationCallback -= LayoutSerializationCallback;
        }
        SelectTabs(selected);
        if (document != null && Layout.Descendents().OfType<LayoutDocument>().FirstOrDefault(d => ReferenceEquals(d.Content, document)) is { } restored)
            restored.IsActive = true;
    }

    void SelectTabs(HashSet<string> contentIds)
    {
        if (contentIds == null)
            return;
        foreach (var anchorable in dockingManager.Layout.Descendents().OfType<LayoutAnchorable>().Where(a => contentIds.Contains(a.ContentId) && !a.IsHidden).ToList())
            anchorable.IsSelected = true;
    }

    /// <summary>
    /// Tells which panes a layout file names before the layout replaces the current one, which docks or hides the other panes
    /// by their visibility.
    /// </summary>
    sealed class WorkspaceLayoutSerializer(DockingManager manager) : XmlLayoutSerializer(manager)
    {
        public event Action<HashSet<string>> LayoutRead;

        /// <summary>The panes that are the selected tab of their group.</summary>
        public event Action<HashSet<string>> SelectionRead;

        protected override void FixupLayout(ISerializableLayoutRoot layout)
        {
            base.FixupLayout(layout);
            LayoutRead?.Invoke(layout.Descendents().OfType<ISerializableLayoutAnchorable>().Select(anchorable => anchorable.ContentId).ToHashSet());
            SelectionRead?.Invoke(layout.Descendents().OfType<LayoutAnchorable>().Where(anchorable => anchorable.IsSelected).Select(anchorable => anchorable.ContentId).ToHashSet());
        }
    }

    void RestoreLayoutFromSnapshot(string fileName, string json)
    {
        LayoutSnapshot snapshot;
        try {
            snapshot = JsonSerializer.Deserialize<LayoutSnapshot>(json);
        } catch (JsonException ex) {
            LoggingService.Warn($"Layout file '{fileName}' looked like JSON but failed to parse as a layout snapshot - falling back to template.", ex);
            throw new FileFormatException(new Uri(fileName, UriKind.RelativeOrAbsolute));
        }
        if (snapshot == null || snapshot.Root == null || snapshot.SchemaVersion != LayoutSnapshot.CurrentSchemaVersion) {
            LoggingService.Warn($"Layout file '{fileName}' has layout-snapshot schema version " +
                $"{snapshot?.SchemaVersion} (expected {LayoutSnapshot.CurrentSchemaVersion}) - falling back to template.");
            throw new FileFormatException(new Uri(fileName, UriKind.RelativeOrAbsolute));
        }
        LayoutSnapshotConverter.Apply(dockingManager.Layout, snapshot);
        // Step 3 (doc/technotes/ilspy.md, "Real versioned layout DTO"): reopen whichever real or
        // virtual documents this snapshot recorded, same pipeline as switching layouts brought the
        // panes back - documents are addressed by SD.FileService.OpenFile's own dispatch, not by
        // this converter constructing any view content directly.
        //
        // Only when a solution/project is actually loaded, though - this restore runs off the
        // dockingManager's Loaded event, which fires from app.Run() in WorkbenchStartup.Run, i.e.
        // strictly after that method has already decided (command line / LoadPrevProjectOnStartup)
        // whether to open a solution. Reopening loose files from the last session on a bare
        // "start with nothing loaded" run isn't wanted (they'd have no project context anyway).
        if (SD.ProjectService.CurrentSolution != null)
            LayoutSnapshotConverter.ReopenDocuments(snapshot);
    }

    public void SaveLayout(string fileName)
    {
        // Not into the file itself: a crash or a full disk half way would cost the user's arrangement.
        string temporary = fileName + ".tmp";
        new XmlLayoutSerializer(dockingManager).Serialize(temporary);
        File.Move(temporary, fileName, overwrite: true);
    }

    private void LayoutSerializationCallback(object sender, LayoutSerializationCallbackEventArgs e)
    {
        if (e.Model is LayoutDocument) {
            e.Cancel = true;
            return;
        }

        if (e.Model is not LayoutAnchorable anchorable) {
            e.Cancel = true;
            return;
        }

        var pane = ToolPanes.FirstOrDefault(p => p.ContentId == anchorable.ContentId)
            // A layout saved while the pad of an extension still had a short id of its own ("CallStackPad").
            ?? ToolPanes.OfType<PadPaneModel>().FirstOrDefault(p => !string.IsNullOrEmpty(anchorable.ContentId)
                && p.ContentId.EndsWith("." + (anchorable.ContentId == "UnitTestingPad" ? "UnitTestsPad" : anchorable.ContentId), StringComparison.Ordinal));
        if (pane == null) {
            e.Cancel = true;
            return;
        }

        e.Content = pane;
        anchorable.ContentId = pane.ContentId;
        anchorable.CanDockAsTabbedDocument = false;
        // Preserve whichever visibility was actually saved (doc/technotes/ilspy.md "real
        // versioned layout DTO") - this used to force IsVisible = true unconditionally, so a pane
        // the user had explicitly hidden before closing the IDE silently reappeared on every
        // restore.
        pane.IsVisible = anchorable.IsVisible;
        if (pane is PadPaneModel { IsVisible: true } pad)
            pad.IsPlaced = true;
    }

    public bool BeforeInsertAnchorable(LayoutRoot layout, LayoutAnchorable anchorableToShow, ILayoutContainer destinationContainer)
    {
        anchorableToShow.CanDockAsTabbedDocument = false;

        // Consult ToolPaneModel.PreferredDockSide (previously declared but never read - see its
        // own doc comment) for a pane that isn't already part of the persisted layout: without
        // this, AvalonDock's AttachAnchorablesSource import (DockingManager.cs) falls back to
        // whatever pane currently hosts the active content (or the first pane it finds), so e.g.
        // the Output pad ends up tab-docked behind an unrelated pane instead of its own "Bottom"
        // strip - it's technically shown, just not anywhere the user would look for it, which
        // reads as "the Output panel wasn't shown immediately" when Build first activates it.
        if (anchorableToShow.Content is ToolPaneModel pane && pane.PreferredDockSide is PreferredDockSide side) {
            // ContentId is otherwise unset at this point and lazily derives from Content.Name on
            // first read (LayoutContent.SetContentIdFromContent) - which won't match the model's
            // own ContentId (our Content is the ToolPaneModel itself, not a named visual). Without
            // this, ShowToolPane's later `a.ContentId == contentId` lookup (to select/activate the
            // anchorable) never finds this one, so the pad docks correctly but never becomes the
            // front-most tab in its group.
            anchorableToShow.ContentId = pane.ContentId;
            if (anchorableToShow.IsHidden) {
                // Re-show of a hidden anchorable (LayoutAnchorable.Show()): AddToLayout's own
                // guard rejects an anchorable that is still marked hidden, so this strategy must
                // not try to place it itself. HideAnchorable recorded the anchorable's previous
                // container/index, so falling back to Show()'s default re-insertion restores the
                // pad where it was (PreferredDockSide if it had never been docked before) - the
                // same placement this branch would have chosen anyway.
                return false;
            }
            // A floating pad that is docked again without a pane to go back to (it was the only one there) comes here from its window:
            // AddToLayout takes only a pad without a place, and would find the emptied window again.
            if (anchorableToShow.Parent is ILayoutContainer floatingPane) {
                floatingPane.RemoveChild(anchorableToShow);
                layout.CollectGarbage();
            }
            var strategy = ToShowStrategy(side);
            // Nor into the window of another floating pad, which AddToLayout counts as a pane of the right side.
            if (!layout.Descendents().OfType<LayoutAnchorablePane>().Any(p => !p.IsHostedInFloatingWindow && ToShowStrategy(p.GetSide()) == strategy))
                strategy |= AnchorableShowStrategy.Most;
            anchorableToShow.AddToLayout(dockingManager, strategy);
            if (!pane.IsVisible) {
                // A layout switch is incremental (AvalonDockLayout.LoadLayout, 2026-08-09): panes
                // not named in the restored layout are re-docked here rather than evicted, so a
                // pad the user had hidden (or a default-hidden one like the Outline) must go to
                // the Hidden area - not be selected - or every switch would re-surface it.
                anchorableToShow.Hide();
                pane.IsSelected = false;
                pane.IsActive = false;
                return true;
            }
            // AddToLayout only touches the tree (Parent); LayoutAnchorable.IsSelected is a plain
            // flag, not tree-derived like IsVisible (`Parent != null && Parent is not LayoutRoot`),
            // so a freshly-added anchorable defaults to unselected - i.e. a background tab in
            // whatever pane it landed in, indistinguishable from the original bug this whole method
            // exists to fix. Set both the anchorable and the model directly rather than relying on
            // the style's Model.IsSelected/IsActive TwoWay bindings (those target the generated
            // LayoutItem chrome, not this LayoutAnchorable, and its sync back to the model wasn't
            // reliably observed here) to guarantee the pad is the visible tab immediately.
            anchorableToShow.IsSelected = true;
            anchorableToShow.IsActive = true;
            pane.IsSelected = true;
            pane.IsActive = true;
            // Not while AvalonDock is still inserting the anchorable.
            if (pane is PadPaneModel pad)
                _ = dockingManager.Dispatcher.BeginInvoke(new Action(() => pad.Place(anchorableToShow)));
            return true;
        }
        return false;
    }

    static AnchorableShowStrategy ToShowStrategy(AnchorSide side) => side switch {
        AnchorSide.Left => AnchorableShowStrategy.Left,
        AnchorSide.Right => AnchorableShowStrategy.Right,
        AnchorSide.Top => AnchorableShowStrategy.Top,
        _ => AnchorableShowStrategy.Bottom,
    };

    static AnchorableShowStrategy ToShowStrategy(PreferredDockSide side) => side switch {
        PreferredDockSide.Left => AnchorableShowStrategy.Left,
        PreferredDockSide.Right => AnchorableShowStrategy.Right,
        PreferredDockSide.Top => AnchorableShowStrategy.Top,
        PreferredDockSide.Bottom => AnchorableShowStrategy.Bottom,
        _ => AnchorableShowStrategy.Most,
    };

    public void AfterInsertAnchorable(LayoutRoot layout, LayoutAnchorable anchorableShown)
    {
        anchorableShown.IsActive = true;
        anchorableShown.IsSelected = true;

        // Host-neutral pane/workspace contract vertical slice (doc/technotes/ilspy.md "Immediate
        // next actions" #3, 2026-08-02): PreferredDockSize replaces what used to be a single
        // `ContentId == "ProjectBrowser"` special case, so any ToolPaneModel can express a docked
        // size preference instead of only the one pane the old code happened to special-case.
        // The size applies to the pane's axis: a pane in a horizontally-stacked panel (left/right
        // side) gets DockWidth, one in a vertically-stacked panel (top/bottom strip) gets
        // DockHeight - the pads ask for exactly this
        // (DockWidth 250/280 for left/right, DockHeight 188 for bottom), and without it a
        // re-docked pane collapses to a tab-row-only strip (0-height content viewport, so
        // virtualized tree/list content never realizes).
        // The anchorable's ContentId is not always the model's ContentId: AvalonDock falls back to
        // the content control's Name when ContentId is unset (LayoutContent.SetContentIdFromContent),
        // which for a migrated pad ends up being the legacy pad class full name (e.g.
        // "ICSharpCode.SharpDevelop.Editor.Search.SearchResultsPad" vs model ContentId
        // "SearchResultsPad") - so match on the LegacyPadClass too, or the size preference is
        // silently never applied.
        var pane = ToolPanes.FirstOrDefault(p => p.ContentId == anchorableShown.ContentId || p.LegacyPadClass == anchorableShown.ContentId);
        if (pane?.PreferredDockSize is double size && anchorableShown.Parent is LayoutAnchorablePane layoutPane) {
            if (IsInVerticallyStackedPanel(layoutPane))
                layoutPane.DockHeight = new GridLength(size);
            else
                layoutPane.DockWidth = new GridLength(size);
        }
    }

    static bool IsInVerticallyStackedPanel(LayoutAnchorablePane pane)
    {
        // The pane's docking axis is the orientation of the first LayoutPanel ancestor: a
        // top/bottom strip is a vertically-stacked panel (its panes' height is the sized axis),
        // a left/right side is horizontally-stacked (width).
        ILayoutContainer parent = pane.Parent;
        while (parent != null) {
            if (parent is LayoutPanel panel)
                return panel.Orientation == Orientation.Vertical;
            parent = parent.Parent;
        }
        return false;
    }

    public bool BeforeInsertDocument(LayoutRoot layout, LayoutDocument anchorableToShow, ILayoutContainer destinationContainer)
    {
        return false;
    }

    public void AfterInsertDocument(LayoutRoot layout, LayoutDocument anchorableShown)
    {
    }
}

/// <summary>
/// Public seam for external addins (hosted panes that aren't MEF parts of this assembly, e.g.
/// ILSpy's) to add/remove pads without exposing the rest of <see cref="DockWorkspace"/>'s
/// internal surface (which references internal types like AvalonWorkbenchWindow).
/// </summary>
public static class DockWorkspaceExtensibility
{
    public static void AddToolPane(ToolPaneModel pane) => DockWorkspace.Current?.AddToolPane(pane);

    public static void RemoveToolPane(ToolPaneModel pane) => DockWorkspace.Current?.RemoveToolPane(pane);

    /// <summary>Shows a pane in front, adding it when it is not there, and again after the user closed it.</summary>
    public static void ShowToolPane(ToolPaneModel pane)
    {
        AddToolPane(pane);
        DockWorkspace.Current?.ShowToolPane(pane.ContentId);
    }
}
