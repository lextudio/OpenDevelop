using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using ICSharpCode.Core;
using OpenDevelop.Extensibility.Shell;
using ExtensionDialogResult = OpenDevelop.Extensibility.Shell.DialogResult;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The modal window of an extension dialog (<c>Shell().ShowDialogAsync</c>): the extension's XAML, parsed with the IDE's
	/// own XAML reader like a tool window's, above the buttons of the <see cref="DialogOption"/>.
	/// </summary>
	public sealed class ExtensionDialog : Window
	{
		ExtensionDialog(object dataContext, string xaml, string title, DialogOption options)
		{
			NameScope.SetNameScope(this, new NameScope()); // for the buttons' names; the body keeps its own scope
			Title = title;
			SizeToContent = SizeToContent.WidthAndHeight;
			MinWidth = 320;
			ResizeMode = ResizeMode.NoResize;
			WindowStartupLocation = WindowStartupLocation.CenterOwner;
			ShowInTaskbar = false;

			Body = (FrameworkElement)XamlReader.Parse(xaml);
			Body.DataContext = dataContext;
			var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8) };
			if (options == DialogOption.OKCancel) {
				buttons.Children.Add(Button("OKButton", StringParser.Parse("${res:Global.OK}"), ExtensionDialogResult.OK, isDefault: true));
				buttons.Children.Add(Button("CancelButton", StringParser.Parse("${res:Global.Cancel}"), ExtensionDialogResult.Cancel, isCancel: true));
			} else {
				buttons.Children.Add(Button("CloseButton", StringParser.Parse("${res:Global.Close}"), ExtensionDialogResult.None, isDefault: true, isCancel: true));
			}
			var panel = new DockPanel();
			DockPanel.SetDock(buttons, Dock.Bottom);
			panel.Children.Add(buttons);
			panel.Children.Add(Body);
			Content = panel;
		}

		/// <summary>The dialog being shown, or null; at most one extension dialog is modal at a time on the main thread.</summary>
		public static ExtensionDialog Current { get; private set; }

		/// <summary>The extension's XAML root.</summary>
		public FrameworkElement Body { get; }

		/// <summary>The result; Cancel (OKCancel) or None (Close) until a button sets it.</summary>
		public ExtensionDialogResult Result { get; private set; }

		Button Button(string name, string text, ExtensionDialogResult result, bool isDefault = false, bool isCancel = false)
		{
			var button = new Button { Name = name, Content = text, MinWidth = 80, Margin = new Thickness(4, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
			button.Click += (_, _) => {
				Result = result;
				Close();
			};
			RegisterName(name, button);
			return button;
		}

		/// <summary>Finds a button of the dialog or a named element of its body.</summary>
		public FrameworkElement FindElement(string name) => FindName(name) as FrameworkElement ?? Body.FindName(name) as FrameworkElement;

		/// <summary>Shows the dialog modally; call on the main thread.</summary>
		public static ExtensionDialogResult Show(object dataContext, string xaml, string title, DialogOption options, CancellationToken cancellationToken)
		{
			var dialog = new ExtensionDialog(dataContext, xaml, title, options);
			dialog.Result = options == DialogOption.OKCancel ? ExtensionDialogResult.Cancel : ExtensionDialogResult.None;
			Window owner = Application.Current?.MainWindow;
			if (owner != null && owner.IsVisible)
				dialog.Owner = owner;
			ExtensionDialog previous = Current;
			Current = dialog;
			using (cancellationToken.Register(() => dialog.Dispatcher.BeginInvoke(new Action(() => {
				if (dialog.IsVisible)
					dialog.Close();
			})))) {
				try {
					dialog.ShowDialog();
				} finally {
					Current = previous;
				}
			}
			cancellationToken.ThrowIfCancellationRequested();
			return dialog.Result;
		}
	}
}
