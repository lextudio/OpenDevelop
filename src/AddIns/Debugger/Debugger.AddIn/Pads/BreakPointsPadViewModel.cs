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

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System;
using System.Windows.Controls;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using Debugger.AddIn.Breakpoints;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// What the <see cref="BreakPointsPad"/> tool window shows. There is one, created on the UI thread when it is first needed.
	/// </summary>
	sealed class BreakPointsPadViewModel : BookmarkPadViewModelBase
	{
		static BreakPointsPadViewModel instance;

		public static BreakPointsPadViewModel Instance => instance ??= new BreakPointsPadViewModel();

		/// <summary>The content of the tool window.</summary>
		public System.Windows.FrameworkElement Control => control;

		BreakPointsPadViewModel()
		{
			EnsureSubscribed();
		}

		protected override void CreateToolBarContent()
		{
			var res = new CommonResources();
			res.InitializeComponent();

			ToolBar toolbar = ToolBarService.CreateToolBar(control, this, "/SharpDevelop/Pads/BreakpointPad/Toolbar");
			// The toolbar's items come from its commands, so the search box sits beside it: it searches the locations, conditions and labels
			search = new TextBox { Width = 160, Margin = new System.Windows.Thickness(4, 2, 2, 2), VerticalContentAlignment = System.Windows.VerticalAlignment.Center };
			search.TextChanged += (_, _) => Search(search.Text);
			// Breakpoint groups, as in Visual Studio: by label or by file, each with a check box for the whole group
			groupBy = new ComboBox { Margin = new System.Windows.Thickness(4, 2, 2, 2), VerticalContentAlignment = System.Windows.VerticalAlignment.Center };
			foreach (var grouping in new[] { BreakpointGrouping.None, BreakpointGrouping.Label, BreakpointGrouping.File })
				groupBy.Items.Add(new ComboBoxItem { Tag = grouping });
			SetTexts();
			control.listView.GroupStyle.Add(new GroupStyle {
				HeaderTemplate = new System.Windows.DataTemplate { VisualTree = new System.Windows.FrameworkElementFactory(typeof(BreakpointGroupHeader)) }
			});
			groupBy.SelectionChanged += (_, _) => {
				if (groupBy.SelectedItem is ComboBoxItem { Tag: BreakpointGrouping grouping })
					ApplyGrouping(grouping);
			};
			GroupBy(SD.PropertyService.Get(GroupingProperty, BreakpointGrouping.None));
			var bar = new DockPanel();
			DockPanel.SetDock(search, Dock.Right);
			DockPanel.SetDock(groupBy, Dock.Right);
			bar.Children.Add(search);
			bar.Children.Add(groupBy);
			bar.Children.Add(toolbar);
			control.Children.Add(bar);

			control.listView.View = (GridView)res["breakpointsGridView"];
			control.listView.SetValue(GridViewColumnAutoSize.AutoWidthProperty, "35;45%;35%;20%");

			// Function breakpoints belong to no file, so they are no bookmarks: the list shows them after the line breakpoints.
			FunctionBreakpoints.EnsureLoaded();
			foreach (var breakpoint in FunctionBreakpoints.All)
				Rows.Add(breakpoint);
			FunctionBreakpoints.All.CollectionChanged += (_, _) => {
				foreach (var shown in Rows.OfType<FunctionBreakpoint>().ToList())
					Rows.Remove(shown);
				foreach (var breakpoint in FunctionBreakpoints.All)
					Rows.Add(breakpoint);
			};
		}

		void SetTexts()
		{
			search.ToolTip = StringParser.Parse("${res:MainWindow.Windows.Debug.Breakpoints.Search}");
			groupBy.ToolTip = StringParser.Parse("${res:MainWindow.Windows.Debug.Breakpoints.GroupBy}");
			foreach (ComboBoxItem item in groupBy.Items)
				item.Content = StringParser.Parse("${res:MainWindow.Windows.Debug.Breakpoints.GroupBy." + item.Tag + "}");
		}

		protected override void Relocalize()
		{
			SetTexts();
			// The closed box shows the text of the item from when it was selected.
			var selected = groupBy.SelectedItem;
			groupBy.SelectedItem = null;
			groupBy.SelectedItem = selected;
			base.Relocalize();
		}

		TextBox search;
		ComboBox groupBy;
		const string GroupingProperty = "Debugger.BreakpointsPad.GroupBy";

		/// <summary>How the window groups the breakpoints, kept between sessions.</summary>
		internal BreakpointGrouping Grouping { get; private set; }

		/// <summary>Groups the breakpoints as the "Group by" box does.</summary>
		internal void GroupBy(BreakpointGrouping grouping)
		{
			var item = groupBy?.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (BreakpointGrouping)i.Tag == grouping);
			if (item != null && !ReferenceEquals(groupBy.SelectedItem, item))
				groupBy.SelectedItem = item; // applies it through SelectionChanged
			else
				ApplyGrouping(grouping);
		}

		void ApplyGrouping(BreakpointGrouping grouping)
		{
			Grouping = grouping;
			SD.PropertyService.Set(GroupingProperty, grouping);
			Items.GroupDescriptions.Clear();
			if (grouping != BreakpointGrouping.None)
				Items.GroupDescriptions.Add(new BreakpointGroupDescription(grouping));
		}

		/// <summary>The groups as the window shows them (the search applied): name, breakpoints, and whether they are enabled.</summary>
		internal IReadOnlyList<(string Name, IReadOnlyList<object> Items)> Groups
			=> Items.Groups?.OfType<System.Windows.Data.CollectionViewGroup>()
				.Select(g => (g.Name as string ?? string.Empty, (IReadOnlyList<object>)g.Items.Cast<object>().ToList())).ToList()
				?? new List<(string, IReadOnlyList<object>)>();

		/// <summary>Shows only the breakpoints whose location, statement, condition, message, filter or labels hold all the words.</summary>
		internal void Search(string text)
		{
			if (search != null && search.Text != text)
				search.Text = text;
			var words = (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
			Items.Filter = words.Length == 0 ? null : item => words.All(word => SearchText(item).Contains(word, StringComparison.OrdinalIgnoreCase));
		}

		static string SearchText(object item) => item switch {
			BreakpointBookmark b => string.Join("\n", b.LocationText, b.StatementText, b.Condition, b.HitCondition, b.LogMessage, b.Filter, b.Labels),
			FunctionBreakpoint f => string.Join("\n", f.LocationText, f.Condition),
			_ => string.Empty
		};

		public override void DeleteItems(IEnumerable<object> items)
		{
			var list = items.ToList();
			base.DeleteItems(list);
			foreach (var breakpoint in list.OfType<FunctionBreakpoint>())
				FunctionBreakpoints.Remove(breakpoint);
		}

		/// <summary>The breakpoints as "od.debug.pad-snapshot" reports them.</summary>
		public Task<IEnumerable<object>> GetSnapshotAsync()
		{
			// What the window shows, the search applied
			IEnumerable<object> items = Items.Cast<object>().Select(item => item switch {
				BreakpointBookmark b => (object)new { File = b.FileName != null ? b.FileName.ToString() : null, Line = b.LineNumber, Column = b.IsColumnBreakpoint ? b.ColumnNumber : 0, Statement = b.StatementText, b.IsEnabled, b.IsHealthy, IsBound = ICSharpCode.SharpDevelop.Services.WindowsDebugger.IsBound(b), b.Condition, b.Labels, Behaviour = b.BehaviourText },
				FunctionBreakpoint b => new { Function = b.FunctionName, Statement = b.StatementText, b.IsEnabled, b.IsHealthy, b.Condition },
				_ => null
			}).Where(item => item != null).ToList();
			return Task.FromResult(items);
		}

		/// <summary>Goes to the statement of the breakpoint: its line can hold several.</summary>
		protected override void OnItemActivated(SDBookmark bm)
		{
			SD.FileService.JumpToFilePosition(bm.FileName, bm.LineNumber, bm.ColumnNumber);
		}

		protected override bool ShowBookmarkInThisPad(SDBookmark mark)
		{
			return mark.ShowInPad(this) && mark is BreakpointBookmark;
		}
	}
}
