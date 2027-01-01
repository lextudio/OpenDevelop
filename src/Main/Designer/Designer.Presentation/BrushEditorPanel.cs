using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using System.Windows.Data;
using System.Windows.Documents;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>The kinds of brush that a property can have.</summary>
[Flags]
public enum BrushKinds { NoBrush = 1, Solid = 2, Gradient = 4, Image = 8, Resource = 16, All = NoBrush | Solid | Gradient | Image | Resource }

/// <summary>
/// The brush editor, laid out like Visual Studio's: tabs for the kind of brush, a gradient slider with stops (click to add, drag
/// to move, drag down to remove), one color editor for the solid color or the selected stop, and what is needed less often below
/// a fold. It fits the width of the Properties pad; <see cref="BrushEditorDialog"/> shows the same. It changes only its model:
/// <see cref="Edited"/> tells when a change is complete, so a drag is one edit.
/// </summary>
public sealed class BrushEditorPanel : StackPanel
{
	const double FieldHeight = 132;
	const double SliderHeight = 18;
	const double CellHeight = 20;
	// With the margins of the area, the values stand in the column of the Properties pad's own values.
	const double LabelWidth = 97;
	// A pointer: a tip on the bar, and below it a field with the color of the stop.
	const double PointerWidth = 11, PointerHeight = 16;
	static readonly Geometry pointerShape = Geometry.Parse("M5.5,0.5 L10.5,5.5 V15.5 H0.5 V5.5 Z");
	static readonly Geometry sidePointerShape = Geometry.Parse("M0.5,5.5 L6.5,0.5 V10.5 Z");
	static readonly Geometry closedArrow = Geometry.Parse("M 5 0 L 9 4 L 5 8 Z"), openArrow = Geometry.Parse("M 3 2 L 11 2 L 7 6 Z");

