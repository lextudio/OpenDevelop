using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.HotReload;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// The running WPF program's visual tree, as Visual Studio's Live Visual Tree shows it: its windows and their elements, with
	/// Just My XAML keeping only the elements the program's own XAML made. Selecting an element outlines it in the program and
	/// shows its properties in the <see cref="LivePropertyExplorerPad"/>; a double click goes to its XAML. The WPF Hot Reload
	/// agent reads the tree, so the program must run with Hot Reload, and not be paused by the debugger. While one of the two
	/// windows is shown, the tree follows the program's changes.
	/// </summary>
	[Contribution]
	public sealed class LiveVisualTreePad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.LiveVisualTree}", "PadIcons.ParallelStacks");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => LiveVisualTreeViewModel.Instance.TreeControl, cancellationToken);
	}

	/// <summary>The properties of the element selected in the <see cref="LiveVisualTreePad"/>; a local value can be changed.</summary>
	[Contribution]
	public sealed class LivePropertyExplorerPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.LivePropertyExplorer}", "PadIcons.LocalVariables");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => LiveVisualTreeViewModel.Instance.PropertiesControl, cancellationToken);
	}

	/// <summary>
	/// What both tool windows show. There is one, created on the UI thread when it is first needed.
	/// </summary>
	sealed class LiveVisualTreeViewModel
	{
		static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
		/// <summary>How often a shown window asks whether the tree changed, and how long it waits after no answer.</summary>
		static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
		static readonly TimeSpan PollRetryDelay = TimeSpan.FromSeconds(5);
		/// <summary>How often it asks while the user picks an element in the program.</summary>
		static readonly TimeSpan PickPollInterval = TimeSpan.FromMilliseconds(200);
		const string JustMyXamlProperty = "Debugger.LiveVisualTree.JustMyXaml";

		static LiveVisualTreeViewModel instance;

		public static LiveVisualTreeViewModel Instance => instance ??= new LiveVisualTreeViewModel();

		readonly TreeView tree = new TreeView();
		readonly CheckBox justMyXaml;
		readonly ToggleButton pick;
		readonly TextBlock treeMessage = new TextBlock { Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap };
		readonly ListView properties = new ListView();
		readonly TextBlock propertiesMessage = new TextBlock { Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap };
		readonly ObservableCollection<LiveElement> windows = new ObservableCollection<LiveElement>();
		readonly ObservableCollection<LiveProperty> shownProperties = new ObservableCollection<LiveProperty>();
		readonly DispatcherTimer pollTimer;
		LiveElement selected;
		/// <summary>The element whose properties are listed.</summary>
		LiveElement propertiesElement;
		/// <summary>The program the shown tree is from: another one numbers its elements anew.</summary>
		AgentPipeHotReloadSession treeSession;
		/// <summary>The agent's version of the shown tree; null when it could not be read, or by an agent that counts none.</summary>
		int? TreeVersion {
			get => treeVersion;
			set {
				treeVersion = value;
				// An agent without versions cannot pick either, and its refusal would be an exception in the program
				pick.IsEnabled = value != null;
				if (value == null)
					StopPick();
			}
		}
		int? treeVersion;
		bool treeFailed;
		bool merging;
		bool polling;
		DateTime nextPoll;
		/// <summary>The program in which the user picks an element; null when none is picked.</summary>
		AgentPipeHotReloadSession picking;
		Task refreshing;
		bool refreshAgain;

		/// <summary>The content of the Live Visual Tree.</summary>
		public FrameworkElement TreeControl { get; }

		/// <summary>The content of the Live Property Explorer.</summary>
		public FrameworkElement PropertiesControl { get; }

		LiveVisualTreeViewModel()
		{
			var refresh = new Button { Margin = new Thickness(4, 2, 4, 2), Padding = new Thickness(6, 0, 6, 0) }.Localized(ContentControl.ContentProperty, "${res:MainWindow.Windows.Debug.LiveVisualTree.Refresh}");
			refresh.Click += (_, _) => RefreshAsync().FireAndForget();
			justMyXaml = new CheckBox {
				IsChecked = SD.PropertyService.Get(JustMyXamlProperty, true),
				VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 2, 4, 2),
			}.Localized(ContentControl.ContentProperty, "${res:MainWindow.Windows.Debug.LiveVisualTree.JustMyXaml}");
			justMyXaml.Click += (_, _) => {
				SD.PropertyService.Set(JustMyXamlProperty, justMyXaml.IsChecked == true);
				RefreshAsync().FireAndForget();
			};
			var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
			pick = new ToggleButton {
				Margin = new Thickness(4, 2, 4, 2), Padding = new Thickness(6, 0, 6, 0), IsEnabled = false,
			}.Localized(ContentControl.ContentProperty, "${res:MainWindow.Windows.Debug.LiveVisualTree.SelectElement}").Localized(FrameworkElement.ToolTipProperty, "${res:MainWindow.Windows.Debug.LiveVisualTree.SelectElement.ToolTip}");
			pick.Click += (_, _) => {
				if (pick.IsChecked == true)
					StartPickAsync().FireAndForget();
				else
					StopPick();
			};
			toolbar.Children.Add(refresh);
			toolbar.Children.Add(pick);
			toolbar.Children.Add(justMyXaml);

			var item = new HierarchicalDataTemplate(typeof(LiveElement)) { ItemsSource = new Binding(nameof(LiveElement.Children)) };
			var text = new FrameworkElementFactory(typeof(TextBlock));
			text.SetBinding(TextBlock.TextProperty, new Binding(nameof(LiveElement.Text)));
			item.VisualTree = text;
			tree.ItemTemplate = item;
			var row = new Style(typeof(TreeViewItem), Application.Current?.TryFindResource(typeof(TreeViewItem)) as Style);
			row.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty, new Binding(nameof(LiveElement.IsExpanded)) { Mode = BindingMode.TwoWay }));
			row.Setters.Add(new Setter(TreeViewItem.IsSelectedProperty, new Binding(nameof(LiveElement.IsSelected)) { Mode = BindingMode.TwoWay }));
			tree.ItemContainerStyle = row;
			tree.ItemsSource = windows;
			tree.SelectedItemChanged += (_, _) => {
				// Not the row of an element that is selected already: one made again, or one selected from here
				if (!merging && tree.SelectedItem != selected)
					SelectAsync(tree.SelectedItem as LiveElement).FireAndForget();
			};
			tree.MouseDoubleClick += (_, e) => {
				if (tree.SelectedItem is LiveElement element) {
					OpenXaml(element);
					e.Handled = true;
				}
			};
			tree.KeyDown += (_, e) => {
				if (e.Key == Key.Enter && tree.SelectedItem is LiveElement element) {
					OpenXaml(element);
					e.Handled = true;
				}
			};

			var treePanel = new DockPanel();
			DockPanel.SetDock(toolbar, Dock.Top);
			DockPanel.SetDock(treeMessage, Dock.Top);
			treePanel.Children.Add(toolbar);
			treePanel.Children.Add(treeMessage);
			treePanel.Children.Add(tree);
			TreeControl = treePanel;

			var view = new GridView();
			view.Columns.Add(new GridViewColumn { DisplayMemberBinding = new Binding(nameof(LiveProperty.DisplayName)), Width = 160 }.Localized(GridViewColumn.HeaderProperty, "${res:MainWindow.Windows.Debug.LivePropertyExplorer.Property}"));
			view.Columns.Add(new GridViewColumn { CellTemplate = ValueTemplate(), Width = 200 }.Localized(GridViewColumn.HeaderProperty, "${res:MainWindow.Windows.Debug.LivePropertyExplorer.Value}"));
			view.Columns.Add(new GridViewColumn { DisplayMemberBinding = new Binding(nameof(LiveProperty.Source)), Width = 90 }.Localized(GridViewColumn.HeaderProperty, "${res:MainWindow.Windows.Debug.LivePropertyExplorer.Source}"));
			properties.View = view;
			properties.ItemsSource = shownProperties;
			var propertiesPanel = new DockPanel();
			DockPanel.SetDock(propertiesMessage, Dock.Top);
			propertiesPanel.Children.Add(propertiesMessage);
			propertiesPanel.Children.Add(properties);
			PropertiesControl = propertiesPanel;

			// The tree can be read once the agent answers: when the new session is ready
			HotReloadService.CurrentSessionChanged += (_, _) => {
				if (HotReloadService.CurrentSession is { } session)
					session.StateChanged += (_, state) => {
						if (state == HotReloadSessionState.Ready)
							SD.MainThread.InvokeAsyncAndForget(() => RefreshAsync().FireAndForget());
					};
				SD.MainThread.InvokeAsyncAndForget(() => RefreshAsync().FireAndForget());
			};
			WindowsDebugger.RefreshingPads += () => RefreshAsync().FireAndForget();

			pollTimer = new DispatcherTimer { Interval = PollInterval };
			pollTimer.Tick += (_, _) => PollAsync().FireAndForget();
			void FollowWhileShown()
			{
				UpdatePollTimer();
				if (pollTimer.IsEnabled)
					PollAsync().FireAndForget();
			}
			TreeControl.IsVisibleChanged += (_, _) => FollowWhileShown();
			PropertiesControl.IsVisibleChanged += (_, _) => FollowWhileShown();
			RefreshAsync().FireAndForget();
		}

		/// <summary>A value: a text box for a value that can be set, which sets it on Enter or when it loses the focus.</summary>
		DataTemplate ValueTemplate()
		{
			var box = new FrameworkElementFactory(typeof(TextBox));
			box.SetBinding(TextBox.TextProperty, new Binding(nameof(LiveProperty.Text)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
			box.SetBinding(TextBoxBase.IsReadOnlyProperty, new Binding(nameof(LiveProperty.ReadOnly)) { Mode = BindingMode.OneWay });
			box.SetValue(Control.BorderThicknessProperty, new Thickness(0));
			box.SetValue(Control.BackgroundProperty, Brushes.Transparent);
			box.SetValue(FrameworkElement.MinWidthProperty, 180.0);
			box.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((sender, e) => {
				if (e.Key == Key.Enter && sender is TextBox { DataContext: LiveProperty { ReadOnly: false } property }) {
					SetPropertyAsync(property, property.Text).FireAndForget();
					e.Handled = true;
				}
			}));
			box.AddHandler(UIElement.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((sender, _) => {
				if (sender is TextBox { DataContext: LiveProperty { ReadOnly: false, IsBeingTyped: true } property })
					SetPropertyAsync(property, property.Text).FireAndForget();
			}));
			return new DataTemplate { VisualTree = box };
		}

		/// <summary>The session that reads the tree; null with the reason when there is none, or the program cannot answer now.</summary>
		internal static AgentPipeHotReloadSession Session(out string reason)
		{
			reason = null;
			if (HotReloadService.CurrentSession is not AgentPipeHotReloadSession { Framework: "WPF" } session) {
				reason = StringParser.Parse("${res:MainWindow.Windows.Debug.LiveVisualTree.NoSession}");
				return null;
			}
			if (WindowsDebugger.CurrentSession is { IsPaused: true }) {
				reason = StringParser.Parse("${res:MainWindow.Windows.Debug.LiveVisualTree.Paused}");
				return null;
			}
			return session;
		}

		static string Unavailable(Exception ex)
			=> StringParser.Parse("${res:MainWindow.Windows.Debug.LiveVisualTree.Unavailable}") + " " + ex.Message;

		void ShowTreeMessage(string message)
		{
			treeMessage.Text = message ?? string.Empty;
			treeMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
		}

		void ShowPropertiesMessage(string message)
		{
			propertiesMessage.Text = message ?? string.Empty;
			propertiesMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
		}

		/// <summary>
		/// Reads the tree again; expansion, selection and scroll position stay. One read runs at a time: when one is asked for
		/// during another, the running one reads once more before it ends.
		/// </summary>
		public Task RefreshAsync()
		{
			if (refreshing is { IsCompleted: false }) {
				refreshAgain = true;
				return refreshing;
			}
			return refreshing = RefreshUntilCurrentAsync();
		}

		async Task RefreshUntilCurrentAsync()
		{
			do {
				refreshAgain = false;
				await ReadTreeAsync().ConfigureAwait(true);
			} while (refreshAgain);
		}

		async Task ReadTreeAsync()
		{
			// Another program, or none: the pause of a program keeps its last tree
			if (HotReloadService.CurrentSession != treeSession) {
				ShowElements(Array.Empty<LiveElement>());
				treeSession = null;
				TreeVersion = null;
			}
			var session = Session(out var reason);
			if (session == null) {
				ShowTreeMessage(reason);
				ShowPropertiesMessage(reason);
				return;
			}
			try {
				var json = JsonNode.Parse(await session.SendLiveTreeAsync("tree", null, null, null, RequestTimeout, CancellationToken.None).ConfigureAwait(true));
				if (session != HotReloadService.CurrentSession)
					return;
				var filter = justMyXaml.IsChecked == true;
				treeSession = session;
				TreeVersion = json?["version"]?.GetValue<int>();
				treeFailed = false;
				ShowElements((json?["windows"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
					.SelectMany(window => Read(window, filter, isRoot: true)).ToList());
				ShowTreeMessage(null);
				if (selected != null)
					await LoadPropertiesAsync(selected).ConfigureAwait(true);
				else
					ShowPropertiesMessage(StringParser.Parse("${res:MainWindow.Windows.Debug.LivePropertyExplorer.NoSelection}"));
			} catch (Exception ex) {
				TreeVersion = null;
				treeFailed = true;
				ShowTreeMessage(Unavailable(ex));
			}
		}

		/// <summary>
		/// Lets the user pick an element in the program: it outlines the one under the pointer, and a click selects it here. It ends
		/// with that click, with Esc in the program or here, with the button, with a pause and with the program.
		/// </summary>
		async Task StartPickAsync()
		{
			if (Session(out var reason) is not { } session) {
				StopPick();
				ShowTreeMessage(reason);
				return;
			}
			try {
				// A poll on its way says that nothing is picked, and would end what is started now
				while (polling)
					await Task.Delay(50).ConfigureAwait(true);
				if (pick.IsChecked != true)
					return;
				polling = true;
				try {
					await session.SendLiveTreeAsync("pickStart", null, null, null, RequestTimeout, CancellationToken.None).ConfigureAwait(true);
				} finally {
					polling = false;
				}
				// The button was pressed again meanwhile: the next poll ends it
				if (pick.IsChecked != true)
					return;
				picking = session;
				InputManager.Current.PreNotifyInput += StopPickOnEscape;
				UpdatePollTimer();
			} catch (Exception ex) {
				StopPick();
				ShowTreeMessage(Unavailable(ex));
			}
		}

		/// <summary>The button on the Hot Reload badge in the program: picks an element, or ends that. The window need not be open.</summary>
		internal async Task TogglePickFromProgramAsync()
		{
			if (pick.IsChecked == true) {
				StopPick();
				return;
			}
			// Nobody read this program's tree while the window was closed
			await RefreshAsync().ConfigureAwait(true);
			if (!pick.IsEnabled || pick.IsChecked == true)
				return;
			pick.IsChecked = true;
			await StartPickAsync().ConfigureAwait(true);
		}

		/// <summary>Ends it here; the program ends it with the next poll, which no longer says that an element is picked.</summary>
		void StopPick()
		{
			pick.IsChecked = false;
			if (picking == null)
				return;
			picking = null;
			InputManager.Current.PreNotifyInput -= StopPickOnEscape;
			UpdatePollTimer();
			PollAsync().FireAndForget();
		}

		void StopPickOnEscape(object sender, NotifyInputEventArgs e)
		{
			if (e.StagingItem.Input is KeyEventArgs { Key: Key.Escape } key && key.RoutedEvent == Keyboard.PreviewKeyDownEvent)
				StopPick();
		}

		/// <summary>An auto-hidden window goes away when the program is activated, so a pick goes on without it.</summary>
		void UpdatePollTimer()
		{
			pollTimer.Interval = picking != null ? PickPollInterval : PollInterval;
			pollTimer.IsEnabled = picking != null || TreeControl.IsVisible || PropertiesControl.IsVisible;
		}

		/// <summary>Selects the picked element, or, when Just My XAML hides it, the nearest one above it that is shown.</summary>
		async Task RevealPickedAsync(IReadOnlyList<int> path)
		{
			LiveElement Find()
			{
				var shown = LiveElement.Flatten(windows).ToLookup(e => e.Id);
				return path.Reverse().Select(id => shown[id].FirstOrDefault()).FirstOrDefault(e => e != null);
			}
			var element = Find();
			if (element == null) {
				await RefreshAsync().ConfigureAwait(true);
				element = Find();
			}
			if (element == null)
				return;
			if (!TreeControl.IsVisible)
				SD.Workbench.GetPad(typeof(LiveVisualTreePad))?.BringPadToFront();
			await RevealAsync(element).ConfigureAwait(true);
		}

		void ShowElements(IReadOnlyList<LiveElement> elements)
		{
			merging = true;
			try {
				LiveElement.Merge(windows, elements);
			} finally {
				merging = false;
			}
			selected = selected == null ? null : LiveElement.Flatten(windows).FirstOrDefault(e => e.Id == selected.Id);
			if (selected == null) {
				propertiesElement = null;
				shownProperties.Clear();
			}
		}

		/// <summary>
		/// Asks the agent whether the tree changed since it was read, and only then reads it again. An agent from before this
		/// gave the tree no version: with it, only Refresh reads the tree again.
		/// </summary>
		async Task PollAsync()
		{
			// A pause and the end of the session end a pick; a paused program hears of it with the first poll after it goes on
			if (picking != null && Session(out _) != picking)
				StopPick();
			if (polling || DateTime.UtcNow < nextPoll || Session(out _) is not { } session)
				return;
			polling = true;
			try {
				if (treeVersion is { } version && session == treeSession) {
					// Each poll says whether the user still picks, so the program gets its clicks back whatever happened here
					var json = JsonNode.Parse(await session.SendLiveTreeAsync("poll", picking == session ? "picking" : null, null, null, RequestTimeout, CancellationToken.None).ConfigureAwait(true));
					if (json?["version"]?.GetValue<int>() != version && session == HotReloadService.CurrentSession)
						await RefreshAsync().ConfigureAwait(true);
					if (picking == session && json?["picking"]?.GetValue<bool>() != true) {
						// A click in the program ended it, or Esc there
						StopPick();
						if (json?["picked"] is JsonArray path)
							await RevealPickedAsync(path.Select(id => id.GetValue<int>()).ToList()).ConfigureAwait(true);
					}
				} else if (treeFailed) {
					await RefreshAsync().ConfigureAwait(true);
				}
			} catch (Exception ex) {
				// The program was paused meanwhile, is busy or has ended: the tree it had stays
				LoggingService.Debug("Live Visual Tree: no answer: " + ex.Message);
				nextPoll = DateTime.UtcNow + PollRetryDelay;
			} finally {
				polling = false;
			}
			if (treeFailed)
				nextPoll = DateTime.UtcNow + PollRetryDelay;
		}

		/// <summary>The element, or with Just My XAML, when no XAML of the program made it, the elements under it that one did.</summary>
		static IEnumerable<LiveElement> Read(JsonObject node, bool justMyXaml, bool isRoot = false)
		{
			var children = (node["children"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().SelectMany(child => Read(child, justMyXaml)).ToList();
			var file = node["file"]?.GetValue<string>();
			if (justMyXaml && !isRoot && !IsProgramXaml(file))
				return children;
			// A tooltip, for one, that no XAML of the program made
			if (justMyXaml && children.Count == 0 && node["popup"]?.GetValue<bool>() == true && !IsProgramXaml(file))
				return children;
			var element = new LiveElement {
				Id = node["id"]!.GetValue<int>(),
				Type = node["type"]?.GetValue<string>(),
				FullType = node["fullType"]?.GetValue<string>(),
				Name = node["name"]?.GetValue<string>(),
				File = file,
				Line = node["line"]?.GetValue<int>() ?? 0,
			};
			foreach (var child in children)
				element.Children.Add(child);
			return new[] { element };
		}

		/// <summary>XAML of the program: a XAML file of the solution (also when the build recorded only its pack URI).</summary>
		static bool IsProgramXaml(string file) => !string.IsNullOrEmpty(file) && SolutionFile(file) != null;

		/// <summary>The solution's file a recorded XAML location names: its path, or a pack URI's component path.</summary>
		static string SolutionFile(string file)
		{
			var solution = SD.ProjectService.CurrentSolution;
			if (string.IsNullOrEmpty(file) || solution == null)
				return null;
			var files = solution.Projects.SelectMany(project => project.Items.OfType<FileProjectItem>()).Select(item => item.FileName.ToString());
			if (Path.IsPathRooted(file))
				return files.FirstOrDefault(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase)) ?? (File.Exists(file) ? file : null);
			// pack://application:,,,/Assembly;component/Folder/File.xaml
			var component = file.IndexOf(";component/", StringComparison.OrdinalIgnoreCase);
			var relative = (component >= 0 ? file.Substring(component + ";component/".Length) : file).Replace('/', Path.DirectorySeparatorChar);
			return files.FirstOrDefault(f => f.EndsWith(Path.DirectorySeparatorChar + relative, StringComparison.OrdinalIgnoreCase));
		}

		/// <summary>Selects the element's row, with the rows above it expanded, and scrolls to it.</summary>
		Task RevealAsync(LiveElement element)
		{
			foreach (var other in LiveElement.Flatten(windows).Where(e => e.IsSelected && e != element))
				other.IsSelected = false;
			selected = element;
			for (var parent = element.Parent; parent != null; parent = parent.Parent)
				parent.IsExpanded = true;
			element.IsSelected = true;
			ScrollTo(element);
			return SelectAsync(element);
		}

		void ScrollTo(LiveElement element)
		{
			var path = new Stack<LiveElement>();
			for (var at = element; at != null; at = at.Parent)
				path.Push(at);
			ItemsControl container = tree;
			foreach (var step in path) {
				// The rows under one that was just expanded are made by the layout
				container.UpdateLayout();
				container = container.ItemContainerGenerator.ContainerFromItem(step) as ItemsControl;
				if (container == null)
					return;
			}
			// Its own line, not all that is expanded under it
			container.BringIntoView(new Rect(0, 0, 1, container.FontSize * 1.5));
		}

		async Task SelectAsync(LiveElement element)
		{
			selected = element;
			if (element == null)
				return;
			if (Session(out _) is { } session) {
				try {
					await session.SendLiveTreeAsync("highlight", element.Id.ToString(), null, null, RequestTimeout, CancellationToken.None).ConfigureAwait(true);
				} catch (Exception ex) {
					LoggingService.Debug("Live Visual Tree: no outline for " + element.Text + ": " + ex.Message);
				}
			}
			await LoadPropertiesAsync(element).ConfigureAwait(true);
		}

		async Task LoadPropertiesAsync(LiveElement element)
		{
			var session = Session(out var reason);
			if (session == null) {
				ShowPropertiesMessage(reason);
				return;
			}
			try {
				var json = JsonNode.Parse(await session.SendLiveTreeAsync("properties", element.Id.ToString(), null, null, RequestTimeout, CancellationToken.None).ConfigureAwait(true));
				var list = (json?["properties"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(p => new LiveProperty(p["value"]?.GetValue<string>(), p["source"]?.GetValue<string>()) {
					Name = p["name"]?.GetValue<string>(),
					Owner = p["owner"]?.GetValue<string>(),
					Type = p["type"]?.GetValue<string>(),
					ReadOnly = p["readOnly"]?.GetValue<bool>() ?? true,
					Attached = p["attached"]?.GetValue<bool>() ?? false,
				})
				// Those set on the element first, as Visual Studio lists them, then the rest by name
				.OrderBy(p => p.Source == "Local" || p.Source == "Binding" ? 0 : 1).ThenBy(p => p.DisplayName, StringComparer.Ordinal).ToList();
				// Another element was selected meanwhile
				if (selected?.Id != element.Id || session != HotReloadService.CurrentSession)
					return;
				if (propertiesElement?.Id != element.Id)
					shownProperties.Clear();
				propertiesElement = element;
				LiveProperty.Merge(shownProperties, list);
				ShowPropertiesMessage(element.Text);
			} catch (Exception ex) {
				if (selected?.Id != element.Id)
					return;
				propertiesElement = null;
				shownProperties.Clear();
				ShowPropertiesMessage(Unavailable(ex));
			}
		}

		async Task<string> SetPropertyAsync(LiveProperty property, string text)
		{
			// The one listed, which a click on another row can have left while the box still had the focus
			var element = propertiesElement;
			if (element == null || Session(out _) is not { } session)
				return null;
			try {
				var json = JsonNode.Parse(await session.SendLiveTreeAsync("setProperty", element.Id.ToString(), property.Attached ? property.Owner + "." + property.Name : property.Name, text, RequestTimeout, CancellationToken.None).ConfigureAwait(true));
				var taken = json?["value"]?.GetValue<string>();
				property.Set(taken);
				await LoadPropertiesAsync(element).ConfigureAwait(true);
				return taken;
			} catch (Exception ex) {
				ShowPropertiesMessage(Unavailable(ex));
				return null;
			}
		}

		/// <summary>Goes to the XAML that made the element; false when that is not a file of the solution or on disk.</summary>
		static bool OpenXaml(LiveElement element)
		{
			var file = SolutionFile(element.File);
			if (file == null || !File.Exists(file))
				return false;
			SD.FileService.JumpToFilePosition(FileName.Create(file), Math.Max(1, element.Line), 1);
			return true;
		}

		/// <summary>What "od.debug.live-tree" reports: each element shown, in order, with its depth.</summary>
		internal async Task<object> GetSnapshotAsync(bool? justMyXamlFilter)
		{
			if (justMyXamlFilter is { } filter) {
				justMyXaml.IsChecked = filter;
				SD.PropertyService.Set(JustMyXamlProperty, filter);
			}
			await RefreshAsync().ConfigureAwait(true);
			var rows = new List<object>();
			void Add(LiveElement element, int depth)
			{
				rows.Add(new { element.Id, Depth = depth, element.Type, element.Name, File = element.File == null ? null : SolutionFile(element.File) ?? element.File, element.Line });
				foreach (var child in element.Children)
					Add(child, depth + 1);
			}
			foreach (var window in windows)
				Add(window, 0);
			return new { Message = treeMessage.Visibility == Visibility.Visible ? treeMessage.Text : null, JustMyXaml = justMyXaml.IsChecked == true, Elements = rows };
		}

		/// <summary>What "od.debug.live-tree-select" does: selects the first element with the x:Name and reports its properties.</summary>
		internal async Task<object> SelectByNameAsync(string name)
		{
			LiveElement Find() => LiveElement.Flatten(windows).FirstOrDefault(e => e.Name == name);
			var element = Find();
			if (element == null) {
				await RefreshAsync().ConfigureAwait(true);
				element = Find();
			}
			if (element == null)
				return new { Success = false };
			await RevealAsync(element).ConfigureAwait(true);
			return new { Success = true, Properties = shownProperties.Select(p => new { p.Name, p.DisplayName, p.Value, p.Source, p.ReadOnly }) };
		}

		/// <summary>What "od.debug.live-tree-set" does: sets a property of the selected element as its value box does.</summary>
		internal async Task<object> SetSelectedPropertyAsync(string name, string value)
		{
			var property = shownProperties.FirstOrDefault(p => p.DisplayName == name);
			if (property == null || property.ReadOnly)
				return new { Success = false };
			var taken = await SetPropertyAsync(property, value).ConfigureAwait(true);
			return new { Success = taken != null, Value = taken };
		}

		/// <summary>What "od.debug.live-tree-type" does: types into a property's value box, without Enter and without leaving it.</summary>
		internal object TypeProperty(string name, string text)
		{
			var property = shownProperties.FirstOrDefault(p => p.DisplayName == name);
			if (property == null || property.ReadOnly)
				return new { Success = false };
			property.Text = text;
			return new { Success = true };
		}

		/// <summary>What "od.debug.live-tree-shown" reports: the windows as they are now, without reading the program's tree.</summary>
		internal object GetShown(double? scrollTo)
		{
			var scroll = Descendants(tree).OfType<ScrollViewer>().FirstOrDefault();
			if (scrollTo is { } offset && scroll != null) {
				scroll.ScrollToVerticalOffset(offset);
				scroll.UpdateLayout();
			}
			return new {
				Following = pollTimer.IsEnabled && treeVersion != null,
				Picking = picking != null,
				PickPressed = pick.IsChecked == true,
				Message = treeMessage.Visibility == Visibility.Visible ? treeMessage.Text : null,
				SelectedRowInView = IsInView(scroll),
				ScrollOffset = scroll?.VerticalOffset,
				SelectedRow = (tree.SelectedItem as LiveElement)?.Id,
				Elements = LiveElement.Flatten(windows).Select(e => new { e.Id, e.Type, e.Name, e.IsExpanded, e.IsSelected }),
				Properties = shownProperties.Select(p => new { p.DisplayName, p.Value, p.Text }),
			};
		}

		/// <summary>Whether the user sees the selected row's line; null when none is selected.</summary>
		bool? IsInView(ScrollViewer scroll)
		{
			var row = Descendants(tree).OfType<TreeViewItem>().FirstOrDefault(item => item.IsSelected);
			if (row == null || scroll == null)
				return null;
			var top = row.TranslatePoint(new Point(), scroll).Y;
			return top >= -1 && top < scroll.ViewportHeight;
		}

		/// <summary>What "od.debug.live-tree-pick" does: a click on the button that lets the user pick an element in the program.</summary>
		internal async Task<object> TogglePickAsync()
		{
			if (!pick.IsEnabled)
				return new { Picking = false };
			pick.IsChecked = pick.IsChecked != true;
			if (pick.IsChecked == true)
				await StartPickAsync().ConfigureAwait(true);
			else
				StopPick();
			return new { Picking = picking != null };
		}

		static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
		{
			for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
				var child = VisualTreeHelper.GetChild(parent, i);
				yield return child;
				foreach (var inside in Descendants(child))
					yield return inside;
			}
		}

		/// <summary>What "od.debug.live-tree-open" does: a double click on the selected element.</summary>
		internal object OpenSelected() => new { Success = selected != null && OpenXaml(selected) };
	}
}
