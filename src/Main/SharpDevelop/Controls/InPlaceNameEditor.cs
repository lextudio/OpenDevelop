#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop.Controls;

/// <summary>The box in the row of a <see cref="StickyTreeView"/> for the <see cref="InPlaceNameEdit"/> that is its DataContext.</summary>
internal sealed class InPlaceNameEditor : StackPanel
{
    // The key the tree must not see, while it goes on to the main window and becomes text.
    private static KeyEventArgs? keyOfEditor;

    private readonly TextBox box = new() { MinWidth = 80, Padding = new Thickness(1, 0, 1, 0), VerticalContentAlignment = VerticalAlignment.Center };

    public InPlaceNameEditor()
    {
        box.SetBinding(TextBox.TextProperty, new Binding(nameof(InPlaceNameEdit.Text)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        var error = new TextBlock { Margin = new Thickness(3, 1, 3, 1), Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35)) };
        error.SetBinding(TextBlock.TextProperty, new Binding(nameof(InPlaceNameEdit.Error)));
        var errorArea = new Border { Child = error, HorizontalAlignment = HorizontalAlignment.Left };
        errorArea.SetResourceReference(Border.BackgroundProperty, "ToolWindowBackground"); // not that of a selected row
        var style = new Style(typeof(Border));
        style.Triggers.Add(new DataTrigger { Binding = new Binding(nameof(InPlaceNameEdit.Error)), Value = null, Setters = { new Setter(VisibilityProperty, Visibility.Collapsed) } });
        errorArea.Style = style;
        Children.Add(box);
        Children.Add(errorArea);

        box.KeyDown += BoxOnKeyDown;
        box.LostKeyboardFocus += BoxOnLostKeyboardFocus;
        Loaded += (_, _) => FocusBox();
        IsVisibleChanged += (_, _) => FocusBox();
        DataContextChanged += (_, _) => FocusBox();
    }

    private InPlaceNameEdit? Edit => DataContext as InPlaceNameEdit;

    private void FocusBox()
    {
        // After the menu that started this gave the focus back.
        if (Edit is { IsFinished: false } edit && IsVisible)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => {
                // A pinned row shows a node too, but the user types in the row of the tree.
                if (Edit != edit || edit.IsFinished || !IsVisible || box.IsKeyboardFocused || StickyTreeView.FindAncestor<TreeViewItem>(this) == null)
                    return;
                box.Focus();
                box.Select(0, edit.Text == edit.OldName ? edit.SelectionLength : box.Text.Length);
            });
    }

    private void BoxOnKeyDown(object sender, KeyEventArgs e)
    {
        // The Enter and Escape of an input method come as Key.ImeProcessed.
        if (Edit is { } edit && e.Key is Key.Enter or Key.Escape && Keyboard.Modifiers == ModifierKeys.None) {
            e.Handled = true;
            var row = StickyTreeView.FindAncestor<TreeViewItem>(this);
            if (e.Key == Key.Escape)
                edit.Cancel();
            else if (!edit.Accept())
                return;
            row?.Focus();
        } else {
            keyOfEditor = e;
            e.Handled = true;
        }
    }

    private void BoxOnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // The box gets the focus back from its own menu.
        if (e.NewFocus is not (System.Windows.Controls.ContextMenu or MenuItem))
            Edit?.Leave();
    }

    /// <summary>For the tree, whose rows and shortcuts skipped the key as a handled one: lets it go on from there.</summary>
    internal static void ReleaseKey(KeyEventArgs e)
    {
        if (ReferenceEquals(e, keyOfEditor)) {
            keyOfEditor = null;
            e.Handled = false;
        }
    }

    internal static bool IsIn(DependencyObject? source) => StickyTreeView.FindAncestor<InPlaceNameEditor>(source) != null;
}
