using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

using Debugger.AddIn.Service;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Services;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// The Debug toolbar's list of the programs being debugged, which chooses the one the debugger windows and commands follow, as a double
	/// click in the <see cref="ProcessesPad"/> does. Hidden unless there are several.
	/// </summary>
	public sealed class ProcessComboBox : ComboBox
	{
		bool refreshing;

		/// <summary>The one on the toolbar, for integration tests.</summary>
		internal static ProcessComboBox Shown { get; private set; }

		public ProcessComboBox()
		{
			Width = 200;
			Margin = new Thickness(4, 0, 4, 0);
			VerticalAlignment = VerticalAlignment.Center;
			DisplayMemberPath = nameof(ProcessItem.Label);
			this.Localized(ToolTipProperty, "${res:MainWindow.Windows.Debug.Processes.Choose}");
			Visibility = Visibility.Collapsed;
			Loaded += (_, _) => {
				// LibreWPF does not give a derived class the theme's ComboBox style.
				if (Style == null)
					Style = Application.Current?.TryFindResource(typeof(ComboBox)) as Style;
				WindowsDebugger.TargetsChanged -= Refresh;
				WindowsDebugger.TargetsChanged += Refresh;
				Shown = this;
				Refresh();
			};
			Unloaded += (_, _) => WindowsDebugger.TargetsChanged -= Refresh;
		}

		protected override void OnSelectionChanged(SelectionChangedEventArgs e)
		{
			base.OnSelectionChanged(e);
			if (!refreshing && SelectedItem is ProcessItem item)
				WindowsDebugger.Instance?.SelectTarget(item.Target);
		}

		protected override void OnDropDownClosed(EventArgs e)
		{
			base.OnDropDownClosed(e);
			Refresh();
		}

		void Refresh()
		{
			// The list must not change under the mouse.
			if (IsDropDownOpen)
				return;
			refreshing = true;
			try {
				var items = WindowsDebugger.Targets.Select(t => new ProcessItem(t, ReferenceEquals(t, WindowsDebugger.CurrentTarget))).ToList();
				ItemsSource = items;
				SelectedItem = items.FirstOrDefault(i => i.IsCurrent);
				Visibility = items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
			} finally {
				refreshing = false;
			}
		}
	}
}
