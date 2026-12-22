using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Debugger.AddIn.Service.Dap;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// The program's tasks that have not finished, as Visual Studio's Tasks window lists them: the async methods that wait at an
	/// await, and the tasks a thread runs or that wait to start. A double click goes to where the task runs or waits.
	/// </summary>
	[Contribution]
	public sealed class TasksPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.Tasks}", "PadIcons.Threads");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => TasksPadViewModel.Instance.Control, cancellationToken);
	}

	public sealed class TaskItem
	{
		public DapTaskInfo Info { get; }
		public string ID => Info.Id?.ToString() ?? string.Empty;
		public string Name => Info.Name;
		public string StatusText { get; }
		public string Location => string.IsNullOrEmpty(Info.FilePath) || Info.Line <= 0 ? string.Empty : Path.GetFileName(Info.FilePath) + ":" + Info.Line;
		public string Thread { get; }

		public TaskItem(DapTaskInfo task, IReadOnlyDictionary<int, string> threadNames)
		{
			Info = task;
			StatusText = task.Status switch {
				"active" => StringParser.Parse("${res:MainWindow.Windows.Debug.Tasks.Active}"),
				"awaiting" => StringParser.Parse("${res:MainWindow.Windows.Debug.Tasks.Awaiting}"),
				"scheduled" => StringParser.Parse("${res:MainWindow.Windows.Debug.Tasks.Scheduled}"),
				_ => task.Status,
			};
			Thread = task.ThreadId is { } id ? id + (threadNames.TryGetValue(id, out var name) && !string.IsNullOrEmpty(name) ? " (" + name + ")" : string.Empty) : string.Empty;
		}
	}

	/// <summary>
	/// What the <see cref="TasksPad"/> tool window shows. There is one, created on the UI thread when it is first needed.
	/// </summary>
	sealed class TasksPadViewModel
	{
		readonly ListView listView;

		static TasksPadViewModel instance;

		public static TasksPadViewModel Instance => instance ??= new TasksPadViewModel();

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		TasksPadViewModel()
		{
			var res = new CommonResources();
			res.InitializeComponent();

			listView = new ListView();
			listView.View = (GridView)res["tasksGridView"];
			listView.MouseDoubleClick += (_, _) => OpenAsync(listView.SelectedItem as TaskItem).FireAndForget();
			listView.KeyDown += (_, e) => {
				if (e.Key == Key.Enter) {
					OpenAsync(listView.SelectedItem as TaskItem).FireAndForget();
					e.Handled = true;
				}
			};
			listView.SetValue(GridViewColumnAutoSize.AutoWidthProperty, "50;80;50%;25%;25%");
			Control = listView;

			WindowsDebugger.RefreshingPads += RefreshPad;
			RefreshPad();
		}

		async void RefreshPad()
		{
			try {
				await RefreshPadAsync().ConfigureAwait(true);
			} catch (Exception ex) {
				LoggingService.Warn("The Tasks window could not read the tasks", ex);
				listView.ItemsSource = null;
			}
		}

		async Task<IReadOnlyList<TaskItem>> RefreshPadAsync()
		{
			var session = WindowsDebugger.CurrentSession;
			if (session == null || !session.IsPaused) {
				listView.ItemsSource = null;
				return Array.Empty<TaskItem>();
			}

			var tasks = await session.GetTasksAsync().ConfigureAwait(true);
			var threadNames = tasks.Any(t => t.ThreadId != null)
				? (await session.GetThreadsAsync().ConfigureAwait(true)).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First().Name)
				: new Dictionary<int, string>();
			// Those that run first, then those that wait, each by method
			var items = tasks.OrderBy(t => t.Status switch { "active" => 0, "awaiting" => 1, _ => 2 }).ThenBy(t => t.Name, StringComparer.Ordinal)
				.Select(t => new TaskItem(t, threadNames)).ToList();
			listView.ItemsSource = items;
			return items;
		}

		/// <summary>Goes to the task: an active one's thread becomes the current thread; otherwise the editor shows where it waits.</summary>
		async Task<bool> OpenAsync(TaskItem item)
		{
			if (item == null)
				return false;
			var session = WindowsDebugger.CurrentSession;
			if (item.Info.ThreadId is { } threadId && session is { IsPaused: true }) {
				var thread = (await session.GetThreadsAsync().ConfigureAwait(true)).FirstOrDefault(t => t.Id == threadId);
				if (thread != null) {
					await WindowsDebugger.SwitchToThreadAsync(thread).ConfigureAwait(true);
					return true;
				}
			}
			if (!string.IsNullOrEmpty(item.Info.FilePath) && File.Exists(item.Info.FilePath) && item.Info.Line > 0) {
				SD.FileService.JumpToFilePosition(FileName.Create(item.Info.FilePath), item.Info.Line, 1);
				return true;
			}
			return false;
		}

		/// <summary>What "od.debug.task-open" does: a double click on the first task whose method name ends in the given text.</summary>
		internal async Task<bool> OpenAsync(string name)
		{
			var items = await RefreshPadAsync().ConfigureAwait(true);
			var item = items.FirstOrDefault(i => i.Name.EndsWith(name, StringComparison.Ordinal));
			listView.SelectedItem = item;
			return await OpenAsync(item).ConfigureAwait(true);
		}

		/// <summary>What "od.debug.pad-snapshot" reports.</summary>
		public async Task<IEnumerable<object>> GetSnapshotAsync()
		{
			var items = await RefreshPadAsync().ConfigureAwait(true);
			return items.Select(i => (object)new { i.ID, i.Info.Status, i.StatusText, i.Name, i.Location, i.Info.Line, i.Info.ThreadId, i.Thread });
		}
	}
}
