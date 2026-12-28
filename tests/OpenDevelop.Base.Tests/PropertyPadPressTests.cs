using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop.Gui;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Where the grid takes a press for itself, beside the editors of the rows of the Properties pad. In a child process, as for
/// <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class PropertyPadPressTests
{
	[Fact]
	public void A_press_on_an_editor_is_not_taken_for_a_resize()
		=> WpfTestChild.Run("-method", "*PropertyPadPressChildTests.A_press_on_an_editor_is_not_taken_for_a_resize");
}

public sealed class PropertyPadPressChildTests
{
	enum Choice { One, Two }

	sealed class Element
	{
		[Category("Behavior")] public bool Enabled { get; set; } = true;
		[Category("Behavior")] public Choice Dock { get; set; }
		[Category("Behavior")] public string Tag { get; set; } = "";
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
	public void A_press_on_an_editor_is_not_taken_for_a_resize()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by PropertyPadPressTests in a fresh process.");
		var grid = new PropertyGrid { IsCategorized = true, ShowSearchBox = true, AutoGenerateProperties = true, BorderThickness = new Thickness(0) };
		var root = new Border { Child = grid, Width = 260, Height = 400 };
		root.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenDevelop;component/Themes/Theme.Light.xaml", UriKind.Relative) });
		PropertyPadLook.Prepare(grid);
		grid.Loaded += (_, _) => PropertyCategoryPanel.Attach(grid);
		void Wait()
		{
			for (var pass = 0; pass < 10; pass++) {
				root.Measure(new Size(260, 400));
				root.Arrange(new Rect(0, 0, 260, 400));
				root.UpdateLayout();
				Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
			}
		}
		Wait();
		var source = new NoWindow { RootVisual = root };
		Wait();
		// What the grid takes for the begin of a resize: 5 pixels at both sides of this place, whatever lies there.
		var end = typeof(PropertyGrid).GetMethod("NameColumnBoundaryX", BindingFlags.NonPublic | BindingFlags.Instance)!;
		void Check(object shown, double width)
		{
			Wait();
			var ends = (double)end.Invoke(grid, null)!;
			Assert.Equal((shown, width), (shown, ends));
			var grip = (Thumb)grid.Template.FindName("PART_DragThumb", grid);
			Assert.Equal(ends, grip.TranslatePoint(new Point(grip.ActualWidth / 2, 0), grid).X);
			var rows = All<PropertyItem>(grid).Where(row => row.IsVisible).ToArray();
			Assert.Equal(["Dock", "Enabled", "Tag"], rows.Select(row => row.PropertyName).Order());
			foreach (var row in rows) {
				var cell = All<Border>(row).First(border => border.Name == "PART_Editor");
				Assert.Equal((row.PropertyName, ends), (row.PropertyName, cell.TranslatePoint(default, grid).X));
			}
			// The middle of the square of the check box.
			var box = All<CheckBox>(grid).Single();
			var square = All<Border>(box).First(border => border.Name == "checkBoxBorder");
			var middle = square.TranslatePoint(new Point(square.ActualWidth / 2, square.ActualHeight / 2), grid);
			Assert.True(middle.X > ends + 5, $"{middle.X} is within the grip at {ends}");
			Assert.True(grid.InputHitTest(middle) is DependencyObject hit && box.IsAncestorOf(hit));
		}
		// The grid measures its rows only before it has shown an object.
		foreach (var element in new[] { new Element(), new Element() }) {
			grid.SelectedObject = element;
			Check(element, 120);
		}
		grid.NameColumnWidth += 30;
		Check("wider", 150);
	}
}
