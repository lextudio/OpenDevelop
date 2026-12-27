// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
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
using System.Windows.Shapes;

using ICSharpCode.SharpDevelop.Designer.Shell;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>The four numbers behind a <c>Thickness</c> or a <c>CornerRadius</c>, in the order of their XAML text.</summary>
public static class BoxValueText
{
	public static IReadOnlyList<string> Sides { get; } = new[] { "Left", "Top", "Right", "Bottom" };
	public static IReadOnlyList<string> Corners { get; } = new[] { "TopLeft", "TopRight", "BottomRight", "BottomLeft" };

	/// <summary>Reads "8", "8,4" (sides only: left and right, top and bottom) or "1,2,3,4"; null for any other text.</summary>
	public static double[]? Parse(string? text, bool corners)
	{
		var parts = (text ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
		var values = new double[parts.Length];
		for (var i = 0; i < parts.Length; i++)
			if (!TryParseNumber(parts[i], corners, out values[i])) return null;
		return values.Length switch {
			1 => new[] { values[0], values[0], values[0], values[0] },
			2 when !corners => new[] { values[0], values[1], values[0], values[1] },
			4 => values,
			_ => null
		};
	}

	/// <summary>A finite number; a corner has no negative radius, a margin may be negative.</summary>
	public static bool TryParseNumber(string? text, bool corners, out double value)
		=> double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value) && (!corners || value >= 0);

	/// <summary>The shortest text of the same value.</summary>
	public static string Format(IReadOnlyList<double> values, bool corners)
	{
		var texts = values.Select(value => value.ToString(CultureInfo.InvariantCulture)).ToArray();
		if (texts.Distinct().Count() == 1) return texts[0];
		return !corners && texts[0] == texts[2] && texts[1] == texts[3] ? texts[0] + "," + texts[1] : string.Join(",", texts);
	}
}

