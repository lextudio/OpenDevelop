using System;
using System.Globalization;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Data;
using AvalonDock.Properties;

namespace ICSharpCode.SharpDevelop.Workbench;

/// <summary>
/// The texts of AvalonDock's own menus. It has one menu for all pads and one for all documents, whose texts are read when the
/// menu is made, so a change of the UI language would only show after a restart.
/// </summary>
static class DockMenuTexts
{
    /// <summary>What AvalonDock reads from now on is in the UI language of the IDE, whatever culture the thread has.</summary>
    public static void UseLanguage() => Resources.Culture = CultureInfo.DefaultThreadCurrentUICulture ?? CultureInfo.CurrentUICulture;

    /// <param name="menu">The menu; null if it is not made yet.</param>
    /// <param name="kind">How the names of its texts begin: "Document" or "Anchorable".</param>
    public static void Update(ContextMenu menu, string kind)
    {
        if (menu == null)
            return;
        bool pinSeen = false;
        foreach (var item in menu.Items.OfType<MenuItem>()) {
            // The IDE's own items in the menu have no binding here.
            string command = BindingOperations.GetBinding(item, MenuItem.CommandProperty)?.Path?.Path;
            if (command == null || !command.EndsWith("Command", StringComparison.Ordinal))
                continue;
            string name = command[..^"Command".Length];
            if (name == "KeepOpen") {
                name = "KeepTabOpen";
            } else if (name == "TogglePin") {
                // Two items, of which one shows: first the one that pins.
                name = pinSeen ? "UnpinTab" : "PinTab";
                pinSeen = true;
            }
            if ((Text(kind + "_" + name) ?? Text("Document_" + name)) is { } text)
                item.Header = text;
        }
    }

    static string Text(string name) => Resources.ResourceManager.GetString(name, Resources.Culture);
}
