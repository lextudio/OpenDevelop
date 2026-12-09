using System;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Gui;

public class ShowOutputFromComboBox : ComboBox
{
    // Resolved via the already-registered IOutputPadHost service, not
    // OpenDevelopMefHost.ExportProvider.GetExportedValue<CompilerMessageViewViewModel>(): this
    // toolbar is built *inside* CompilerMessageViewViewModel's own constructor
    // (ToolBarService.CreateToolBar), so resolving the plain-type MEF contract here - a different
    // contract than the "ToolPane" one DockWorkspace.ToolPanes already constructed this instance
    // under - built a second, distinct instance whose constructor then crashed on its own
    // SD.Services.AddService(typeof(IOutputPad), ...) call ("duplicate key", confirmed live).
    // IOutputPadHost, already registered by the one real instance's constructor before the
    // toolbar is built, exposes everything these commands need.
    static IOutputPadHost Host => SD.Services.GetService(typeof(IOutputPadHost)) as IOutputPadHost;

    public ShowOutputFromComboBox()
    {
        // LibreWPF's implicit-style lookup only queries the exact element type and does
        // not walk BaseType like WPF does (see FrameworkElement.FindImplicitStyleResource),
        // so ComboBox subclasses never pick up the implicit ComboBox style from the
        // semantic theme dictionary (Themes/Theme.Light.xaml / Theme.Dark.xaml) and fall
        // back to the Aero2 chrome with its hardcoded light body. Resolve the style by its
        // type key instead and pin it once the element is realized; the DynamicResource
        // token colors inside the style keep following theme switches, so this is one-time.
        Loaded += (_, _) => {
            if (Style == null && Application.Current != null)
                Style = Application.Current.TryFindResource(typeof(ComboBox)) as Style;
        };
        SetItems();
        this.SelectedIndex = 0;
        Host.MessageCategoryAdded += CompilerMessageViewMessageCategoryAdded;
        Host.SelectedCategoryIndexChanged += CompilerMessageViewSelectedCategoryIndexChanged;
        // Display names are ${res:...} strings parsed into plain items; re-parse them when the
        // UI language changes. The combo lives as long as the Output pad, i.e. the app.
        SD.ResourceService.LanguageChanged += (_, _) => SetItems();
    }

    void CompilerMessageViewSelectedCategoryIndexChanged(object sender, EventArgs e)
    {
        if (this.SelectedIndex != Host.SelectedCategoryIndex) {
            this.SelectedIndex = Host.SelectedCategoryIndex;
        }
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        if (this.SelectedIndex != Host.SelectedCategoryIndex) {
            Host.SelectedCategoryIndex = this.SelectedIndex;
        }
    }

    void CompilerMessageViewMessageCategoryAdded(object sender, EventArgs e)
    {
        SetItems();
    }

    void SetItems()
    {
        // Rebuilding the items clears the selection; restore the host's current category rather
        // than jumping back to the first one.
        int selected = Host.SelectedCategoryIndex;
        this.Items.Clear();
        foreach (MessageViewCategory category in Host.MessageCategories) {
            this.Items.Add(StringParser.Parse(category.DisplayCategory));
        }
        this.SelectedIndex = selected >= 0 && selected < this.Items.Count ? selected : 0;
    }
}

[Contribution]
public class ClearOutputWindow : MainThreadCommand
{
    public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.CompilerMessageView.ClearAllButton.ToolTip}") {
        Placements = [
            ShellPlacements.CompilerMessageViewContextMenu.WithInsertPosition(insertAfter: "SelectAll").WithPriority(30),
            ShellPlacements.CompilerMessageViewToolbar.WithInsertPosition(insertAfter: "CategorySelectSeparator").WithPriority(30),
        ],
        ItemId = "Clear",
        Icon = "OutputPad.Toolbar.ClearOutputWindow",
    };

    protected override void Run(IClientContext context)
    {
        MessageViewCategory selectedMessageViewCategory = (SD.Services.GetService(typeof(IOutputPadHost)) as IOutputPadHost)?.SelectedMessageViewCategory;
        if (selectedMessageViewCategory != null) {
            selectedMessageViewCategory.ClearText();
        }
    }
}

[Contribution]
public class ToggleMessageViewWordWrap : MainThreadToggleCommand
{
    public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.CompilerMessageView.ToggleWordWrapButton.ToolTip}") {
        Placements = [ShellPlacements.CompilerMessageViewToolbar.WithPriority(40)],
        ItemId = "ToggleWordWrap",
        Icon = "OutputPad.Toolbar.ToggleWordWrap",
    };

    static IOutputPadHost Host => SD.Services.GetService(typeof(IOutputPadHost)) as IOutputPadHost;

    public override bool GetIsChecked(object owner) => Host.WordWrap;

    protected override void SetIsChecked(object owner, bool value) => Host.WordWrap = value;
}
