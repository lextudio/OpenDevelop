using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using AvalonDock;
using AvalonDock.Layout;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Another layout, as for debugging, moves the pads and leaves the documents where the user put them.</summary>
public sealed class DocumentPlacesTests
{
	static LayoutDocumentPane Pane(params string[] documents)
	{
		var pane = new LayoutDocumentPane();
		foreach (string document in documents)
			pane.Children.Add(new LayoutDocument { Content = document, Title = document });
		return pane;
	}

	static LayoutDocumentPaneGroup Group(Orientation orientation, params ILayoutDocumentPane[] children)
	{
		var group = new LayoutDocumentPaneGroup { Orientation = orientation };
		foreach (var child in children)
			group.Children.Add(child);
		return group;
	}

	static LayoutDocumentFloatingWindow Window(double left, double top, params ILayoutDocumentPane[] children)
	{
		var root = Group(Orientation.Horizontal, children);
		(root.FloatingLeft, root.FloatingTop, root.FloatingWidth, root.FloatingHeight) = (left, top, 640, 480);
		return new LayoutDocumentFloatingWindow { RootPanel = root };
	}

	/// <summary>What another layout file gives: pads around one empty place for the documents.</summary>
	static LayoutRoot NewLayout()
	{
		var root = new LayoutPanel(new LayoutAnchorablePane(new LayoutAnchorable { Title = "Call Stack", Content = "calls" }));
		root.Children.Add(new LayoutDocumentPane());
		return new LayoutRoot { RootPanel = root };
	}

	/// <summary>The documents of a group in order, the selected one with a star; groups side by side in brackets.</summary>
	static string Describe(ILayoutElement element) => element switch {
		LayoutDocumentPane pane => string.Join(" ", pane.Children.Select(c => c.Content + (c.IsSelected ? "*" : ""))),
		LayoutDocumentPaneGroup group => (group.Orientation == Orientation.Horizontal ? "[" : "(") + string.Join(" | ", group.Children.Select(Describe)) + (group.Orientation == Orientation.Horizontal ? "]" : ")"),
		_ => "",
	};

	static string MainWindow(LayoutRoot layout) => string.Join("", layout.RootPanel.Children.Select(Describe));

	static DockingManager Load(LayoutRoot current, LayoutRoot next, params string[] opened)
	{
		var manager = new DockingManager { Layout = current, KeepDocumentWindowsOnLayoutChange = true };
		manager.DocumentsSource = new ObservableCollection<string>(opened);
		DocumentPlaces.Copy(current, next);
		manager.Layout = next;
		return manager;
	}

	[UIFact]
	public void WindowsOfTheirOwn_KeepTheirDocuments_OrderAndPlace()
	{
		var two = Pane("d", "b");
		var second = two.Children[1];
		var current = new LayoutRoot { RootPanel = new LayoutPanel(Pane("c", "a")) };
		current.FloatingWindows.Add(Window(100, 120, two));
		current.FloatingWindows.Add(Window(900, 50, Pane("e")));
		two.Children[1].IsSelected = true;
		current.RootPanel.Descendents().OfType<LayoutDocument>().First().IsSelected = true;
		var before = current.FloatingWindows.ToList();

		var manager = Load(current, NewLayout(), "a", "b", "c", "d", "e");

		Assert.Equal("c* a", MainWindow(manager.Layout));
		var windows = manager.Layout.FloatingWindows.Cast<LayoutDocumentFloatingWindow>().ToList();
		Assert.Equal(before, windows); // the very same ones: on Wayland a new window cannot be put where the old one was
		Assert.Same(second, two.Children[1]);
		Assert.Same(manager.Layout, second.Root);
		Assert.Equal(["[d b*]", "[e*]"], windows.Select(w => Describe(w.RootPanel)));
		Assert.Equal([new Rect(100, 120, 640, 480), new Rect(900, 50, 640, 480)],
			windows.Select(w => new Rect(w.RootPanel.FloatingLeft, w.RootPanel.FloatingTop, w.RootPanel.FloatingWidth, w.RootPanel.FloatingHeight)));
	}

	/// <summary>Docked again while debugging, the document was gone and its empty window stayed.</summary>
	[UIFact]
	public void AWindowOfTheLayoutBefore_DocksItsDocumentInTheNewOne()
	{
		var current = new LayoutRoot { RootPanel = new LayoutPanel(Pane("a")) };
		var floating = Pane("b");
		current.FloatingWindows.Add(Window(10, 10, floating));
		var document = floating.Children[0];
		((ILayoutPreviousContainer)document).PreviousContainer = current.RootPanel.Descendents().OfType<LayoutDocumentPane>().Single();

		var manager = Load(current, NewLayout(), "a", "b");
		DocumentPlaces.ForgetPlacesOfOtherLayouts(manager.Layout);
		document.DockAsDocument();

		Assert.Equal("a b*", MainWindow(manager.Layout));
		Assert.Empty(manager.Layout.FloatingWindows);
	}

	[UIFact]
	public void TabGroupsSideBySide_StayInTheMainWindow_AtThePlaceTheLayoutHasForDocuments()
	{
		var current = new LayoutRoot { RootPanel = new LayoutPanel(Group(Orientation.Horizontal, Pane("b"), Group(Orientation.Vertical, Pane("a"), Pane("c")))) };

		var manager = Load(current, NewLayout(), "a", "b", "c");

		Assert.Equal("[b* | (a* | c*)]", MainWindow(manager.Layout));
		Assert.IsType<LayoutAnchorablePane>(manager.Layout.RootPanel.Children[0]);
		Assert.Equal(2, manager.Layout.RootPanel.Children.Count);
	}

	[UIFact]
	public void AllDocumentsInWindows_LeaveThePlaceEmpty_AndNoDocumentIsAFreshOne()
	{
		var current = new LayoutRoot { RootPanel = new LayoutPanel(new LayoutDocumentPane()) };
		current.FloatingWindows.Add(Window(10, 10, Pane("a")));

		var manager = Load(current, NewLayout(), "a");
		manager = Load(manager.Layout, NewLayout(), "a"); // debugging ends

		Assert.Equal("", MainWindow(manager.Layout));
		Assert.Equal("[a*]", Describe(Assert.IsType<LayoutDocumentFloatingWindow>(Assert.Single(manager.Layout.FloatingWindows)).RootPanel));
	}

	[UIFact]
	public void WithoutDocuments_TheLayoutIsAsItWas()
	{
		var next = NewLayout();
		var place = next.RootPanel.Children[1];

		Load(new LayoutRoot(), next);

		Assert.Same(place, next.RootPanel.Children[1]);
		Assert.Empty(next.FloatingWindows);
	}
}