/// <summary>
/// Shows the text of a box that the user does not type in, with an ellipsis when it is too long. The box itself shows a long text up
/// to its edge, which can read as another value: 12 of 125.
/// </summary>
static class WholeText
{
	/// <summary>What stands over the box, in the same cell.</summary>
	public static TextBlock Over(TextBox box)
	{
		var shown = new TextBlock { Text = box.Text, IsHitTestVisible = false, Margin = new Thickness(2), Padding = new Thickness(1, 0, 1, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
		shown.SetResourceReference(TextBlock.BackgroundProperty, "ControlBackground");
		shown.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");
		box.TextChanged += (_, _) => shown.Text = box.Text;
		box.GotKeyboardFocus += (_, _) => shown.Visibility = Visibility.Collapsed;
		box.LostKeyboardFocus += (_, _) => shown.Visibility = Visibility.Visible;
		return shown;
	}
}

/// <summary>The part of an editor that a button unfolds stands below the name of its row, too: the column of the values is too narrow for it.</summary>
static class WholeRow
{
	const double NameIndent = 16;

	public static void Use(FrameworkElement editor, FrameworkElement unfolded)
	{
		editor.Loaded += (_, _) => Place();
		// The grip between names and values changes the width.
		editor.SizeChanged += (_, _) => Place();

		void Place()
		{
			// The names, the values and the marks: the columns of a row in the Properties pad.
			for (var parent = VisualTreeHelper.GetParent(editor); parent != null; parent = VisualTreeHelper.GetParent(parent))
				if (parent is Grid { ColumnDefinitions: { Count: 3 } columns }) {
					unfolded.Margin = new Thickness(Math.Min(0, NameIndent - columns[0].ActualWidth), unfolded.Margin.Top, 0, unfolded.Margin.Bottom);
					return;
				}
		}
	}
}

/// <summary>
/// The editor of a value that holds several numbers, in a row of the Properties pad: a margin or a padding, the radii of corners, a
/// location or a size. The row shows the whole value as text, cut off with an ellipsis and never within a number that then reads as
/// another. A button unfolds a box per number below it, over the width of the whole row: the sides around a diagram, the corners on a
/// rounded preview, as the editors of UnoPropertyGrid. Text, boxes and preview follow each other while the user types. The value is
/// written on Enter and when the focus leaves, since a commit replaces the row. Which rows are unfolded is remembered by property name.
/// </summary>
public sealed class BoxValueEditor : StackPanel
{
	static readonly HashSet<string> unfolded = new(StringComparer.Ordinal);
	const double RowHeight = 20;

	readonly LayoutPart? part;
	readonly bool wholeNumbers;
	readonly Func<string?> read;
	readonly Action<string> commit;
	readonly TextBox[] boxes;
	readonly string[] names;
	readonly DockPanel line = new() { Margin = new Thickness(0, 2, 0, 2) };
	readonly Grid panel = new() { Margin = new Thickness(0, 2, 0, 6), MaxWidth = 280 };
	readonly FrameworkElement? otherText;
	bool isUpdating;

	/// <param name="part">What the numbers are; null for the radii of four corners.</param>
	/// <param name="otherText">Shown instead for a text that is not such a value, as a binding, and when the selected objects differ. Without it the row stays empty then.</param>
	/// <param name="read">The committed text; null when several selected objects differ.</param>
	/// <param name="commit">Writes a changed text.</param>
	/// <param name="wholeNumbers">Takes no fractions, as Windows Forms.</param>
	public BoxValueEditor(string propertyName, LayoutPart? part, FrameworkElement? otherText, Func<string?> read, Action<string> commit, bool wholeNumbers = false)
	{
		(this.part, this.wholeNumbers, this.read, this.commit, this.otherText) = (part, wholeNumbers, read, commit, otherText);
		names = (part is { } known ? LayoutNumbers.Names(known) : BoxValueText.Corners).ToArray();
		boxes = names.Select(name => new TextBox { ToolTip = propertyName + ": " + DesignerText.Menu(name), TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center }).ToArray();
		Toggle = new ToggleButton { Content = CreateIcon(), Width = 18, Margin = new Thickness(1, 0, 0, 0), Focusable = false, IsChecked = unfolded.Contains(propertyName) };
		Toggle.Click += (_, _) => {
			if (Toggle.IsChecked == true) unfolded.Add(propertyName); else unfolded.Remove(propertyName);
			ShowPanel();
		};
		DockPanel.SetDock(Toggle, Dock.Right);
		line.Children.Add(Toggle);
		line.Children.Add(new Grid { Children = { Text, WholeText.Over(Text) } });
		Children.Add(line);
		if (otherText != null) Children.Add(otherText);
		Children.Add(panel);
		if (boxes.Length == 2) FillPair(); else FillAround();

		Text.TextChanged += (_, _) => {
			Follow(() => {
				if (Parse(Text.Text) is { } values) ShowInBoxes(values);
			});
		};
		Text.GotKeyboardFocus += (_, _) => Text.SelectAll();
		Text.LostKeyboardFocus += (_, _) => { if (CommitsNow) CommitText(); };
		Text.KeyDown += (_, e) => OnKeyDown(e, CommitText);
		foreach (var box in boxes) {
			box.GotKeyboardFocus += (_, _) => box.SelectAll();
			box.TextChanged += (_, _) => Follow(() => {
				if (Typed() is not { } values) return;
				Text.Text = Format(values);
				UpdatePreview(values);
			});
		}
		panel.KeyDown += (_, e) => OnKeyDown(e, Commit);
		panel.IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is false && CommitsNow) Commit(); };
		WholeRow.Use(this, panel);
		Revert();
	}

	/// <summary>The editor of a row of the Properties pad, whose value <paramref name="get"/> reads and <paramref name="set"/> writes.</summary>
	/// <param name="instance">The object that has the property; an adapter for several.</param>
	public static BoxValueEditor For(object? instance, PropertyDescriptor property, Func<object?> get, Action<object?> set, LayoutPart? part,
		FrameworkElement? otherText, bool wholeNumbers = false, bool commitsWhenRemoved = true)
	{
		var type = property.PropertyType;
		return new BoxValueEditor(property.Name, part, otherText, () => TextOf(get()), text => set(FromText(text)), wholeNumbers) {
			CommitsWhenRemoved = commitsWhenRemoved,
			Several = instance is not DesignerMultiPropertyAdapter several ? null : (
				() => several.GetValues(property.Name).Select(TextOf).ToArray(),
				texts => several.SetValues(property.Name, texts.Select(text => text == null ? null : FromText(text)).ToArray()))
		};

		static string? TextOf(object? value) => value is null or string ? value as string : TypeDescriptor.GetConverter(value).ConvertToInvariantString(value);
		object? FromText(string text) => type == typeof(string) ? text : TypeDescriptor.GetConverter(type).ConvertFromInvariantString(text);
	}

