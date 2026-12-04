using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenDevelop.Chat.ViewModels;

namespace OpenDevelop.Chat.Views;

public partial class ChatSessionBrowserView : UserControl
{
	ChatSessionBrowserViewModel? viewModel;
	object? transcriptAnchor;

	public ChatSessionBrowserView()
	{
		InitializeComponent();
		DataContextChanged += OnDataContextChanged;
	}

	void SessionListMouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
		if (viewModel == null || e.OriginalSource is not DependencyObject source)
			return;
		if (ItemsControl.ContainerFromElement((ItemsControl)sender, source) is not ListBoxItem)
			return;
		if (viewModel.OpenInTerminalCommand.CanExecute(null))
			viewModel.OpenInTerminalCommand.Execute(null);
	}

	void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
	{
		if (viewModel != null)
			viewModel.PropertyChanged -= OnViewModelPropertyChanged;
		viewModel = DataContext as ChatSessionBrowserViewModel;
		if (viewModel != null)
			viewModel.PropertyChanged += OnViewModelPropertyChanged;
	}

	void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(ChatSessionBrowserViewModel.Messages))
			Dispatcher.BeginInvoke(UpdateTranscriptScroll, DispatcherPriority.Background);
		else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.StreamingText))
			Dispatcher.BeginInvoke(ScrollLiveResponseToEnd, DispatcherPriority.Background);
		else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.StreamingReasoning))
			Dispatcher.BeginInvoke(ScrollLiveReasoningToEnd, DispatcherPriority.Background);
		else if (e.PropertyName == nameof(ChatSessionBrowserViewModel.StreamingActivity))
			Dispatcher.BeginInvoke(ScrollLiveActivityToEnd, DispatcherPriority.Background);
	}

	void ScrollLiveResponseToEnd()
	{
		if (LiveResponseText.IsVisible)
			LiveResponseText.ScrollToEnd();
	}

	void ScrollLiveReasoningToEnd()
	{
		if (LiveReasoningText.IsVisible)
			LiveReasoningText.ScrollToEnd();
	}

	void ScrollLiveActivityToEnd()
	{
		if (LiveActivityScroll.IsVisible)
			LiveActivityScroll.ScrollToEnd();
	}

	void UpdateTranscriptScroll()
	{
		var items = TranscriptList.Items;
		if (items.Count == 0) {
			transcriptAnchor = null;
			return;
		}

		if (!string.IsNullOrWhiteSpace(viewModel?.TranscriptSearchText)) {
			TranscriptList.ScrollIntoView(items[0]);
			transcriptAnchor = items[0];
			return;
		}

		// Show earlier prepends messages: keep the previously first message in view instead
		// of jumping to the bottom. A different session or a completed prompt has no such
		// anchor and should scroll to the newest message.
		if (transcriptAnchor != null) {
			var index = items.IndexOf(transcriptAnchor);
			if (index > 0) {
				TranscriptList.ScrollIntoView(items[index]);
				transcriptAnchor = items[0];
				return;
			}
		}

		TranscriptList.ScrollIntoView(items[items.Count - 1]);
		transcriptAnchor = items[0];
	}
}
