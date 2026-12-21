using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using AvalonDock.Layout;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.ViewModels;

namespace ICSharpCode.SharpDevelop.Workbench;

/// <summary>
/// The tool pane of a &lt;Pad&gt; that brings no tool pane of its own: an extension's tool window, or an old pad class. As a
/// pane of the workspace it is saved and restored with the layout like the IDE's own pads. The pad is created when the pane
/// is first seen.
/// </summary>
sealed class PadPaneModel : ToolPaneModel, IDisposable
{
    readonly AvalonDockLayout layout;
    readonly ContentControl host = new ContentControl { Focusable = false };

    public PadPaneModel(AvalonDockLayout layout, PadDescriptor descriptor)
    {
        this.layout = layout;
        Descriptor = descriptor;
        ContentId = LegacyPadClass = descriptor.Class;
        Title = descriptor.Title;
        Icon = descriptor.Icon;
        IsCloseable = true;
        DefaultPadPositions position = descriptor.DefaultPosition;
        IsVisible = (position & DefaultPadPositions.Hidden) == 0;
        (PreferredDockSide, PreferredDockSize) =
            (position & DefaultPadPositions.Top) != 0 ? (ICSharpCode.ILSpy.ViewModels.PreferredDockSide.Top, (double?)null)
            : (position & DefaultPadPositions.Left) != 0 ? (ICSharpCode.ILSpy.ViewModels.PreferredDockSide.Left, 250)
            : (position & DefaultPadPositions.Bottom) != 0 ? (ICSharpCode.ILSpy.ViewModels.PreferredDockSide.Bottom, 188)
            : (ICSharpCode.ILSpy.ViewModels.PreferredDockSide.Right, 280);
        host.IsVisibleChanged += OnHostIsVisibleChanged;
        Content = host;
        PropertyChanged += OnPropertyChanged;
    }

    internal const double InitialFloatingWidth = 360;
    internal const double InitialFloatingHeight = 420;

    public PadDescriptor Descriptor { get; }

    /// <summary>The pad, or null until the pane was first seen.</summary>
    public IPadContent Pad { get; private set; }

    /// <summary>Whether the user has seen the pane somewhere, which is then where it returns to; see <see cref="Place"/>.</summary>
    public bool IsPlaced { get; set; }

    /// <summary>Set when the pad brought a tool pane of its own, which then shows its content instead.</summary>
    public bool IsReplaced { get; set; }

    /// <summary>
    /// Moves the pane, docked at its side, to where the pad asks to be shown the first time: a tab beside another pad that is
    /// shown, or a floating window. A layout that does not say where the pane is counts as the first time.
    /// </summary>
    public void Place(LayoutAnchorable anchorable)
    {
        // The layout may have been replaced, and the anchorable with it, since the caller found it.
        if (IsPlaced || layout.Busy || !layout.DockingManager.IsLoaded || anchorable.Root != layout.DockingManager.Layout)
            return;
        IsPlaced = true;
        if (Descriptor.DockedTo != null) {
            if (layout.FindPadPane(Descriptor.DockedTo) is { } pane && pane != anchorable.Parent) {
                anchorable.Parent?.RemoveChild(anchorable);
                pane.Children.Add(anchorable);
            }
        } else if ((Descriptor.DefaultPosition & DefaultPadPositions.Floating) != 0) {
            // A pane that never floated has no floating size; without one the window opens as an empty frame.
            if (!(anchorable.FloatingWidth > 0))
                anchorable.FloatingWidth = InitialFloatingWidth;
            if (!(anchorable.FloatingHeight > 0))
                anchorable.FloatingHeight = InitialFloatingHeight;
            anchorable.Float();
        }
    }

    /// <summary>The pad's own title when it set one, else the descriptor's, in the current UI language.</summary>
    public void UpdateTitle() => Title = Pad is IPadContentTitle { Title: { } own } ? StringParser.Parse(own) : Descriptor.Title;

    void OnHostIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _ = host.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(LoadPadIfVisible));
    }

    /// <summary>Creates the pad once its pane is on screen; not while a layout is being restored, which may hide it again.</summary>
    internal void LoadPadIfVisible()
    {
        if (Pad != null || IsReplaced || !host.IsVisible || layout.Busy || !layout.DockingManager.IsLoaded)
            return;
        Pad = Descriptor.PadContent;
        if (Pad == null || IsReplaced)
            return;
        host.IsVisibleChanged -= OnHostIsVisibleChanged;
        host.Content = Pad.Control;
        if (Pad is IPadContentTitle titled) {
            titled.TitleChanged += OnPadTitleChanged;
            UpdateTitle();
        }
        // A tool window's content arrives later, and again when its process was started again.
        if (Pad is ICSharpCode.SharpDevelop.Extensibility.ExtensionToolWindowPad toolWindow)
            toolWindow.RootChanged += OnRootChanged;
        if (IsActive)
            FocusPad();
    }

    void OnRootChanged(object sender, EventArgs e)
    {
        if (IsActive)
            FocusPad();
    }

    void OnPadTitleChanged(object sender, EventArgs e) => UpdateTitle();

    void OnPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsActive) && IsActive)
            FocusPad();
    }

    void FocusPad()
    {
        if (Pad?.InitiallyFocusedControl is IInputElement focus)
            _ = host.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
                if (IsActive && !host.IsKeyboardFocusWithin)
                    Keyboard.Focus(focus);
            }));
    }

    public void Dispose()
    {
        if (Pad is IPadContentTitle titled)
            titled.TitleChanged -= OnPadTitleChanged;
        if (Pad is ICSharpCode.SharpDevelop.Extensibility.ExtensionToolWindowPad toolWindow)
            toolWindow.RootChanged -= OnRootChanged;
        Pad?.Dispose();
    }
}
