using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Widgets;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The shared Outline pad's selection contract. A host asks for a row by ELEMENT NAME (the
/// Properties pad, designer actions, and the host's own outline sync all do), while WinUI/Uno rows
/// are keyed by tree PATH; selecting by name used to find no row, and the empty result then cleared
/// the row the user had just clicked. The document root's own id is the empty string, which the
/// control used to filter out as "nothing selected", so "[Page]" could never stay selected either.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public class DocumentOutlineControlTests
{
	static DocumentOutlineControl CreateOutline(string rootId, string childId)
	{
		var outline = new DocumentOutlineControl {
			// No glyphs: resolving one needs the running IDE's resource service.
			IconSelector = _ => null
		};
		var root = new DesignerElementNode { Id = rootId, Name = null, Type = "Page", Path = rootId };
		root.Children.Add(new DesignerElementNode { Id = childId, Name = "TitleText", Type = "TextBlock", Path = childId });
		outline.SetRoot(root);
		return outline;
	}

	/// <summary>A GTK control without an id is "$root1_2" in its host. In the outline of a source file "$x" is a real name.</summary>
	[Xunit.UIFactAttribute]
	public void A_row_shows_the_name_that_the_designer_gives()
	{
		var root = new DesignerElementNode { Id = "window", Name = "window", Type = "GtkWindow" };
		root.Children.Add(new DesignerElementNode { Id = "$root1_2", Name = "$root1_2", Type = "GtkButton" });
		string[] Labels(DocumentOutlineControl outline)
		{
			outline.SetRoot(root);
			return outline.Snapshot().Nodes.Select(node => node.Label).ToArray();
		}

		Assert.Equal(["window", "$root1_2"], Labels(new DocumentOutlineControl { IconSelector = _ => null }));
		Assert.Equal(["window", "[Button]"], Labels(new DocumentOutlineControl {
			IconSelector = _ => null,
			NameSelector = ICSharpCode.SharpDevelop.Designer.Surface.ContributedDesignerPropertyAdapter.NameOf
		}));
	}

	/// <summary>Del and Edit > Delete did nothing while the focus was in the outline.</summary>
	[Xunit.UIFactAttribute]
	public void Edit_commands_in_the_outline_go_to_the_design_surface()
	{
		var outline = CreateOutline(rootId: "0", childId: "1");
		var row = (TreeViewItem)outline.Items[0];
		var surface = new Border();
		var enabled = false;
		var executed = new List<ICommand>();
		var commands = new[] { ApplicationCommands.Delete, ApplicationCommands.Cut, ApplicationCommands.Copy,
			ApplicationCommands.Paste, ApplicationCommands.Undo, ApplicationCommands.Redo };
		foreach (var command in commands)
			surface.CommandBindings.Add(new CommandBinding(command, (_, _) => executed.Add(command), (_, e) => e.CanExecute = enabled));

		Assert.All(commands, command => Assert.False(command.CanExecute(null, row)));
		outline.CommandTarget = () => surface;
		Assert.All(commands, command => Assert.False(command.CanExecute(null, row)));
		enabled = true;
		Assert.All(commands, command => Assert.True(command.CanExecute(null, row)));
		foreach (var command in commands)
			command.Execute(null, row);
		Assert.Equal(commands, executed);

		// A designer that is closed has no surface any more.
		outline.CommandTarget = () => null;
		Assert.False(ApplicationCommands.Delete.CanExecute(null, row));
	}

	[Xunit.UIFactAttribute]
	public void A_row_can_be_selected_by_element_name_when_ids_are_tree_paths()
	{
		var outline = CreateOutline(rootId: "0", childId: "1");

		outline.SelectNodeById("TitleText");

		Assert.Equal("TitleText", outline.SelectedNode?.Name);
		Assert.Equal("1", outline.Snapshot().SelectedId);
	}

	[Xunit.UIFactAttribute]
	public void Selecting_a_row_by_name_keeps_it_selected_instead_of_clearing_the_tree()
	{
		var outline = CreateOutline(rootId: "0", childId: "1");
		var row = (TreeViewItem)((TreeViewItem)outline.Items[0]).Items[0];
		row.IsSelected = true;

		// The host's sync asks for the element name, not the tree path.
		outline.SelectNodeById("TitleText");

		Assert.True(row.IsSelected);
		Assert.Equal("TitleText", outline.SelectedNode?.Name);
	}

	[Xunit.UIFactAttribute]
	public void The_document_root_row_can_be_selected_by_its_empty_id()
	{
		var outline = CreateOutline(rootId: "", childId: "1");

		outline.SelectNodeById("");

		var root = Assert.IsType<DesignerElementNode>(outline.SelectedNode);
		Assert.Equal("", root.Id);
		Assert.Equal("[Page]", DocumentOutlineControl.GetDisplayText(root));
		Assert.Equal("", outline.Snapshot().SelectedId);
	}

	/// <summary>The theme's template colors the selected row, with other colors while the pad has no focus. A color set on the row itself wins over them.</summary>
	[Xunit.UIFactAttribute]
	public void Only_additional_rows_get_colors_of_their_own()
	{
		var outline = CreateOutline(rootId: "0", childId: "1");
		var root = (TreeViewItem)outline.Items[0];
		var child = (TreeViewItem)root.Items[0];

		outline.SelectNodesById(["1", "0"]);

		Assert.Equal(DependencyProperty.UnsetValue, child.ReadLocalValue(Control.ForegroundProperty));
		Assert.NotEqual(DependencyProperty.UnsetValue, root.ReadLocalValue(Control.ForegroundProperty));

		outline.SelectNodeById("0");

		Assert.Equal(DependencyProperty.UnsetValue, root.ReadLocalValue(Control.ForegroundProperty));
		Assert.Equal(DependencyProperty.UnsetValue, child.ReadLocalValue(Control.ForegroundProperty));
	}

	/// <summary>After Ctrl+V in the outline Del did nothing: the tree was built anew and the focus went with the old row.</summary>
	[Xunit.UIFactAttribute]
	public void The_focus_stays_in_the_outline_when_the_tree_is_built_anew()
	{
		var outline = CreateOutline(rootId: "0", childId: "1");
		var other = new TextBox();
		var panel = new StackPanel { Children = { outline, other } };
		// The presentation source of OpenAvalon can have the keyboard without a window on the screen.
		var source = (PresentationSource)Activator.CreateInstance(typeof(PresentationSource).Assembly.GetType("System.Windows.PortablePresentationSource", true)!, true)!;
		using var end = (IDisposable)source;
		source.RootVisual = panel;
		void Show()
		{
			panel.Measure(new Size(400, 300));
			panel.Arrange(new Rect(0, 0, 400, 300));
			panel.UpdateLayout();
			outline.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
		}
		void Build(params string[] children)
		{
			var root = new DesignerElementNode { Id = "0", Type = "Page", Path = "0" };
			root.Children.AddRange(children.Select(id => new DesignerElementNode { Id = id, Name = "element" + id, Type = "TextBlock", Path = id }));
			outline.SetRoot(root);
		}
		string? Focused() => ((Keyboard.FocusedElement as TreeViewItem)?.Tag as DesignerElementNode)?.Id;
		Show();
		outline.SelectNodeById("1");
		((TreeViewItem)outline.SelectedItem).Focus();
		Assert.Equal("1", Focused());

		// A copy is pasted: the tree is built anew, and then the copy is selected.
		Build("1", "2");
		Assert.True(outline.IsKeyboardFocusWithin);
		outline.SelectNodeById("2");
		Show();
		Assert.Equal("2", Focused());

		// The TreeView leaves the focus on a row below the one that is selected.
		outline.SelectNodeById("0");
		Show();
		Assert.Equal("0", Focused());
		// The row of the root is there at once, unlike those below it.
		Assert.Equal("0", Focused());
		Build("1", "2", "3");
		outline.SelectNodeById("3");
		Show();
		Assert.Equal("3", Focused());

		// Nothing is selected, as the element is deleted.
		Build("1");
		Show();
		Assert.True(outline.IsKeyboardFocusWithin);
		Assert.Null(outline.SelectedNode);
		outline.SelectNodeById("0");
		Assert.Equal("0", Focused());
		outline.SetRoot(null!);
		Show();
		Assert.Same(outline, Keyboard.FocusedElement);

		// The focus of another control is left alone.
		Build("1", "2");
		outline.SelectNodeById("1");
		Show();
		other.Focus();
		Build("1");
		outline.SelectNodeById("1");
		Show();
		Assert.Same(other, Keyboard.FocusedElement);
	}

	/// <summary>After the arrow keys the rows were cut at the left.</summary>
	[Xunit.UIFactAttribute]
	public void A_selected_row_scrolls_the_outline_only_up_and_down()
	{
		var root = new DesignerElementNode { Id = "0", Type = "Page", Path = "0" };
		var parent = root;
		for (var i = 1; i <= 30; i++) {
			var child = new DesignerElementNode { Id = i.ToString(), Name = "elementWithALongName" + i, Type = "StackPanel", Path = i.ToString() };
			parent.Children.Add(child);
			if (i <= 8)
				parent = child;
		}
		var outline = new DocumentOutlineControl { IconSelector = _ => null };
		outline.SetRoot(root);
		var source = (PresentationSource)Activator.CreateInstance(typeof(PresentationSource).Assembly.GetType("System.Windows.PortablePresentationSource", true)!, true)!;
		using var end = (IDisposable)source;
		source.RootVisual = outline;
		void Show()
		{
			outline.Measure(new Size(150, 120));
			outline.Arrange(new Rect(0, 0, 150, 120));
			outline.UpdateLayout();
			outline.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
			outline.UpdateLayout();
		}
		Show();
		var scroll = Assert.Single(WalkthroughViewChildTests.All<ScrollViewer>(outline));
		Assert.True(scroll.ScrollableWidth > 20);

		// By the canvas or the program.
		outline.SelectNodeById("25");
		Show();
		Assert.True(scroll.VerticalOffset > 0);
		Assert.Equal(0, scroll.HorizontalOffset);

		// By a key, which moves the focus. What the user has scrolled sideways stays.
		scroll.ScrollToHorizontalOffset(10);
		Show();
		var before = scroll.VerticalOffset;
		var row = (TreeViewItem)outline.SelectedItem;
		var last = (TreeViewItem)ItemsControl.ItemsControlFromItemContainer(row).Items[^1];
		last.Focus();
		last.BringIntoView();
		Show();
		Assert.Equal("30", outline.SelectedNode?.Id);
		Assert.True(scroll.VerticalOffset > before);
		Assert.Equal(10, scroll.HorizontalOffset);
	}

	/// <summary>Makes elements visible, and so open to a hit test, without a window on the screen.</summary>
	sealed class NoWindow : PresentationSource
	{
		System.Windows.Media.Visual root = null!;
		public override System.Windows.Media.Visual RootVisual { get => root; set { var old = root; root = value; AddSource(); RootChanged(old, value); } }
		public override bool IsDisposed => false;
		protected override System.Windows.Media.CompositionTarget GetCompositionTargetCore() => null!;
	}

	// OpenAvalon's drags on macOS and Linux name the tree as the source of the event, not the text of the row.
	[Xunit.UITheoryAttribute]
	[InlineData(false)]
	[InlineData(true)]
	public void A_row_dropped_on_another_moves_into_it(bool sourceIsTheRow)
	{
		var outline = new DocumentOutlineControl { IconSelector = _ => null, AllowElementMoves = true };
		var root = new DesignerElementNode { Id = "0", Type = "Page" };
		root.Children.Add(new DesignerElementNode { Id = "1", Name = "panel", Type = "StackPanel" });
		root.Children.Add(new DesignerElementNode { Id = "2", Name = "b1", Type = "Button" });
		outline.SetRoot(root);
		_ = new NoWindow { RootVisual = outline };
		outline.Measure(new Size(300, 300));
		outline.Arrange(new Rect(0, 0, 300, 300));
		outline.UpdateLayout();
		string? moved = null;
		outline.MoveRequested += (_, move) => moved = move.Item1.Name + " into " + move.Item2.Name;

		var header = (FrameworkElement)((TreeViewItem)((TreeViewItem)outline.Items[0]).Items[0]).Header;
		var middle = new Point(header.ActualWidth / 2, header.ActualHeight / 2);
		UIElement source = sourceIsTheRow ? header : outline;
		var data = new DataObject("OpenDevelop.DesignerOutlineNodeIds", new[] { "2" });
		var drop = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
			[data, DragDropKeyStates.None, DragDropEffects.Move, source, header.TranslatePoint(middle, source)], null)!;
		drop.RoutedEvent = DragDrop.DropEvent;
		source.RaiseEvent(drop);

		Assert.Equal("b1 into panel", moved);
	}
}
