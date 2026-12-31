#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop.Controls;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The tree of the Projects pad with the folders above the first row pinned, without a window.</summary>
[Collection(ProcessWideStateCollection.Name)]
public class StickyTreeViewTests
{
	public sealed class Node(string name, params Node[] children)
	{
		public string Name { get; } = name;
		public Node[] Children { get; } = children;
		public bool IsExpanded { get; set; } = children.Length > 0;
		public override string ToString() => Name;
	}

	static Node[] Files(string folder, int count) => Enumerable.Range(0, count).Select(i => new Node(folder + i)).ToArray();

	readonly Node solution = new("Solution",
		new Node("Project", [new Node("A", [new Node("Deep", Files("deep", 20))]), new Node("B", Files("b", 40)),
			new Node("L3", new Node("L4", new Node("L5", [new Node("L6", new Node("L7", Files("x", 30))), .. Files("y", 3)]))), .. Files("p", 3)]));

	StickyTreeView Create()
	{
		var style = new Style(typeof(TreeViewItem));
		style.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty, new Binding(nameof(Node.IsExpanded)) { Mode = BindingMode.TwoWay }));
		var tree = new StickyTreeView {
			ItemTemplate = new HierarchicalDataTemplate { ItemsSource = new Binding(nameof(Node.Children)), VisualTree = NameText() },
			StickyHeaderTemplate = new DataTemplate { VisualTree = NameText() },
			ItemContainerStyle = style,
			StickyItemPredicate = item => ((Node)item).Children.Length > 0,
			ItemsSource = new[] { solution }
		};
		Settle(tree);
		tree.ScrollToVerticalOffset(0);
		Settle(tree);
		return tree;

		static FrameworkElementFactory NameText()
		{
			var name = new FrameworkElementFactory(typeof(TextBlock));
			name.SetBinding(TextBlock.TextProperty, new Binding(nameof(Node.Name)));
			return name;
		}
	}

	static void Settle(FrameworkElement tree)
	{
		for (var i = 0; i < 5; i++) {
			tree.Measure(new Size(300, 200));
			tree.Arrange(new Rect(0, 0, 300, 200));
			tree.UpdateLayout();
			Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
		}
	}

	static T Find<T>(DependencyObject root, Func<T, bool> accept) where T : DependencyObject
	{
		return All(root).OfType<T>().First(accept);

		static IEnumerable<DependencyObject> All(DependencyObject parent)
			=> Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(i => VisualTreeHelper.GetChild(parent, i)).SelectMany(child => All(child).Prepend(child));
	}

	static double TopOf(StickyTreeView tree, Node node) => tree.ContainerOf(node)!.TranslatePoint(default, tree).Y;

	/// <summary>Rows above the first one in view, also after a branch that is deeper than theirs, and the last ones of the tree.</summary>
	[UITheory]
	[InlineData("deep5"), InlineData("Deep"), InlineData("B"), InlineData("b0"), InlineData("b20"), InlineData("p0"), InlineData("p2"), InlineData("L7"), InlineData("x0"), InlineData("x15"), InlineData("y0")]
	public void A_row_brought_into_view_is_not_covered(string name)
	{
		// In a tree of which nothing else was seen the panel only assumes how high the rows are.
		var seen = Create();
		foreach (var (tree, offset) in new[] { (Create(), 100000d), (Create(), 0d), (seen, 100000d), (seen, 0d) }) {
			tree.ScrollToVerticalOffset(offset);
			Settle(tree);
			var path = PathTo(solution, name)!;

			tree.SelectAndBringIntoView(path);
			Settle(tree);

			var layout = tree.GetLayoutSnapshot();
			var top = TopOf(tree, path[^1]);
			Assert.DoesNotContain(layout.Rows, row => row.Name == name);
			Assert.True(layout.Rows.Count == 0 || top >= layout.OverlayPanel.Bottom - 1.5, $"{name} at {top} below {layout.OverlayPanel.Bottom}"); // 1 is the line below the pinned rows
			Assert.InRange(top, 0, 199);
		}

		static List<Node>? PathTo(Node node, string name)
			=> node.Name == name ? [node] : node.Children.Select(child => PathTo(child, name)).FirstOrDefault(path => path != null) is { } path ? [node, .. path] : null;
	}

	/// <summary>Shift+F10 opens the menu below the selected row, which can be scrolled out of view.</summary>
	[UITheory]
	[InlineData(0), InlineData(100000)]
	public void A_row_out_of_view_is_shown_at_once(double offset)
	{
		var tree = Create();
		tree.ScrollToVerticalOffset(offset);
		Settle(tree);
		var b = solution.Children[0].Children[1];
		var node = b.Children[20];

		var row = tree.ShowRow([solution, solution.Children[0], b, node]);

		Assert.Same(node, row?.DataContext);
		Assert.InRange(TopOf(tree, node), tree.GetLayoutSnapshot().OverlayPanel.Bottom - 1.5, 199);
	}

	[UIFact]
	public void The_pinned_rows_leave_the_scroll_bar_free()
	{
		var tree = Create();
		tree.ScrollToVerticalOffset(200);
		Settle(tree);

		var layout = tree.GetLayoutSnapshot();
		var bar = Find<ScrollBar>(tree, bar => bar.Orientation == Orientation.Vertical && bar.ActualWidth > 0);
		Assert.NotEmpty(layout.Rows);
		Assert.Equal(bar.TranslatePoint(default, tree).X, layout.OverlayPanel.Right, 1);
	}

	[UIFact]
	public void A_pinned_row_is_found_by_what_is_in_it_and_a_click_reports_it()
	{
		var tree = Create();
		tree.ScrollToVerticalOffset(200);
		Settle(tree);
		var pinned = Find<Border>(tree, border => border.Child is ContentPresenter { Content: Node { Name: "Project" } } && StickyTreeView.FindAncestor<TreeViewItem>(border) == null);
		var text = Find<TextBlock>(pinned, _ => true);

		Assert.Same(pinned, tree.RowOf(text));
		Assert.Equal("Project", (tree.RowOf(text)!.DataContext as Node)?.Name);
		var row = tree.ContainerOf(solution.Children[0].Children[0].Children[0].Children[^1]) ?? tree.ContainerOf(solution)!;
		Assert.Same(row, tree.RowOf(row));
		Assert.Null(tree.RowOf(tree));

		object? clicked = null;
		tree.StickyRowClicked += (_, item) => clicked = item;
		pinned.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
		Assert.Equal("Project", clicked?.ToString());
	}

	[UIFact]
	public void With_too_many_levels_the_outermost_stay_pinned_and_no_row_is_shown_twice()
	{
		var tree = Create();
		tree.ScrollToVerticalOffset(100000);
		Settle(tree);
		for (var i = 0; i < 40; i++) {
			var layout = tree.GetLayoutSnapshot();
			// A row in view and pinned at the same time would stand below the pinned ones.
			Assert.All(layout.Rows, row => Assert.True(row.RealHeader.Y < layout.OverlayPanel.Bottom - 1.5, $"{row.Name} is shown twice at {layout.VerticalOffset}"));
			Assert.Equal(new[] { "Solution", "Project", "L3", "L4", "L5" }.Take(layout.Rows.Count), layout.Rows.Select(row => row.Name).Select((name, level) => level < 2 || name[0] == 'L' ? name : "L" + (level + 1)));
			Assert.InRange(layout.Rows.Count, 0, 5);
			tree.ScrollToVerticalOffset(layout.VerticalOffset - 20);
			Settle(tree);
		}
	}

	[UIFact]
	public void The_wheel_scrolls_over_the_pinned_rows_as_over_the_tree()
	{
		var tree = Create();
		var scrollViewer = Find<ScrollViewer>(tree, _ => true);
		Assert.Equal(Turn(scrollViewer, UIElement.MouseWheelEvent), Turn(Find<ItemsControl>(tree, control => control.Name == "stickyHeaders"), UIElement.PreviewMouseWheelEvent));

		double Turn(UIElement element, RoutedEvent routedEvent)
		{
			for (var i = 0; i < 2; i++) { // the first time rows are made whose height was only assumed
				tree.ScrollToVerticalOffset(200);
				Settle(tree);
			}
			element.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = routedEvent });
			Settle(tree);
			var moved = tree.GetLayoutSnapshot().VerticalOffset - 200;
			Assert.True(moved > 0, moved.ToString());
			return moved;
		}
	}

	[UIFact]
	public void The_free_part_of_a_row_belongs_to_it()
	{
		var tree = Create();
		var seen = 0;
		foreach (var node in new[] { solution, solution.Children[0], solution.Children[0].Children[0], solution.Children[0].Children[0].Children[0], solution.Children[0].Children[0].Children[0].Children[1] }) {
			var row = tree.ContainerOf(node)!;
			var middle = row.TranslatePoint(new Point(0, 8), tree.Tree);
			foreach (var x in new[] { 1d, 250d }) {
				var hit = VisualTreeHelper.HitTest(tree.Tree, new Point(x, middle.Y))?.VisualHit;
				Assert.NotNull(hit); // or the tree would not hear of the click
				if (tree.RowOf(hit) == null) {
					seen++;
					Assert.Same(row, tree.RowBeside(hit, new Point(x, middle.Y)));
				}
			}
			Assert.Null(tree.RowBeside(row, middle)); // on the row itself the TreeView does its work
		}
		Assert.True(seen >= 5, seen.ToString());
		Assert.Null(tree.RowBeside(Find<ScrollBar>(tree, bar => bar.Orientation == Orientation.Vertical), new Point(290, 8)));

		solution.IsExpanded = false;
		tree = Create();
		Assert.Null(tree.RowBeside(tree.Tree, new Point(100, 100)));
	}

	[UIFact]
	public void Page_up_moves_by_the_height_below_the_pinned_rows()
	{
		var tree = Create();
		tree.SelectAndBringIntoView([solution, solution.Children[0], solution.Children[0].Children[^1]]);
		Settle(tree);
		var rows = new List<Node>();
		Add(solution);
		var index = rows.Count - 1;
		var steps = new List<int>();
		while (tree.PageUp(tree.ContainerOf(rows[index])!)) {
			Settle(tree);
			var next = rows.IndexOf((Node)tree.Tree.SelectedItem);
			steps.Add(index - next);
			index = next;
			var layout = tree.GetLayoutSnapshot();
			var top = TopOf(tree, rows[index]);
			Assert.True(top >= (layout.Rows.Count == 0 ? 0 : layout.OverlayPanel.Bottom - 1.5) && top < 184, $"{rows[index].Name} at {top}, covered to {layout.OverlayPanel.Bottom}");
			Assert.True(steps.Count < 40);
		}

		// 200 px are 12 rows, of which at most 5 are pinned. The first step only goes to the first free row, the last one is what is left.
		Assert.All(steps.Skip(1).SkipLast(1), step => Assert.InRange(step, 5, 12));
		Assert.True(index <= 12, $"stopped at {rows[index].Name} after {string.Join(",", steps)}"); // nothing is pinned there and the TreeView goes on

		void Add(Node node)
		{
			rows.Add(node);
			foreach (var child in node.Children) Add(child);
		}
	}

	/// <summary>The tree would make each of the rows and scroll to it, and more come later for the files with types.</summary>
	[UIFact]
	public void Expanding_a_large_project_makes_only_the_rows_in_view()
	{
		var project = new ProjectBrowserNodeModel("Project", "/p/p.csproj", true, ProjectBrowserNodeKind.Project);
		for (var i = 0; i < 60; i++) {
			var folder = new ProjectBrowserNodeModel("F" + i, "/p/F" + i, true, ProjectBrowserNodeKind.Folder);
			for (var j = 0; j < 10; j++)
				folder.Children.Add(new ProjectBrowserNodeModel("x" + j, "/p/F" + i + "/x" + j, false, ProjectBrowserNodeKind.File));
			project.Children.Add(folder);
		}
		var tree = Create();
		tree.ExpandAllBelow = item => ((ProjectBrowserNodeModel)item).ExpandAllBelow();
		tree.StickyItemPredicate = item => ((ProjectBrowserNodeModel)item).IsDirectory;
		tree.ItemsSource = new[] { project };
		Settle(tree);

		tree.ExpandAll(tree.ContainerOf(project)!);
		Settle(tree);

		Assert.All(project.Children, folder => Assert.True(folder.IsExpanded));
		Assert.Equal(0, tree.GetLayoutSnapshot().VerticalOffset);
		Assert.Null(tree.ContainerOf(project.Children[^1]));
	}

	[UIFact]
	public void Expanding_all_keeps_the_row_in_view()
	{
		foreach (var name in new[] { "Project", "B" }) {
			var tree = Create();
			var project = solution.Children[0];
			var node = name == "B" ? project.Children[1] : project;
			tree.SelectAndBringIntoView(name == "B" ? [solution, project, node] : [solution, node]);
			Settle(tree);
			tree.ExpandAll(tree.ContainerOf(node)!);
			Settle(tree);

			Assert.Same(node, tree.Tree.SelectedItem);
			var layout = tree.GetLayoutSnapshot();
			Assert.DoesNotContain(layout.Rows, row => row.Name == name);
			Assert.InRange(TopOf(tree, node), layout.Rows.Count == 0 ? 0 : layout.OverlayPanel.Bottom - 1.5, 184);
		}
	}
}
