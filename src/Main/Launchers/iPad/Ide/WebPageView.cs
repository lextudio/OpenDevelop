using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>
/// A page of the user's own web server, beside the open files. Safari cannot show it: the server runs in this process, which iPadOS stops as
/// soon as another application is in front.
/// </summary>
sealed class WebPageView : AbstractViewContent
{
	readonly DockPanel panel = new() { Focusable = true, FocusVisualStyle = null };
	readonly TextBox address = new() { Margin = new Thickness(4, 2, 4, 2), VerticalContentAlignment = VerticalAlignment.Center };
	readonly WebBrowser browser = new();
	readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };

	WebPageView()
	{
		var bar = new DockPanel { LastChildFill = true };
		var back = Button("Icons.16x16.NavigateBack", "${res:Global.BackButtonText}", browser.GoBack);
		var forward = Button("Icons.16x16.NavigateForward", "${res:XML.MainMenu.Navigation.Forward}", browser.GoForward);
		bar.Children.Add(back);
		bar.Children.Add(forward);
		bar.Children.Add(Button("Icons.16x16.BrowserRefresh", "${res:Global.Refresh}", browser.Refresh));
		bar.Children.Add(address);
		DockPanel.SetDock(bar, Dock.Top);
		panel.Children.Add(bar);
		panel.Children.Add(browser);
		address.KeyDown += (_, e) => {
			if (e.Key != Key.Enter)
				return;
			e.Handled = true;
			if (Uri.TryCreate(address.Text.Contains("://") ? address.Text : "http://" + address.Text, UriKind.Absolute, out var page))
				browser.Navigate(page);
		};
		browser.Navigated += (_, e) => ShowAddress(e.Uri);
		// The page is a view of the system, above all that WPF draws: menus and dialogs would be below it.
		timer.Tick += (_, _) => {
			browser.Visibility = IsCovered() ? Visibility.Hidden : Visibility.Visible;
			back.IsEnabled = browser.CanGoBack;
			forward.IsEnabled = browser.CanGoForward;
		};
		panel.IsVisibleChanged += (_, _) => timer.IsEnabled = panel.IsVisible;
	}

	public override object Control => panel;
	public override object InitiallyFocusedControl => panel;

	/// <summary>Shows the page in the open view, or in a new one.</summary>
	public static void Open(Uri page)
	{
		var view = SD.Workbench.ViewContentCollection.OfType<WebPageView>().FirstOrDefault();
		if (view == null)
			SD.Workbench.ShowView(view = new WebPageView());
		else
			view.WorkbenchWindow.SelectWindow();
		view.ShowAddress(page);
		view.browser.Navigate(page);
		// Takes the focus from the terminal or an editor, and so the soft keyboard from the lower half of the page.
		SD.MainThread.InvokeAsyncAndForget(() => view.panel.Focus(), DispatcherPriority.Background);
	}

	void ShowAddress(Uri page)
	{
		address.Text = page.AbsoluteUri;
		TitleName = page.Authority;
	}

	bool IsCovered()
	{
		if (PresentationSource.FromVisual(browser)?.RootVisual is not { } window)
			return false;
		var place = OnScreen(browser, new Rect(browser.RenderSize));
		// Popups and dialogs have layers of their own, which are always there and as large as the window.
		return PresentationSource.CurrentSources.Cast<PresentationSource>().Select(source => source.RootVisual).Any(layer =>
			layer != window && layer is UIElement { IsVisible: true } && PresentationSource.FromVisual(layer) != null
			&& VisualTreeHelper.GetDescendantBounds(layer) is { IsEmpty: false } content && OnScreen(layer, content).IntersectsWith(place));
	}

	static Rect OnScreen(Visual visual, Rect part) => new(visual.PointToScreen(part.TopLeft), visual.PointToScreen(part.BottomRight));

	static Button Button(string icon, string text, Action click)
	{
		var button = new Button { Content = new Image { Source = PresentationResourceService.GetBitmapSource(icon), Width = 16, Height = 16 }, ToolTip = StringParser.Parse(text), Padding = new Thickness(8, 4, 8, 4) };
		button.SetResourceReference(FrameworkElement.StyleProperty, ToolBar.ButtonStyleKey);
		button.Click += (_, _) => click();
		return button;
	}

	public override void Dispose()
	{
		timer.Stop();
		browser.Dispose();
		base.Dispose();
	}
}