	readonly BrushEditModel model;
	readonly bool colorOnly;
	readonly Color initialColor;
	readonly ToggleButton noBrushTab, solidTab, gradientTab, imageTab, resourcesTab;
	readonly ListBox resources = new() { MaxHeight = 200 };
	readonly ComboBox imageSource = new() { IsEditable = true };
	readonly ComboBox imageStretch = new();
	readonly StackPanel imagePanel = new();
	readonly FrameworkElement imageSourceRow;
	readonly StackPanel transformPanel = new();
	readonly Button transform = new(), relativeTransform = new();
	readonly ComboBox tileMode = new() { ItemsSource = BrushEditModel.TileModeValues };
	readonly ComboBox alignmentX = new() { ItemsSource = BrushEditModel.AlignmentXValues };
	readonly ComboBox alignmentY = new() { ItemsSource = BrushEditModel.AlignmentYValues };
	readonly TextBox viewport = new() { ToolTip = DesignerText.Get("Designer.Brush.TileSize.ToolTip", "x,y,width,height (blank = whole brush)") };
	readonly ComboBox viewportUnits = new() { ItemsSource = BrushEditModel.MappingModeValues };
	readonly TextBox viewbox = new() { ToolTip = DesignerText.Get("Designer.Brush.ImageRegion.ToolTip", "x,y,width,height (blank = whole image)") };
	readonly ComboBox viewboxUnits = new() { ItemsSource = BrushEditModel.MappingModeValues };
	bool showImage;
	bool showResources;
	// The page of the solid color is open for a named color or none, and nothing is chosen on it yet.
	bool showSolid;
	readonly ToggleButton linear = Choice(DesignerText.Get("Designer.Brush.Linear", "Linear")), radial = Choice(DesignerText.Get("Designer.Brush.Radial", "Radial"));
	readonly Border gradientBar = new() { Height = SliderHeight, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(6, 0, 6, 0) };
	readonly Canvas stopLayer = new() { Height = PointerHeight, Background = Brushes.Transparent, Margin = new Thickness(6, 0, 6, 0) };
	readonly TextBox offsetBox = new();
	readonly Rectangle svField = new();
	FrameworkElement field = null!;
	// Two rings, so that it shows on every color.
	readonly Grid svMarker = new() { Width = 12, Height = 12, Children = { new Ellipse { Stroke = Brushes.Black, StrokeThickness = 1 }, new Ellipse { Stroke = Brushes.White, StrokeThickness = 2, Margin = new Thickness(1) } } };
	readonly Path huePointer = new() { Data = sidePointerShape, StrokeThickness = 1, IsHitTestVisible = false };
	readonly TextBox red = new(), green = new(), blue = new(), alpha = new();
	readonly TextBox hueBox = new(), saturationBox = new(), brightnessBox = new();
	(string, string, string) displayedHsb;
	readonly TextBox hex = new() { MinWidth = 74 };
	readonly Border initialChip = new() { Width = 26, Height = CellHeight, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
	readonly Border currentChip = new() { Width = 26, Height = CellHeight, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
	readonly TextBox opacity = new();
	readonly TextBox start = new(), end = new(), center = new(), origin = new(), radius = new();
	readonly ComboBox mapping = new() { ItemsSource = new[] { "RelativeToBoundingBox", "Absolute" } };
	readonly ComboBox spread = new() { ItemsSource = new[] { "Pad", "Reflect", "Repeat" } };
	readonly FrameworkElement gradientPanel, colorPanel, advancedPanel;
	readonly Grid linearRows, radialRows;
	FrameworkElement hsbRow = null!;
	double currentHue;
	static bool advancedOpen;
	bool syncing;
	int draggedStop = -1;
	// Where the pointer took the stop, from its middle, and where it was then. A click alone moves nothing.
	double grabbed, pressedAt;
	bool dragging;
	string settled;

	readonly ToggleButton eyedropperToggle = new() { Content = DesignerText.Get("Designer.Brush.Pick", "Pick"), Margin = new Thickness(6, 0, 6, 0), Padding = new Thickness(4, 0, 4, 0), ToolTip = DesignerText.Get("Designer.Brush.PickColor", "Pick a color from the design") };
	readonly Image eyedropperFrame = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Cross, Margin = new Thickness(0, 4, 0, 0) };
	BitmapSource? designFrame;

	/// <summary>The design frame the eyedropper samples; without one there is no eyedropper.</summary>
	public BitmapSource? DesignFrame
	{
		get => designFrame;
		set {
			designFrame = value;
			eyedropperFrame.Source = value;
			Refresh();
		}
	}

	/// <param name="kinds">The tabs to offer; a designer whose framework has only colors offers <see cref="BrushKinds.Solid"/>,
	/// and one kind alone needs no tabs.</param>
	public BrushEditorPanel(BrushEditModel model, BrushKinds kinds = BrushKinds.All)
	{
		this.model = model;
		// A color has no transparency beside its alpha, and nothing to transform.
		colorOnly = (kinds & ~(model.NamedColors.Count > 0 ? BrushKinds.Solid | BrushKinds.Resource : BrushKinds.Solid)) == 0;
		initialColor = model.SelectedColor;
		currentHue = ToHsv(initialColor).Hue;
		settled = model.Text;

		noBrushTab = Tab(DesignerText.Get("Designer.Brush.NoBrush", "No brush"), new Path { Data = Geometry.Parse("M0,0 H14 V10 H0 Z M0,10 L14,0") });
		solidTab = Tab(DesignerText.Get("Designer.Brush.SolidColor", "Solid color"), new Path { Data = Geometry.Parse("M0,0 H14 V10 H0 Z M3,3 H11 V7 H3 Z"), StrokeThickness = 1.5 });
		gradientTab = Tab(DesignerText.Get("Designer.Brush.Gradient", "Gradient"), new Rectangle { Width = 14, Height = 10, Fill = new LinearGradientBrush(Colors.Black, Colors.White, 0) });
		imageTab = Tab(DesignerText.Get("Designer.Brush.Image", "Image"), new Path { Data = Geometry.Parse("M0,0 H14 V10 H0 Z M1,9 L5,4 L8,7 L10,5 L13,9 M10,2.5 H11") });
		resourcesTab = Tab(DesignerText.Get("Designer.Brush.Resources", "Resources"), new Path { Data = Geometry.Parse("M3,0 H14 V7 H3 Z M3,3 H0 V10 H11 V7") });
		var tabs = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, 0, 4) };
		foreach (var (tab, kind) in new[] { (noBrushTab, BrushKinds.NoBrush), (solidTab, BrushKinds.Solid), (gradientTab, BrushKinds.Gradient), (imageTab, BrushKinds.Image), (resourcesTab, BrushKinds.Resource) })
			if (kinds.HasFlag(kind)) tabs.Children.Add(tab);
		if (tabs.Children.Count < 2) tabs.Visibility = Visibility.Collapsed;
		imageSourceRow = Row(DesignerText.Get("Designer.Brush.ImageSource", "Image source"), imageSource);
		imagePanel.Children.Add(imageSourceRow);
		foreach (var (label, control, note) in new (string, FrameworkElement, string?)[] { (DesignerText.Menu("Stretch"), imageStretch, null), (DesignerText.Get("Designer.Brush.TileMode", "Tile mode"), tileMode, null),
			(DesignerText.Menu("Horizontal Alignment"), alignmentX, null), (DesignerText.Menu("Vertical Alignment"), alignmentY, null),
			(DesignerText.Get("Designer.Brush.TileSize", "Tile size"), viewport, "Viewport"), ("ViewportUnits", viewportUnits, null), (DesignerText.Get("Designer.Brush.ImageRegion", "Image region"), viewbox, "Viewbox"), ("ViewboxUnits", viewboxUnits, null) })
			imagePanel.Children.Add(Row(label, control, note));
		void TileCombo(ComboBox box, string name) => box.SelectionChanged += (_, _) => { if (!syncing && box.SelectedItem is string chosen) Change(() => model.SetTileSetting(name, chosen)); };
		void TileText(TextBox box, string name) => box.LostKeyboardFocus += (_, _) => { if (!syncing) Change(() => model.SetTileSetting(name, box.Text)); };
		TileCombo(tileMode, "TileMode"); TileCombo(alignmentX, "AlignmentX"); TileCombo(alignmentY, "AlignmentY");
		TileCombo(viewportUnits, "ViewportUnits"); TileCombo(viewboxUnits, "ViewboxUnits");
		TileText(viewport, "Viewport"); TileText(viewbox, "Viewbox");
		imageSource.ItemsSource = model.ImageSources;
		imageStretch.ItemsSource = BrushEditModel.StretchValues;
		Click(imageTab, () => { showImage = true; showResources = false; showSolid = false; Refresh(); });
		imageSource.SelectionChanged += (_, _) => { if (!syncing && imageSource.SelectedItem is string picked) Change(() => model.SetImage(picked)); };
		imageSource.LostKeyboardFocus += (_, _) => { if (!syncing && !string.IsNullOrWhiteSpace(imageSource.Text) && imageSource.Text != model.ImageSource) Change(() => model.SetImage(imageSource.Text)); };
		imageStretch.SelectionChanged += (_, _) => { if (!syncing && imageStretch.SelectedItem is string stretch) Change(() => model.SetStretch(stretch)); };
		showImage = model.Kind == BrushEditModel.ImageKind || model.IsContentTileBrush;
		Click(resourcesTab, () => { showResources = true; showImage = false; showSolid = false; Refresh(); });
		if (model.NamedColors.Count > 0) resources.ItemTemplate = NamedColorTemplate(model.NamedColors);
		resources.ItemsSource = model.ResourceEntries;
		resources.SelectionChanged += (_, _) => { if (!syncing && resources.SelectedItem is string entry) Change(() => model.SelectResourceEntry(entry)); };
		Click(noBrushTab, () => { showResources = false; showImage = false; showSolid = false; Change(() => model.SetKind(BrushEditModel.NullKind)); });
		Click(solidTab, () => {
			showResources = false;
			showImage = false;
			// Where colors have names, the present color as one of the user's own would only be another name for it.
			showSolid = model.NamedColors.Count > 0 && model.Kind is BrushEditModel.NullKind or BrushEditModel.ResourceKind;
			if (showSolid) Refresh();
			else Change(() => model.SetKind(BrushEditModel.SolidKind));
		});
		Click(gradientTab, () => { showResources = false; showImage = false; showSolid = false; Change(() => model.SetKind(model.Kind == BrushEditModel.RadialKind ? BrushEditModel.RadialKind : BrushEditModel.LinearKind)); });
		showResources = model.Kind is BrushEditModel.ResourceKind or BrushEditModel.SystemKind or BrushEditModel.ColorResourceKind;

