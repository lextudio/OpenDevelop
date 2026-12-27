#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Controls;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>Makes the context menus, which depend on what was clicked.</summary>
static class Menus
{
    public static void Fill(ContextMenu menu, List<Control> items, ContextMenuEventArgs e)
    {
        menu.Items.Clear();
        foreach (var item in items)
            menu.Items.Add(item);
        // An empty menu would show as a dot.
        e.Handled = items.Count == 0;
    }

    /// <param name="icon">A name in the IDE's image library.</param>
    public static MenuItem Item(string text, Func<Task> run, string? icon = null) => Item(text, () => RepositorySession.Current.Guard(run), icon);

    public static MenuItem Item(string text, Action run, string? icon = null)
    {
        var item = new MenuItem { Header = Escape(text) };
        if (icon != null)
            item.Icon = new Image { Source = PresentationResourceService.GetImageSource("KnownMonikers." + icon), Width = 16, Height = 16 };
        item.Click += (_, _) => run();
        return item;
    }

    public static MenuItem Submenu(string text, List<Control> items)
    {
        var item = new MenuItem { Header = Escape(text) };
        foreach (var child in items)
            item.Items.Add(child);
        return item;
    }

    /// <summary>A single underscore would mark an access key.</summary>
    static string Escape(string text) => text.Replace("_", "__", StringComparison.Ordinal);

    public static MenuItem CopyItem(string text, string value) => Item(text, () => { SD.Clipboard.SetText(value); }, "Copy");
}
