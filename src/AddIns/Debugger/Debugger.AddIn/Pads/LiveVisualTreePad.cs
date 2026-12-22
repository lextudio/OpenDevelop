using System;
using System.Collections.Generic;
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
	/// agent reads the tree, so the program must run with Hot Reload, and not be paused by the debugger.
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

	/// <summary>An element of the live visual tree, with the elements under it that the current filter shows.</summary>
	public sealed class LiveElement
	{
		public int Id { get; init; }
		public string Type { get; init; }
		public string FullType { get; init; }
		public string Name { get; init; }
		/// <summary>The XAML that made it: a file path, or a pack URI when the build recorded no path; null when not known.</summary>
		public string File { get; init; }
		public int Line { get; init; }
		public List<LiveElement> Children { get; } = new List<LiveElement>();
		public string Text => string.IsNullOrEmpty(Name) ? Type : Type + " \"" + Name + "\"";
	}

	/// <summary>A property of the selected element, as the Live Property Explorer lists it.</summary>
	public sealed class LiveProperty
	{
		public string Name { get; init; }
		public string Owner { get; init; }
		public string Type { get; init; }
		public string Value { get; set; }
		public string Source { get; init; }
		public bool ReadOnly { get; init; }
		public bool Attached { get; init; }
		public string DisplayName => Attached ? Owner + "." + Name : Name;
		public bool CanEdit => !ReadOnly;
	}

	/// <summary>
	/// What both tool windows show. There is one, created on the UI thread when it is first needed.
	/// </summary>
	sealed class LiveVisualTreeViewModel
	{
		static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
		const string JustMyXamlProperty = "Debugger.LiveVisualTree.JustMyXaml";

		static LiveVisualTreeViewModel instance;

		public static LiveVisualTreeViewModel Instance => instance ??= new LiveVisualTreeViewModel();

		readonly TreeView tree = new TreeView();
		readonly CheckBox justMyXaml;
		readonly TextBlock treeMessage = new TextBlock { Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap };
		readonly ListView properties = new ListView();
		readonly TextBlock propertiesMessage = new TextBlock { Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap };
		IReadOnlyList<LiveElement> windows = Array.Empty<LiveElement>();
		LiveElement selected;

		/// <summary>The content of the Live Visual Tree.</summary>
		public FrameworkElement TreeControl { get; }

		/// <summary>The content of the Live Property Explorer.</summary>
		public FrameworkElement PropertiesControl { get; }

		LiveVisualTreeViewModel()
		{
			var refresh = new Button { Content = StringParser.Parse("${res:MainWindow.Windows.Debug.LiveVisualTree.Refresh}"), Margin = new Thickness(4, 2, 4, 2), Padding = new Thickness(6, 0, 6, 0) };
			refresh.Click += (_, _) => RefreshAsync().FireAndForget();
			justMyXaml = new CheckBox {
				Content = StringParser.Parse("${res:MainWindow.Windows.Debug.LiveVisualTree.JustMyXaml}"),
				IsChecked = SD.PropertyService.Get(JustMyXamlProperty, true),
				VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 2, 4, 2),
			};
			justMyXaml.Click += (_, _) => {
				SD.PropertyService.Set(JustMyXamlProperty, justMyXaml.IsChecked == true);
				RefreshAsync().FireAndForget();
			};
			var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
			toolbar.Children.Add(refresh);
			toolbar.Children.Add(justMyXaml);

			var item = new HierarchicalDataTemplate(typeof(LiveElement)) { ItemsSource = new Binding(nameof(LiveElement.Children)) };
			var text = new FrameworkElementFactory(typeof(TextBlock));
			text.SetBinding(TextBlock.TextProperty, new Binding(nameof(LiveElement.Text)));
			item.VisualTree = text;
			tree.ItemTemplate = item;
			tree.SelectedItemChanged += (_, _) => SelectAsync(tree.SelectedItem as LiveElement).FireAndForget();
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
			view.Columns.Add(new GridViewColumn { Header = StringParser.Parse("${res:MainWindow.Windows.Debug.LivePropertyExplorer.Property}"), DisplayMemberBinding = new Binding(nameof(LiveProperty.DisplayName)), Width = 160 });
			view.Columns.Add(new GridViewColumn { Header = StringParser.Parse("${res:MainWindow.Windows.Debug.LivePropertyExplorer.Value}"), CellTemplate = ValueTemplate(), Width = 200 });
			view.Columns.Add(new GridViewColumn { Header = StringParser.Parse("${res:MainWindow.Windows.Debug.LivePropertyExplorer.Source}"), DisplayMemberBinding = new Binding(nameof(LiveProperty.Source)), Width = 90 });
			properties.View = view;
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
			RefreshAsync().FireAndForget();
		}

		/// <summary>A value: a text box for a value that can be set, which sets it on Enter or when it loses the focus.</summary>
		DataTemplate ValueTemplate()
		{
			var box = new FrameworkElementFactory(typeof(TextBox));
			box.SetBinding(TextBox.TextProperty, new Binding(nameof(LiveProperty.Value)) { Mode = BindingMode.OneWay });
			box.SetBinding(TextBoxBase.IsReadOnlyProperty, new Binding(nameof(LiveProperty.ReadOnly)));
			box.SetValue(Control.BorderThicknessProperty, new Thickness(0));
			box.SetValue(Control.BackgroundProperty, System.Windows.Media.Brushes.Transparent);
			box.SetValue(FrameworkElement.MinWidthProperty, 180.0);
			box.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((sender, e) => {
				if (e.Key == Key.Enter && sender is TextBox { DataContext: LiveProperty property } textBox) {
					SetPropertyAsync(property, textBox.Text).FireAndForget();
					e.Handled = true;
				}
			}));
			box.AddHandler(UIElement.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((sender, _) => {
				if (sender is TextBox { DataContext: LiveProperty { ReadOnly: false } property } textBox && textBox.Text != property.Value)
					SetPropertyAsync(property, textBox.Text).FireAndForget();
			}));
			return new DataTemplate { VisualTree = box };
		}

		/// <summary>The session that reads the tree; null with the reason when there is none, or the program cannot answer now.</summary>
		static AgentPipeHotReloadSession Session(out string reason)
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

		/// <summary>Reads the tree again and keeps the selection when its element is still there.</summary>
		public async Task<IReadOnlyList<LiveElement>> RefreshAsync()
		{
			var session = Session(out var reason);
			if (session == null) {
				// A pause keeps the last tree; with no program there is none
				if (HotReloadService.CurrentSession == null) {
					windows = Array.Empty<LiveElement>();
					tree.ItemsSource = null;
					properties.ItemsSource = null;
					selected = null;
				}
				ShowTreeMessage(reason);
				ShowPropertiesMessage(reason);
				return windows;
			}
			try {
				var json = JsonNode.Parse(await session.SendLiveTreeAsync("tree", null, null, null, RequestTimeout, CancellationToken.None).ConfigureAwait(true));
				var filter = justMyXaml.IsChecked == true;
				windows = (json?["windows"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
					.Select(window => Read(window, filter, isRoot: true).Single()).ToList();
				var keep = selected?.Id;
				tree.ItemsSource = windows;
				ShowTreeMessage(null);
				selected = keep is { } id ? Flatten(windows).FirstOrDefault(e => e.Id == id) : null;
				if (selected != null)
					await LoadPropertiesAsync(selected).ConfigureAwait(true);
				else
					ShowPropertiesMessage(StringParser.Parse("${res:MainWindow.Windows.Debug.LivePropertyExplorer.NoSelection}"));
			} catch (Exception ex) {
				ShowTreeMessage(Unavailable(ex));
			}
			return windows;
		}

		/// <summary>The element, or with Just My XAML, when no XAML of the program made it, the elements under it that one did.</summary>
		static IEnumerable<LiveElement> Read(JsonObject node, bool justMyXaml, bool isRoot = false)
		{
			var children = (node["children"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().SelectMany(child => Read(child, justMyXaml)).ToList();
			var file = node["file"]?.GetValue<string>();
			if (justMyXaml && !isRoot && !IsProgramXaml(file))
				return children;
			var element = new LiveElement {
				Id = node["id"]!.GetValue<int>(),
				Type = node["type"]?.GetValue<string>(),
				FullType = node["fullType"]?.GetValue<string>(),
				Name = node["name"]?.GetValue<string>(),
				File = file,
				Line = node["line"]?.GetValue<int>() ?? 0,
			};
			element.Children.AddRange(children);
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

		static IEnumerable<LiveElement> Flatten(IEnumerable<LiveElement> elements)
			=> elements.SelectMany(e => new[] { e }.Concat(Flatten(e.Children)));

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

		async Task<IReadOnlyList<LiveProperty>> LoadPropertiesAsync(LiveElement element)
		{
			var session = Session(out var reason);
			if (session == null) {
				ShowPropertiesMessage(reason);
				return Array.Empty<LiveProperty>();
			}
			try {
				var json = JsonNode.Parse(await session.SendLiveTreeAsync("properties", element.Id.ToString(), null, null, RequestTimeout, CancellationToken.None).ConfigureAwait(true));
				var list = (json?["properties"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(p => new LiveProperty {
					Name = p["name"]?.GetValue<string>(),
					Owner = p["owner"]?.GetValue<string>(),
					Type = p["type"]?.GetValue<string>(),
					Value = p["value"]?.GetValue<string>(),
					Source = p["source"]?.GetValue<string>(),
					ReadOnly = p["readOnly"]?.GetValue<bool>() ?? true,
					Attached = p["attached"]?.GetValue<bool>() ?? false,
				})
				// Those set on the element first, as Visual Studio lists them, then the rest by name
				.OrderBy(p => p.Source == "Local" || p.Source == "Binding" ? 0 : 1).ThenBy(p => p.DisplayName, StringComparer.Ordinal).ToList();
				properties.ItemsSource = list;
				ShowPropertiesMessage(element.Text);
				return list;
			} catch (Exception ex) {
				properties.ItemsSource = null;
				ShowPropertiesMessage(Unavailable(ex));
				return Array.Empty<LiveProperty>();
			}
		}

		async Task<string> SetPropertyAsync(LiveProperty property, string text)
		{
			var element = selected;
			if (element == null || Session(out _) is not { } session)
				return null;
			try {
				var json = JsonNode.Parse(await session.SendLiveTreeAsync("setProperty", element.Id.ToString(), property.Attached ? property.Owner + "." + property.Name : property.Name, text, RequestTimeout, CancellationToken.None).ConfigureAwait(true));
				await LoadPropertiesAsync(element).ConfigureAwait(true);
				return json?["value"]?.GetValue<string>();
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
			var elements = await RefreshAsync().ConfigureAwait(true);
			var rows = new List<object>();
			void Add(LiveElement element, int depth)
			{
				rows.Add(new { element.Id, Depth = depth, element.Type, element.Name, File = element.File == null ? null : SolutionFile(element.File) ?? element.File, element.Line });
				foreach (var child in element.Children)
					Add(child, depth + 1);
			}
			foreach (var window in elements)
				Add(window, 0);
			return new { Message = treeMessage.Visibility == Visibility.Visible ? treeMessage.Text : null, JustMyXaml = justMyXaml.IsChecked == true, Elements = rows };
		}

		/// <summary>What "od.debug.live-tree-select" does: selects the first element with the x:Name and reports its properties.</summary>
		internal async Task<object> SelectByNameAsync(string name)
		{
			var element = Flatten(windows).FirstOrDefault(e => e.Name == name)
				?? Flatten(await RefreshAsync().ConfigureAwait(true)).FirstOrDefault(e => e.Name == name);
			if (element == null)
				return new { Success = false };
			selected = element;
			await SelectAsync(element).ConfigureAwait(true);
			var list = properties.ItemsSource as IReadOnlyList<LiveProperty> ?? Array.Empty<LiveProperty>();
			return new { Success = true, Properties = list.Select(p => new { p.Name, p.DisplayName, p.Value, p.Source, p.ReadOnly }) };
		}

		/// <summary>What "od.debug.live-tree-set" does: sets a property of the selected element as its value box does.</summary>
		internal async Task<object> SetSelectedPropertyAsync(string name, string value)
		{
			var property = (properties.ItemsSource as IReadOnlyList<LiveProperty>)?.FirstOrDefault(p => p.DisplayName == name);
			if (property == null || property.ReadOnly)
				return new { Success = false };
			var taken = await SetPropertyAsync(property, value).ConfigureAwait(true);
			return new { Success = taken != null, Value = taken };
		}

		/// <summary>What "od.debug.live-tree-open" does: a double click on the selected element.</summary>
		internal object OpenSelected() => new { Success = selected != null && OpenXaml(selected) };
	}
}
