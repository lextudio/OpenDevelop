using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

using Debugger.AddIn;
using Debugger.AddIn.Breakpoints;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>How the Breakpoints window groups its breakpoints.</summary>
	public enum BreakpointGrouping { None, Label, File }

	/// <summary>
	/// The groups of the Breakpoints window, as Visual Studio's breakpoint groups: by label (a breakpoint with several labels is in
	/// each of their groups, one without in the "no label" group) or by file (function breakpoints have a group of their own).
	/// </summary>
	public static class BreakpointGroups
	{
		/// <summary>The groups of a breakpoint whose labels are <paramref name="labels"/>.</summary>
		public static IReadOnlyList<string> OfLabels(string labels, string noLabel)
		{
			var list = BreakpointBookmark.SplitLabels(labels).ToList();
			return list.Count == 0 ? new[] { noLabel } : list;
		}

		public static string NoLabel => StringParser.Parse("${res:MainWindow.Windows.Debug.Breakpoints.NoLabel}");

		public static string Functions => StringParser.Parse("${res:MainWindow.Windows.Debug.Breakpoints.FunctionBreakpoints}");

		/// <summary>The groups of a row of the Breakpoints window.</summary>
		public static IReadOnlyList<string> Of(object item, BreakpointGrouping grouping) => (grouping, item) switch {
			(BreakpointGrouping.Label, BreakpointBookmark b) => OfLabels(b.Labels, NoLabel),
			(BreakpointGrouping.Label, _) => new[] { NoLabel },
			(BreakpointGrouping.File, BreakpointBookmark { FileName: not null } b) => new[] { b.FileName.ToString() },
			(BreakpointGrouping.File, _) => new[] { Functions },
			_ => Array.Empty<string>(),
		};

		/// <summary>Whether a row's breakpoint is enabled.</summary>
		public static bool IsEnabled(object item) => item switch {
			BreakpointBookmark b => b.IsEnabled,
			FunctionBreakpoint f => f.IsEnabled,
			_ => false,
		};

		/// <summary>True when every breakpoint of the rows is enabled, false when none is, null for some.</summary>
		public static bool? State(IEnumerable<object> items)
		{
			var states = items.Select(IsEnabled).Distinct().ToList();
			return states.Count == 1 ? states[0] : states.Count == 0 ? false : null;
		}

		/// <summary>Enables or disables the breakpoints of the rows, also in a program being debugged.</summary>
		public static void SetEnabled(IEnumerable<object> items, bool enabled)
		{
			var list = items.ToList();
			BreakpointUtil.SetEnabled(list.OfType<BreakpointBookmark>(), enabled);
			foreach (var function in list.OfType<FunctionBreakpoint>())
				function.IsEnabled = enabled;
		}
	}

	/// <summary>Puts a row of the Breakpoints window in its groups.</summary>
	sealed class BreakpointGroupDescription : GroupDescription
	{
		readonly BreakpointGrouping grouping;

		public BreakpointGroupDescription(BreakpointGrouping grouping)
		{
			this.grouping = grouping;
		}

		public override object GroupNameFromItem(object item, int level, CultureInfo culture)
		{
			var groups = BreakpointGroups.Of(item, grouping);
			// A collection puts the row in every group it names.
			return groups.Count == 1 ? groups[0] : groups.ToList();
		}
	}

	/// <summary>
	/// The header of a group of the Breakpoints window: a check box that enables or disables the group's breakpoints (filled while
	/// some are enabled), its name and how many breakpoints it has.
	/// </summary>
	sealed class BreakpointGroupHeader : StackPanel
	{
		readonly CheckBox check = new() { IsThreeState = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
		readonly TextBlock text = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
		CollectionViewGroup group;
		readonly List<object> watched = new();

		public BreakpointGroupHeader()
		{
			Orientation = Orientation.Horizontal;
			Margin = new Thickness(0, 4, 0, 2);
			check.ToolTip = StringParser.Parse("${res:MainWindow.Windows.Debug.Breakpoints.GroupToggle}");
			check.Click += (_, _) => Toggle();
			Children.Add(check);
			Children.Add(text);
			DataContextChanged += (_, _) => Attach(DataContext as CollectionViewGroup);
			Unloaded += (_, _) => {
				Watch(Array.Empty<object>());
				if (group != null)
					((INotifyCollectionChanged)group.Items).CollectionChanged -= OnItemsChanged;
				group = null;
			};
			Loaded += (_, _) => Attach(DataContext as CollectionViewGroup);
		}

		void Attach(CollectionViewGroup newGroup)
		{
			// Items is a read-only observable collection: it says when the group gains or loses a breakpoint.
			if (group != null)
				((INotifyCollectionChanged)group.Items).CollectionChanged -= OnItemsChanged;
			group = newGroup;
			if (group != null)
				((INotifyCollectionChanged)group.Items).CollectionChanged += OnItemsChanged;
			OnItemsChanged(null, null);
		}

		void OnItemsChanged(object sender, NotifyCollectionChangedEventArgs e)
		{
			Watch(group?.Items.Cast<object>().ToList() ?? new List<object>());
			Update();
		}

		/// <summary>Follows the enabled state of the group's breakpoints.</summary>
		void Watch(IReadOnlyList<object> items)
		{
			foreach (var item in watched) {
				if (item is BreakpointBookmark b) b.IsEnabledChanged -= OnEnabledChanged;
				if (item is INotifyPropertyChanged n) n.PropertyChanged -= OnPropertyChanged;
			}
			watched.Clear();
			watched.AddRange(items);
			foreach (var item in watched) {
				if (item is BreakpointBookmark b) b.IsEnabledChanged += OnEnabledChanged;
				else if (item is INotifyPropertyChanged n) n.PropertyChanged += OnPropertyChanged;
			}
		}

		void OnEnabledChanged(object sender, EventArgs e) => Update();

		void OnPropertyChanged(object sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(FunctionBreakpoint.IsEnabled))
				Update();
		}

		void Update()
		{
			if (group == null)
				return;
			string name = group.Name as string ?? string.Empty;
			text.Text = (Path.IsPathRooted(name) ? Path.GetFileName(name) : name) + " (" + group.ItemCount + ")";
			text.ToolTip = Path.IsPathRooted(name) ? name : null;
			check.IsChecked = BreakpointGroups.State(group.Items.Cast<object>());
		}

		void Toggle()
		{
			if (group == null)
				return;
			var items = group.Items.Cast<object>().ToList();
			// Enables a group of which some are disabled, as Visual Studio does; disables one that is all enabled.
			BreakpointGroups.SetEnabled(items, BreakpointGroups.State(items) != true);
			Update();
		}
	}
}
