#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using static ICSharpCode.GitAddIn.Repositories.Texts;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>A small modal question: a sentence, any fields, and a button named after what it does.</summary>
/// <remarks>The action is the key of its name, which is the title and the button.</remarks>
sealed class Prompt : Window
{
    readonly StackPanel fields = new() { Margin = new Thickness(14) };
    readonly Button accept;
    readonly List<TextBox> required = [];

    public Prompt(string action, string question)
    {
        Title = L(action);
        Owner = SD.Workbench.MainWindow;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        SetResourceReference(StyleProperty, GlobalStyles.DialogWindowStyleKey);
        SetResourceReference(ForegroundProperty, "Foreground");
        fields.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Left });

        accept = new Button { Content = L(action), IsDefault = true, MinWidth = 80, Padding = new Thickness(10, 3, 10, 3) };
        accept.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = L("Cancel"), IsCancel = true, MinWidth = 80, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(14, 0, 14, 14) };
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        var content = new StackPanel { MinWidth = 380 };
        content.Children.Add(fields);
        content.Children.Add(buttons);
        Content = content;
        Loaded += (_, _) => {
            if (fields.Children.OfType<TextBox>().FirstOrDefault() is { } first) {
                first.Focus();
                first.SelectAll();
            }
        };
    }

    public TextBox AddText(string label, string text = "", bool isRequired = true, bool lines = false)
    {
        AddLabel(label);
        var box = new TextBox { Text = text, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(2) };
        if (lines) {
            box.AcceptsReturn = true;
            box.Height = 70;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        if (isRequired) {
            required.Add(box);
            box.TextChanged += (_, _) => Check();
        }
        fields.Children.Add(box);
        Check();
        return box;
    }

    public CheckBox AddCheck(string label, bool value = false)
    {
        // Not the text itself, in which an underscore would mark an access key.
        var box = new CheckBox { Content = TextOf(label), IsChecked = value, Margin = new Thickness(0, 0, 0, 8) };
        fields.Children.Add(box);
        return box;
    }

    public static TextBlock TextOf(string label) => new() { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = 430 };

    public ComboBox AddChoice(string label, IEnumerable<string> choices, int selected = 0)
    {
        AddLabel(label);
        var box = new ComboBox { ItemsSource = choices.ToArray(), SelectedIndex = selected, Margin = new Thickness(0, 0, 0, 8) };
        fields.Children.Add(box);
        return box;
    }

    void AddLabel(string label) => fields.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 3) });

    void Check() => accept.IsEnabled = required.All(box => !string.IsNullOrWhiteSpace(box.Text));

    public bool Ask() => ShowDialog() == true;

    public static bool Confirm(string action, string question) => new Prompt(action, question).Ask();
}