	/// <summary>The texts of the selected objects when there are several, and what writes a text to each; null leaves one as it is.</summary>
	public (Func<IReadOnlyList<string?>> Read, Action<IReadOnlyList<string?>> Write)? Several { get; init; }
	public ToggleButton Toggle { get; }
	/// <summary>The whole value.</summary>
	public TextBox Text { get; } = new();
	/// <summary>One box per side (left, top, right, bottom), corner (clockwise from the top left) or number.</summary>
	public IReadOnlyList<TextBox> Boxes => boxes;
	/// <summary>The rounded preview, or the diagram whose inset follows the sides.</summary>
	public Border Preview { get; } = new() { BorderThickness = new Thickness(1), Margin = new Thickness(4) };
	/// <summary>Whether the value is one that the boxes can hold.</summary>
	public bool ShowsBoxes => line.Visibility == Visibility.Visible;
	/// <summary>Whether the focus that is lost because the row is taken away commits, too. False for an owner that lets the user go on typing in the new row.</summary>
	public bool CommitsWhenRemoved { get; init; } = true;
	/// <summary>A text that was typed and cannot be taken.</summary>
	public event Action<string>? Refused;

	bool CommitsNow => CommitsWhenRemoved || PresentationSource.FromVisual(this) != null;

	void FillAround()
	{
		// Row and column of each box: the sides around the middle, the corners in the corners.
		var cells = part == null ? new[] { (0, 0), (0, 2), (2, 2), (2, 0) } : new[] { (1, 0), (0, 1), (1, 2), (2, 1) };
		for (var i = 0; i < 3; i++) {
			panel.ColumnDefinitions.Add(new ColumnDefinition());
			panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(part == null ? i != 1 ? RowHeight + 14 : 4 : i != 1 ? RowHeight + 4 : 44) });
		}
		Preview.SetResourceReference(Border.BorderBrushProperty, "MutedForeground");
		if (part != null) {
			var inner = new Border { Opacity = 0.35 };
			inner.SetResourceReference(Border.BackgroundProperty, "MutedForeground");
			Preview.Child = inner;
		}
		Place(Preview, part == null ? 0 : 1, part == null ? 0 : 1, part == null ? 3 : 1);
		for (var i = 0; i < boxes.Length; i++) {
			// Within the outline, whose corners stay in sight.
			if (part == null) boxes[i].Margin = new Thickness(i is 0 or 3 ? 14 : 0, 0, i is 0 or 3 ? 0 : 14, 0);
			Place(boxes[i], cells[i].Item1, cells[i].Item2, 1);
		}

		void Place(UIElement element, int row, int column, int span)
		{
			Grid.SetRow(element, row);
			Grid.SetColumn(element, column);
			Grid.SetRowSpan(element, span);
			Grid.SetColumnSpan(element, span);
			panel.Children.Add(element);
		}
	}

	void FillPair()
	{
		for (var i = 0; i < boxes.Length; i++) {
			panel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			panel.ColumnDefinitions.Add(new ColumnDefinition());
			var name = new TextBlock { Text = DesignerText.Menu(names[i]), ToolTip = DesignerText.Menu(names[i]), Margin = new Thickness(i == 0 ? 0 : 8, 0, 4, 0), MaxWidth = 44, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
			name.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");
			Grid.SetColumn(name, 2 * i);
			Grid.SetColumn(boxes[i], 2 * i + 1);
			panel.Children.Add(name);
			panel.Children.Add(boxes[i]);
		}
	}

	FrameworkElement CreateIcon()
	{
		var icon = new Path {
			Data = Geometry.Parse(boxes.Length == 2 ? "M0.5,0.5 V10.5 H10.5" : part == null ? "M0.5,10.5 V6 A5.5,5.5 0 0 1 6,0.5 H10.5" : "M0.5,0.5 H10.5 V10.5 H0.5 Z M3.5,3.5 H7.5 V7.5 H3.5 Z"),
			Width = 11, Height = 11, StrokeThickness = 1, SnapsToDevicePixels = true
		};
		icon.SetResourceReference(Shape.StrokeProperty, "Foreground");
		return icon;
	}

	void ShowPanel() => panel.Visibility = Toggle.IsChecked == true && ShowsBoxes ? Visibility.Visible : Visibility.Collapsed;

	double[]? Parse(string? text)
		=> (part is { } known ? LayoutNumbers.Parse(text, known) : BoxValueText.Parse(text, corners: true)) is { } values
			&& !(wholeNumbers && values.Any(value => value != Math.Truncate(value) || Math.Abs(value) > int.MaxValue)) ? values : null;

	string Format(IReadOnlyList<double> values) => part == null ? BoxValueText.Format(values, corners: true) : LayoutNumbers.Format(values, wholeNumbers);

	double[]? Typed()
	{
		// A box also takes the text of a whole value.
		if (boxes.FirstOrDefault(box => box.Text.Trim().IndexOfAny(new[] { ',', ' ' }) > 0) is { } whole) return Parse(whole.Text);
		return boxes.Any(box => box.Text.Trim().Length == 0) ? null : Parse(string.Join(",", boxes.Select(box => box.Text.Trim())));
	}

	void Follow(Action update)
	{
		if (isUpdating) return;
		isUpdating = true;
		update();
		isUpdating = false;
	}

	void ShowInBoxes(double[]? values)
	{
		for (var i = 0; i < boxes.Length; i++) boxes[i].Text = values?[i].ToString(CultureInfo.InvariantCulture) ?? "";
		if (values != null) UpdatePreview(values);
	}

	void UpdatePreview(double[] values)
	{
		// The small diagram shows which side is wider, not the size itself.
		double Shown(int index) => Math.Clamp(values[index], 0, part == null ? 24 : 12);
		if (part == null) Preview.CornerRadius = new CornerRadius(Shown(0), Shown(1), Shown(2), Shown(3));
		else if (values.Length == 4) Preview.Padding = new Thickness(Shown(0), Shown(1), Shown(2), Shown(3));
	}

	void Revert()
	{
		var values = Parse(read());
		Follow(() => {
			Text.Text = values == null ? "" : Format(values);
			ShowInBoxes(values);
		});
		var toolTip = values == null ? null : string.Join(", ", names.Select((name, index) => DesignerText.Menu(name) + " " + values[index].ToString(CultureInfo.InvariantCulture)));
		Text.ToolTip = Toggle.ToolTip = toolTip;
		var isOther = values == null && otherText != null;
		line.Visibility = isOther ? Visibility.Collapsed : Visibility.Visible;
		if (otherText != null) otherText.Visibility = isOther ? Visibility.Visible : Visibility.Collapsed;
		ShowPanel();
	}

	/// <summary>Writes the boxes when they hold a value that differs from the committed one; shows the committed value again.</summary>
	public void Commit() => Commit(Typed(), string.Join(", ", boxes.Select(box => box.Text).Where(text => text.Length > 0)));

	/// <summary>The same for the text.</summary>
	public void CommitText() => Commit(Parse(Text.Text), Text.Text.Trim());

	void Commit(double[]? typed, string text)
	{
		if (typed == null) {
			// Empty: several elements that differ.
			if (text.Length > 0 && !CommitSides()) Refused?.Invoke(text);
		}
		else if (Parse(read())?.SequenceEqual(typed) != true)
			commit(Format(typed));
		Revert();
	}

	/// <summary>A number typed for several objects that differ goes to each of them, and their other numbers stay.</summary>
	bool CommitSides()
	{
		if (Several is not { } several || Parse(read()) != null || boxes.All(box => box.Text.Trim().Length == 0)) return false;
		var typed = boxes.Select(box => box.Text.Trim() is { Length: > 0 } side ? Parse(string.Join(",", Enumerable.Repeat(side, boxes.Length))) : null).ToArray();
		if (boxes.Where((box, index) => box.Text.Trim().Length > 0 && typed[index] == null).Any()) return false;
		var texts = several.Read().Select(text => Parse(text) is not { } own ? null
			: own.Select((number, index) => typed[index]?[0] ?? number).ToArray() is var next && next.SequenceEqual(own) ? null : Format(next)).ToArray();
		// A binding, for example.
		if (texts.Length == 0 || several.Read().All(text => Parse(text) == null)) return false;
		try {
			if (texts.Any(text => text != null)) several.Write(texts);
			return true;
		} catch (Exception) {
			// The designer refuses it.
			return false;
		}
	}

	void OnKeyDown(KeyEventArgs e, Action write)
	{
		if (e.Key == Key.Enter) write();
		else if (e.Key == Key.Escape) Revert();
		else return;
		e.Handled = true;
	}
}
