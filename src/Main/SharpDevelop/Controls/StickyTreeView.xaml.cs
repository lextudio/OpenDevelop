#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop.Controls;

/// <summary>
/// A hierarchical tree with ancestor rows pinned at the top of its real scrolling viewport.
/// Consumers provide their normal tree item template and a template for the duplicate pinned row.
/// </summary>
internal partial class StickyTreeView : UserControl
{
    private sealed record StickyHeaderRow(object Item, Thickness Indent, double Height);
    internal sealed record StickyRowLayout(string Name, Rect RealHeader, Rect Overlay);
    internal sealed record StickyLayoutSnapshot(Rect Viewport, Rect OverlayPanel, double VerticalOffset,
        IReadOnlyList<StickyRowLayout> Rows);

    private readonly List<StickyHeaderRow> stickyHeaderRows = new();
    private ScrollViewer? scrollViewer;
    private double lastScrollOffset = double.NaN;

    public StickyTreeView()
    {
        InitializeComponent();
        tree.Loaded += TreeOnLoaded;
        tree.AddHandler(RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler(TreeOnRequestBringIntoView), handledEventsToo: true);
        // Who scrolls or clicks meanwhile is not taken back to the row.
        PreviewMouseWheel += (_, _) => rowToReveal = null;
        PreviewMouseDown += (_, _) => rowToReveal = null;
        AddHandler(KeyDownEvent, new KeyEventHandler((_, e) => InPlaceNameEditor.ReleaseKey(e)), handledEventsToo: true);
    }

    public TreeView Tree => tree;

    public IEnumerable? ItemsSource {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(StickyTreeView),
        new PropertyMetadata(null, (d, _) => ((StickyTreeView)d).tree.ItemsSource = ((StickyTreeView)d).ItemsSource));

