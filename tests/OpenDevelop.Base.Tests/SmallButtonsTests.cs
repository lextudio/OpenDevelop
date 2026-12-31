using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Debugger.AddIn.Tooltips;
using Debugger.AddIn.TreeModel;
using ICSharpCode.AvalonEdit.Search;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Buttons that are as large as their picture. In a child process, as for <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class SmallButtonsTests
{
	[Theory]
	[InlineData("The_find_box_shows_its_buttons_whole")]
	[InlineData("A_press_opens_the_visualizers_of_a_data_tip")]
	public void In_a_fresh_process(string test) => WpfTestChild.Run("-method", "*SmallButtonsChildTests." + test);
}

public sealed class SmallButtonsChildTests
{
	static IEnumerable<T> All<T>(DependencyObject parent) where T : DependencyObject
	{
		if (parent is T self) yield return self;
		for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
			foreach (var deeper in All<T>(VisualTreeHelper.GetChild(parent, i))) yield return deeper;
	}

	static void SkipInTheParent() => Assert.SkipUnless(Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") == "1", "Run only by SmallButtonsTests in a fresh process.");

	static IDisposable Show(Border root, string theme)
	{
		root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenDevelop;component/Themes/Theme." + theme + ".xaml", UriKind.Relative) });
		var source = (PresentationSource)Activator.CreateInstance(typeof(PresentationSource).Assembly.GetType("System.Windows.PortablePresentationSource", true)!, true)!;
		source.RootVisual = root;
		Wait(root);
		return (IDisposable)source;
	}

	static void Wait(UIElement root)
	{
		for (var pass = 0; pass < 5; pass++) {
			root.Measure(new Size(600, 200));
			root.Arrange(new Rect(0, 0, 600, 200));
			root.UpdateLayout();
			Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
		}
	}

	[UIFact]
	public void The_find_box_shows_its_buttons_whole()
	{
		SkipInTheParent();
		foreach (var theme in new[] { "Light", "Dark" }) {
			var panel = (SearchPanel)Activator.CreateInstance(typeof(SearchPanel), nonPublic: true)!;
			using var end = Show(new Border { Child = panel }, theme);
			var buttons = All<Button>(panel).ToArray();
			Assert.Equal(3, buttons.Length);
			Assert.All(buttons, button => Assert.Null(LayoutInformation.GetLayoutClip((FrameworkElement)button.Content)));
		}
	}

	sealed class Visualizer : IVisualizerCommand
	{
		public void Execute() { }
	}

	sealed class Node : TreeNode
	{
		public Node() : base("numbers", (Func<IEnumerable<TreeNode>>)null!) => VisualizerCommands = [new Visualizer()];
	}

	[UIFact]
	public void A_press_opens_the_visualizers_of_a_data_tip()
	{
		SkipInTheParent();
		AddInTestSupport.InitializeServices();
		var tip = new DebuggerTooltipControl(new Node());
		var content = tip.Child;
		tip.Child = null;   // the tip itself is a window
		var root = new Border { Child = content, Resources = tip.Resources };
		using var end = Show(root, "Light");
		var picker = Assert.Single(All<VisualizerPicker>(root));
		var button = Assert.Single(All<ToggleButton>(picker));
		Assert.NotNull(Assert.Single(All<Image>(button)).Source);
		// The list is a window too.
		((Popup)picker.Template.FindName("PART_Popup", picker)).SetValue(Popup.IsOpenProperty, false);

		Assert.True(((ITooltip)tip).CloseWhenMouseMovesAway);
		Raise(Mouse.MouseDownEvent);
		Wait(root);
		Assert.True(picker.IsDropDownOpen, "after the press");
		Raise(Mouse.MouseUpEvent);
		Wait(root);
		Assert.True(picker.IsDropDownOpen, "after the release");

		// On the way to an entry the mouse leaves the tip, which closed, and the list with it.
		Assert.False(((ITooltip)tip).CloseWhenMouseMovesAway);
		picker.IsDropDownOpen = false;
		Assert.True(((ITooltip)tip).CloseWhenMouseMovesAway);

		void Raise(RoutedEvent what) => button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = what });
	}
}
