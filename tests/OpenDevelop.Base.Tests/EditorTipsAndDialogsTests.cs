using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.AvalonEdit.AddIn.ContextActions;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The tips and lists of the editor are windows of their own: one that is open would stay above a dialog.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class EditorTipsAndDialogsTests : IDisposable
{
	static readonly FieldInfo Tip = typeof(CodeEditorView).GetField("popupToolTip", BindingFlags.Instance | BindingFlags.NonPublic)!;

	public EditorTipsAndDialogsTests() => AddInTestSupport.InitializeServices();

	public void Dispose() => ICSharpCode.SharpDevelop.SD.TearDownForUnitTests();

	[UIFact]
	public void ADialogClosesTheTipOfTheEditor()
	{
		using var editor = new CodeEditorView();
		Tip.SetValue(editor, new Popup());
		ComponentDispatcher.PushModal();
		try {
			Assert.Null(Tip.GetValue(editor));
		} finally {
			ComponentDispatcher.PopModal();
		}
	}

	/// <summary>The light bulb and a tip stayed on the screen, over another document, when a floating window was moved.</summary>
	[Fact]
	public void AMovedWindowClosesTheBulbAndTheTipOfItsEditor() => RunAlone();

	[UIFact]
	public void AMovedWindowClosesTheBulbAndTheTipOfItsEditor_Child()
	{
		SkipUnlessAlone();
		using var editor = new CodeEditorView();
		var first = new Window { Content = new Border() };
		// As in a docking layout, the logical parent stays in the main window when the document floats.
		((Border)first.Content).Child = new LogicalParent(editor);
		Assert.Same(first, Window.GetWindow(editor));
		var firstPlace = new ContentPresenterOf(editor);
		firstPlace.Take();
		_ = new NoWindow { RootVisual = Holding(first, firstPlace) };
		Assert.True(MoveClosesBoth(first));

		var second = new Window();
		var secondPlace = new ContentPresenterOf(editor);
		_ = new NoWindow { RootVisual = Holding(second, secondPlace) };
		firstPlace.Give();
		secondPlace.Take();
		Assert.Same(first, Window.GetWindow(editor));
		Assert.True(MoveClosesBoth(second));
		Assert.False(MoveClosesBoth(first));

		editor.Dispose();
		Assert.False(MoveClosesBoth(second));

		bool MoveClosesBoth(Window window)
		{
			const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic;
			var renderer = typeof(CodeEditorView).GetField("contextActionsRenderer", Any)!.GetValue(editor)!;
			var bulb = renderer.GetType().GetField("popup", Any)!;
			var shown = new ContextActionsBulbPopup(editor.TextArea) { ViewModel = (ContextActionsBulbViewModel)RuntimeHelpers.GetUninitializedObject(typeof(ContextActionsBulbViewModel)) };
			bulb.SetValue(renderer, shown);
			Tip.SetValue(editor, new Popup());
			typeof(Window).GetMethod("OnLocationChanged", Any)!.Invoke(window, [EventArgs.Empty]);
			Assert.Equal(shown.ViewModel == null, Tip.GetValue(editor) == null);
			return shown.ViewModel == null;
		}
	}

	/// <summary>The light bulb was drawn in the middle of the code after a floating document was docked.</summary>
	[Fact]
	public void TheBulbFollowsItsLineWhenTheLayoutMovesIt() => RunAlone();

	[UIFact]
	public void TheBulbFollowsItsLineWhenTheLayoutMovesIt_Child()
	{
		SkipUnlessAlone();
		using var editor = new CodeEditorView { Document = new("class C\n{\n}\n") };
		var root = new Border { Child = editor };
		var source = (PresentationSource)Activator.CreateInstance(typeof(PresentationSource).Assembly.GetType("System.Windows.PortablePresentationSource", true)!, true)!;
		using var end = (IDisposable)source;
		source.RootVisual = root;
		Arrange();
		var renderer = typeof(CodeEditorView).GetField("contextActionsRenderer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
		// Without the keyboard focus in the editor it does not open a window.
		var bulb = new ContextActionsBulbPopup(editor.TextArea) { IsOpenIfFocused = true };
		renderer.GetType().GetField("popup", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(renderer, bulb);
		Arrange();
		var (x, y) = (bulb.HorizontalOffset, bulb.VerticalOffset);

		root.Padding = new Thickness(60, 40, 0, 0);
		Arrange();
		Assert.False(bulb.IsOpen);
		Assert.Equal((x + 60, y + 40), (bulb.HorizontalOffset, bulb.VerticalOffset));

		void Arrange()
		{
			root.InvalidateMeasure();
			// The editor keeps its size.
			root.Measure(new Size(600 + root.Padding.Left, 400 + root.Padding.Top));
			root.Arrange(new Rect(0, 0, 600 + root.Padding.Left, 400 + root.Padding.Top));
			root.UpdateLayout();
		}
	}

	/// <summary>The picture of the light bulb belongs to the thread that showed it first, and every test has a thread of its own.</summary>
	static void RunAlone([CallerMemberName] string test = "") =>
		WpfTestChild.Run("-method", "*" + nameof(EditorTipsAndDialogsTests) + "." + test + "_Child");

	static void SkipUnlessAlone()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by the test of the same name, in a fresh process.");
	}

	static Window Holding(Window window, UIElement place)
	{
		typeof(Visual).GetMethod("AddVisualChild", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [place]);
		return window;
	}

	sealed class LogicalParent : FrameworkElement
	{
		readonly object child;
		public LogicalParent(object child) => AddLogicalChild(this.child = child);
		protected override System.Collections.IEnumerator LogicalChildren => new[] { child }.GetEnumerator();
	}

	/// <summary>Shows an element without being its logical parent, as a ContentPresenter does.</summary>
	sealed class ContentPresenterOf(UIElement child) : FrameworkElement
	{
		bool has;
		public void Take() { has = true; AddVisualChild(child); }
		public void Give() { has = false; RemoveVisualChild(child); }
		protected override int VisualChildrenCount => has ? 1 : 0;
		protected override Visual GetVisualChild(int index) => child;
	}

	sealed class NoWindow : PresentationSource
	{
		Visual root = null!;
		public override Visual RootVisual { get => root; set { var old = root; root = value; AddSource(); RootChanged(old, value); } }
		public override bool IsDisposed => false;
		protected override CompositionTarget GetCompositionTargetCore() => null!;
	}

	[UIFact]
	public void AClosedEditorDoesNotListenAnyMore()
	{
		var editor = new CodeEditorView();
		editor.Dispose();
		var popup = new Popup();
		Tip.SetValue(editor, popup);
		ComponentDispatcher.PushModal();
		ComponentDispatcher.PopModal();
		Assert.Same(popup, Tip.GetValue(editor));
	}
}
