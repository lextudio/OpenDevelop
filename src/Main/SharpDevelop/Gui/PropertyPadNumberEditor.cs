// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
#nullable enable

using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Xceed.Wpf.Toolkit;
using Xceed.Wpf.Toolkit.Core.Input;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// Makes the number editors of the Properties pad commit like its text boxes: on Enter and when the focus leaves.
/// By default they commit every key. A designer answers a commit with a new selected object, which replaces
/// the editor being typed in, so the keys that follow were lost ("260" became "2").
/// </summary>
static class PropertyPadNumberEditor
{
    /// <summary>Call with the element that got the keyboard focus.</summary>
    internal static void CommitWhenDone(DependencyObject? focused)
    {
        for (var element = focused; element is Visual; element = VisualTreeHelper.GetParent(element)) {
            if (Prepare<double>(element) || Prepare<int>(element) || Prepare<float>(element) || Prepare<decimal>(element)
                || Prepare<long>(element) || Prepare<short>(element) || Prepare<byte>(element) || Prepare<sbyte>(element)
                || Prepare<uint>(element) || Prepare<ulong>(element) || Prepare<ushort>(element))
                return;
        }
    }

    static bool Prepare<T>(DependencyObject element) where T : struct, IFormattable, IComparable<T>
    {
        if (element is not CommonNumericUpDown<T> editor)
            return false;
        if (!editor.UpdateValueOnEnterKey) {
            editor.UpdateValueOnEnterKey = true;
            editor.Spinned -= OnSpinned<T>;
            editor.Spinned += OnSpinned<T>;
            editor.InputValidationError -= OnRefused<T>;
            editor.InputValidationError += OnRefused<T>;
        }
        return true;
    }

    // Comes before the editor shows its last value again.
    static void OnRefused<T>(object? sender, InputValidationErrorEventArgs e) where T : struct, IFormattable, IComparable<T>
    {
        var editor = (CommonNumericUpDown<T>)sender!;
        PropertyPadRefusal.Value(editor.Text, editor);
    }

    // The arrows change the value at once, starting from what has been typed.
    static void OnSpinned<T>(object? sender, SpinEventArgs e) where T : struct, IFormattable, IComparable<T>
    {
        var editor = (CommonNumericUpDown<T>)sender!;
        editor.CommitInput();
        editor.UpdateValueOnEnterKey = false;
        editor.Dispatcher.BeginInvoke(DispatcherPriority.Send, () => { editor.UpdateValueOnEnterKey = true; });
    }
}
