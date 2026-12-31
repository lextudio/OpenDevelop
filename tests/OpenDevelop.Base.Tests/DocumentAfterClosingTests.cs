using System.Collections.ObjectModel;
using AvalonDock;
using AvalonDock.Layout;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>When the last tab of a group or of a window closes, the document used before is the active one.</summary>
public sealed class DocumentAfterClosingTests
{
	readonly ObservableCollection<string> opened = ["a", "b", "c"];
	readonly LayoutAnchorable pad = new() { Title = "Output", Content = "output" };

	static LayoutDocumentPane Pane(params string[] documents)
	{
		var pane = new LayoutDocumentPane();
		foreach (string document in documents)
			pane.Children.Add(new LayoutDocument { Content = document, Title = document });
		return pane;
	}

	/// <summary>Two documents in the main window and one in a window of its own.</summary>
	DockingManager Manager()
	{
		var root = new LayoutPanel(Pane("a", "b"));
		root.Children.Add(new LayoutAnchorablePane(pad));
		var layout = new LayoutRoot { RootPanel = root };
		layout.FloatingWindows.Add(new LayoutDocumentFloatingWindow { RootPanel = new LayoutDocumentPaneGroup(Pane("c")) });
		return new DockingManager { Layout = layout, DocumentsSource = opened };
	}

	static void Use(DockingManager manager, string document, int minute)
	{
		var used = manager.Layout.Descendents().OfType<LayoutDocument>().Single(d => (string)d.Content == document);
		used.IsActive = true;
		used.LastActivationTimeStamp = new DateTime(2026, 1, 1, 12, minute, 0);
	}

	[UIFact]
	public void TheOnlyTabOfAWindowCloses_TheDocumentUsedBeforeIsActive()
	{
		var manager = Manager();
		Use(manager, "a", 1);
		Use(manager, "b", 2);
		Use(manager, "a", 3);
		Use(manager, "c", 4);

		opened.Remove("c");
		Assert.Null(manager.ActiveContent); // what AvalonDock leaves
		DocumentAfterClosing.Activate(manager);

		Assert.Equal("a", manager.ActiveContent);
	}

	[UIFact]
	public void APadTheUserWentTo_KeepsTheKeyboard()
	{
		var manager = Manager();
		Use(manager, "c", 1);

		opened.Remove("c");
		pad.IsActive = true;
		DocumentAfterClosing.Activate(manager);

		Assert.Equal("output", manager.ActiveContent);
	}

	[UIFact]
	public void WhileAPadIsActive_TheDocumentInFrontIsTheNextOne()
	{
		var manager = Manager();
		Use(manager, "b", 1);
		Use(manager, "a", 2); // in front of b
		Use(manager, "c", 3);
		pad.IsActive = true;

		opened.Remove("c");
		Assert.Equal("a", DocumentAfterClosing.InFront(manager));
		opened.Remove("a");
		Assert.Equal("b", DocumentAfterClosing.InFront(manager));
		opened.Remove("b");
		Assert.Null(DocumentAfterClosing.InFront(manager));
		Assert.Equal("output", manager.ActiveContent);
	}

	[UIFact]
	public void AllDocumentsClosed_NothingIsActive()
	{
		var manager = Manager();
		Use(manager, "c", 1);

		foreach (string document in opened.ToList())
			opened.Remove(document);
		DocumentAfterClosing.Activate(manager);

		Assert.Null(manager.ActiveContent);
	}
}
