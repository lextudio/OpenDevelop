using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Gui;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The focus and the place of the Properties pad when the answer of a designer builds the rows anew. In a child process, as for
/// <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class PropertyPadPlaceTests
{
	[Fact]
	public void The_focus_and_the_place_stay_with_the_answer_to_an_edit()
		=> WpfTestChild.Run("-method", "*PropertyPadPlaceChildTests.The_focus_and_the_place_stay_with_the_answer_to_an_edit");
}

public sealed class PropertyPadPlaceChildTests
{
	/// <summary>An element as the designers show it: a new object with every answer, whose values are texts.</summary>
	sealed class Element(string name, Dictionary<string, string> values, Action answer) : CustomTypeDescriptor
	{
		public string Name => name;
		public Dictionary<string, string> Values => values;
		public override string GetComponentName() => name;
		public override PropertyDescriptorCollection GetProperties(Attribute[]? attributes) => GetProperties();
		public override object GetPropertyOwner(PropertyDescriptor? property) => this;
		public override PropertyDescriptorCollection GetProperties()
		{
			var all = new List<PropertyDescriptor> {
				new Value("Width", "Layout", new LayoutPartAttribute(LayoutPart.Width), new LengthTextAttribute()),
				new Value("Height", "Layout", new LayoutPartAttribute(LayoutPart.Height), new LengthTextAttribute()),
				new Value("Margin", "Layout", new LayoutPartAttribute(LayoutPart.Margin)),
				new Value("FontFamily", "Text", new TextPartAttribute(TextPart.Family)),
				new Value("FontSize", "Text", new TextPartAttribute(TextPart.Size)),
				new Value("FontWeight", "Text", new TextPartAttribute(TextPart.Bold, "Bold", "Normal")),
				new Value("FontStyle", "Text", new TextPartAttribute(TextPart.Italic, "Italic", "Normal")),
				new Value("FontStretch", "Text"),
			};
			foreach (var category in new[] { "Appearance", "Brushes", "Common", "Misc" })
				for (var i = 0; i < 12; i++) all.Add(new Value(category + i, category));
			return new(all.ToArray());
		}

		sealed class Value(string name, string category, params Attribute[] more) : PropertyDescriptor(name, more.Append(new CategoryAttribute(category)).ToArray())
		{
			public override Type ComponentType => typeof(Element);
			public override bool IsReadOnly => false;
			public override Type PropertyType => typeof(string);
			public override bool CanResetValue(object component) => ShouldSerializeValue(component);
			public override object GetValue(object? component) => ((Element)component!).Values.GetValueOrDefault(Name) ?? "";
			public override void ResetValue(object component) { ((Element)component).Values.Remove(Name); ((Element)component).Answer(); }
			public override void SetValue(object? component, object? value) { ((Element)component!).Values[Name] = (string)value!; ((Element)component!).Answer(); }
			public override bool ShouldSerializeValue(object component) => ((Element)component).Values.ContainsKey(Name);
		}
		void Answer() => answer();
	}

	/// <summary>Loads elements without a window on the screen.</summary>
	sealed class NoWindow : PresentationSource
	{
		Visual root = null!;
		public override Visual RootVisual { get => root; set { var old = root; root = value; AddSource(); RootChanged(old, value); } }
		public override bool IsDisposed => false;
		protected override CompositionTarget GetCompositionTargetCore() => null!;
	}

	static IEnumerable<T> All<T>(DependencyObject parent) where T : DependencyObject
	{
		if (parent is T self) yield return self;
		for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
			foreach (var deeper in All<T>(VisualTreeHelper.GetChild(parent, i))) yield return deeper;
	}