		gradientPanel = BuildGradientPanel();
		colorPanel = BuildColorPanel();
		(advancedPanel, linearRows, radialRows) = BuildAdvancedPanel();

		Children.Add(tabs);
		Children.Add(resources);
		Children.Add(imagePanel);
		Children.Add(gradientPanel);
		Children.Add(colorPanel);
		Children.Add(eyedropperFrame);
		eyedropperToggle.Click += (_, _) => Refresh();
		eyedropperFrame.MouseLeftButtonDown += (_, e) => {
			if (DesignFrame == null || eyedropperFrame.ActualWidth <= 0 || eyedropperFrame.ActualHeight <= 0)
				return;
			var point = e.GetPosition(eyedropperFrame);
			if (BrushEyedropper.Sample(DesignFrame, point.X / eyedropperFrame.ActualWidth, point.Y / eyedropperFrame.ActualHeight) is { } picked)
				Change(() => SetColor(picked, true));
			e.Handled = true;
		};
		foreach (var (label, open, which) in new[] { (DesignerText.Get("Designer.Brush.Transform", "Transform"), transform, "Transform"), (DesignerText.Get("Designer.Brush.RelativeTransform", "Relative transform"), relativeTransform, "RelativeTransform") }) {
			open.Click += (_, _) => EditTransform(which);
			transformPanel.Children.Add(Row(label, open));
		}
		Children.Add(advancedPanel);
		Children.Add(transformPanel);
		foreach (var cell in new Control[] { imageSource, imageStretch, tileMode, alignmentX, alignmentY, viewport, viewportUnits, viewbox, viewboxUnits, offsetBox, red, green, blue, alpha, hueBox, saturationBox, brightnessBox,
			hex, opacity, start, end, center, origin, radius, mapping, spread, transform, relativeTransform, linear, radial, eyedropperToggle }) FitCell(cell);
		KeyDown += (_, e) => {
			if (e.Key != Key.Escape || e.OriginalSource is not TextBox box) return;
			var typed = box.Text;
			Refresh();
			// With nothing to take back, the key is for the dialog.
			if (box.Text == typed) return;
			box.SelectAll();
			e.Handled = true;
		};
		Refresh();
	}

	static void FitCell(Control cell)
	{
		(cell.Height, cell.MinHeight, cell.VerticalContentAlignment) = (CellHeight, 0, VerticalAlignment.Center);
		if (cell is not ComboBox && cell.Padding == default) cell.Padding = new Thickness(2, 0, 2, 0);
		cell.SetResourceReference(Control.BorderBrushProperty, "Border");
		cell.SetResourceReference(Control.BackgroundProperty, "ControlBackground");
		cell.SetResourceReference(Control.ForegroundProperty, "Foreground");
	}

	/// <summary>A change of the model is complete: a click, a typed value, the end of a drag.</summary>
	public event EventHandler? Edited;

	public BrushEditModel Model => model;

	/// <summary>Changes the brush by the steps of <see cref="BrushEditing.ApplyScript"/>, as one edit.</summary>
	public void ApplyScript(string script) => Change(() => BrushEditing.ApplyScript(model, script));

	static DataTemplate NamedColorTemplate(IReadOnlyList<NamedBrushColor> colors)
	{
		var chip = new FrameworkElementFactory(typeof(Border));
		chip.SetValue(WidthProperty, 24.0);
		chip.SetValue(MarginProperty, new Thickness(0, 1, 6, 1));
		chip.SetValue(Border.BorderBrushProperty, Brushes.Gray);
		chip.SetValue(Border.BorderThicknessProperty, new Thickness(1));
		chip.SetBinding(Border.BackgroundProperty, new Binding { Converter = new NameToBrush(colors.ToDictionary(color => color.Name, color => color.Color)) });
		var name = new FrameworkElementFactory(typeof(TextBlock));
		name.SetBinding(TextBlock.TextProperty, new Binding());
		var row = new FrameworkElementFactory(typeof(StackPanel));
		row.SetValue(OrientationProperty, Orientation.Horizontal);
		row.AppendChild(chip);
		row.AppendChild(name);
		return new DataTemplate { VisualTree = row };
	}

	sealed class NameToBrush(IReadOnlyDictionary<string, Color> colors) : IValueConverter
	{
		public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
			=> value is string name && colors.TryGetValue(name, out var color) ? new SolidColorBrush(color) : null;
		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
	}

	static void Click(ToggleButton tab, Action action) => tab.Click += (_, _) => action();

	static ToggleButton Tab(string name, Shape glyph)
	{
		LikeText(glyph, Shape.StrokeProperty);
		glyph.HorizontalAlignment = HorizontalAlignment.Center;
		glyph.SnapsToDevicePixels = true;
		return new ToggleButton { Content = glyph, ToolTip = name, Padding = new Thickness(0, 3, 0, 3) };
	}

	/// <summary>Glyphs follow the theme like text.</summary>
	static void LikeText(Shape glyph, DependencyProperty brush)
		=> glyph.SetBinding(brush, new Binding { RelativeSource = new RelativeSource(RelativeSourceMode.Self), Path = new PropertyPath(TextElement.ForegroundProperty) });

	static ToggleButton Choice(string text) => new() { Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center }, ToolTip = text };

	static Button GlyphButton(string toolTip, string shape, Action action)
	{
		var glyph = new Path { Data = Geometry.Parse(shape), StrokeThickness = 1.2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
		LikeText(glyph, Shape.StrokeProperty);
		var button = new Button { Content = glyph, Width = 24, ToolTip = toolTip };
		button.Click += (_, _) => action();
		FitCell(button);
		return button;
	}

	FrameworkElement BuildGradientPanel()
	{
		Click(linear, () => Change(() => model.SetKind(BrushEditModel.LinearKind)));
		Click(radial, () => Change(() => model.SetKind(BrushEditModel.RadialKind)));
		var steps = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0), Children = {
			GlyphButton(DesignerText.Get("Designer.Brush.ReverseStops", "Reverse the gradient stops"), "M1,3 H12 M9.5,0.5 L12,3 L9.5,5.5 M12,8 H1 M3.5,5.5 L1,8 L3.5,10.5", () => Change(model.Reverse)),
			GlyphButton(DesignerText.Get("Designer.Brush.PreviousStop", "Select the previous gradient stop"), "M5,0.5 L0.5,5 L5,9.5", () => Change(() => model.SelectPreviousStop())),
			GlyphButton(DesignerText.Get("Designer.Brush.NextStop", "Select the next gradient stop"), "M0.5,0.5 L5,5 L0.5,9.5", () => Change(() => model.SelectNextStop()))
		} };
		DockPanel.SetDock(steps, Dock.Right);
		var kinds = new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { steps, new UniformGrid { Rows = 1, Children = { linear, radial } } } };

		// Clicking the bar adds a stop there; the pointers below it move or, dragged down off the
		// slider, remove a stop.
		gradientBar.MouseLeftButtonDown += (_, e) => Change(() => model.AddStop(e.GetPosition(gradientBar).X / Math.Max(1, gradientBar.ActualWidth)));
		gradientBar.SizeChanged += (_, _) => LayoutStops();
		stopLayer.MouseMove += (_, e) => {
			if (draggedStop < 0 || e.LeftButton != MouseButtonState.Pressed)
				return;
			var x = e.GetPosition(gradientBar).X;
			if (!dragging && Math.Abs(x - pressedAt) < 2)
				return;
			dragging = true;
			Drag(() => model.SetStopOffset(draggedStop, (x - grabbed) / Math.Max(1, gradientBar.ActualWidth)));
			draggedStop = model.SelectedStop;
		};
		stopLayer.MouseLeftButtonUp += (_, e) => {
			if (draggedStop >= 0 && e.GetPosition(stopLayer).Y > stopLayer.ActualHeight + 20)
				Change(() => model.RemoveStop(draggedStop));
			draggedStop = -1;
			dragging = false;
			stopLayer.ReleaseMouseCapture();
			Settle();
		};

		offsetBox.LostFocus += (_, _) => CommitOffset();
		offsetBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitOffset(); };
		var offsetRow = Row(DesignerText.Get("Designer.Brush.StopOffset", "Stop offset"), offsetBox);

		var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
		panel.Children.Add(kinds);
		panel.Children.Add(gradientBar);
		panel.Children.Add(stopLayer);
		panel.Children.Add(offsetRow);
		return panel;
	}

	FrameworkElement BuildColorPanel()
	{
		// Saturation runs left to right over the pure hue, value top to bottom.
		var white = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0);
		var black = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90);
		var picker = new Grid { Height = FieldHeight, Cursor = Cursors.Cross };
		picker.Children.Add(svField);
		picker.Children.Add(new Rectangle { Fill = white, IsHitTestVisible = false });
		picker.Children.Add(new Rectangle { Fill = black, IsHitTestVisible = false });
		var markerCanvas = new Canvas { IsHitTestVisible = false };
		markerCanvas.Children.Add(svMarker);
		picker.Children.Add(markerCanvas);
		void PickSv(Point point) => Drag(() => {
			var a = model.SelectedColor.A;
			var saturation = Math.Max(0, Math.Min(1, point.X / Math.Max(1, picker.ActualWidth)));
			var value = Math.Max(0, Math.Min(1, 1 - point.Y / FieldHeight));
			SetColor(FromHsv(currentHue, saturation, value, a), true);
		});
		picker.MouseLeftButtonDown += (_, e) => { picker.CaptureMouse(); PickSv(e.GetPosition(picker)); };
		picker.MouseMove += (_, e) => { if (picker.IsMouseCaptured) PickSv(e.GetPosition(picker)); };
		picker.MouseLeftButtonUp += (_, _) => { picker.ReleaseMouseCapture(); Settle(); };
		picker.SizeChanged += (_, _) => PlaceMarker();
		field = picker;

		var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0) };
		for (var i = 0; i <= 6; i++)
			rainbow.GradientStops.Add(new GradientStop(FromHsv(i * 60, 1, 1, 255), i / 6.0));
		LikeText(huePointer, Shape.FillProperty);
		var hue = new Grid { Width = 24, Height = FieldHeight, Background = Brushes.Transparent, Margin = new Thickness(6, 0, 0, 0), Children = {
			new Rectangle { Fill = rainbow, Width = 14, HorizontalAlignment = HorizontalAlignment.Left },
			new Canvas { IsHitTestVisible = false, Children = { huePointer } }
		} };
		Canvas.SetLeft(huePointer, 15);
		void PickHue(double y) => Drag(() => {
			var (_, saturation, value) = ToHsv(model.SelectedColor);
			currentHue = Math.Max(0, Math.Min(1, 1 - y / FieldHeight)) * 360;
			SetColor(FromHsv(currentHue, saturation, value, model.SelectedColor.A), false);
		});
		hue.MouseLeftButtonDown += (_, e) => { hue.CaptureMouse(); PickHue(e.GetPosition(hue).Y); };
		hue.MouseMove += (_, e) => { if (hue.IsMouseCaptured) PickHue(e.GetPosition(hue).Y); };
		hue.MouseLeftButtonUp += (_, _) => { hue.ReleaseMouseCapture(); Settle(); };

		foreach (var box in new[] { red, green, blue, alpha, hex }) {
			box.LostFocus += (_, _) => CommitColorText(box, false);
			box.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitColorText(box, true); };
		}
		var channels = new StackPanel { Width = 54, Margin = new Thickness(4, 0, 0, 0) };
		foreach (var (label, box) in new[] { ("R", red), ("G", green), ("B", blue), ("A", alpha) }) {
			var line = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
			line.Children.Add(new TextBlock { Text = label, Width = 13, VerticalAlignment = VerticalAlignment.Center });
			line.Children.Add(box);
			channels.Children.Add(line);
		}
		// Hue in degrees, saturation and brightness in percent - the HSB view of the same color.
		foreach (var box in new[] { hueBox, saturationBox, brightnessBox }) {
			box.LostFocus += (_, _) => CommitHsbText();
			box.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitHsbText(); };
		}
		var hsb = new UniformGrid { Rows = 1, Height = CellHeight + 4 };
		foreach (var (label, box) in new[] { ("H", hueBox), ("S", saturationBox), ("B", brightnessBox) }) {
			var letter = new TextBlock { Text = label, Width = 18, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
			hsb.Children.Add(new DockPanel { Children = { letter, box } });
		}
		var chips = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
		DockPanel.SetDock(hex, Dock.Right);
		hex.VerticalAlignment = VerticalAlignment.Top;
		chips.Children.Add(hex);
		// Where the text of the button does not fit beside the chips, the button goes below them.
		currentChip.Margin = initialChip.Margin = new Thickness(0, 0, 0, 2);
		chips.Children.Add(new WrapPanel { Children = { currentChip, initialChip, eyedropperToggle } });
		currentChip.ToolTip = DesignerText.Get("Designer.Brush.CurrentColor", "Current color");
		initialChip.Background = new SolidColorBrush(initialColor);
		initialChip.ToolTip = DesignerText.Get("Designer.Brush.InitialColor", "Restore the initial color");
		initialChip.MouseLeftButtonDown += (_, _) => Change(() => SetColor(initialColor, false));

		var top = new DockPanel();
		DockPanel.SetDock(channels, Dock.Right);
		DockPanel.SetDock(hue, Dock.Right);
		top.Children.Add(channels);
		top.Children.Add(hue);
		top.Children.Add(picker);
		var panel = new StackPanel();
		panel.Children.Add(top);
		panel.Children.Add(chips);
		hsbRow = hsb;
		return panel;
	}

	(FrameworkElement, Grid, Grid) BuildAdvancedPanel()
	{
		void Bind(TextBox box, Action<string> apply)
		{
			void Commit()
			{
				if (syncing)
					return;
				try {
					Change(() => apply(box.Text));
				} catch (FormatException) {
					Refresh();
				}
			}
			box.LostFocus += (_, _) => Commit();
			box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
		}
		static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
		static (double, double) Pair(string text)
		{
			var parts = text.Split(',');
			return parts.Length == 2 ? (Number(parts[0]), Number(parts[1])) : throw new FormatException();
		}
		Bind(opacity, text => model.Opacity = Math.Max(0, Math.Min(1, Number(text))));
		Bind(start, text => (model.StartX, model.StartY) = Pair(text));
		Bind(end, text => (model.EndX, model.EndY) = Pair(text));
		Bind(center, text => (model.CenterX, model.CenterY) = Pair(text));
		Bind(origin, text => (model.OriginX, model.OriginY) = Pair(text));
		Bind(radius, text => (model.RadiusX, model.RadiusY) = Pair(text));
		mapping.SelectionChanged += (_, _) => { if (!syncing && mapping.SelectedItem is string value) Change(() => model.MappingMode = value); };
		spread.SelectionChanged += (_, _) => { if (!syncing && spread.SelectedItem is string value) Change(() => model.SpreadMethod = value); };

		var linearGrid = Rows(("StartPoint", start), ("EndPoint", end), ("MappingMode", mapping), ("SpreadMethod", spread));
		var radialGrid = Rows(("Center", center), ("GradientOrigin", origin), ("RadiusX, RadiusY", radius), ("MappingMode", mapping), ("SpreadMethod", spread));
		// One mapping/spread pair is shared, so it lives in whichever grid is shown.
		var panel = new StackPanel();
		panel.Children.Add(hsbRow);
		if (!colorOnly) panel.Children.Add(Row(DesignerText.Get("Designer.Brush.Opacity", "Opacity"), opacity));
		panel.Children.Add(linearGrid);
		panel.Children.Add(radialGrid);
		var arrow = new Path { Width = 14, Height = 8, VerticalAlignment = VerticalAlignment.Center };
		LikeText(arrow, Shape.FillProperty);
		var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
		var header = new FrameworkElementFactory(typeof(Border));
		header.SetValue(Border.BackgroundProperty, Brushes.Transparent);
		header.AppendChild(presenter);
		var fold = new ToggleButton {
			Template = new ControlTemplate(typeof(ToggleButton)) { VisualTree = header }, Height = CellHeight, Margin = new Thickness(-6, 4, 0, 0), IsChecked = advancedOpen,
			Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { arrow, new TextBlock { Text = DesignerText.Get("Designer.Brush.Advanced", "Advanced"), Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } } }
		};
		fold.SetResourceReference(Control.ForegroundProperty, "Foreground");
		void Show()
		{
			arrow.Data = advancedOpen ? openArrow : closedArrow;
			panel.Visibility = advancedOpen ? Visibility.Visible : Visibility.Collapsed;
		}
		fold.Checked += (_, _) => { advancedOpen = true; Show(); };
		fold.Unchecked += (_, _) => { advancedOpen = false; Show(); };
		Show();
		return (new StackPanel { Children = { fold, panel } }, linearGrid, radialGrid);
	}

	static Grid Rows(params (string Label, FrameworkElement Editor)[] rows)
	{
		var grid = new Grid { Tag = rows };
		grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
		grid.ColumnDefinitions.Add(new ColumnDefinition());
		for (var i = 0; i < rows.Length; i++) {
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = CellHeight + 4 });
			var label = new TextBlock { Text = rows[i].Label, ToolTip = rows[i].Label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 4, 0) };
			Grid.SetRow(label, i);
			grid.Children.Add(label);
		}
		return grid;
	}

	static FrameworkElement Row(string label, FrameworkElement editor, string? propertyName = null)
	{
		var grid = Rows((label, editor));
		if (propertyName != null) ((TextBlock)grid.Children[0]).ToolTip = label + " (" + propertyName + ")";
		Populate(grid);
		return grid;
	}

	/// <summary>Moves the shared editors into the grid being shown (a WPF element has one parent).</summary>
	static void Populate(Grid grid)
	{
		var rows = ((string Label, FrameworkElement Editor)[])grid.Tag;
		for (var i = 0; i < rows.Length; i++) {
			var editor = rows[i].Editor;
			if (editor.Parent == grid)
				continue;
			(editor.Parent as Panel)?.Children.Remove(editor);
			editor.VerticalAlignment = VerticalAlignment.Center;
			Grid.SetRow(editor, i);
			Grid.SetColumn(editor, 1);
			grid.Children.Add(editor);
		}
	}

	void CommitOffset()
	{
		if (syncing || model.SelectedStop < 0)
			return;
		if (double.TryParse(offsetBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var offset))
			Change(() => model.SetStopOffset(model.SelectedStop, offset));
		else
			Refresh();
	}

	/// <summary>A named color, or none, stays what it is as long as the user leaves its color alone.</summary>
	/// <param name="chosen">The user points at this very color, which chooses it where there was none.</param>
	void SetColor(Color color, bool chosen)
	{
		if (color != model.SelectedColor || chosen && model.Kind == BrushEditModel.NullKind)
			model.SelectedColor = color;
	}

	void CommitColorText(TextBox box, bool chosen)
	{
		if (syncing)
			return;
		var color = model.SelectedColor;
		if (box == hex) {
			if (BrushEditModel.TryParseColor(hex.Text, out var parsed))
				color = parsed;
		} else if (byte.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var channel)) {
			color = box == red ? Color.FromArgb(color.A, channel, color.G, color.B)
				: box == green ? Color.FromArgb(color.A, color.R, channel, color.B)
				: box == blue ? Color.FromArgb(color.A, color.R, color.G, channel)
				: Color.FromArgb(channel, color.R, color.G, color.B);
		}
		var hsv = ToHsv(color);
		if (hsv.Saturation > 0)
			currentHue = hsv.Hue;
		Change(() => SetColor(color, chosen));
	}

	void CommitHsbText()
	{
		// HSB text is rounded for display, so re-applying unedited text would move the color (a
		// near-black red rounds to black): only a real edit commits.
		if (syncing || !IsHsbEdit((hueBox.Text, saturationBox.Text, brightnessBox.Text), displayedHsb)
			|| !TryParseHsb(hueBox.Text, saturationBox.Text, brightnessBox.Text, out var h, out var s, out var b))
			return;
		currentHue = h;
		Change(() => SetColor(FromHsv(h, s, b, model.SelectedColor.A), false));
	}

	/// <summary>Whether the HSB boxes differ from what the editor last displayed.</summary>
	public static bool IsHsbEdit((string Hue, string Saturation, string Brightness) current, (string, string, string) displayed)
		=> current != displayed;

	/// <summary>Parses HSB text: hue in degrees (0-360), saturation and brightness in percent
	/// (0-100), returned as 0-1 fractions. False for anything out of range or not a number.</summary>
	public static bool TryParseHsb(string hue, string saturation, string brightness, out double h, out double s, out double b)
	{
		h = s = b = 0;
		if (!double.TryParse(hue, NumberStyles.Float, CultureInfo.InvariantCulture, out h) || !(h >= 0 && h <= 360)
			|| !double.TryParse(saturation, NumberStyles.Float, CultureInfo.InvariantCulture, out var sp) || !(sp >= 0 && sp <= 100)
			|| !double.TryParse(brightness, NumberStyles.Float, CultureInfo.InvariantCulture, out var bp) || !(bp >= 0 && bp <= 100))
			return false;
		h %= 360;
		(s, b) = (sp / 100, bp / 100);
		return true;
	}

	void Change(Action action)
	{
		Drag(action);
		Settle();
	}

	/// <summary>A step on the way: more of them follow before the change is complete.</summary>
	void Drag(Action action)
	{
		action();
		Refresh();
	}

	void Settle()
	{
		var text = model.Text;
		if (text == settled) return;
		settled = text;
		Edited?.Invoke(this, EventArgs.Empty);
	}

	void PlaceMarker()
	{
		var (_, s, v) = ToHsv(model.SelectedColor);
		Canvas.SetLeft(svMarker, s * field.ActualWidth - svMarker.Width / 2);
		Canvas.SetTop(svMarker, (1 - v) * FieldHeight - svMarker.Height / 2);
		Canvas.SetTop(huePointer, (1 - currentHue / 360) * FieldHeight - 5.5);
	}

	/// <summary>Opens the transform editor over the brush's <c>Transform</c> or <c>RelativeTransform</c> and keeps an accepted, changed list.</summary>
	void EditTransform(string which)
	{
		var transformModel = new TransformEditModel(which == "Transform" ? model.Transform : model.RelativeTransform);
		if (new TransformEditorDialog(transformModel, which) { Owner = DialogOwner.ActiveOr(Window.GetWindow(this)) }.ShowDialog() == true && transformModel.IsChanged)
			Change(() => model.SetTransform(which, transformModel.ToOps()));
	}

	static string DescribeTransforms(IReadOnlyList<DesignerTransformOp> ops)
		=> ops.Count == 0 ? ResourceReferenceEntries.NoneEntry : string.Join(", ", ops.Select(TransformEditModel.Describe));

	void Refresh()
	{
		syncing = true;
		try {
			noBrushTab.IsChecked = !showResources && !showImage && !showSolid && model.Kind == BrushEditModel.NullKind;
			solidTab.IsChecked = !showResources && !showImage && (showSolid || model.Kind == BrushEditModel.SolidKind);
			gradientTab.IsChecked = !showResources && !showImage && model.IsGradient;
			resourcesTab.IsChecked = showResources;
			imageTab.IsChecked = showImage;
			imagePanel.Visibility = showImage ? Visibility.Visible : Visibility.Collapsed;
			imageSource.Text = model.Kind == BrushEditModel.ImageKind ? model.ImageSource : "";
			imageStretch.SelectedItem = model.Kind == BrushEditModel.ImageKind || model.IsContentTileBrush ? (model.Stretch.Length == 0 ? "Fill" : model.Stretch) : null;
			var isImage = model.Kind == BrushEditModel.ImageKind || model.IsContentTileBrush;
			imageSourceRow.Visibility = model.IsContentTileBrush ? Visibility.Collapsed : Visibility.Visible;
			imageTab.ToolTip = DesignerText.BrushKind(model.Kind, DesignerText.Get("Designer.Brush.Image", "Image"));
			tileMode.SelectedItem = isImage ? (model.TileMode.Length == 0 ? "None" : model.TileMode) : null;
			alignmentX.SelectedItem = isImage ? (model.AlignmentX.Length == 0 ? "Center" : model.AlignmentX) : null;
			alignmentY.SelectedItem = isImage ? (model.AlignmentY.Length == 0 ? "Center" : model.AlignmentY) : null;
			viewportUnits.SelectedItem = isImage ? (model.ViewportUnits.Length == 0 ? "RelativeToBoundingBox" : model.ViewportUnits) : null;
			viewboxUnits.SelectedItem = isImage ? (model.ViewboxUnits.Length == 0 ? "RelativeToBoundingBox" : model.ViewboxUnits) : null;
			viewport.Text = isImage ? model.Viewport : "";
			viewbox.Text = isImage ? model.Viewbox : "";
			resources.Visibility = showResources ? Visibility.Visible : Visibility.Collapsed;
			resources.SelectedItem = model.SelectedResourceEntry;
			gradientPanel.Visibility = !showResources && !showImage && model.IsGradient ? Visibility.Visible : Visibility.Collapsed;
			colorPanel.Visibility = showResources || showImage || !showSolid && model.Kind is BrushEditModel.NullKind or BrushEditModel.ResourceKind or BrushEditModel.SystemKind or BrushEditModel.ImageKind or BrushEditModel.ColorResourceKind or BrushEditModel.DrawingKind or BrushEditModel.VisualKind ? Visibility.Collapsed : Visibility.Visible;
			// The eyedropper sets the color the color editor shows, so it lives and hides with it.
			eyedropperToggle.Visibility = designFrame != null && colorPanel.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
			eyedropperFrame.Visibility = eyedropperToggle.Visibility == Visibility.Visible && eyedropperToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
			advancedPanel.Visibility = colorPanel.Visibility;
			// Any brush with pixels of its own can carry transforms, wherever its other settings are shown.
			transformPanel.Visibility = !colorOnly && !showResources && model.CanTransform ? Visibility.Visible : Visibility.Collapsed;
			foreach (var (open, ops, note) in new[] { (transform, model.Transform, DesignerText.Get("Designer.Brush.Transform.ToolTip", "Transform the brush in the element's own coordinates: {0}")), (relativeTransform, model.RelativeTransform, DesignerText.Get("Designer.Brush.RelativeTransform.ToolTip", "Transform the brush relative to the element's bounds: {0}")) }) {
				open.Content = new TextBlock { Text = DescribeTransforms(ops), TextTrimming = TextTrimming.CharacterEllipsis };
				open.ToolTip = string.Format(note, DescribeTransforms(ops));
			}
			linear.IsChecked = model.Kind == BrushEditModel.LinearKind;
			radial.IsChecked = model.Kind == BrushEditModel.RadialKind;
			linearRows.Visibility = model.Kind == BrushEditModel.LinearKind ? Visibility.Visible : Visibility.Collapsed;
			radialRows.Visibility = model.Kind == BrushEditModel.RadialKind ? Visibility.Visible : Visibility.Collapsed;
			Populate(model.Kind == BrushEditModel.RadialKind ? radialRows : linearRows);

			var color = model.SelectedColor;
			var (h, s, v) = ToHsv(color);
			if (s > 0 && v > 0)
				currentHue = h;
			svField.Fill = new SolidColorBrush(FromHsv(currentHue, 1, 1, 255));
			PlaceMarker();
			red.Text = color.R.ToString(CultureInfo.InvariantCulture);
			green.Text = color.G.ToString(CultureInfo.InvariantCulture);
			blue.Text = color.B.ToString(CultureInfo.InvariantCulture);
			alpha.Text = color.A.ToString(CultureInfo.InvariantCulture);
			hex.Text = BrushEditModel.FormatColor(color);
			hueBox.Text = Math.Round(currentHue).ToString(CultureInfo.InvariantCulture);
			saturationBox.Text = Math.Round(s * 100).ToString(CultureInfo.InvariantCulture);
			brightnessBox.Text = Math.Round(v * 100).ToString(CultureInfo.InvariantCulture);
			displayedHsb = (hueBox.Text, saturationBox.Text, brightnessBox.Text);
			currentChip.Background = new SolidColorBrush(color);

			gradientBar.Background = new LinearGradientBrush(new GradientStopCollection(
				model.Stops.Select(stop => new GradientStop(stop.Color, stop.Offset))), 0);
			offsetBox.Text = model.SelectedStop >= 0 && model.IsGradient
				? model.Stops[model.SelectedStop].Offset.ToString("0.###", CultureInfo.InvariantCulture) : "";
			LayoutStops();

			opacity.Text = model.Opacity.ToString("0.###", CultureInfo.InvariantCulture);
			string P(double x, double y) => x.ToString("0.###", CultureInfo.InvariantCulture) + "," + y.ToString("0.###", CultureInfo.InvariantCulture);
			start.Text = P(model.StartX, model.StartY);
			end.Text = P(model.EndX, model.EndY);
			center.Text = P(model.CenterX, model.CenterY);
			origin.Text = P(model.OriginX, model.OriginY);
			radius.Text = P(model.RadiusX, model.RadiusY);
			mapping.SelectedItem = model.MappingMode;
			spread.SelectedItem = model.SpreadMethod;
		} finally {
			syncing = false;
		}
	}

	void LayoutStops()
	{
		stopLayer.Children.Clear();
		if (!model.IsGradient)
			return;
		var width = Math.Max(1, gradientBar.ActualWidth);
		for (var i = 0; i < model.Stops.Count; i++) {
			var index = i;
			var selected = i == model.SelectedStop;
			var thumb = new Path { Data = pointerShape, Fill = new SolidColorBrush(model.Stops[i].Color), StrokeThickness = selected ? 2 : 1, Cursor = Cursors.SizeWE };
			if (selected) thumb.SetResourceReference(Shape.StrokeProperty, "Selection");
			else LikeText(thumb, Shape.StrokeProperty);
			Canvas.SetLeft(thumb, model.Stops[i].Offset * width - PointerWidth / 2);
			// The selected one is above its neighbors.
			if (selected) Panel.SetZIndex(thumb, 1);
			thumb.MouseLeftButtonDown += (_, e) => {
				pressedAt = e.GetPosition(gradientBar).X;
				grabbed = pressedAt - model.Stops[index].Offset * Math.Max(1, gradientBar.ActualWidth);
				Drag(() => model.SelectStop(index));
				draggedStop = index;
				stopLayer.CaptureMouse();
				e.Handled = true;
			};
			stopLayer.Children.Add(thumb);
		}
	}

	/// <summary>Hue in degrees, saturation and value in 0-1.</summary>
	public static (double Hue, double Saturation, double Value) ToHsv(Color color)
	{
		double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
		var max = Math.Max(r, Math.Max(g, b));
		var min = Math.Min(r, Math.Min(g, b));
		var delta = max - min;
		double hue = 0;
		if (delta > 0) {
			hue = max == r ? 60 * (((g - b) / delta) % 6)
				: max == g ? 60 * ((b - r) / delta + 2)
				: 60 * ((r - g) / delta + 4);
			if (hue < 0)
				hue += 360;
		}
		return (hue, max == 0 ? 0 : delta / max, max);
	}

	public static Color FromHsv(double hue, double saturation, double value, byte alpha)
	{
		var c = value * saturation;
		var x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
		var m = value - c;
		var (r, g, b) = (hue % 360) switch {
			< 60 => (c, x, 0.0),
			< 120 => (x, c, 0.0),
			< 180 => (0.0, c, x),
			< 240 => (0.0, x, c),
			< 300 => (x, 0.0, c),
			_ => (c, 0.0, x)
		};
		byte Channel(double component) => (byte)Math.Round((component + m) * 255);
		return Color.FromArgb(alpha, Channel(r), Channel(g), Channel(b));
	}
}
