using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Workbench;
using Microsoft.VisualStudio.Threading;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The pad of an extension tool window (doc/technotes/extensibility-v2-design.md, phase 4): it asks for the content
	/// off the UI thread, then parses the XAML on the UI thread and binds it to the session's data context. The XAML is
	/// parsed with the IDE's own XAML reader, so it may name only framework types; nothing of the extension is loaded.
	/// </summary>
	public sealed class ExtensionToolWindowPad : IPadContent, IPadContentTitle
	{
		/// <summary>How many times in a row the content is created again after its process ended quickly, before giving up.</summary>
		public const int MaxRestarts = 3;

		/// <summary>A render that lasts this long before its process ends resets the count of restarts in a row.</summary>
		public static readonly TimeSpan StableAfter = TimeSpan.FromSeconds(30);

		readonly ContentControl control = new ContentControl();
		readonly Func<CancellationToken, Task<ToolWindowSession>> createSession;
		ToolWindowSession session;
		bool disposed;

		public ExtensionToolWindowPad(Type toolWindowType, Func<CancellationToken, Task<ToolWindowSession>> createSession)
		{
			ToolWindowType = toolWindowType ?? throw new ArgumentNullException(nameof(toolWindowType));
			this.createSession = createSession ?? throw new ArgumentNullException(nameof(createSession));
			control.IsVisibleChanged += (sender, e) => {
				// The toolbar's items show their commands' EnabledWhen/VisibleWhen as of when the pad is shown.
				if ((bool)e.NewValue && ToolBar != null)
					ToolBarService.UpdateStatus(ToolBar.ItemsSource);
				session?.SetVisible((bool)e.NewValue);
			};
			Loaded = LoadAsync(0);
		}

		// Creates the session off the UI thread, renders it, and when its add-in host process ends, renders a new one
		// (the host is started again), up to MaxRestarts times in a row while each render ends within StableAfter.
		Task LoadAsync(int restarts)
		{
			return SD.JoinableTaskFactory.RunAsync(async () => {
				await TaskScheduler.Default;
				ToolWindowSession created;
				try {
					created = await createSession(CancellationToken.None).ConfigureAwait(false);
				} catch (Exception ex) {
					await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
					ShowError(ex);
					return;
				}
				await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
				if (disposed) {
					created.Dispose();
					return;
				}
				session = created;
				created.TitleChanged += OnSessionTitleChanged;
				if (created.Title != null)
					OnSessionTitleChanged(created, EventArgs.Empty);
				try {
					var root = (FrameworkElement)XamlReader.Parse(created.Xaml);
					AddXamlFragmentTemplate(root.Resources);
					root.DataContext = created.DataContext;
					Root = root;
					control.Content = root;
					RootChanged?.Invoke(this, EventArgs.Empty);
				} catch (Exception ex) {
					ShowError(ex);
					return;
				}
				// A content rendered into an already visible pad gets no IsVisibleChanged.
				if (control.IsVisible)
					created.SetVisible(true);
				_ = RestartWhenEndedAsync(created, restarts, System.Diagnostics.Stopwatch.StartNew());
			}).Task;
		}

		async Task RestartWhenEndedAsync(ToolWindowSession ended, int restarts, System.Diagnostics.Stopwatch rendered)
		{
			try {
				await ended.Ended.ConfigureAwait(false);
			} catch {
				// A crash faults the task; either way the content is gone.
			}
			await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
			if (disposed || session != ended)
				return;
			session = null;
			ended.TitleChanged -= OnSessionTitleChanged;
			ended.Dispose();
			Root = null;
			if (rendered.Elapsed >= StableAfter)
				restarts = 0;
			if (restarts >= MaxRestarts) {
				ShowError(new InvalidOperationException(string.Format(ResourceText.Get("ExtensionToolWindow.EndedRepeatedly", "The extension's process ended {0} times in a row."), restarts + 1)));
				return;
			}
			LoggingService.Warn("Extension tool window " + ToolWindowType.FullName + " lost its process; creating it again.");
			Restarts++;
			control.Content = new TextBlock { Text = ResourceText.Get("ExtensionToolWindow.Restarting", "Restarting the extension..."), Margin = new Thickness(8) };
			Loaded = LoadAsync(restarts + 1);
		}

		void ShowError(Exception ex)
		{
			LoggingService.Error("Extension tool window " + ToolWindowType.FullName + " failed to load", ex);
			control.Content = new TextBlock { Text = string.Format(ResourceText.Get("ExtensionToolWindow.LoadFailed", "The tool window failed to load: {0}"), ex.Message), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) };
		}

		void OnSessionTitleChanged(object sender, EventArgs e)
		{
			var from = (ToolWindowSession)sender;
			SD.MainThread.InvokeAsyncAndForget(() => {
				string title = from.Title == null ? null : ExtensionText.ToResourceReference(from.Title);
				if (disposed || from != session || title == null || title == Title)
					return;
				Title = title;
				TitleChanged?.Invoke(this, EventArgs.Empty);
			});
		}

		public Type ToolWindowType { get; }

		/// <summary>The title the extension set (a <c>${res:...}</c> reference is parsed by the window showing it), or null.</summary>
		public string Title { get; private set; }

		/// <summary>Raised on the main thread when <see cref="Title"/> changes.</summary>
		public event EventHandler TitleChanged;

		/// <summary>Completes when the latest content was rendered or its failure shown.</summary>
		public Task Loaded { get; private set; }

		/// <summary>How many times the content was created again after its process ended.</summary>
		public int Restarts { get; private set; }

		/// <summary>The parsed XAML root, or null until it is rendered (or when loading failed).</summary>
		public FrameworkElement Root { get; private set; }

		/// <summary>Raised on the main thread each time content is rendered: the first time and after a restart.</summary>
		public event EventHandler RootChanged;

		/// <summary>The AddInTree path of a tool window's toolbar (OpenDevelop.Extensibility.Build writes the same path).</summary>
		public static string ToolBarPath(Type toolWindowType) => ToolBarPath(toolWindowType, Dock.Top);

		/// <summary>
		/// The AddInTree path of a tool window's toolbar on one edge: <c>.../ToolBar</c> on top, else
		/// <c>.../LeftToolBar</c>, <c>.../RightToolBar</c> or <c>.../BottomToolBar</c> (as CommandPlacement.PadToolBar writes them).
		/// </summary>
		public static string ToolBarPath(Type toolWindowType, Dock edge)
			=> "/SharpDevelop/Pads/" + toolWindowType.FullName.Replace('+', '.') + "/" + (edge == Dock.Top ? "" : edge.ToString()) + "ToolBar";

		/// <summary>The toolbar beside the content, or null when the tool window has none; built with <see cref="Control"/>.</summary>
		public ToolBar ToolBar { get; private set; }

		/// <summary>The edge <see cref="ToolBar"/> sits on.</summary>
		public Dock ToolBarEdge { get; private set; } = Dock.Top;

		DockPanel host;

		// Built on first use (on the UI thread): the toolbar's commands run with this pad as their caller.
		public object Control {
			get {
				if (host == null) {
					host = new DockPanel { LastChildFill = true };
					foreach (Dock edge in new[] { Dock.Top, Dock.Left, Dock.Right, Dock.Bottom }) {
						string path = ToolBarPath(ToolWindowType, edge);
						if (SD.AddInTree.GetTreeNode(path, false) == null)
							continue;
						ToolBar = ToolBarService.CreateToolBar(host, this, path);
						ToolBarEdge = edge;
						// A ToolBar takes its orientation from its tray, so a side toolbar sits in a vertical one.
						UIElement bar = ToolBar;
						if (edge is Dock.Left or Dock.Right)
							bar = new ToolBarTray { Orientation = Orientation.Vertical, ToolBars = { ToolBar } };
						DockPanel.SetDock(bar, edge);
						host.Children.Add(bar);
						break;
					}
					host.Children.Add(control);
				}
				return host;
			}
		}

		// What an in-process tool window wraps in a WpfControlWrapper; remote content has neither.
		WpfControlWrapper.ControlModel WrappedControl => session?.DataContext as WpfControlWrapper.ControlModel;

		public object InitiallyFocusedControl => WrappedControl?.InitiallyFocusedControl;

		/// <summary>The wrapped control when it is a <paramref name="serviceType"/>, else the service it provides.</summary>
		public object GetService(Type serviceType)
		{
			FrameworkElement wrapped = WrappedControl?.Control;
			return serviceType.IsInstanceOfType(wrapped) ? wrapped : (wrapped as IServiceProvider)?.GetService(serviceType);
		}

		/// <summary>
		/// Lets a <see cref="OpenDevelop.Extensibility.ToolWindows.XamlFragment"/> in the data context show as its parsed XAML
		/// wherever content is presented (an implicit data template); XAML that does not parse shows its error as text.
		/// </summary>
		public static void AddXamlFragmentTemplate(ResourceDictionary resources)
		{
			var key = new DataTemplateKey(typeof(OpenDevelop.Extensibility.ToolWindows.XamlFragment));
			if (resources.Contains(key))
				return;
			var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
			presenter.SetBinding(ContentPresenter.ContentProperty, new System.Windows.Data.Binding { Converter = XamlFragmentConverter.Instance });
			resources.Add(key, new DataTemplate(typeof(OpenDevelop.Extensibility.ToolWindows.XamlFragment)) { VisualTree = presenter });
		}

		/// <summary>Parses a fragment into a new element each time it is shown.</summary>
		public sealed class XamlFragmentConverter : System.Windows.Data.IValueConverter
		{
			public static readonly XamlFragmentConverter Instance = new XamlFragmentConverter();

			public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
			{
				if (value is not OpenDevelop.Extensibility.ToolWindows.XamlFragment fragment)
					return value;
				try {
					return XamlReader.Parse(fragment.Xaml);
				} catch (Exception ex) when (ex is XamlParseException || ex is System.Xml.XmlException) {
					return new TextBlock { Text = ex.Message };
				}
			}

			public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
				=> throw new NotSupportedException();
		}

		public void Dispose()
		{
			disposed = true;
			if (session != null)
				session.TitleChanged -= OnSessionTitleChanged;
			session?.Dispose();
			session = null;
		}
	}
}
