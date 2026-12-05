using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.ContainerManager
{
	public enum PadAction
	{
		Refresh, NewContainer, Start, Stop, Kill, Delete, Shell, Logs, Inspect, PullImage, BuildImage, DeleteImage, StartService, StopService, ToggleDetails,
	}

	/// <summary>
	/// View &gt; Containers. An icon toolbar (declared in the .addin, like every other pad), an info bar that appears only
	/// when the container service needs attention, Containers and Images lists with a state icon and a context menu, and a
	/// details panel for the selection. Toolbar buttons enable and disable with the selection.
	/// </summary>
	public sealed class ContainerPad : AbstractPadContent
	{
		const string ToolBarPath = "/SharpDevelop/Pads/ContainerPad/ToolBar";

		readonly ContainerService service = ContainerService.Default;
		readonly Grid root = new Grid();
		readonly ToolBar toolBar;
		readonly Border infoBar = new Border { Padding = new Thickness(8, 4, 8, 4), Visibility = Visibility.Collapsed };
		readonly TextBlock infoText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
		readonly Button infoButton = new Button { Content = "Start Service", Margin = new Thickness(12, 0, 0, 0), Padding = new Thickness(10, 1, 10, 1) };
		readonly TabControl tabs = new TabControl { BorderThickness = new Thickness(0, 1, 0, 0), TabStripPlacement = Dock.Left, Padding = new Thickness(0) };
		readonly ListView containers = new ListView { BorderThickness = new Thickness(0) };
		readonly ListView images = new ListView { BorderThickness = new Thickness(0) };
		readonly TextBlock details = new TextBlock { Margin = new Thickness(10), TextWrapping = TextWrapping.Wrap };
		readonly GridSplitter splitter = new GridSplitter();
		readonly ScrollViewer detailScrollViewer = new ScrollViewer();
		ColumnDefinitionCollection? bodyColumns;
		bool detailsVisible;
		double detailsWidth = 260;
		readonly TextBlock footer = new TextBlock { Margin = new Thickness(8, 3, 8, 3), TextTrimming = TextTrimming.CharacterEllipsis };

		/// <summary>The pad most recently created, so DevFlow can select rows that a synthetic tap cannot.</summary>
		internal static ContainerPad? Current { get; private set; }

		public ContainerPad()
		{
			Current = this;
			toolBar = ToolBarService.CreateToolBar(root, this, ToolBarPath);

			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition());
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

			var infoPanel = new DockPanel();
			DockPanel.SetDock(infoButton, Dock.Right);
			infoPanel.Children.Add(infoButton);
			infoPanel.Children.Add(infoText);
			infoBar.Child = infoPanel;
			infoBar.SetResourceReference(Border.BackgroundProperty, SystemColors.InfoBrushKey);
			infoButton.Click += (_, _) => Execute(PadAction.StartService);

			containers.View = ContainerColumns();
			images.View = Columns(("Image", "Reference", 380), ("Digest", "Digest", 300), ("Size", "SizeText", 80));
			containers.ContextMenu = BuildContextMenu(PadAction.Start, PadAction.Stop, PadAction.Kill, PadAction.Delete, null, PadAction.Shell, PadAction.Logs, PadAction.Inspect);
			images.ContextMenu = BuildContextMenu(PadAction.DeleteImage);
			containers.SelectionChanged += (_, _) => SelectionChanged();
			images.SelectionChanged += (_, _) => SelectionChanged();
			tabs.SelectionChanged += (_, e) => { if (e.OriginalSource == tabs) SelectionChanged(); };
			tabs.Items.Add(SideTab("Containers", "Icons.16x16.Container", containers));
			tabs.Items.Add(SideTab("Images", "Icons.16x16.Image", images));

			var body = new Grid();
			body.ColumnDefinitions.Add(new ColumnDefinition());
			body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
			splitter.Width = 4;
			splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
			var detailScroll = detailScrollViewer;
			detailScroll.Content = details;
			detailScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
			bodyColumns = body.ColumnDefinitions;
			SetDetailsVisible(false);
			Grid.SetColumn(tabs, 0); Grid.SetColumn(splitter, 1); Grid.SetColumn(detailScroll, 2);
			body.Children.Add(tabs); body.Children.Add(splitter); body.Children.Add(detailScroll);

			Grid.SetRow(toolBar, 0); Grid.SetRow(infoBar, 1); Grid.SetRow(body, 2); Grid.SetRow(footer, 3);
			root.Children.Add(toolBar); root.Children.Add(infoBar); root.Children.Add(body); root.Children.Add(footer);

			service.Changed += OnChanged;
			Render();
			_ = service.RefreshAsync();
		}

		public override object Control => root;

		public override void Dispose()
		{
			service.Changed -= OnChanged;
			if (ReferenceEquals(Current, this))
				Current = null;
			base.Dispose();
		}

		// ---- side tabs and details -----------------------------------------------------------------------------

		/// <summary>An icon-only tab for the left strip: accent bar on the selected tab, hover shading, tooltip as its name.</summary>
		static TabItem SideTab(string name, string iconName, UIElement content)
		{
			var icon = new Image { Width = 16, Height = 16, Source = SafeIcon(iconName) };
			var item = new TabItem { Header = icon, Content = content, ToolTip = name };
			System.Windows.Automation.AutomationProperties.SetName(item, name);

			var root = new FrameworkElementFactory(typeof(Grid));
			root.SetValue(FrameworkElement.SnapsToDevicePixelsProperty, true);
			var hover = new FrameworkElementFactory(typeof(Border), "hover");
			hover.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
			hover.SetValue(Border.OpacityProperty, 0.25);
			hover.SetResourceReference(Border.BackgroundProperty, SystemColors.HighlightBrushKey);
			var selected = new FrameworkElementFactory(typeof(Border), "selected");
			selected.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
			selected.SetValue(Border.OpacityProperty, 0.12);
			selected.SetResourceReference(Border.BackgroundProperty, SystemColors.HighlightBrushKey);
			var bar = new FrameworkElementFactory(typeof(Border), "bar");
			bar.SetValue(FrameworkElement.WidthProperty, 2.0);
			bar.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
			bar.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
			bar.SetResourceReference(Border.BackgroundProperty, SystemColors.HighlightBrushKey);
			var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
			presenter.SetValue(ContentPresenter.ContentSourceProperty, "Header");
			presenter.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 8, 6, 8));
			presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
			presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
			root.AppendChild(hover); root.AppendChild(selected); root.AppendChild(bar); root.AppendChild(presenter);

			var template = new ControlTemplate(typeof(TabItem)) { VisualTree = root };
			var isSelected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
			isSelected.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "selected"));
			isSelected.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "bar"));
			var isHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
			isHover.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "hover"));
			template.Triggers.Add(isHover);
			template.Triggers.Add(isSelected);
			item.Template = template;
			return item;
		}

		void SetDetailsVisible(bool visible)
		{
			if (bodyColumns == null)
				return;
			if (!visible && detailsVisible && bodyColumns[2].Width.IsAbsolute)
				detailsWidth = Math.Max(120, bodyColumns[2].ActualWidth);
			detailsVisible = visible;
			var v = visible ? Visibility.Visible : Visibility.Collapsed;
			splitter.Visibility = v;
			detailScrollViewer.Visibility = v;
			bodyColumns[1].Width = visible ? GridLength.Auto : new GridLength(0);
			bodyColumns[2].MinWidth = visible ? 120 : 0;
			bodyColumns[2].Width = visible ? new GridLength(detailsWidth) : new GridLength(0);
		}

		// ---- selection and enablement ------------------------------------------------------------------------

		ContainerRow? SelectedContainer => containers.SelectedItem as ContainerRow;
		ImageRow? SelectedImage => images.SelectedItem as ImageRow;
		bool ServiceRunning => service.Status.Available && service.Status.ServiceRunning;

		internal bool DetailsVisible => detailsVisible;

		internal bool SelectContainer(string id)
		{
			var row = (containers.ItemsSource as IEnumerable<ContainerRow>)?.FirstOrDefault(r => r.Id == id);
			tabs.SelectedIndex = 0;
			containers.SelectedItem = row;
			return row != null;
		}

		public bool CanExecute(PadAction action) => action switch {
			PadAction.Refresh => true,
			PadAction.NewContainer or PadAction.PullImage or PadAction.BuildImage => ServiceRunning,
			PadAction.Start => SelectedContainer is { StateValue: ContainerState.Stopped or ContainerState.Created or ContainerState.Unknown },
			PadAction.Stop or PadAction.Kill or PadAction.Shell => SelectedContainer is { StateValue: ContainerState.Running },
			PadAction.Delete or PadAction.Logs or PadAction.Inspect => SelectedContainer != null,
			PadAction.DeleteImage => SelectedImage != null,
			PadAction.StartService => service.Status.Available && !service.Status.ServiceRunning,
			PadAction.StopService => ServiceRunning,
			PadAction.ToggleDetails => true,
			_ => false,
		};

		void SelectionChanged()
		{
			System.Windows.Input.CommandManager.InvalidateRequerySuggested();
			details.Text = tabs.SelectedIndex == 0 ? DescribeContainer(SelectedContainer) : DescribeImage(SelectedImage);
		}

		static string DescribeContainer(ContainerRow? c) => c == null ? "Select a container to see its details." :
			$"{c.Id}\n\nState: {c.State}\nImage: {c.Image}\nAddress: {Or(c.Address)}\nPorts: {Or(c.PortsText)}\nCPUs: {Or(c.Cpus)}\nMemory: {Or(c.Memory)}";

		static string DescribeImage(ImageRow? i) => i == null ? "Select an image to see its details." :
			$"{i.Reference}\n\nDigest: {Or(i.Digest)}\nSize: {Or(i.SizeText)}";

		static string Or(string? value) => string.IsNullOrEmpty(value) ? "-" : value!;

		// ---- rendering ----------------------------------------------------------------------------------------

		void OnChanged(object? sender, EventArgs e) => root.Dispatcher.BeginInvoke(new Action(Render));

		void Render()
		{
			var s = service.Status;
			if (!s.Available) {
				ShowInfo(s.Detail, false);
			} else if (!s.ServiceRunning) {
				ShowInfo("The container service is not running.", true);
			} else {
				infoBar.Visibility = Visibility.Collapsed;
			}

			var selectedId = SelectedContainer?.Id;
			var selectedImage = SelectedImage?.Reference;
			containers.ItemsSource = service.Containers.Select(c => new ContainerRow(c)).ToList();
			images.ItemsSource = service.Images.Select(i => new ImageRow(i)).ToList();
			containers.SelectedItem = (containers.ItemsSource as List<ContainerRow>)?.FirstOrDefault(r => r.Id == selectedId);
			images.SelectedItem = (images.ItemsSource as List<ImageRow>)?.FirstOrDefault(r => r.Reference == selectedImage);

			if (service.LastError != null) {
				footer.Text = service.LastError;
				footer.Foreground = Brushes.Firebrick;
			} else {
				var running = service.Containers.Count(c => c.State == ContainerState.Running);
				footer.Text = s.Available ? $"{s.Version}   |   {service.Containers.Count} containers ({running} running), {service.Images.Count} images" : "";
				footer.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.GrayTextBrushKey);
			}
			SelectionChanged();
		}

		void ShowInfo(string text, bool canStart)
		{
			infoText.Text = text;
			infoButton.Visibility = canStart ? Visibility.Visible : Visibility.Collapsed;
			infoBar.Visibility = Visibility.Visible;
		}

		GridView ContainerColumns()
		{
			var view = new GridView();
			var nameTemplate = new DataTemplate();
			var panel = new FrameworkElementFactory(typeof(StackPanel));
			panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
			var icon = new FrameworkElementFactory(typeof(Image));
			icon.SetValue(FrameworkElement.WidthProperty, 16.0);
			icon.SetValue(FrameworkElement.HeightProperty, 16.0);
			icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 6, 0));
			icon.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding(nameof(ContainerRow.StateIcon)));
			var text = new FrameworkElementFactory(typeof(TextBlock));
			text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ContainerRow.Id)));
			panel.AppendChild(icon);
			panel.AppendChild(text);
			nameTemplate.VisualTree = panel;
			view.Columns.Add(new GridViewColumn { Header = "Name", Width = 190, CellTemplate = nameTemplate });
			foreach (var c in new[] { ("Image", nameof(ContainerRow.Image), 230.0), ("State", nameof(ContainerRow.State), 80.0), ("Address", nameof(ContainerRow.Address), 120.0), ("Ports", nameof(ContainerRow.PortsText), 180.0) })
				view.Columns.Add(new GridViewColumn { Header = c.Item1, Width = c.Item3, DisplayMemberBinding = new System.Windows.Data.Binding(c.Item2) });
			return view;
		}

		static GridView Columns(params (string Header, string Path, double Width)[] columns)
		{
			var view = new GridView();
			foreach (var c in columns)
				view.Columns.Add(new GridViewColumn { Header = c.Header, Width = c.Width, DisplayMemberBinding = new System.Windows.Data.Binding(c.Path) });
			return view;
		}

		ContextMenu BuildContextMenu(params PadAction?[] actions)
		{
			var menu = new ContextMenu();
			foreach (var action in actions) {
				if (action is not { } a) {
					menu.Items.Add(new Separator());
					continue;
				}
				var (label, icon) = Describe(a);
				var item = new MenuItem { Header = label, Icon = Icon(icon) };
				item.Click += (_, _) => Execute(a);
				menu.Items.Add(item);
			}
			menu.Opened += (_, _) => {
				var i = 0;
				foreach (var action in actions) {
					if (action is { } a && menu.Items[i] is MenuItem m)
						m.IsEnabled = CanExecute(a);
					i++;
				}
			};
			return menu;
		}

		static (string Label, string? Icon) Describe(PadAction a) => a switch {
			PadAction.Start => ("Start", "Icons.16x16.Run"),
			PadAction.Stop => ("Stop", "Icons.16x16.StopProcess"),
			PadAction.Kill => ("Kill", null),
			PadAction.Delete => ("Delete", "Icons.16x16.Delete"),
			PadAction.Shell => ("Open Shell in Terminal", "Icons.16x16.Console"),
			PadAction.Logs => ("Follow Logs in Terminal", "Icons.16x16.Log"),
			PadAction.Inspect => ("Inspect", "Icons.16x16.Output"),
			PadAction.DeleteImage => ("Delete Image", "Icons.16x16.Delete"),
			_ => (a.ToString(), null),
		};

		static Image? Icon(string? name) => name == null ? null : new Image { Width = 16, Height = 16, Source = SafeIcon(name) };

		internal static ImageSource? SafeIcon(string name)
		{
			try {
				return PresentationResourceService.GetBitmapSource(name);
			} catch (Exception) {
				return null;
			}
		}

		// ---- actions ------------------------------------------------------------------------------------------

		/// <summary>Runs a toolbar or menu action; a failure is shown in the footer, never thrown into the UI.</summary>
		public async void Execute(PadAction action)
		{
			try {
				await ExecuteAsync(action);
			} catch (ContainerOperationException ex) {
				footer.Text = ex.Message;
				footer.Foreground = Brushes.Firebrick;
			}
		}

		Task ExecuteAsync(PadAction action)
		{
			switch (action) {
				case PadAction.Refresh: return service.RefreshAsync();
				case PadAction.StartService: return service.ExecuteAsync(r => r.StartSystemAsync());
				case PadAction.StopService: return service.ExecuteAsync(r => r.StopSystemAsync());
				case PadAction.ToggleDetails: SetDetailsVisible(!detailsVisible); return Task.CompletedTask;
				case PadAction.NewContainer: return RunDialogAsync();
				case PadAction.PullImage: return PullAsync();
				case PadAction.BuildImage: return BuildAsync();
				case PadAction.DeleteImage: return DeleteImageAsync();
				case PadAction.Start: { var id = RequireContainer(); return service.ExecuteAsync(r => r.StartAsync(id)); }
				case PadAction.Stop: { var id = RequireContainer(); return service.ExecuteAsync(r => r.StopAsync(id)); }
				case PadAction.Kill: { var id = RequireContainer(); return service.ExecuteAsync(r => r.KillAsync(id)); }
				case PadAction.Delete: { var id = RequireContainer(); return service.ExecuteAsync(r => r.DeleteAsync(id)); }
				case PadAction.Shell: return OpenTerminalAsync(false);
				case PadAction.Logs: return OpenTerminalAsync(true);
				case PadAction.Inspect: return InspectAsync();
				default: return Task.CompletedTask;
			}
		}

		string RequireContainer() => SelectedContainer?.Id ?? throw new ContainerOperationException("Select a container first.");

		Task OpenTerminalAsync(bool logs)
		{
			var id = RequireContainer();
			var command = logs ? service.Runtime.LogsCommand(id) : service.Runtime.ShellCommand(id);
			return ContainerTerminal.OpenAsync(command, (logs ? "logs " : "sh ") + id, "container:" + (logs ? "logs:" : "sh:") + id);
		}

		async Task InspectAsync()
		{
			var id = RequireContainer();
			var json = await service.Runtime.InspectAsync(id);
			var window = new Window {
				Title = "Inspect " + id, Width = 640, Height = 480, Owner = SD.Workbench.MainWindow,
				Content = new TextBox { Text = json, IsReadOnly = true, FontFamily = new FontFamily("Menlo"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
			};
			window.Show();
		}

		Task RunDialogAsync()
		{
			var dialog = new FormDialog("New Container", new[] {
				("Image", SelectedImage?.Reference ?? ""), ("Name", ""), ("Ports (8080:80, ...)", ""), ("Environment (K=V, ...)", ""),
				("Volumes (host:container, ...)", ""), ("CPUs", ""), ("Memory (1G)", ""), ("Command", ""),
			}, v => service.Runtime.CliName + " " + string.Join(' ', service.Runtime.RunArguments(ToRunOptions(v)))) { Owner = SD.Workbench.MainWindow };
			if (dialog.ShowDialog() != true)
				return Task.CompletedTask;
			var options = ToRunOptions(dialog.Values);
			return service.ExecuteAsync(r => r.RunAsync(options));
		}

		static RunOptions ToRunOptions(string[] v) => new RunOptions {
			Image = v[0],
			Name = v[1].Length > 0 ? v[1] : null,
			Ports = FormDialog.Split(v[2]),
			Environment = FormDialog.Split(v[3]),
			Volumes = FormDialog.Split(v[4]),
			Cpus = int.TryParse(v[5], out var cpus) ? cpus : null,
			Memory = v[6].Length > 0 ? v[6] : null,
			Command = v[7].Length > 0 ? v[7].Split(' ', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>(),
		};

		Task PullAsync()
		{
			var dialog = new FormDialog("Pull Image", new[] { ("Reference", "docker.io/library/") }) { Owner = SD.Workbench.MainWindow };
			if (dialog.ShowDialog() != true)
				return Task.CompletedTask;
			var reference = dialog.Values[0];
			return service.ExecuteAsync(r => r.PullImageAsync(reference));
		}

		Task BuildAsync()
		{
			var projectDir = ProjectService.CurrentProject?.Directory.ToString() ?? "";
			var dialog = new FormDialog("Build Image", new[] { ("Context directory", projectDir), ("Tag", ""), ("Containerfile (optional)", "") }) { Owner = SD.Workbench.MainWindow };
			if (dialog.ShowDialog() != true)
				return Task.CompletedTask;
			var v = dialog.Values;
			var options = new BuildOptions(v[0], v[1], v[2].Length > 0 ? v[2] : null);
			return service.ExecuteAsync(async r => {
				var output = await r.BuildAsync(options);
				LoggingService.Info("container build: " + output);
			});
		}

		Task DeleteImageAsync()
		{
			var reference = SelectedImage?.Reference ?? throw new ContainerOperationException("Select an image first.");
			if (MessageBox.Show($"Delete image {reference}?", "Delete Image", MessageBoxButton.OKCancel) != MessageBoxResult.OK)
				return Task.CompletedTask;
			return service.ExecuteAsync(r => r.DeleteImageAsync(reference));
		}

		// ---- rows ---------------------------------------------------------------------------------------------

		sealed class ContainerRow
		{
			public ContainerRow(ContainerInfo c)
			{
				Id = c.Id; Image = c.Image; State = c.State.ToString(); Address = c.Address ?? ""; PortsText = string.Join(", ", c.Ports);
				StateValue = c.State;
				Cpus = c.Cpus?.ToString() ?? ""; Memory = c.MemoryBytes is { } m ? $"{m / 1048576} MB" : "";
				StateIcon = SafeIcon(c.State == ContainerState.Running ? "Icons.16x16.StatusRunning" : "Icons.16x16.StatusStopped");
			}
			public string Id { get; }
			public string Image { get; }
			public string State { get; }
			public ContainerState StateValue { get; }
			public string Address { get; }
			public string PortsText { get; }
			public string Cpus { get; }
			public string Memory { get; }
			public ImageSource? StateIcon { get; }
		}

		sealed class ImageRow
		{
			public ImageRow(ImageInfo i) { Reference = i.Reference; Digest = i.Digest ?? ""; SizeText = i.SizeBytes is { } b ? $"{b / 1048576.0:F1} MB" : ""; }
			public string Reference { get; }
			public string Digest { get; }
			public string SizeText { get; }
		}
	}
}
