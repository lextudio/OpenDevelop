using System;
using ICSharpCode.Core;
using System.Composition;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.ILSpy.ViewModels;
using ICSharpCode.SharpDevelop.Workbench;

using XceedPropertyGrid = Xceed.Wpf.Toolkit.PropertyGrid.PropertyGrid;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// Modern (doc/technotes/ilspy.md "Docking and layout replacement" item 4, 2026-08-03)
/// replacement for the legacy AddInTree-registered <see cref="PropertyPad"/>: shows the Xceed
/// property grid for the active tool pane or, for a split designer document, its stable designer
/// selection. Implements <see cref="IPropertyPadHost"/> and registers itself as
/// that service so <see cref="PropertyContainer"/> (Base project) and other AddIns (e.g.
/// WpfDesign.AddIn) can reach it without a compile-time reference to this class.
/// </summary>
[Export(typeof(PropertyPadViewModel))]
[Export("ToolPane", typeof(ToolPaneModel))]
[Shared]
internal sealed class PropertyPadViewModel : ToolPaneModel, IPropertyPadHost, IDisposable
{
    readonly PropertyContainer emptyContainer = new PropertyContainer(false);
    readonly ContentPresenter contentPresenter = new ContentPresenter();
    readonly Grid propertyGridContainer = new Grid();
    readonly XceedPropertyGrid propertyGrid = new XceedPropertyGrid();
    readonly PropertyPadKeys keys;

    PropertyContainer activeContainer;
    object currentReplacementContent;
    bool subscribed;

    public XceedPropertyGrid Grid {
        get {
            EnsureSubscribed();
            return propertyGrid;
        }
    }

    public PropertyContainer ActiveContainer {
        get {
            EnsureSubscribed();
            return activeContainer;
        }
    }

    public PropertyPadViewModel()
    {
        SetTitleFromResource("Pad.Properties.Title");
        ContentId = "PropertyPad";
        IsVisible = true; // Matches the legacy Pad's `defaultPosition = "Right"`.
        IsCloseable = true;
        PreferredDockSide = ICSharpCode.ILSpy.ViewModels.PreferredDockSide.Right;
        // Without a pixel DockSize the newly-docked right pane stays `1*` and AvalonDock's
        // OnFixChildrenDockLengths freezes it to the rendered star width on first layout - which
        // on the LibreWPF backend is the 25px DockMinWidth, collapsing the pad into a title-bar
        // sliver whose property grid renders nothing (measured: "Properties pad is empty" after
        // selecting a designed control). Same mechanism the ProjectBrowser/ErrorList/SearchResults
        // pads rely on to keep their docked size (see DockWorkspace.AfterInsertAnchorable).
        PreferredDockSize = 250;
        LegacyPadClass = typeof(PropertyPad).FullName;

        propertyGrid.IsCategorized = true;
        propertyGrid.ShowSearchBox = true;
        propertyGrid.PropertyChanged += (_, e) => {
            if (e.PropertyName == nameof(XceedPropertyGrid.ViewMode))
                UpdateFilterWatermark();
        };
        // The grid already sits inside the AvalonDock pane's own bordered ContentPanel
        // (AnchorablePaneControlStyle, src/Libraries/AvalonDock/.../Themes/generic.xaml) - its
        // own default 1px BorderThickness (Xceed's PropertyGrid style) just doubled that line.
        // Zeroing the instance property (not overriding the Style/Template) leaves the rest of
        // the default look intact.
        propertyGrid.BorderThickness = new Thickness(0);
        PropertyPadLook.Prepare(propertyGrid);
        keys = PropertyPadKeys.Attach(propertyGrid);
        UpdateFilterWatermark();
        LocalizeCategories();
        SD.ResourceService.LanguageChanged += (_, _) => {
            UpdateFilterWatermark();
            LocalizeCategories();
            LocalizeToolbarToolTips(propertyGrid);
        };
        // The Xceed PropertyGrid template hard-codes its four toolbar tooltips in English.
        // Keep the third-party template intact (including its theme resources) and replace just
        // those instantiated controls with OpenDevelop-localized strings once it is realized.
        propertyGrid.Loaded += OnPropertyGridLoaded;
        propertyGridContainer.Children.Add(propertyGrid);
        contentPresenter.Content = propertyGridContainer;
        Content = contentPresenter;

        // VS-style double-click on an Events row: the selected object (e.g. the WinForms
        // designer's remote component proxy) creates and binds the conventional handler.
        // Both the routed MouseDoubleClick and a manual press-timing check are wired because
        // LibreWPF's ClickCount/MouseDoubleClick delivery is not reliable across control types.
        propertyGrid.MouseDoubleClick += OnGridMouseDoubleClick;
        propertyGrid.PreviewMouseLeftButtonDown += OnGridPreviewMouseLeftButtonDown;
        propertyGrid.ContextMenuOpening += OnGridContextMenuOpening;
        propertyGrid.GotKeyboardFocus += (_, e) => PropertyPadNumberEditor.CommitWhenDone(e.NewFocus as DependencyObject);

        SD.Services.AddService(typeof(IPropertyPadHost), this);
    }

