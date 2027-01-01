using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The document window rebuilds its split body from the views' own controls. What a view does meanwhile
/// - add another view, or fail to create its control - must not leave a half-built body behind: every
/// later change to the window, closing it included, then threw from SplitLengths.
/// </summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class SplitViewRebuildTests : IDisposable
{
	const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	public SplitViewRebuildTests()
	{
		ForgetIcons();
		AddInTestSupport.InitializeServices();
		SD.Services.AddService(typeof(IMessageLoop), DispatchProxy.Create<IMessageLoop, CurrentThreadLoop>());
	}

	public void Dispose()
	{
		ForgetIcons();
		SD.TearDownForUnitTests();
	}

	/// <summary>The split bar's cached icons belong to the UI thread that loaded them, and each UIFact has its own.</summary>
	static void ForgetIcons() =>
		((System.Collections.IDictionary)typeof(PresentationResourceService)
			.GetField("imageCache", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!).Clear();

	[UIFact]
	public void ViewAddedWhileTheSplitIsBuilt_IsShownByTheNextPass()
	{
		var window = new Window();
		var late = new FakeView("late", () => new TextBlock());
		var primary = new FakeView("primary", () => new TextBlock());
		bool added = false;
		var secondary = new FakeView("secondary", () => {
			if (!added) {
				added = true;
				window.Views.Add(late);
			}
			return new TextBlock();
		});

		window.Views.Add(primary);
		window.Views.Add(secondary);

		Assert.Equal(new IViewContent[] { primary, secondary, late }, window.Views);
		window.AssertShows(late.Control, primary.Control);
	}

	[UIFact]
	public void ViewAddedWhileTheSingleViewIsShown_MakesASplit()
	{
		var window = new Window();
		var late = new FakeView("late", () => new TextBlock());
		bool added = false;
		var primary = new FakeView("primary", () => {
			if (!added) {
				added = true;
				window.Views.Add(late);
			}
			return new TextBlock();
		});

		window.Views.Add(primary);

		window.AssertShows(late.Control, primary.Control);
	}

	[UIFact]
	public void ViewWhoseControlCannotBeCreated_ShowsTheErrorAndKeepsTheWindowUsable()
	{
		var window = new Window();
		var primary = new FakeView("primary", () => new TextBlock());
		var broken = new FakeView("broken", () => throw new InvalidOperationException("no native library"));
		window.Views.Add(primary);

		window.Views.Add(broken);

		Assert.Contains("no native library", Assert.IsType<TextBox>(window.Pane("splitTopHost")!.Content).Text);
		Assert.Same(primary.Control, window.Pane("splitBottomHost")!.Content);

		var third = new FakeView("third", () => new TextBlock());
		window.Views.Add(third);
		window.AssertShows(third.Control, primary.Control);

		window.Views.Clear();   // what closing the document does
		Assert.Null(window.Content);
	}

	[UITheory]
	[InlineData(true)]
	[InlineData(false)]
	public void ActivatedWindow_TakesTheFocusOnlyIfItIsStillActiveLater(bool staysActive)
	{
		var window = new Window();
		var view = new FakeView("view", () => new TextBlock());
		window.Views.Add(view);

		window.IsActive = true;
		Assert.Equal(0, view.FocusRequests);
		window.IsActive = staysActive;   // a pad or another document became the active one
		RunQueuedActions();

		Assert.Equal(staysActive ? 1 : 0, view.FocusRequests);
	}

	[UITheory]
	[InlineData(true)]
	[InlineData(false)]
	public void SwitchedView_TakesTheFocusOnlyIfTheWindowIsStillActiveLater(bool staysActive)
	{
		var window = new Window();
		var primary = new FakeView("primary", () => new TextBlock());
		var secondary = new FakeView("secondary", () => new TextBlock());
		window.Views.Add(primary);
		window.Views.Add(secondary);
		window.IsActive = true;
		RunQueuedActions();
		Assert.Equal(0, secondary.FocusRequests);

		window.SwitchView(1);
		window.IsActive = staysActive;
		RunQueuedActions();

		Assert.Equal(staysActive ? 1 : 0, secondary.FocusRequests);
	}

	/// <summary>A press on the members above an editor activates the document too: the editor took the keyboard, and the list closed at once.</summary>
	[UIFact]
	public void ActivatedWindow_LeavesTheKeyboardInAListThatIsOpen()
	{
		var list = new List { Items = { new ComboBoxItem(), new ComboBoxItem() } };
		var source = (PresentationSource)Activator.CreateInstance(typeof(PresentationSource).Assembly.GetType("System.Windows.PortablePresentationSource", true)!, true)!;
		using var end = (IDisposable)source;
		source.RootVisual = list;
		Assert.True(list.Focus());
		var window = new Window();
		var view = new FakeView("view", () => new TextBlock());
		window.Views.Add(view);

		list.SetCurrentValue(ComboBox.IsDropDownOpenProperty, true);
		window.IsActive = true;
		RunQueuedActions();
		Assert.True(list.IsDropDownOpen);
		Assert.Equal(0, view.FocusRequests);

		list.IsDropDownOpen = false;
		window.IsActive = false;
		window.IsActive = true;
		RunQueuedActions();
		Assert.Equal(1, view.FocusRequests);
	}

	/// <summary>Can be open without a window on the screen.</summary>
	sealed class List : ComboBox
	{
		static List() => IsDropDownOpenProperty.OverrideMetadata(typeof(List), new FrameworkPropertyMetadata(false, null, (_, value) => value));
	}

	static void RunQueuedActions()
	{
		var frame = new DispatcherFrame();
		_ = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
		Dispatcher.PushFrame(frame);
	}

	/// <summary>The internal AvalonWorkbenchWindow, over a layout and workbench that only have to exist.</summary>
	sealed class Window
	{
		readonly object instance;

		public Window()
		{
			var assembly = Assembly.Load("OpenDevelop");
			object Blank(string name) =>
				RuntimeHelpers.GetUninitializedObject(assembly.GetType("ICSharpCode.SharpDevelop.Workbench." + name, throwOnError: true)!);
			object layout = Blank("AvalonDockLayout");
			layout.GetType().GetField("workbench", Any)!.SetValue(layout, Blank("WpfWorkbench"));
			// A new name of a document asks the layout for the other windows.
			layout.GetType().GetField("workbenchWindows", Any)!.SetValue(layout, new List<IWorkbenchWindow>());
			instance = Activator.CreateInstance(
				assembly.GetType("ICSharpCode.SharpDevelop.Workbench.AvalonWorkbenchWindow", throwOnError: true)!, layout)!;
		}

		public IList<IViewContent> Views => ((IWorkbenchWindow)instance).ViewContents;
		public bool IsActive {
			get => (bool)instance.GetType().GetProperty("IsActive", Any)!.GetValue(instance)!;
			set => instance.GetType().GetProperty("IsActive", Any)!.SetValue(instance, value);
		}
		public void SwitchView(int number) => ((IWorkbenchWindow)instance).SwitchView(number);
		public object? Content => instance.GetType().GetProperty("Content", Any)!.GetValue(instance);
		public ContentControl? Pane(string field) => (ContentControl?)instance.GetType().GetField(field, Any)!.GetValue(instance);

		public void AssertShows(object top, object bottom)
		{
			var body = Assert.IsType<Grid>(Content);
			Assert.Equal(3, body.RowDefinitions.Count);
			// The panes, and in the lane between them the splitter below the bar: it resizes the rows of its parent.
			Assert.Equal(4, body.Children.Count);
			Assert.Equal(1, Grid.GetRow(Assert.Single(body.Children.OfType<SplitBarThumb>())));
			Assert.Same(top, Pane("splitTopHost")!.Content);
			Assert.Same(bottom, Pane("splitBottomHost")!.Content);
		}
	}

	sealed class FakeView(string name, Func<object> create) : AbstractViewContent
	{
		object? control;
		public override object Control => control ??= Create();
		/// <summary>How often the window asked for the control that gets the focus.</summary>
		public int FocusRequests { get; private set; }
		public override object InitiallyFocusedControl {
			get {
				FocusRequests++;
				return Control;
			}
		}
		public override string ToString() => name;

		object Create()
		{
			object created = create();
			return control ?? created;   // a nested rebuild may have asked first
		}
	}

	public class CurrentThreadLoop : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			Type type = targetMethod!.ReturnType;
			return type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
		}
	}
}
