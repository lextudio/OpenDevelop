using System;
using System.Linq;
using System.Windows;
using AvalonDock;
using AvalonDock.Layout;
using ICSharpCode.ILSpy.ViewModels;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Where a pad comes back that was hidden, as the Terminal is until it is first used.</summary>
public sealed class DockedPadPlaceTests
{
	[UITheory]
	[InlineData(false, false)]
	[InlineData(false, true)] // the user closed all pads at the bottom
	[InlineData(true, false)]
	public void AHiddenPad_ComesBackToItsGroup_ElseToItsSide(bool groupIsThere, bool nothingAtTheBottom)
	{
		var left = new LayoutAnchorablePane(new LayoutAnchorable { Title = "Projects" }) { DockWidth = new GridLength(430) };
		var bottom = new LayoutAnchorablePane(new LayoutAnchorable { Title = "Output" });
		var middle = new LayoutPanel(new LayoutDocumentPane()) { Orientation = System.Windows.Controls.Orientation.Vertical };
		if (!nothingAtTheBottom)
			middle.Children.Add(bottom);
		var root = new LayoutPanel(left);
		root.Children.Add(middle);
		var layout = new LayoutRoot { RootPanel = root };
		var manager = new DockingManager { Layout = layout, LayoutUpdateStrategy = new Strategy() };
		var terminal = new LayoutAnchorable { Title = "Terminal" };
		if (groupIsThere) {
			left.Children.Add(terminal); // moved there by the user
			terminal.HideAnchorable(false);
		} else
			layout.Hidden.Add(terminal);

		terminal.Show();

		Assert.False(terminal.IsHidden);
		Assert.Empty(layout.Hidden);
		Assert.Equal(new GridLength(430), left.DockWidth);
		if (groupIsThere)
			Assert.Same(left, terminal.Parent);
		else {
			Assert.Single(left.Children);
			Assert.Equal(AnchorSide.Bottom, ((LayoutAnchorablePane)terminal.Parent).GetSide());
			Assert.Equal(!nothingAtTheBottom, ReferenceEquals(bottom, terminal.Parent));
		}
		GC.KeepAlive(manager);
	}

	[UIFact]
	public void TheDebugLayout_ShowsVariablesAndCalls_AndTheTerminalDoesNotCoverTheVariables()
	{
		var folder = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
		while (!System.IO.File.Exists(System.IO.Path.Combine(folder.FullName, "data", "layouts", "Debug.xml")))
			folder = folder.Parent;
		var manager = new DockingManager { LayoutUpdateStrategy = new Strategy() };
		var serializer = new AvalonDock.Serializer.Xml.XmlLayoutSerializer(manager);
		serializer.LayoutSerializationCallback += (_, e) => e.Content = e.Model.ContentId;
		serializer.Deserialize(System.IO.Path.Combine(folder.FullName, "data", "layouts", "Debug.xml"));
		LayoutAnchorablePane PaneOf(string pad) => (LayoutAnchorablePane)manager.Layout.Descendents().OfType<LayoutAnchorable>()
			.Single(a => a.ContentId == "ICSharpCode.SharpDevelop.Gui.Pads." + pad && a.IsSelected).Parent;
		var variables = PaneOf("LocalVarPad");
		var calls = PaneOf("CallStackPad");
		Assert.Equal(AnchorSide.Bottom, variables.GetSide());
		Assert.Equal(AnchorSide.Bottom, calls.GetSide());

		var terminal = new LayoutAnchorable { Title = "Terminal" };
		manager.Layout.Hidden.Add(terminal);
		terminal.Show();

		Assert.Same(calls, terminal.Parent);
		Assert.NotSame(variables, terminal.Parent);
	}

	/// <summary>The Walkthroughs pad after a change of the layout, which showed Chat in its place or hid it.</summary>
	[UITheory]
	[InlineData(false)]
	[InlineData(true)]
	public void APadIsBroughtForward_WithoutTheFocus(bool hidden)
	{
		var chat = new LayoutAnchorable { Title = "Chat", Content = "chat" };
		var walkthroughs = new LayoutAnchorable { Title = "Walkthroughs", Content = "walkthroughs" };
		var terminal = new LayoutAnchorable { Title = "Terminal", Content = "terminal" };
		var right = new LayoutAnchorablePane { Children = { chat, walkthroughs } };
		var root = new LayoutPanel(new LayoutDocumentPane()) { Children = { new LayoutAnchorablePane(terminal), right } };
		var manager = new DockingManager { Layout = new LayoutRoot { RootPanel = root } };
		if (hidden)
			walkthroughs.HideAnchorable(false);
		chat.IsSelected = true;
		terminal.IsActive = true;
		Assert.Equal("terminal", manager.ActiveContent);

		DockedPadPlace.BringForward(manager, walkthroughs);

		Assert.False(walkthroughs.IsHidden);
		Assert.Same(walkthroughs, right.SelectedContent);
		Assert.False(chat.IsSelected);
		Assert.Equal("terminal", manager.ActiveContent);
		Assert.True(terminal.IsActive);
		Assert.False(walkthroughs.IsActive);
	}

	/// <summary>The Terminal at the end of debugging, which the first layout does not show: the document in its own window keeps the keyboard.</summary>
	[UIFact]
	public void AHiddenPadIsBroughtForward_AndTheDocumentInAWindowStaysActive()
	{
		var output = new LayoutAnchorable { Title = "Output", Content = "output" };
		var terminal = new LayoutAnchorable { Title = "Terminal", Content = "terminal" };
		var bottom = new LayoutAnchorablePane(output);
		var middle = new LayoutPanel(new LayoutDocumentPane()) { Orientation = System.Windows.Controls.Orientation.Vertical, Children = { bottom } };
		var document = new LayoutDocument { Title = "Program.cs", Content = "program" };
		var layout = new LayoutRoot { RootPanel = middle };
		layout.FloatingWindows.Add(new LayoutDocumentFloatingWindow { RootPanel = new LayoutDocumentPaneGroup(new LayoutDocumentPane(document)) });
		layout.Hidden.Add(terminal);
		var manager = new DockingManager { Layout = layout, LayoutUpdateStrategy = new Strategy { Activates = true } };
		document.IsActive = true;

		DockedPadPlace.BringForward(manager, terminal);

		Assert.Same(terminal, bottom.SelectedContent);
		Assert.Equal("program", manager.ActiveContent);
		Assert.True(document.IsActive);
		Assert.False(terminal.IsActive);
	}

	/// <summary>What DockWorkspace does for a pad of the bottom, without the workbench.</summary>
	sealed class Strategy : ILayoutUpdateStrategy
	{
		public bool Activates { get; init; }

		public bool BeforeInsertAnchorable(LayoutRoot layout, LayoutAnchorable anchorable, ILayoutContainer destination)
		{
			if (DockedPadPlace.Remembers(layout, destination))
				return false;
			DockedPadPlace.Dock(layout.Manager, anchorable, PreferredDockSide.Bottom);
			return true;
		}

		public void AfterInsertAnchorable(LayoutRoot layout, LayoutAnchorable anchorable)
		{
			if (Activates)
				anchorable.IsActive = anchorable.IsSelected = true;
			DockedPadSize.Set(anchorable, 188);
		}

		public bool BeforeInsertDocument(LayoutRoot layout, LayoutDocument document, ILayoutContainer destination) => false;
		public void AfterInsertDocument(LayoutRoot layout, LayoutDocument document) { }
	}
}
