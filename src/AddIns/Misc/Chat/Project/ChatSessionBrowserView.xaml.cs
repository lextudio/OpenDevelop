using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenDevelop.Chat.ViewModels;

namespace OpenDevelop.Chat.Views;

// Scrolling is stated in the XAML (core:ScrollBehavior); only the session list's double-click is handled here.
public partial class ChatSessionBrowserView : UserControl
{
	public ChatSessionBrowserView()
	{
		InitializeComponent();
	}

	void SessionListMouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
		if (DataContext is not ChatSessionBrowserViewModel viewModel || e.OriginalSource is not DependencyObject source)
			return;
		if (ItemsControl.ContainerFromElement((ItemsControl)sender, source) is not ListBoxItem)
			return;
		ICommand command = viewModel.OpenInTerminalCommand;
		if (command.CanExecute(null))
			command.Execute(null);
	}
}
