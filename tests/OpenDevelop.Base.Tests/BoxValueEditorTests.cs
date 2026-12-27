using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.SharpDevelop.Gui;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Margins and sizes in the Properties pad. In a child process, as for <see cref="DesignerCanvasLiveBindingsTests"/>.</summary>
public sealed class BoxValueEditorTests
{
	[Fact]
	public void A_margin_shows_its_whole_value_and_unfolds_around_a_diagram()
		=> WpfTestChild.Run("-method", "*BoxValueEditorChildTests.A_margin_shows_its_whole_value_and_unfolds_around_a_diagram");

	[Fact]
	public void A_side_typed_for_several_that_differ_goes_to_each_of_them()
		=> WpfTestChild.Run("-method", "*BoxValueEditorChildTests.A_side_typed_for_several_that_differ_goes_to_each_of_them");

	[Fact]
	public void No_value_is_cut_in_a_narrow_pad()
		=> WpfTestChild.Run("-method", "*BoxValueEditorChildTests.No_value_is_cut_in_a_narrow_pad");
}

public sealed class BoxValueEditorChildTests
{
	[UIFact]
	public void A_side_typed_for_several_that_differ_goes_to_each_of_them()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by BoxValueEditorTests in a fresh process.");
		Button first = new() { Margin = "1,2,3,4" }, second = new() { Margin = "5" }, bound = new() { Margin = "{Binding Gap}" };
		BoxValueEditor Editor(params Button[] buttons)
		{
			var adapter = new DesignerMultiPropertyAdapter(buttons);
			var margin = adapter.GetProperties()["Margin"]!;
			return BoxValueEditor.For(adapter, margin, () => margin.GetValue(adapter), value => margin.SetValue(adapter, value), LayoutPart.Margin, null);
		}

		var editor = Editor(first, second, bound);
		Assert.All(editor.Boxes, box => Assert.Equal("", box.Text));
		var refused = 0;
		editor.Refused += _ => refused++;
		editor.Boxes[1].Text = "30";
		Enter(editor.Boxes[1]);
		Assert.Equal(("1,30,3,4", "5,30,5,5", "{Binding Gap}", 0), (first.Margin, second.Margin, bound.Margin, refused));

