using System.Collections;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AvalonDock;

namespace ICSharpCode.SharpDevelop.Workbench;

/// <summary>The menu of a document's tab: one of AvalonDock, for all tabs, which the IDE's own commands join while it opens.</summary>
static class DocumentTabMenu
{
    static readonly object OwnItem = new object();

    /// <summary>The commands of AvalonDock that the IDE's menu has too.</summary>
    static readonly string[] Doubled = ["CloseCommand", "CloseAllCommand", "CloseAllButThisCommand"];

    /// <summary>
    /// Calls <paramref name="opened"/> each time the menu opens. Each theme brings a menu of its own, and the first one is only there
    /// when the style is applied, so the handler moves to whichever menu the docking manager has.
    /// </summary>
    public static void WhenOpened(DockingManager manager, RoutedEventHandler opened)
    {
        ContextMenu current = null;
        void Follow()
        {
            if (ReferenceEquals(current, manager.DocumentContextMenu))
                return;
            if (current != null)
                current.Opened -= opened;
            current = manager.DocumentContextMenu;
            if (current != null)
                current.Opened += opened;
        }
        DependencyPropertyDescriptor.FromProperty(DockingManager.DocumentContextMenuProperty, typeof(DockingManager)).AddValueChanged(manager, (_, _) => Follow());
        Follow();
    }

    /// <summary>Puts the IDE's items for the tab above those of AvalonDock, in place of the ones for the tab before.</summary>
    public static void Join(ContextMenu menu, IList items)
    {
        foreach (var item in menu.Items.OfType<FrameworkElement>().Where(item => ReferenceEquals(item.Tag, OwnItem)).ToList())
            menu.Items.Remove(item);
        if (items == null || items.Count == 0)
            return;

        foreach (var item in menu.Items.OfType<MenuItem>()) {
            if (Doubled.Contains(BindingOperations.GetBinding(item, MenuItem.CommandProperty)?.Path?.Path))
                item.Visibility = Visibility.Collapsed;
        }
        int index = 0;
        foreach (var item in items) {
            if (item is FrameworkElement element)
                element.Tag = OwnItem;
            menu.Items.Insert(index++, item);
        }
        menu.Items.Insert(index, new Separator { Tag = OwnItem });
    }
}
