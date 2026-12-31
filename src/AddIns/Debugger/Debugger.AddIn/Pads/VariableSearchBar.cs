using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Debugger.AddIn.Pads.Controls;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.ILSpy.Controls.TreeView;
using ICSharpCode.ILSpyX.TreeView;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>The search of the variable windows, apart from the controls that show it.</summary>
	public static class VariableSearch
	{
		/// <summary>The rows one search reads at most, so that a deep search of a large object graph stays quick.</summary>
		public const int MaxRows = 5000;

		/// <summary>The search depth a new window starts with, as in Visual Studio.</summary>
		public const int DefaultDepth = 3;

		/// <summary>
		/// The rows that match, in the order the window shows them: <paramref name="roots"/> are depth 1, and the rows under a row
		/// are read (expanding it) while its depth is below <paramref name="depth"/>.
		/// </summary>
		public static async Task<IReadOnlyList<T>> FindAllAsync<T>(IEnumerable<T> roots, Func<T, Task<IEnumerable<T>>> children, Func<T, bool> matches, int depth)
		{
			var found = new List<T>();
			int read = 0;
			async Task<bool> WalkAsync(IEnumerable<T> level, int levelDepth)
			{
				foreach (var row in level) {
					if (++read > MaxRows)
						return false;
					if (matches(row))
						found.Add(row);
					if (levelDepth < depth && await children(row).ConfigureAwait(true) is { } below && !await WalkAsync(below, levelDepth + 1).ConfigureAwait(true))
						return false;
				}
				return true;
			}
			await WalkAsync(roots, 1).ConfigureAwait(true);
			return found;
		}

		/// <summary>Whether a row's name, value or type contains <paramref name="text"/>, ignoring case.</summary>
		public static bool Matches(string text, params string[] fields)
			=> !string.IsNullOrEmpty(text) && fields.Any(field => field != null && field.Contains(text, StringComparison.OrdinalIgnoreCase));

		/// <summary>
		/// The match to go to from <paramref name="current"/> (-1 when the selected row is no match), going round at either end.
		/// -1 when there is none.
		/// </summary>
		public static int Next(int count, int current, bool forward)
		{
			if (count == 0)
				return -1;
			if (current < 0)
				return forward ? 0 : count - 1;
			return forward ? (current + 1) % count : (current - 1 + count) % count;
		}
	}

	/// <summary>
	/// The search box over the Locals, Autos and Watch windows, as in Visual Studio: it finds the rows whose name, value or type
	/// contains the text, expanding rows down to the search depth, and selects the next or previous one. It takes no place until
	/// Ctrl+F, or Find in the context menu beside the rows, asks for it; Escape closes it.
	/// </summary>
	public sealed class VariableSearchBar : DockPanel
	{
		readonly SharpTreeView tree;
		readonly TextBox box;
		readonly ComboBox depth;
		readonly TextBlock result;

		/// <summary>The bar over <paramref name="tree"/>, and the panel that holds both.</summary>
		public static DockPanel Wrap(SharpTreeView tree, out VariableSearchBar bar)
		{
			bar = new VariableSearchBar(tree);
			var panel = new DockPanel();
			DockPanel.SetDock(bar, Dock.Top);
			panel.Children.Add(bar);
			panel.Children.Add(tree);

			var searchBar = bar;
			// Before the cells see the key, which are text editors.
			panel.PreviewKeyDown += (_, e) => {
				if (e.Key == Key.F && Keyboard.Modifiers is ModifierKeys.Control or ModifierKeys.Windows) {
					searchBar.Open();
					e.Handled = true;
				}
			};
			var find = new MenuItem { Header = MenuService.ConvertLabel(StringParser.Parse("${res:XML.MainMenu.SearchMenu.Find}")), InputGestureText = "Ctrl+F" };
			find.Click += (_, _) => searchBar.Open();
			// The rows have menus of their own.
			panel.ContextMenu = new ContextMenu { Items = { find } };
			// Beside the rows is nothing to click otherwise.
			panel.Background = System.Windows.Media.Brushes.Transparent;
			return panel;
		}

		VariableSearchBar(SharpTreeView tree)
		{
			this.tree = tree;
			Margin = new Thickness(2);
			LastChildFill = true;
			Visibility = Visibility.Collapsed;

			result = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
			depth = new ComboBox {
				ItemsSource = Enumerable.Range(1, 10).ToArray(),
				SelectedItem = VariableSearch.DefaultDepth,
				Width = 48,
				Margin = new Thickness(4, 0, 0, 0),
			}.Localized(FrameworkElement.ToolTipProperty, "${res:MainWindow.Windows.Debug.Search.Depth}");
			var previous = new Button {
				Content = "\u25B2", Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(4, 0, 0, 0),
			}.Localized(FrameworkElement.ToolTipProperty, "${res:MainWindow.Windows.Debug.Search.Previous}");
			var next = new Button {
				Content = "\u25BC", Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(2, 0, 0, 0),
			}.Localized(FrameworkElement.ToolTipProperty, "${res:MainWindow.Windows.Debug.Search.Next}");
			var close = new Button {
				Content = "\u2715", Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(4, 0, 0, 0),
				ToolTip = "Esc",
			};
			box = new TextBox().Localized(FrameworkElement.ToolTipProperty, "${res:MainWindow.Windows.Debug.Search.ToolTip}");

			previous.Click += (_, _) => FindAsync(false).FireAndForget();
			next.Click += (_, _) => FindAsync(true).FireAndForget();
			close.Click += (_, _) => Close();
			box.KeyDown += (_, e) => {
				if (e.Key == Key.Enter) {
					FindAsync((Keyboard.Modifiers & ModifierKeys.Shift) == 0).FireAndForget();
					e.Handled = true;
				} else if (e.Key == Key.Escape) {
					Close();
					e.Handled = true;
				}
			};
			box.TextChanged += (_, _) => {
				search++;
				result.Text = string.Empty;
			};

			foreach (var element in new FrameworkElement[] { close, result, depth, next, previous }) {
				DockPanel.SetDock(element, Dock.Right);
				Children.Add(element);
			}
			Children.Add(box);
		}

		/// <summary>Shows the bar, with the keyboard in its box.</summary>
		internal void Open()
		{
			Visibility = Visibility.Visible;
			box.Focus();
			box.SelectAll();
		}

		/// <summary>Hides the bar and gives the keyboard back to the rows.</summary>
		internal void Close()
		{
			box.Clear();
			Visibility = Visibility.Collapsed;
			tree.Focus();
		}

		/// <summary>What the box holds; for tests.</summary>
		internal string Text {
			get => box.Text;
			set => box.Text = value;
		}

		/// <summary>The search depth; for tests.</summary>
		internal int Depth {
			get => depth.SelectedItem is int value ? value : VariableSearch.DefaultDepth;
			set => depth.SelectedItem = value;
		}

		/// <summary>What the bar says after a search ("2 of 5", "No results").</summary>
		internal string Result => result.Text;

		/// <summary>Counts the searches, and the texts typed: one that takes long does not answer for a later one.</summary>
		int search;

		/// <summary>Selects the next (or previous) row that matches, as Enter (Shift+Enter) in the box does. Null when none does.</summary>
		internal async Task<SharpTreeNodeAdapter> FindAsync(bool forward)
		{
			int started = ++search;
			string text = box.Text.Trim();
			if (text.Length == 0) {
				result.Text = string.Empty;
				return null;
			}
			var matches = await VariableSearch.FindAllAsync(
				tree.Root.Children.OfType<SharpTreeNodeAdapter>().ToList(),
				RowsUnderAsync,
				row => VariableSearch.Matches(text, row.Node.Name, row.Node.Value, row.Node.TypeText),
				Depth).ConfigureAwait(true);
			if (started != search)
				return null;
			// Without those the window replaced while they were searched.
			matches = matches.Where(IsShown).ToList();
			int index = VariableSearch.Next(matches.Count, matches.ToList().IndexOf(tree.SelectedItem as SharpTreeNodeAdapter), forward);
			if (index < 0) {
				result.Text = StringParser.Parse("${res:MainWindow.Windows.Debug.Search.NoResults}");
				return null;
			}
			var row = matches[index];
			for (var parent = row.Parent; parent != null && parent != tree.Root; parent = parent.Parent)
				parent.IsExpanded = true;
			tree.SelectedItem = row;
			tree.ScrollIntoView(row);
			result.Text = string.Format(StringParser.Parse("${res:MainWindow.Windows.Debug.Search.Position}"), index + 1, matches.Count);
			return row;
		}

		bool IsShown(ICSharpCode.ILSpyX.TreeView.SharpTreeNode row)
		{
			while (row.Parent != null)
				row = row.Parent;
			return row == tree.Root;
		}

		/// <summary>The rows under a row, read now if it has not shown them yet.</summary>
		static async Task<IEnumerable<SharpTreeNodeAdapter>> RowsUnderAsync(SharpTreeNodeAdapter row)
		{
			await row.Evaluated.ConfigureAwait(true);
			if (!row.ShowExpander)
				return null;
			// A value the program cannot give now (it threw, or timed out) has no rows: the rest is searched.
			await row.LoadAsync().ConfigureAwait(true);
			return row.Children.OfType<SharpTreeNodeAdapter>().ToList();
		}
	}
}