	[UIFact]
	public void The_focus_and_the_place_stay_with_the_answer_to_an_edit()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by PropertyPadPlaceTests in a fresh process.");
		var grid = new PropertyGrid { IsCategorized = true, ShowSearchBox = true, AutoGenerateProperties = true, BorderThickness = new Thickness(0) };
		var root = new Border { Child = grid, Width = 260, Height = 400 };
		root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenDevelop;component/Themes/Theme.Light.xaml", UriKind.Relative) });
		PropertyPadLook.Prepare(grid);
		var type = typeof(PropertyPadLook).Assembly.GetType("ICSharpCode.SharpDevelop.Gui.PropertyPadKeys")!;
		var keys = type.GetMethod("Attach")!.Invoke(null, new object[] { grid })!;
		grid.Loaded += (_, _) => PropertyCategoryPanel.Attach(grid);
		void Show(Element element) => type.GetMethod("Show")!.Invoke(keys, new object[] { () => { grid.SelectedObject = element; } });
		void Wait(int milliseconds)
		{
			var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
			// The rows take several passes, and the first ones can be slow.
			for (var pass = 0; pass < 10 || DateTime.UtcNow < until; pass++) {
				root.Measure(new Size(260, 400));
				root.Arrange(new Rect(0, 0, 260, 400));
				root.UpdateLayout();
				Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
			}
		}
		var values = new Dictionary<string, string> { ["Width"] = "80", ["Height"] = "24", ["Margin"] = "1,2,3,4" };
		// The designer answers a little later.
		void Answer() => Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => Show(new Element("a", values, Answer)));

		Wait(1);
		var source = new NoWindow { RootVisual = root };
		Wait(100);
		Show(new Element("a", values, Answer));
		Wait(300);
		ScrollViewer Viewer() => All<ScrollViewer>((ItemsControl)grid.Template.FindName("PART_PropertyItemsControl", grid)).First();
		var works = type.GetField("worksInGrid", BindingFlags.NonPublic | BindingFlags.Instance)!;
		void ScrollTo(double offset)
		{
			// The user scrolls.
			grid.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
			Viewer().ScrollToVerticalOffset(offset);
			Wait(50);
			Assert.Equal(offset, Viewer().VerticalOffset);
		}

		// The box in which the user goes on after Enter.
		var findAgain = type.GetMethod("FindAgain", BindingFlags.NonPublic | BindingFlags.Instance)!;
		foreach (var part in new[] { LayoutPart.Width, LayoutPart.Margin }) {
			var box = All<LayoutCategoryEditor>(grid).Single().Boxes(part)[^1];
			var find = Assert.IsType<Func<DependencyObject?>>(findAgain.Invoke(keys, new object[] { box }));
			works.SetValue(keys, true);
			box.Text = "50";
			box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
			Wait(100);
			var next = All<LayoutCategoryEditor>(grid).Single().Boxes(part)[^1];
			Assert.NotSame(box, next);
			Assert.Same(next, find());
		}
		Assert.Equal(("50", "1,2,3,50"), (values["Width"], values["Margin"]));

		// A click on B, whose answer sets the value.
		ScrollTo(700);
		works.SetValue(keys, true);
		var bold = All<TextCategoryEditor>(grid).Single().StyleButtons[0];
		bold.IsChecked = true;
		bold.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		Wait(100);
		Assert.Equal("Bold", values["FontWeight"]);
		Assert.Equal(700, Viewer().VerticalOffset);
		// The panel moves it. The place is kept for a second only, which a slow computer has used up by now: an answer that leaves the
		// rows as they are starts it again.
		works.SetValue(keys, true);
		type.GetMethod("Show")!.Invoke(keys, new object[] { () => { } });
		root.InvalidateArrange();
		root.UpdateLayout();
		Viewer().ScrollToVerticalOffset(733);
		Wait(50);
		Assert.Equal(700, Viewer().VerticalOffset);

		// Another element shows from its top, also when the designer answers twice.
		works.SetValue(keys, false);
		for (var i = 0; i < 2; i++) {
			Show(new Element("b", new Dictionary<string, string> { ["Width"] = "10" }, Answer));
			Wait(50);
			Assert.Equal(0, Viewer().VerticalOffset);
		}

		// The same on a computer that gets to the new rows only after a while.
		var places = new List<(bool Works, double Place)>();
		foreach (var worksInGrid in new[] { true, false }) {
			ScrollTo(700);
			works.SetValue(keys, worksInGrid);
			Show(new Element("c", new Dictionary<string, string> { ["Width"] = "10" }, Answer));
			System.Threading.Thread.Sleep(1100);
			Wait(50);
			places.Add((worksInGrid, Viewer().VerticalOffset));
		}
		Assert.Equal([(true, 700), (false, 0)], places);
	}
}