    void OnPropertyGridLoaded(object sender, RoutedEventArgs e)
    {
        LocalizeToolbarToolTips(propertyGrid);
        PropertyCategoryPanel.Attach(propertyGrid);
    }

    void UpdateFilterWatermark()
    {
        propertyGrid.FilterWatermark = propertyGrid.ViewMode == Xceed.Wpf.Toolkit.PropertyGrid.PropertyGridMode.Events
            ? ResourceService.GetString("PropertyPad.SearchEvents")
            : ResourceService.GetString("PropertyPad.SearchProperties");
    }

    /// <summary>The headers of the categories in the user's language, for every designer. The grid keeps, sorts and groups by the English
    /// names; only what a header shows changes, and a new template makes the headers there are show it again.</summary>
    void LocalizeCategories()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Converter = new CategoryText() });
        propertyGrid.CategoryGroupHeaderTemplate = new DataTemplate { VisualTree = text };
    }

    sealed class CategoryText : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => value is string category ? DesignerText.Category(category) : value;

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }

    static void LocalizeToolbarToolTips(DependencyObject element)
    {
        if (element is RadioButton button && button.ToolTip is string toolTip) {
            // The template's English text, kept for the next change of the language.
            if (button.Uid.Length == 0)
                button.Uid = toolTip;
            string resourceKey = button.Uid switch {
                "Categorized" => "PropertyPad.Toolbar.Categorized",
                "Alphabetical" => "PropertyPad.Toolbar.Alphabetical",
                "Properties" => "PropertyPad.Toolbar.Properties",
                "Events" => "PropertyPad.Toolbar.Events",
                _ => null
            };
            if (resourceKey != null)
                button.ToolTip = ResourceService.GetString(resourceKey);
        }

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            LocalizeToolbarToolTips(VisualTreeHelper.GetChild(element, i));
    }

    int lastEventsRowPressTime;
    string lastEventsRowPressed;
    Point lastEventsRowPressPosition;
    // Half of the rectangle that Windows allows by default for the second press is 2; a hand on a touchpad needs a little more.
    const double DoubleClickDistance = 4;

    void OnGridMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (BindEventFromRow(e.OriginalSource))
            e.Handled = true;
    }

    void OnGridPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // LibreWPF does not reliably populate ClickCount on MouseLeftButtonDown; detect the
        // double click manually by press timing (same pattern as the WinForms design surface).
        var pressTime = ICSharpCode.SharpDevelop.Designer.Surface.SystemDoubleClickTime.TimeOf(e.Timestamp);
        var pressed = EventAt(e.OriginalSource as DependencyObject)?.Descriptor.Name;
        var position = e.GetPosition(propertyGrid);
        var isDoubleClick = pressed != null && pressed == lastEventsRowPressed
            && ICSharpCode.SharpDevelop.Designer.Surface.SystemDoubleClickTime.Covers(lastEventsRowPressTime, pressTime)
            && Math.Abs(position.X - lastEventsRowPressPosition.X) <= DoubleClickDistance
            && Math.Abs(position.Y - lastEventsRowPressPosition.Y) <= DoubleClickDistance;
        lastEventsRowPressTime = pressTime;
        // A third press does not make a second double click.
        lastEventsRowPressed = isDoubleClick ? null : pressed;
        lastEventsRowPressPosition = position;
        if (!isDoubleClick)
            return;
        if (BindEventFromRow(e.OriginalSource))
            e.Handled = true;
    }

    /// <summary>The menu of a row, on its name: a text box in the row has the usual menu of its own.</summary>
    void OnGridContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (CreateRowMenu(PropertyAt(e.OriginalSource as DependencyObject)) is not { } menu)
            return;
        menu.PlacementTarget = propertyGrid;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>The property of the row that contains an element; null in a text box, which has the usual menu of its own.</summary>
    internal static string PropertyAt(DependencyObject hit)
    {
        for (; hit != null; hit = ParentOf(hit)) {
            if (hit is TextBoxBase)
                return null;
            // The data context of the row itself, which is what its name inherits, is not the row.
            if ((hit as Xceed.Wpf.Toolkit.PropertyGrid.PropertyItem ?? (hit as FrameworkElement)?.DataContext as Xceed.Wpf.Toolkit.PropertyGrid.PropertyItem) is { } item)
                return item.PropertyDescriptor?.Name;
        }
        return null;
    }

    /// <summary>The parent of what a mouse event names as its source. A press on text can name a Run, which is not a Visual.</summary>
    static DependencyObject ParentOf(DependencyObject hit) => hit is Visual ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit);

    /// <summary>The event of the row that contains an element, or null.</summary>
    static Xceed.Wpf.Toolkit.PropertyGrid.EventItem EventAt(DependencyObject hit)
    {
        for (; hit != null; hit = ParentOf(hit)) {
            // Two presses on the button that lists the methods are no double click on the event.
            if (hit is EventHandlersButton)
                return null;
            if (((hit as FrameworkElement)?.DataContext ?? (hit as FrameworkContentElement)?.DataContext) is Xceed.Wpf.Toolkit.PropertyGrid.EventItem viaDataContext)
                return viaDataContext;
            if ((hit as ContentPresenter)?.Content is Xceed.Wpf.Toolkit.PropertyGrid.EventItem content)
                return content;
        }
        return null;
    }

    /// <summary>The commands that the shown object has for one property, or null when it has none.</summary>
    internal ContextMenu CreateRowMenu(string propertyName)
    {
        if (string.IsNullOrEmpty(propertyName) || Grid.SelectedObject is not IPropertyRowCommands source
            || source.GetPropertyCommands(propertyName) is not { Count: > 0 } commands)
            return null;
        var menu = new ContextMenu();
        foreach (var command in commands) {
            var entry = new MenuItem { Header = command.Text };
            entry.Click += (_, _) => command.Execute();
            menu.Items.Add(entry);
        }
        return menu;
    }

    bool BindEventFromRow(object originalSource)
        => EventAt(originalSource as DependencyObject) is { } item && BindEventItem(item);

    bool BindEventItem(Xceed.Wpf.Toolkit.PropertyGrid.EventItem eventItem)
    {
        if (propertyGrid.SelectedObject is IEventBindingHost bindable) {
            ICSharpCode.Core.LoggingService.Debug("[PropertyGrid] double-click on event '" + eventItem.Descriptor.Name + "' -> BindEvent");
            bindable.BindEvent(eventItem.Descriptor.Name);
            return true;
        }
        ICSharpCode.Core.LoggingService.Debug("[PropertyGrid] double-click on '" + eventItem.Descriptor.Name + "' but SelectedObject is not IEventBindingHost");
        return false;
    }

    /// <summary>
    /// Real on-screen bounds of an Events-view row, computed via the row element's own
    /// PointToScreen - the same trusted coordinate source the toolbox query actions use.
    /// DevFlow's generic UI-tree walk reports stale/offset bounds for this virtualized Xceed
    /// grid (measured: clicks aimed at its coordinates landed one-to-three rows off), so
    /// synthetic-pointer tests must aim with this instead. Returns null when the named event
    /// isn't realized in the visual tree (scrolled out of view).
    /// </summary>
    public (double X, double Y, double Width, double Height)? QueryEventRowScreenBounds(string eventName)
    {
        var row = FindEventRowElement(propertyGrid, eventName);
        if (row == null)
            return null;
        // By category the row can be below the end of the pad.
        row.BringIntoView();
        propertyGrid.UpdateLayout();
        var topLeft = row.PointToScreen(new Point(0, 0));
        return (topLeft.X, topLeft.Y, row.ActualWidth, row.ActualHeight);
    }

    internal static FrameworkElement? FindEventRowElement(DependencyObject root, string eventName)
    {
        int children = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < children; i++) {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element
                && element.DataContext is Xceed.Wpf.Toolkit.PropertyGrid.EventItem viaDataContext
                && viaDataContext.Descriptor.Name == eventName)
                return element;
            var nested = FindEventRowElement(child, eventName);
            if (nested != null)
                return nested;
        }
        return null;
    }


    /// <summary>
    /// Subscribes to <c>SD.Workbench</c> events on first real use rather than in the constructor -
    /// same early-startup hazard already found and fixed for <see cref="OutlineViewModel"/> et al.
    /// Called from every externally-reachable entry point (<see cref="Grid"/>,
    /// <see cref="ActiveContainer"/>, <see cref="UpdateSelectedObjectIfActive"/>, <see cref="Show"/>),    /// not just <c>Show()</c> - unlike <c>Outline</c>/<c>DefinitionView</c>, this pad defaults
    /// *visible*, so nothing ever calls <c>Show()</c> on it in the ordinary MEF-path case (only
    /// activating a pane the user never touches calls that); the pad still needs to react to
    /// selection changes from the moment anything - e.g. <see cref="PropertyContainer"/> setting
    /// <c>SelectedObject</c> - actually touches it (measured live: without this, the WPF Designer's
    /// selection never reached the Properties pad's grid at all, since the subscription that keeps
    /// them in sync had simply never happened).
    /// </summary>
    internal void EnsureSubscribed()
    {
        if (subscribed || SD.Services.GetService(typeof(IWorkbench)) == null)
            return;
        subscribed = true;
        MessageBus<WorkbenchContextChangedEventArgs>.Subscribers += WorkbenchActiveContentChanged;
        WorkbenchActiveContentChanged(null, null);
    }

    public override void Show()
    {
        EnsureSubscribed();
        base.Show();
    }

    public void UpdateSelectedObjectIfActive(PropertyContainer container)
    {
        EnsureSubscribed();
        if (activeContainer != container)
            return;
        var shown = container.SelectedObjects != null ? DesignerMultiPropertyAdapter.ForSelection(container.SelectedObjects) : container.SelectedObject;
        if (ReferenceEquals(propertyGrid.SelectedObject, shown))
            return;
        PropertyPadRefusal.Clear();
        keys.Show(() => propertyGrid.SelectedObject = shown);
    }

    void UpdateReplacementContent(PropertyContainer container)
    {
        if (activeContainer != container)
            return;
        var replacement = container.PropertyGridReplacementContent;
        if (currentReplacementContent != replacement) {
            currentReplacementContent = replacement;
            contentPresenter.Content = replacement ?? propertyGridContainer;
        }
    }

    void SetActiveContainer(PropertyContainer pc)
    {
        if (activeContainer == pc)
            return;
        activeContainer = pc ?? emptyContainer;
        // What was searched in one document often matches nothing in the next, whose pad would look empty.
        propertyGrid.Filter = "";
        UpdateSelectedObjectIfActive(activeContainer);
        UpdateReplacementContent(activeContainer);
    }

    void WorkbenchActiveContentChanged(object sender, EventArgs e)
    {
        var context = e as WorkbenchContextChangedEventArgs;
        var activeDockContent = context?.ActiveDockContent ?? SD.Workbench.ActiveDockContent;
        var activeViewOrPad = context?.ActiveContent ?? SD.Workbench.ActiveContent;

        var view = activeDockContent as IViewContent
            ?? context?.ActiveViewContent
            ?? SD.Workbench.ActiveViewContent;
        var c = Choose(activeDockContent, view, activeViewOrPad, ref ownerPad);
        SetActiveContainer(c?.PropertyContainer);
    }

    /// <summary>The pad whose properties are shown; null while they are those of a document.</summary>
    IHasPropertyContainer ownerPad;

    /// <summary>
    /// Whose properties the pad shows next. A tool pane with properties of its own (Project Browser, for example) owns the pad
    /// until a document or another such pane has the focus: one without them (Properties itself, Output, Task List) changes nothing.
    /// The properties of a document are looked up each time, never remembered, so those of a closed one go.
    /// A document's source pane does not own the pad: for a side-by-side document its secondary designer owns the selected design
    /// object even while the source pane receives keyboard input.
    /// </summary>
    static IHasPropertyContainer Choose(object activeDockContent, IViewContent view, object activeViewOrPad, ref IHasPropertyContainer ownerPad)
    {
        // The dock names a document by its window.
        ownerPad = activeDockContent is IViewContent or IWorkbenchWindow ? null : activeDockContent as IHasPropertyContainer ?? ownerPad;
        return ownerPad
            ?? DocumentPropertyContainer(view)
            ?? activeViewOrPad as IHasPropertyContainer
            ?? (activeViewOrPad as IServiceProvider)?.GetService<IHasPropertyContainer>();
    }

    /// <summary>
    /// Display bindings append a visual designer after the primary source view. The designer's
    /// container is the document-level property authority in split mode; code focus must not
    /// clear a selected design object's properties. Source-only documents retain their own host.
    /// </summary>
    static IHasPropertyContainer DocumentPropertyContainer(IViewContent view)
    {
        if (view == null)
            return null;

        // When the designer tab itself is active, it owns the selected design object.  The
        // fallback sibling scan below is for a source tab: it keeps the designer's selection
        // visible while source text has keyboard focus.  Treating both cases alike selected the
        // source tab's empty container whenever the designer was active.  Only an outline content
        // host is a design surface; a document tab that merely implements IHasPropertyContainer
        // (the EDM designer, settings) is never a stand-in for a design selection.
        if (view is IOutlineContentHost && view is IHasPropertyContainer activeDesigner)
            return activeDesigner;

        var views = view.WorkbenchWindow?.ViewContents;
        if (views != null && views.Count > 1)
        {
            // ViewContents is not a stable "source first, designer second" contract.  A
            // source/design activation round trip can reorder it, which made index 0 the WPF
            // designer and caused this old index-1 scan to select the source's empty container.
            // Inspect every sibling and skip the currently active source view; the remaining
            // designer container is document-owned regardless of tab/focus order.
            foreach (var candidate in views)
            {
                if (!ReferenceEquals(candidate, view) && candidate is IOutlineContentHost && candidate is IHasPropertyContainer designerContainer)
                    return designerContainer;
            }
        }

        return view as IHasPropertyContainer
            ?? view.GetService(typeof(IHasPropertyContainer)) as IHasPropertyContainer;
    }

    public void Dispose()
    {
        if (!subscribed)
            return;
        MessageBus<WorkbenchContextChangedEventArgs>.Subscribers -= WorkbenchActiveContentChanged;
    }
}
