using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.SharpDevelop;
using Hornung.ResourceToolkit.ResourceFileContent;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;

namespace Hornung.ResourceToolkit.Gui
{
    public class EditStringResourceDialog : Window
    {
        readonly IResourceFileContent content;
        readonly TextBox keyTextBox;
        readonly TextBox valueTextBox;

        public EditStringResourceDialog(IResourceFileContent content, string key, string value, bool allowEditKey) : base()
        {
            this.content = content;
            key = key ?? String.Empty;
            value = value ?? String.Empty;

            this.Title = StringParser.Parse("${res:Hornung.ResourceToolkit.EditStringResourceDialog.Caption}");
            this.SizeToContent = SizeToContent.Height;
            this.Width = 380;
            this.ResizeMode = ResizeMode.NoResize;
            this.WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var stackPanel = new StackPanel { Margin = new Thickness(12) };

            var keyLabel = new Label { Content = StringParser.Parse("${res:Hornung.ResourceToolkit.KeyLabel}") };
            stackPanel.Children.Add(keyLabel);

            keyTextBox = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
            keyTextBox.IsReadOnly = !allowEditKey;
            keyTextBox.Text = key;
            stackPanel.Children.Add(keyTextBox);

            var valueLabel = new Label { Content = StringParser.Parse("${res:Hornung.ResourceToolkit.ValueLabel}") };
            stackPanel.Children.Add(valueLabel);

            valueTextBox = new TextBox {
                Margin = new Thickness(0, 0, 0, 8),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 90
            };
            valueTextBox.Text = value;
            stackPanel.Children.Add(valueTextBox);

            var buttonPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

            var okButton = new Button {
                Content = StringParser.Parse("${res:Global.OKButtonText}"),
                MinWidth = 75,
                MinHeight = 23,
                Padding = new Thickness(8, 1, 8, 1),
                Margin = new Thickness(0, 0, 6, 0),
                IsDefault = true
            };
            okButton.Click += OkButtonClick;
            buttonPanel.Children.Add(okButton);

            var cancelButton = new Button {
                Content = StringParser.Parse("${res:Global.CancelButtonText}"),
                MinWidth = 75,
                MinHeight = 23,
                Padding = new Thickness(8, 1, 8, 1),
                IsCancel = true
            };
            buttonPanel.Children.Add(cancelButton);

            stackPanel.Children.Add(buttonPanel);
            this.Content = stackPanel;

            if (allowEditKey) {
                keyTextBox.Focus();
                keyTextBox.Select(key.Length, 0);
            } else {
                valueTextBox.Focus();
                valueTextBox.Select(value.Length, 0);
            }
        }

        void OkButtonClick(object sender, RoutedEventArgs e)
        {
            if (keyTextBox.Text.Trim().Length == 0) {
                SD.MessageService.ShowWarning("${res:Hornung.ResourceToolkit.EditStringResourceDialog.KeyIsEmpty}");
                keyTextBox.Focus();
                return;
            }
            // A key that cannot be edited is the one whose value is asked for.
            if (!keyTextBox.IsReadOnly && this.content != null && this.content.ContainsKey(keyTextBox.Text.Trim())) {
                SD.MessageService.ShowWarning("${res:Hornung.ResourceToolkit.EditStringResourceDialog.DuplicateKey}");
                keyTextBox.Focus();
                return;
            }
            this.DialogResult = true;
        }

        public string Key {
            get { return keyTextBox.Text.Trim(); }
        }

        public string Value {
            get { return valueTextBox.Text; }
        }
    }
}