		editor = Editor(first, second);
		editor.Refused += _ => refused++;
		editor.Boxes[0].Text = "wide";
		Enter(editor.Boxes[0]);
		Assert.Equal(("1,30,3,4", "5,30,5,5", 1), (first.Margin, second.Margin, refused));
	}

	sealed class Button
	{
		[LayoutPart(LayoutPart.Width), LengthText] public string Width { get; set; } = "112.5";
		[LayoutPart(LayoutPart.Height), LengthText] public string Height { get; set; } = "1024";
		[LayoutPart(LayoutPart.Margin)] public string Margin { get; set; } = "12.5,100,-8,120";
		[LayoutPart(LayoutPart.Padding, WholeNumbers = true)] public string Padding { get; set; } = "3, 3, 3, 3";
		[LayoutPart(LayoutPart.Size)] public string Size { get; set; } = "1024, 768";
	}

	sealed class NoWindow : PresentationSource
	{
		public override Visual RootVisual { get; set; } = null!;
		public override bool IsDisposed => false;
		protected override CompositionTarget GetCompositionTargetCore() => null!;
	}

	static void Enter(UIElement box)
		=> box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, new NoWindow(), 0, Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });

	static void Click(ToggleButton button)
	{
		button.IsChecked = button.IsChecked != true;
		button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
	}

	[UIFact]
	public void A_margin_shows_its_whole_value_and_unfolds_around_a_diagram()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by BoxValueEditorTests in a fresh process.");
		var button = new Button();
		var layout = LayoutCategoryEditor.TryCreate(new PropertyGrid { SelectedObject = button }.Properties.OfType<PropertyItem>().ToArray())!;
		// The pad at its first width with a scroll bar: 120 for the names, 16 for the marks.
		var pad = new Border { Child = layout, Width = 243, Background = Brushes.White };
		foreach (var (name, color) in new[] { ("Foreground", Colors.Black), ("ControlBackground", Colors.WhiteSmoke), ("Border", Colors.Silver), ("MutedForeground", Colors.Gray) })
			pad.Resources.Add(name, new SolidColorBrush(color));
		foreach (var line in layout.Children.OfType<Grid>()) line.ColumnDefinitions[0].Width = new GridLength(120);
		void Arrange()
		{
			// The second time with the place that the first one gave to what is unfolded.
			for (var i = 0; i < 2; i++) {
				pad.Measure(new Size(243, double.PositiveInfinity));
				pad.Arrange(new Rect(pad.DesiredSize));
				pad.UpdateLayout();
			}
		}
		Arrange();

		Assert.All(layout.Children.OfType<Grid>(), line => Assert.Equal(24, line.ActualHeight));
		var margin = layout.Children.OfType<Grid>().SelectMany(line => line.Children.OfType<BoxValueEditor>()).First(editor => editor.Text.Text.StartsWith("12.5"));
		Assert.Equal("12.5,100,-8,120", margin.Text.Text);
		Assert.True(layout.Boxes(LayoutPart.Width)[0].ActualWidth > 48);
		Assert.True(layout.Boxes(LayoutPart.Height)[0].ActualWidth > 48);

		Click(margin.Toggle);
		Arrange();
		Assert.Equal(new[] { "12.5", "100", "-8", "120" }, margin.Boxes.Select(box => box.Text));
		var places = margin.Boxes.Select(box => box.TransformToAncestor(pad).TransformBounds(new Rect(box.RenderSize))).ToArray();
		Assert.All(places, box => Assert.True(box.Width >= 48 && box.Left >= 16 && box.Right <= 243, box.ToString()));
		var middle = margin.Preview.TransformToAncestor(pad).TransformBounds(new Rect(margin.Preview.RenderSize));
		Assert.True(places[0].Right <= middle.Left && places[2].Left >= middle.Right && places[1].Bottom <= middle.Top && places[3].Top >= middle.Bottom);

		// Text and boxes follow each other while the user types; Enter writes.
		margin.Boxes[1].Text = "4";
		Assert.Equal(("12.5,4,-8,120", "12.5,100,-8,120"), (margin.Text.Text, button.Margin));
		Enter(margin.Boxes[1]);
		Assert.Equal("12.5,4,-8,120", button.Margin);
		margin.Text.Text = "8,2";
		Assert.Equal(new[] { "8", "2", "8", "2" }, margin.Boxes.Select(box => box.Text));
		Enter(margin.Text);
		Assert.Equal("8,2", button.Margin);

		var padding = layout.Boxes(LayoutPart.Padding);
		padding[3].Text = "7";
		Enter(padding[3]);
		Assert.Equal("3, 3, 3, 7", button.Padding);
		var size = layout.Boxes(LayoutPart.Size);
		size[1].Text = "769";
		Enter(size[1]);
		Assert.Equal("1024, 769", button.Size);

		// What is no such value is refused and the committed one comes back.
		string committed = "1, 2, 3, 4", refused = "";
		var whole = new BoxValueEditor("Whole", LayoutPart.Padding, null, () => committed, text => committed = text, wholeNumbers: true);
		whole.Refused += text => refused = text;
		whole.Boxes[1].Text = "2.5";
		Enter(whole.Boxes[1]);
		Assert.Equal(("1, 2.5, 3, 4", "1, 2, 3, 4", "2"), (refused, committed, whole.Boxes[1].Text));
		whole.Text.Text = "8,x";
		Enter(whole.Text);
		Assert.Equal(("8,x", "1, 2, 3, 4", "1, 2, 3, 4"), (refused, committed, whole.Text.Text));

		// Several objects that differ: empty, and leaving it so writes nothing. A binding keeps its own text box.
		string? differs = null;
		var several = new BoxValueEditor("Several", LayoutPart.Margin, null, () => differs, text => differs = text);
		Enter(several.Boxes[0]);
		Assert.Equal((true, "", null), (several.ShowsBoxes, several.Text.Text, differs));
		Assert.False(new BoxValueEditor("Bound", LayoutPart.Margin, new TextBox(), () => "{Binding X}", _ => { }).ShowsBoxes);
	}

	sealed class Forms
	{
		[LayoutPart(LayoutPart.Size, WholeNumbers = true)] public string Size { get; set; } = "1024, 768";
		[LayoutPart(LayoutPart.Padding, WholeNumbers = true)] public string Padding { get; set; } = "3, 3, 3, 3";
	}

	/// <summary>The pad is 260 wide with a scroll bar. What does not fit has an ellipsis; no box cuts it so that it reads as another value.</summary>
	[UIFact]
	public void No_value_is_cut_in_a_narrow_pad()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by BoxValueEditorTests in a fresh process.");
		const double width = 260 - 17;
		var both = new StackPanel { Orientation = Orientation.Horizontal };
		foreach (var theme in new[] { "Light", "Dark" }) {
			var rows = new StackPanel { Width = width, Margin = new Thickness(0, 0, 17, 0) };
			var pad = new Border { Child = rows };
			pad.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/OpenDevelop;component/Themes/Theme.{theme}.xaml", UriKind.Relative) });
			pad.SetResourceReference(Border.BackgroundProperty, "ToolWindowBackground");
			pad.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Foreground");
			both.Children.Add(pad);

			var closed = Layout(new Button());
			foreach (var editor in Editors(closed)) Set(editor.Toggle, false);
			var open = Layout(new Button());
			foreach (var editor in Editors(open)) Set(editor.Toggle, true);
			var forms = Layout(new Forms());
			foreach (var editor in Editors(forms)) Set(editor.Toggle, true);
			var corners = new BoxValueEditor("CornerRadius", null, null, () => "12.5,0,24,100", _ => { });
			Set(corners.Toggle, true);
			var tracks = new GridTracksEditor("RowDefinitions", "row", new[] { "30", "1024.5", "Auto", "2.25*" }, new[] { 30, 1024.5, 17.96, 1033.25 }, _ => { });
			Set(tracks.Toggle, true);
			rows.Children.Add(closed);
			rows.Children.Add(open);
			rows.Children.Add(Row("CornerRadius", corners));
			rows.Children.Add(Row("RowDefinitions", tracks));
			rows.Children.Add(forms);
		}
		for (var i = 0; i < 3; i++) {
			both.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			both.Arrange(new Rect(both.DesiredSize));
			both.UpdateLayout();
		}
		Picture(both);
		var cut = All<TextBox>(both).Where(box => box.Text.Length > 0 && TextWidth(box) > box.ActualWidth - 4)
			// The box of a whole value has the ellipsis over it.
			.Where(box => (box.Parent as Grid)?.Children.OfType<TextBlock>().Any(text => text.Text == box.Text && text.TextTrimming == TextTrimming.CharacterEllipsis) != true)
			.Select(box => $"{box.Text}: {TextWidth(box):0.#} in {box.ActualWidth:0.#}").ToArray();
		Assert.Empty(cut);
		// Whole at this width, also beside two buttons.
		foreach (var text in All<TextBlock>(both).Where(text => text.Text == "1024, 768"))
			Assert.True(new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize } is var free && Measured(free) + 2 <= text.ActualWidth, text.ActualWidth.ToString());
		var cutUnits = All<ComboBox>(both).Select(box => box.ActualWidth).Where(own => own < 44).ToArray();
		Assert.Empty(cutUnits);

		static double Measured(TextBlock text)
		{
			text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			return text.DesiredSize.Width;
		}
		static LayoutCategoryEditor Layout(object component)
		{
			var layout = LayoutCategoryEditor.TryCreate(new PropertyGrid { SelectedObject = component }.Properties.OfType<PropertyItem>().ToArray())!;
			foreach (var line in layout.Children.OfType<Grid>()) line.ColumnDefinitions[0].Width = new GridLength(120);
			return layout;
		}
		static BoxValueEditor[] Editors(LayoutCategoryEditor layout) => layout.Children.OfType<Grid>().SelectMany(line => line.Children.OfType<BoxValueEditor>()).ToArray();
		static void Set(ToggleButton toggle, bool on) { if ((toggle.IsChecked == true) != on) Click(toggle); }
		// The columns of a row of the grid.
		static Grid Row(string name, FrameworkElement editor)
		{
			PropertyPadLook.FitCells(editor);
			var row = new Grid { MinHeight = 24, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(120) }, new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(16) } } };
			row.Children.Add(new TextBlock { Text = name, Margin = new Thickness(16, 4, 2, 0) });
			Grid.SetColumn(editor, 1);
			row.Children.Add(editor);
			return row;
		}
	}

	static double TextWidth(TextBox box)
	{
		var text = new TextBlock { Text = box.Text, FontFamily = box.FontFamily, FontSize = box.FontSize };
		text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		return text.DesiredSize.Width + box.Padding.Left + box.Padding.Right;
	}

	static System.Collections.Generic.IEnumerable<T> All<T>(DependencyObject parent) where T : DependencyObject
	{
		for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
			var child = VisualTreeHelper.GetChild(parent, i);
			if (child is UIElement { Visibility: not Visibility.Visible }) continue;
			if (child is T found) yield return found;
			foreach (var deeper in All<T>(child)) yield return deeper;
		}
	}

	/// <summary>For a look at it: a file named by OD_TEST_PICTURE.</summary>
	static void Picture(FrameworkElement element)
	{
		if (Environment.GetEnvironmentVariable("OD_TEST_PICTURE") is not { Length: > 0 } path) return;
		var bitmap = new RenderTargetBitmap((int)element.ActualWidth * 2, (int)element.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
		bitmap.Render(element);
		var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
		using var stream = File.Create(path);
		encoder.Save(stream);
	}
}
