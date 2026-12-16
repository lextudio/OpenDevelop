using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Debugger.AddIn.Service;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Services;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The programs being debugged. A double click makes the other debugger windows and commands follow one.</summary>
	[Contribution]
	public sealed class ProcessesPad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration
			=> DebuggerToolWindows.Configure("${res:MainWindow.Windows.Debug.Processes}", "PadIcons.Threads");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => ProcessesPadViewModel.Instance.Control, cancellationToken);
	}

	public sealed class ProcessItem
	{
		public DebugTarget Target { get; }
		public string Name { get; }
		public string ID { get; }
		public string State { get; }
		public bool IsCurrent { get; }

		/// <summary>What the toolbar's list shows.</summary>
		public string Label => Target.Name + (ID.Length > 0 ? " (" + ID + ")" : string.Empty) + " - " + State;

		public ProcessItem(DebugTarget target, bool isCurrent)
		{
			Target = target;
			IsCurrent = isCurrent;
			Name = (isCurrent ? "▶ " : "    ") + target.Name;
			ID = target.ProcessId?.ToString() ?? string.Empty;
			State = !target.IsStopped ? StringParser.Parse("${res:MainWindow.Windows.Debug.Processes.Running}")
				: StringParser.Parse("${res:MainWindow.Windows.Debug.Processes.Stopped}")
					+ (target.Frame is { Line: > 0 } frame && !string.IsNullOrEmpty(frame.FilePath) ? " - " + Path.GetFileName(frame.FilePath) + ":" + frame.Line : string.Empty);
		}
	}

	/// <summary>
	/// What the <see cref="ProcessesPad"/> tool window shows. There is one, created on the UI thread when it is first needed.
	/// </summary>
	sealed class ProcessesPadViewModel
	{
		readonly ListView listView;

		static ProcessesPadViewModel instance;

		public static ProcessesPadViewModel Instance => instance ??= new ProcessesPadViewModel();

		/// <summary>The content of the tool window.</summary>
		public FrameworkElement Control { get; }

		ProcessesPadViewModel()
		{
			var res = new CommonResources();
			res.InitializeComponent();

			listView = new ListView();
			listView.View = (GridView)res["processesGridView"];
			listView.MouseDoubleClick += (_, _) => SelectChosen();
			listView.KeyDown += (_, e) => {
				if (e.Key == Key.Enter) {
					SelectChosen();
					e.Handled = true;
				}
			};
			listView.SetValue(GridViewColumnAutoSize.AutoWidthProperty, "50%;80;50%");
			Control = listView;

			WindowsDebugger.TargetsChanged += Refresh;
			Refresh();
		}

		void SelectChosen()
		{
			if (listView.SelectedItem is ProcessItem item)
				WindowsDebugger.Instance?.SelectTarget(item.Target);
		}

		void Refresh()
		{
			var selected = (listView.SelectedItem as ProcessItem)?.Target;
			var items = WindowsDebugger.Targets.Select(t => new ProcessItem(t, ReferenceEquals(t, WindowsDebugger.CurrentTarget))).ToList();
			listView.ItemsSource = items;
			listView.SelectedItem = items.FirstOrDefault(i => ReferenceEquals(i.Target, selected));
		}

		/// <summary>What "od.debug.pad-snapshot" reports.</summary>
		public Task<IEnumerable<object>> GetSnapshotAsync()
		{
			Refresh();
			return Task.FromResult<IEnumerable<object>>(listView.Items.OfType<ProcessItem>()
				.Select(i => (object)new { i.Target.Name, i.ID, i.State, i.IsCurrent, i.Target.IsStopped }).ToArray());
		}
	}
}
