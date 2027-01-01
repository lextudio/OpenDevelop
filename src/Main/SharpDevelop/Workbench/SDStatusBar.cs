// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using OpenDevelop.Extensibility.Hosting;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.SharpDevelop.Workbench
{
	class SDStatusBar : StatusBar
	{
		StatusBarItem statusProgressBarItem = new StatusBarItem();
		ProgressBar statusProgressBar = new ProgressBar();
		StatusBarItem jobNamePanel      = new StatusBarItem();
		// Only for work the user can stop.
		readonly StatusBarItem cancelProgressPanel = new StatusBarItem { Visibility = Visibility.Collapsed };
		readonly Button cancelProgressButton = new Button { Name = "CancelProgress", Padding = new Thickness(2, 0, 2, 0) };
		Action cancelProgress;
		
		StatusBarItem txtStatusBarPanel    = new StatusBarItem();
		StatusBarItem cursorStatusBarPanel = new StatusBarItem();
		StatusBarItem selectionStatusBarPanel = new StatusBarItem();
		StatusBarItem modeStatusBarPanel   = new StatusBarItem();
		
		// Workspace Trust badge (doc/technotes/workspace-trust.md): shown only while the open workspace is Restricted.
		StatusBarItem trustStatusBarPanel = new StatusBarItem { Visibility = Visibility.Collapsed };
		readonly Button trustBadge;
		// Extensions' entries (ShellExtensibility.SetStatusBarItemAsync), left of the cursor position.
		readonly StackPanel extensionItems = new StackPanel { Orientation = Orientation.Horizontal };
		readonly StatusBarItem extensionStatusBarPanel = new StatusBarItem { Name = "ExtensionStatusBarItems" };
		IWorkspaceTrustService trustService;

		public StatusBarItem CursorStatusBarPanel {
			get {
				return cursorStatusBarPanel;
			}
		}
		
		public StatusBarItem SelectionStatusBarPanel {
			get {
				return selectionStatusBarPanel;
			}
		}
		
		public StatusBarItem ModeStatusBarPanel {
			get {
				return modeStatusBarPanel;
			}
		}
		
		public SDStatusBar()
		{
			// LibreWPF's implicit-style lookup only queries the exact element type and does
			// not walk BaseType like WPF does (see FrameworkElement.FindImplicitStyleResource),
			// so StatusBar subclasses never pick up the implicit StatusBar style from the
			// semantic theme dictionary (Themes/Theme.Light.xaml / Theme.Dark.xaml) and fall
			// back to the Aero2 chrome with its hardcoded light background. Resolve the style
			// by its type key instead and pin it once the element is realized; the
			// DynamicResource token colors inside the style keep following theme switches,
			// so this is a one-time assignment.
			Loaded += (_, _) => {
				if (Style == null && Application.Current != null)
					Style = Application.Current.TryFindResource(typeof(StatusBar)) as Style;
			};

			// macOS cuts the corners of a window round; without room at both ends they cut the texts there.
			if (OperatingSystem.IsMacOS())
				Padding = new Thickness(14, 0, 14, 0);

			// Minimum widths: the panels stay put while the caret moves, and grow for a language with longer texts.
			cursorStatusBarPanel.MinWidth = 150;
			selectionStatusBarPanel.MinWidth = 50;
			modeStatusBarPanel.MinWidth = 25;
			
			statusProgressBar.Minimum = 0;
			statusProgressBar.Maximum = 1;
			
			statusProgressBarItem.Visibility = Visibility.Hidden;
			statusProgressBarItem.Width = 100;
			statusProgressBarItem.Content = statusProgressBar;
			statusProgressBarItem.VerticalContentAlignment = VerticalAlignment.Stretch;
			statusProgressBarItem.HorizontalContentAlignment = HorizontalAlignment.Stretch;
			
			DockPanel.SetDock(modeStatusBarPanel, Dock.Right);
			DockPanel.SetDock(selectionStatusBarPanel, Dock.Right);
			DockPanel.SetDock(cursorStatusBarPanel, Dock.Right);
			DockPanel.SetDock(cancelProgressPanel, Dock.Right);
			DockPanel.SetDock(statusProgressBarItem, Dock.Right);
			DockPanel.SetDock(jobNamePanel, Dock.Right);
			DockPanel.SetDock(extensionStatusBarPanel, Dock.Right);
			extensionStatusBarPanel.Content = extensionItems;
			DockPanel.SetDock(trustStatusBarPanel, Dock.Left);
			
			Items.Add(modeStatusBarPanel);
			Items.Add(selectionStatusBarPanel);
			Items.Add(cursorStatusBarPanel);
			Items.Add(cancelProgressPanel);
			Items.Add(statusProgressBarItem);
			Items.Add(jobNamePanel);
			Items.Add(extensionStatusBarPanel);
			Items.Add(trustStatusBarPanel);
			
			Items.Add(txtStatusBarPanel);

			cancelProgressButton.SetResourceReference(StyleProperty, ToolBar.ButtonStyleKey);
			cancelProgressButton.Click += (_, _) => {
				cancelProgressButton.IsEnabled = false;
				cancelProgress?.Invoke();
			};
			cancelProgressPanel.Content = cancelProgressButton;

			trustBadge = new Button {
				Name = "WorkspaceTrustBadge",
				Padding = new Thickness(8, 0, 8, 0),
				Margin = new Thickness(0, 0, 6, 0),
				FontWeight = FontWeights.SemiBold,
				Foreground = Brushes.White,
				Background = Brushes.DarkOrange,
			};
			// The theme's button template takes this brush under the pointer; the light theme's own is no ground for white text.
			trustBadge.Resources["HoverBackground"] = Brushes.Chocolate;
			trustBadge.Click += (_, _) => new ICSharpCode.SharpDevelop.Commands.WorkspaceTrustCommand().Run();
			trustStatusBarPanel.Content = trustBadge;
			LocalizeTrustBadge();
			Loaded += (_, _) => HookWorkspaceTrust();
			ExtensionStatusBarItems.Changed += (_, _) => UpdateExtensionItems();
			UpdateExtensionItems();
		}

		void UpdateExtensionItems()
		{
			extensionItems.Children.Clear();
			foreach (var item in ExtensionStatusBarItems.Items) {
				string id = item.Id;
				var button = new Button {
					Content = ExtensionItemContent(item),
					ToolTip = string.IsNullOrEmpty(item.Tooltip) ? null : item.Tooltip,
					Tag = id,
					Padding = new Thickness(6, 0, 6, 0),
					Margin = new Thickness(0, 0, 4, 0),
					Background = Brushes.Transparent,
					BorderThickness = new Thickness(0),
					IsEnabled = !string.IsNullOrEmpty(item.CommandType),
				};
				button.Click += (_, _) => ExtensionStatusBarItems.Run(id);
				extensionItems.Children.Add(button);
			}
			extensionStatusBarPanel.Visibility = extensionItems.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
		}

		// The entry's text, after its icon when it has one that resolves.
		static object ExtensionItemContent(StatusBarItemInfo item)
		{
			if (string.IsNullOrEmpty(item.IconName))
				return item.Text;
			System.Windows.Media.ImageSource source;
			try {
				source = PresentationResourceService.GetBitmapSource(item.IconName);
			} catch (ResourceNotFoundException) {
				return item.Text;
			}
			var panel = new StackPanel { Orientation = Orientation.Horizontal };
			panel.Children.Add(new Image { Source = source, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
			if (!string.IsNullOrEmpty(item.Text))
				panel.Children.Add(new TextBlock { Text = item.Text, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
			return panel;
		}

		void HookWorkspaceTrust()
		{
			// A Keystone Shell product opens no workspace to trust.
			if (trustService != null || ShellProduct.Current != null)
				return;
			trustService = SD.GetService<IWorkspaceTrustService>();
			if (trustService == null)
				return;
			trustService.TrustChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(() => {
				UpdateTrustBadge();
				WorkspaceTrustPrompt.ClearStatusMessage(trustService, SD.StatusBar);
			});
			// The status bar exists before the UI language's strings may be loaded, and the language can change later.
			SD.ResourceService.LanguageChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(LocalizeTrustBadge);
			UpdateTrustBadge();
		}

		void LocalizeTrustBadge()
		{
			trustBadge.Content = WorkspaceTrust.Text("WorkspaceTrust.RestrictedMode", "Restricted Mode");
			trustBadge.ToolTip = WorkspaceTrust.Text("WorkspaceTrust.Badge.ToolTip",
				"Restricted Mode: code view with basic syntax highlighting only. Semantic analysis, designers, build, run, debug, tests and terminals are disabled. Click to manage Workspace Trust.");
		}

		void UpdateTrustBadge()
		{
			bool restricted = trustService != null && trustService.IsEnabled
				&& trustService.CurrentWorkspaceRoot != null && trustService.CurrentState == TrustState.Restricted;
			if (restricted)
				LocalizeTrustBadge();
			trustStatusBarPanel.Visibility = restricted ? Visibility.Visible : Visibility.Collapsed;
		}
		
		public void SetMessage(string message, bool highlighted, string actionText = null, Action action = null)
		{
			Action setMessageAction = delegate {
				// Resource references (DynamicResource-equivalent) into the semantic theme dict
				// (Themes/Theme.Light.xaml / Theme.Dark.xaml) so the panel follows the active
				// theme - the static SystemColors.ControlBrush used before is OS-invariant and
				// stayed light in dark theme.
				if (highlighted) {
					txtStatusBarPanel.SetResourceReference(Control.BackgroundProperty, "Selection");
					txtStatusBarPanel.SetResourceReference(Control.ForegroundProperty, "SelectionForeground");
				} else {
					txtStatusBarPanel.SetResourceReference(Control.BackgroundProperty, "WindowBackground");
					txtStatusBarPanel.SetResourceReference(Control.ForegroundProperty, "Foreground");
				}
				if (actionText != null && action != null) {
					var content = new StackPanel { Orientation = Orientation.Horizontal };
					content.Children.Add(new TextBlock {
						Text = message,
						VerticalAlignment = VerticalAlignment.Center
					});
					var actionButton = new Button {
						Content = actionText,
						Margin = new Thickness(8, 0, 0, 0),
						Padding = new Thickness(6, 0, 6, 0)
					};
					actionButton.Click += (_, _) => action();
					content.Children.Add(actionButton);
					txtStatusBarPanel.Content = content;
				} else {
					txtStatusBarPanel.Content = message;
				}
			};
			if (SD.MainThread.InvokeRequired) {
				SD.MainThread.InvokeAsyncAndForget(setMessageAction);
			} else {
				setMessageAction();
			}
		}
		
		// Displaying progress
		
		bool statusProgressBarIsVisible;
		string currentTaskName;
		OperationStatus currentStatus;
		SolidColorBrush progressForegroundBrush;
		
		public void DisplayProgress(string taskName, double workDone, OperationStatus status)
		{
//			LoggingService.Debug("DisplayProgress(\"" + taskName + "\", " + workDone + ", " + status + ")");
			if (!statusProgressBarIsVisible) {
				statusProgressBarItem.Visibility = Visibility.Visible;
				statusProgressBarIsVisible = true;
				StopHideProgress();
			}
			
			TaskbarItemProgressState taskbarProgressState;
			if (double.IsNaN(workDone)) {
				statusProgressBar.IsIndeterminate = true;
				status = OperationStatus.Normal; // indeterminate doesn't support foreground color
				taskbarProgressState = TaskbarItemProgressState.Indeterminate;
			} else {
				statusProgressBar.IsIndeterminate = false;
				statusProgressBar.Value = workDone;
				
				if (status == OperationStatus.Error)
					taskbarProgressState = TaskbarItemProgressState.Error;
				else
					taskbarProgressState = TaskbarItemProgressState.Normal;
			}
			
			TaskbarItemInfo taskbar = SD.Workbench.MainWindow.TaskbarItemInfo;
			if (taskbar != null) {
				taskbar.ProgressState = taskbarProgressState;
				taskbar.ProgressValue = workDone;
			}
			
			if (status != currentStatus) {
				if (progressForegroundBrush == null) {
					SolidColorBrush defaultForeground = statusProgressBar.Foreground as SolidColorBrush;
					progressForegroundBrush = new SolidColorBrush(defaultForeground != null ? defaultForeground.Color : Colors.Blue);
				}
				
				if (status == OperationStatus.Error) {
					statusProgressBar.Foreground = progressForegroundBrush;
					progressForegroundBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(
						Colors.Red, new Duration(TimeSpan.FromSeconds(0.2)), FillBehavior.HoldEnd));
				} else if (status == OperationStatus.Warning) {
					statusProgressBar.Foreground = progressForegroundBrush;
					progressForegroundBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(
						Colors.YellowGreen, new Duration(TimeSpan.FromSeconds(0.2)), FillBehavior.HoldEnd));
				} else {
					statusProgressBar.ClearValue(ProgressBar.ForegroundProperty);
					progressForegroundBrush = null;
				}
				currentStatus = status;
			}
			
			if (currentTaskName != taskName) {
				currentTaskName = taskName;
				jobNamePanel.Content = taskName;
			}
		}
		
		/// <summary>Offers to stop the work whose progress is shown; null when it cannot be stopped.</summary>
		public void SetCancelProgress(Action cancel)
		{
			cancelProgress = cancel;
			if (cancel != null) {
				// Not in the constructor: the strings and the icons may not be there yet, and the language can change.
				string text = StringParser.Parse("${res:Global.CancelButtonText}").Replace("&", "");
				cancelProgressButton.Content = new Image { Source = PresentationResourceService.GetImageSource("Icons.16x16.Cancel"), Width = 14, Height = 14 };
				cancelProgressButton.ToolTip = text;
				System.Windows.Automation.AutomationProperties.SetName(cancelProgressButton, text);
				cancelProgressButton.IsEnabled = true;
			}
			cancelProgressPanel.Visibility = cancel != null ? Visibility.Visible : Visibility.Collapsed;
		}

		/// <summary>The work that is shown and the button that stops it; for tests.</summary>
		internal (string Task, Button Cancel) ShownProgress => (currentTaskName, cancelProgressPanel.IsVisible ? cancelProgressButton : null);

		public void HideProgress()
		{
//			LoggingService.Debug("HideProgress()");
			statusProgressBarIsVisible = false;
			// to allow the user to see the red progress bar as a visual clue of a failed 
			// build even if it occurs close to the end of the build, we'll hide the progress bar
			// with a bit of time delay
			SD.MainThread.CallLater(
				TimeSpan.FromMilliseconds(currentStatus == OperationStatus.Error ? 500 : 150),
				new Action(DoHideProgress));
		}
		
		void DoHideProgress()
		{
			if (!statusProgressBarIsVisible) {
				// make stuff look nice and delay it a little more by using an animation
				// on the progress bar
				TimeSpan timeSpan = TimeSpan.FromSeconds(0.25);
				var animation = new DoubleAnimation(0, new Duration(timeSpan), FillBehavior.HoldEnd);
				statusProgressBarItem.BeginAnimation(OpacityProperty, animation);
				jobNamePanel.BeginAnimation(OpacityProperty, animation);
				SD.MainThread.CallLater(
					timeSpan,
					delegate{
						if (!statusProgressBarIsVisible) {
							statusProgressBarItem.Visibility = Visibility.Collapsed;
							jobNamePanel.Content = currentTaskName = "";
							var taskbar = SD.Workbench.MainWindow.TaskbarItemInfo;
							if (taskbar != null)
								taskbar.ProgressState = TaskbarItemProgressState.None;
							StopHideProgress();
						}
					});
			}
		}
		
		void StopHideProgress()
		{
			statusProgressBarItem.BeginAnimation(OpacityProperty, null);
			jobNamePanel.BeginAnimation(OpacityProperty, null);
		}
	}
}