    public DataTemplate? ItemTemplate {
        get => (DataTemplate?)GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }
    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
        nameof(ItemTemplate), typeof(DataTemplate), typeof(StickyTreeView),
        new PropertyMetadata(null, (d, _) => ((StickyTreeView)d).tree.ItemTemplate = ((StickyTreeView)d).ItemTemplate));

    public Style? ItemContainerStyle {
        get => (Style?)GetValue(ItemContainerStyleProperty);
        set => SetValue(ItemContainerStyleProperty, value);
    }
    public static readonly DependencyProperty ItemContainerStyleProperty = DependencyProperty.Register(
        nameof(ItemContainerStyle), typeof(Style), typeof(StickyTreeView),
        new PropertyMetadata(null, (d, _) => ((StickyTreeView)d).tree.ItemContainerStyle = ((StickyTreeView)d).ItemContainerStyle));

    public DataTemplate? StickyHeaderTemplate {
        get => (DataTemplate?)GetValue(StickyHeaderTemplateProperty);
        set => SetValue(StickyHeaderTemplateProperty, value);
    }
    public static readonly DependencyProperty StickyHeaderTemplateProperty = DependencyProperty.Register(
        nameof(StickyHeaderTemplate), typeof(DataTemplate), typeof(StickyTreeView),
        new PropertyMetadata(null, (_, _) => { }));

    /// <summary>The style of the Border around a pinned row, whose DataContext is the row's item.</summary>
    public Style? StickyRowStyle { get; set; }

    /// <summary>The outermost items keep their pinned rows; what is deeper scrolls away as usual.</summary>
    public int MaxStickyRows { get; set; } = 5;

    /// <summary>Returns true for expanded container items eligible to be represented by a sticky row.</summary>
    public Func<object, bool>? StickyItemPredicate { get; set; }

    /// <summary>Expands an item and all below it without the rows. False when the item leaves that to the tree, which makes every row and scrolls to it:
    /// slow with many rows, and still going on when the row should be in view again.</summary>
    public Func<object, bool>? ExpandAllBelow { get; set; }

    /// <summary>Raised after the overlay is rebuilt; useful for consumers that map a pinned row back to data.</summary>
    public event EventHandler<object>? StickyRowClicked;

    private void TreeOnLoaded(object sender, RoutedEventArgs e)
    {
        if (!EnsureScrollViewer())
            tree.LayoutUpdated += TreeOnLayoutUpdatedUntilScrollViewerFound;
    }

    private void TreeOnLayoutUpdatedUntilScrollViewerFound(object? sender, EventArgs e)
    {
        if (EnsureScrollViewer())
            tree.LayoutUpdated -= TreeOnLayoutUpdatedUntilScrollViewerFound;
    }

    private bool EnsureScrollViewer()
    {
        if (scrollViewer != null)
            return true;
        tree.ApplyTemplate();
        scrollViewer = FindDescendant<ScrollViewer>(tree);
        if (scrollViewer == null)
            return false;
        scrollViewer.ScrollChanged += (_, _) => ScheduleUpdateStickyHeaders();
        // Before the TreeView, which is above it.
        scrollViewer.KeyDown += (_, e) => {
            if (e.Key == Key.PageUp && (Keyboard.Modifiers & ~ModifierKeys.Shift) == 0 && FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject) is TreeViewItem row)
                e.Handled = PageUp(row);
            else if (e.Key == Key.Multiply && (Keyboard.Modifiers & ModifierKeys.Control) == 0 && FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject) is TreeViewItem { IsSelected: true } expanded) {
                ExpandAll(expanded);
                e.Handled = true;
            }
        };
        ScheduleUpdateStickyHeaders();
        return true;
    }

    private void ScheduleUpdateStickyHeaders()
        => Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(UpdateStickyHeaders));

    private void UpdateStickyHeaders()
    {
        if (scrollViewer == null)
            return;

        var pinned = new List<StickyHeaderRow>();
        // header coordinates below are relative to scrollViewer, whose viewport starts at 0 in
        // that coordinate space.  ViewportTop() is only for placing the sibling overlay in this
        // control's coordinate space.
        CollectPinnedRows(tree, pinned, 0);
        LeaveScrollBarFree();

        var offsetChanged = Math.Abs(scrollViewer.VerticalOffset - lastScrollOffset) > 0.01;
        if (!offsetChanged && SameRows(pinned))
            return;

        lastScrollOffset = scrollViewer.VerticalOffset;
        stickyHeaderRows.Clear();
        stickyHeaderRows.AddRange(pinned);
        stickyHeaders.Items.Clear();

        foreach (var row in pinned) {
            var presenter = new ContentPresenter {
                Margin = row.Indent,
                Content = row.Item,
                ContentTemplate = StickyHeaderTemplate,
            };
            var border = new Border { Child = presenter, DataContext = row.Item };
            if (StickyRowStyle != null)
                border.Style = StickyRowStyle;
            else
                border.Background = Brushes.Transparent;
            border.MouseLeftButtonDown += (_, e) => {
                // As in the tree. Only an expanded item has a pinned row.
                if (e.ClickCount == 2 && ContainerOf(row.Item) is TreeViewItem container)
                    container.IsExpanded = false;
                else
                    StickyRowClicked?.Invoke(this, row.Item);
            };
            stickyHeaders.Items.Add(border);
        }

        // The overlay and TreeView share this Grid cell.  Do not use the ScrollViewer's content
        // translation as a Grid margin: some templates report an internal horizontal inset here,
        // and applying it again shifted the pinned rows by 10 DIP.  The row indent is already
        // measured relative to the TreeView, so the sibling layer must retain that same origin.
        stickyHeaderPanel.Visibility = pinned.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The pinned rows end where the scroll bar begins, or its upper end could not be used.</summary>
    private void LeaveScrollBarFree()
    {
        var bar = scrollViewer!.ComputedVerticalScrollBarVisibility == Visibility.Visible
            ? scrollViewer.Template?.FindName("PART_VerticalScrollBar", scrollViewer) as FrameworkElement : null;
        stickyHeaderPanel.Margin = new Thickness(0, 0, bar == null ? 0 : Math.Max(0, ActualWidth - bar.TranslatePoint(default, this).X), 0);
    }

    private IReadOnlyList<object>? rowToReveal;

    // The keyboard, a new name or a command brings a row to the top of the viewport, where the pinned rows cover it.
    private void TreeOnRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (FindAncestor<TreeViewItem>(e.TargetObject) is not TreeViewItem row)
            return;
        var isScheduled = rowToReveal != null;
        rowToReveal = AncestorsOf(row).Append(row).Select(item => item.DataContext).ToArray();
        if (!isScheduled)
            ScheduleReveal(8, DispatcherPriority.Loaded);
    }

    // After the layout that follows the scrolling. The panel only assumes the height of rows that were never in view, and corrects it
    // when it is idle, which moves the row away again. So the place counts when it is still right then.
    private void ScheduleReveal(int attempts, DispatcherPriority priority)
        => Dispatcher.BeginInvoke(priority, new Action(() => {
            var path = rowToReveal;
            rowToReveal = null;
            if (path == null || !Reveal(path) && priority == DispatcherPriority.ContextIdle || attempts == 1)
                return;
            rowToReveal = path;
            ScheduleReveal(attempts - 1, priority == DispatcherPriority.Loaded ? DispatcherPriority.ContextIdle : DispatcherPriority.Loaded);
        }));

    /// <summary>The rows above a row that contain it, the outermost first.</summary>
    private static IEnumerable<TreeViewItem> AncestorsOf(TreeViewItem row)
    {
        var ancestors = new Stack<TreeViewItem>();
        for (var parent = ItemsControl.ItemsControlFromItemContainer(row) as TreeViewItem; parent != null; parent = ItemsControl.ItemsControlFromItemContainer(parent) as TreeViewItem)
            ancestors.Push(parent);
        return ancestors;
    }

    /// <summary>Scrolls a row that is below the pinned ones to the place under those of its own ancestors, and one out of view into it.
    /// False when it did not have to move.</summary>
    private bool Reveal(IReadOnlyList<object> path)
    {
        if (!EnsureScrollViewer() || MakeRow(path) is not TreeViewItem row || GetHeaderElement(row) is not FrameworkElement header || !scrollViewer!.IsAncestorOf(header))
            return false;
        UpdateStickyHeaders();
        var top = header.TranslatePoint(default, scrollViewer).Y;
        var covered = stickyHeaderRows.Sum(pinned => pinned.Height);
        var isCovered = top < covered - 0.5 || stickyHeaderRows.Any(pinned => ReferenceEquals(pinned.Item, row.DataContext));
        var isBelow = top + header.ActualHeight > scrollViewer.ViewportHeight + 0.5;
        if (!isCovered && !isBelow)
            return false;

        // Nothing below an item that is not pinned is pinned either.
        var distance = !isCovered ? top + header.ActualHeight - scrollViewer.ViewportHeight : top - AncestorsOf(row).TakeWhile(ancestor => StickyItemPredicate?.Invoke(ancestor.DataContext) == true).Take(MaxStickyRows)
            .Sum(ancestor => GetHeaderElement(ancestor)?.ActualHeight ?? 0);
        // At the end of the tree the row cannot go up to that place, but down below what covers it.
        if (isCovered && distance > 0 && scrollViewer.VerticalOffset + distance > scrollViewer.ScrollableHeight)
            distance = top - covered;
        if (Math.Abs(distance) <= 0.5)
            return false;
        scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset + distance);
        return true;
    }

    /// <summary>The row that an element belongs to, a pinned one or one of the tree. The item is its DataContext.</summary>
    public FrameworkElement? RowOf(DependencyObject? element)
    {
        for (; element != null; element = VisualTreeHelper.GetParent(element)) {
            if (element is TreeViewItem || element is Border && stickyHeaders.Items.Contains(element))
                return (FrameworkElement)element;
        }
        return null;
    }

    /// <summary>Expands a row and all below it, as the TreeView does for "*", and keeps the row in view.</summary>
    internal void ExpandAll(TreeViewItem row)
    {
        var path = AncestorsOf(row).Append(row).Select(item => item.DataContext).ToArray();
        if (ExpandAllBelow?.Invoke(row.DataContext) != true)
            row.ExpandSubtree();
        var isScheduled = rowToReveal != null;
        rowToReveal = path;
        if (!isScheduled)
            ScheduleReveal(8, DispatcherPriority.Loaded);
    }

    /// <summary>Page Up below pinned rows. The TreeView goes to the first row of the viewport, which they cover, so it would only move by their
    /// height. As it does, this goes to the first free row, and from there one page up. False when the TreeView can do it.</summary>
    internal bool PageUp(TreeViewItem current)
    {
        if (!EnsureScrollViewer() || GetHeaderElement(current) is not FrameworkElement header || !scrollViewer!.IsAncestorOf(header))
            return false;
        UpdateStickyHeaders();
        if (stickyHeaderRows.Count == 0)
            return false;
        var item = current.DataContext; // the scrolling can give its row to another one
        var top = header.TranslatePoint(default, scrollViewer).Y;
        if (top < Covered() + 2.5 * header.ActualHeight) {
            // It is the first free row, or the second one when the panel has corrected its heights by a row since the last page.
            // It becomes the last one in view.
            scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset + top + header.ActualHeight - scrollViewer.ViewportHeight);
            tree.UpdateLayout();
            UpdateStickyHeaders();
        }
        if (FirstFree(tree) is not TreeViewItem row || ReferenceEquals(row.DataContext, item))
            return false;
        row.Focus();
        row.IsSelected = true;
        row.BringIntoView();
        return true;

        double Covered() => stickyHeaderRows.Sum(pinned => pinned.Height);

        TreeViewItem? FirstFree(ItemsControl parent)
        {
            foreach (var child in parent.Items) {
                if (parent.ItemContainerGenerator.ContainerFromItem(child) is not TreeViewItem row || GetHeaderElement(row) is not FrameworkElement rowHeader)
                    continue;
                if (rowHeader.TranslatePoint(default, scrollViewer).Y >= Covered() - 0.5)
                    return row;
                if (row.IsExpanded && FirstFree(row) is TreeViewItem below)
                    return below;
            }
            return null;
        }
    }

    /// <summary>The row whose free part, left or right of what it shows, is at a point of the tree. Null when the element there belongs to a row
    /// or a scroll bar, and below the last row.</summary>
    public TreeViewItem? RowBeside(DependencyObject? element, Point point)
    {
        return RowOf(element) == null && FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(element) == null ? RowAt(tree) : null;

        TreeViewItem? RowAt(ItemsControl parent)
        {
            foreach (var item in parent.Items) {
                if (parent.ItemContainerGenerator.ContainerFromItem(item) is not TreeViewItem row || GetHeaderElement(row) is not FrameworkElement header)
                    continue;
                var top = row.TranslatePoint(default, tree).Y;
                if (point.Y < top || point.Y >= top + row.ActualHeight)
                    continue;
                return point.Y < header.TranslatePoint(new Point(0, header.ActualHeight), tree).Y ? row : RowAt(row);
            }
            return null;
        }
    }

    private void CollectPinnedRows(ItemsControl parent, List<StickyHeaderRow> pinned, double coverThreshold)
    {
        if (scrollViewer == null || pinned.Count >= MaxStickyRows)
            return;
        foreach (var item in parent.Items) {
            if (parent.ItemContainerGenerator.ContainerFromItem(item) is not TreeViewItem container
                || GetHeaderElement(container) is not FrameworkElement header)
                continue;

            var headerBottom = header.TranslatePoint(new Point(0, header.ActualHeight), scrollViewer).Y;
            if (headerBottom > coverThreshold)
                return;

            var itemBottom = container.TranslatePoint(new Point(0, container.ActualHeight), scrollViewer).Y;
            if (itemBottom <= coverThreshold || !container.IsExpanded)
                continue;

            if (StickyItemPredicate?.Invoke(item) == true) {
                var indent = header.TranslatePoint(default, tree).X;
                pinned.Add(new StickyHeaderRow(item, new Thickness(indent, 0, 0, 0), header.ActualHeight));
                CollectPinnedRows(container, pinned, coverThreshold + header.ActualHeight);
            }
            return;
        }
    }

    internal StickyLayoutSnapshot GetLayoutSnapshot()
    {
        EnsureScrollViewer();
        var viewport = scrollViewer == null ? Rect.Empty : new Rect(ViewportLeft(), ViewportTop(), scrollViewer.ViewportWidth, scrollViewer.ViewportHeight);
        var panelOrigin = stickyHeaderPanel.TranslatePoint(default, this);
        var rows = stickyHeaders.Items.OfType<Border>().Select((border, index) => {
            // The Border deliberately spans the whole overlay for hit testing.  The visible row
            // itself is its indented ContentPresenter, which is the geometry callers must
            // compare with the TreeView header.
            var overlay = (FrameworkElement)border.Child;
            var overlayOrigin = overlay.TranslatePoint(default, this);
            var item = stickyHeaderRows[index].Item;
            var real = FindContainer(tree, item) is TreeViewItem container && GetHeaderElement(container) is FrameworkElement header
                ? RectFrom(header, this) : Rect.Empty;
            return new StickyRowLayout(item.ToString() ?? string.Empty, real, new Rect(overlayOrigin, overlay.RenderSize));
        }).ToArray();
        return new StickyLayoutSnapshot(viewport, new Rect(panelOrigin, stickyHeaderPanel.RenderSize), scrollViewer?.VerticalOffset ?? 0, rows);
    }

    public void ScrollToVerticalOffset(double offset)
    {
        if (EnsureScrollViewer())
            scrollViewer!.ScrollToVerticalOffset(offset);
    }

    public void SelectAndBringIntoView(object item)
    {
        if (ContainerOf(item) is not TreeViewItem container)
            return;
        container.BringIntoView();
        container.IsSelected = true;
    }

    /// <summary>Selects the last item of a path from a root item down, also when its row is out of view: rows are only made for what is seen.</summary>
    public void SelectAndBringIntoView(IReadOnlyList<object> path)
    {
        if (MakeRow(path) is TreeViewItem row) {
            row.BringIntoView();
            row.IsSelected = true;
        }
    }

    /// <summary>Scrolls the row of the last item of a path into view at once and returns it, for what opens beside the row.</summary>
    public TreeViewItem? ShowRow(IReadOnlyList<object> path)
    {
        // The panel corrects its heights when new rows are laid out, which can move the row away again.
        for (var attempt = 0; attempt < 3 && Reveal(path); attempt++)
            tree.UpdateLayout();
        return MakeRow(path);
    }

    /// <summary>The row of the last item of a path; the tree scrolls to it when it has none yet. Rows made on the way can move the others
    /// away, so it takes up to three attempts.</summary>
    private TreeViewItem? MakeRow(IReadOnlyList<object> path)
    {
        for (var attempt = 0; attempt < 3; attempt++) {
            if (TryMakeRow(path) is TreeViewItem row)
                return row;
        }
        return null;
    }

    private TreeViewItem? TryMakeRow(IReadOnlyList<object> path)
    {
        ItemsControl parent = tree;
        foreach (var item in path) {
            parent.UpdateLayout();
            if (parent.ItemContainerGenerator.ContainerFromItem(item) == null && parent.Items.IndexOf(item) is >= 0 and var index) {
                FindDescendant<VirtualizingPanel>(parent)?.BringIndexIntoViewPublic(index);
                parent.UpdateLayout();
            }
            if (parent.ItemContainerGenerator.ContainerFromItem(item) is not TreeViewItem container)
                return null;
            parent = container;
        }
        return parent as TreeViewItem;
    }

    /// <summary>The row of an item; null while it is scrolled out of view.</summary>
    public TreeViewItem? ContainerOf(object item) => FindContainer(tree, item);

    /// <summary>The row itself, without the rows below its node.</summary>
    public static FrameworkElement HeaderOf(TreeViewItem item) => GetHeaderElement(item) ?? item;

    private void StickyHeadersOnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (scrollViewer == null)
            return;
        // The tree scrolls as far as it does for a wheel over its own rows.
        scrollViewer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        e.Handled = true;
    }

    private static FrameworkElement? GetHeaderElement(TreeViewItem item)
        => item.Template?.FindName("PART_Header", item) as FrameworkElement;

    private static TreeViewItem? FindContainer(ItemsControl parent, object item)
    {
        foreach (var candidate in parent.Items) {
            if (parent.ItemContainerGenerator.ContainerFromItem(candidate) is not TreeViewItem container)
                continue;
            if (ReferenceEquals(candidate, item))
                return container;
            if (FindContainer(container, item) is TreeViewItem found)
                return found;
        }
        return null;
    }

    private double ViewportTop() => scrollViewer?.TranslatePoint(default, this).Y ?? 0;
    private double ViewportLeft() => scrollViewer?.TranslatePoint(default, this).X ?? 0;
    private static Rect RectFrom(FrameworkElement element, UIElement relativeTo) => new(element.TranslatePoint(default, relativeTo), element.RenderSize);

    private bool SameRows(IReadOnlyList<StickyHeaderRow> candidate)
        => candidate.Count == stickyHeaderRows.Count && candidate.SequenceEqual(stickyHeaderRows);

    internal static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current != null) {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T result)
            return result;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
            if (FindDescendant<T>(VisualTreeHelper.GetChild(root, i)) is T found)
                return found;
        }
        return null;
    }
}
