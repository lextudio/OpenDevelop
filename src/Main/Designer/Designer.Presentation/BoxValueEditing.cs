// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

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
/// A Properties-pad row for a <c>Thickness</c> or <c>CornerRadius</c>: the row's own text editor and a button that unfolds, inside
/// the row, one number box per side around a diagram or per corner on a rounded preview (the editors of UnoPropertyGrid). The
/// preview follows the typing. The four boxes are committed together, on Enter and when the focus leaves them, since a commit
/// replaces the row. Which rows are unfolded is remembered by property name, so it also survives that.
/// </summary>
public sealed class BoxValueEditor : DockPanel
{
	static readonly HashSet<string> unfolded = new(StringComparer.Ordinal);

	readonly bool corners, wholeNumbers;
	readonly Func<string?> read;
	readonly Action<string> commit;
	readonly TextBox[] boxes;
	readonly Border outline = new() { BorderThickness = new Thickness(1), Margin = new Thickness(3), MinHeight = 36 };
	readonly Border inner = new() { Opacity = 0.35 };
	readonly Grid panel = new() { Margin = new Thickness(0, 2, 0, 4) };

	/// <param name="read">The committed text; null when several selected objects differ.</param>
	/// <param name="commit">Writes a changed text.</param>
	/// <param name="wholeNumbers">Takes no fractions, as a Windows Forms <c>Padding</c>.</param>
	public BoxValueEditor(string propertyName, bool corners, FrameworkElement textEditor, Func<string?> read, Action<string> commit, bool wholeNumbers = false)
	{
		(this.corners, this.wholeNumbers, this.read, this.commit) = (corners, wholeNumbers, read, commit);
		LastChildFill = true;
		Toggle = new ToggleButton {
			Content = corners ? "◰" : "▣", MinWidth = 22, Padding = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Top,
			ToolTip = corners ? "Edit each corner" : "Edit each side", IsChecked = unfolded.Contains(propertyName)
		};
		boxes = (corners ? BoxValueText.Corners : BoxValueText.Sides).Select(name => new TextBox {
			ToolTip = name, MinWidth = 26, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center
		}).ToArray();
		// Row and column of each box: the sides around the middle, the corners in the corners.
		var cells = corners ? new[] { (0, 0), (0, 2), (2, 2), (2, 0) } : new[] { (1, 0), (0, 1), (1, 2), (2, 1) };
		for (var i = 0; i < 3; i++) {
			panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			panel.RowDefinitions.Add(new RowDefinition { Height = i == 1 ? new GridLength(corners ? 24 : 44) : GridLength.Auto });
		}
		outline.SetResourceReference(Border.BorderBrushProperty, SystemColors.GrayTextBrushKey);
		inner.SetResourceReference(Border.BackgroundProperty, SystemColors.GrayTextBrushKey);
		outline.Child = inner;
		Place(outline, corners ? 0 : 1, corners ? 0 : 1, corners ? 3 : 1);
		for (var i = 0; i < boxes.Length; i++) {
			Place(boxes[i], cells[i].Item1, cells[i].Item2, 1);
			boxes[i].TextChanged += (_, _) => UpdatePreview();
			boxes[i].GotKeyboardFocus += (sender, _) => ((TextBox)sender).SelectAll();
		}
		panel.KeyDown += OnPanelKeyDown;
		panel.IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is false) Commit(); };
		Toggle.Click += (_, _) => {
			if (Toggle.IsChecked == true) unfolded.Add(propertyName); else unfolded.Remove(propertyName);
			UpdatePanel();
		};
		SetDock(panel, Dock.Bottom);
		SetDock(Toggle, Dock.Right);
		Children.Add(panel);
		Children.Add(Toggle);
		Children.Add(textEditor);
		UpdatePanel();

		void Place(UIElement element, int row, int column, int span)
		{
			Grid.SetRow(element, row);
			Grid.SetColumn(element, column);
			Grid.SetRowSpan(element, span);
			Grid.SetColumnSpan(element, span);
			panel.Children.Add(element);
		}
	}

	public ToggleButton Toggle { get; }
	/// <summary>One box per side (left, top, right, bottom) or corner (clockwise from the top left).</summary>
	public IReadOnlyList<TextBox> Boxes => boxes;
	/// <summary>The rounded preview, or the diagram whose inset follows the sides.</summary>
	public Border Preview => outline;

	void UpdatePanel()
	{
		panel.Visibility = Toggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
		Revert();
	}

	void Revert()
	{
		// Values that differ between selected objects, and text such as "Auto", leave the boxes empty.
		var values = BoxValueText.Parse(read(), corners);
		for (var i = 0; i < boxes.Length; i++)
			boxes[i].Text = values?[i].ToString(CultureInfo.InvariantCulture) ?? "";
		UpdatePreview();
	}

	double[]? Typed()
	{
		var values = new double[boxes.Length];
		for (var i = 0; i < boxes.Length; i++)
			if (!BoxValueText.TryParseNumber(boxes[i].Text, corners, out values[i]) || wholeNumbers && values[i] != Math.Truncate(values[i])) return null;
		return values;
	}

	void UpdatePreview()
	{
		if (Typed() is not { } values) return;
		if (corners)
			outline.CornerRadius = new CornerRadius(Shown(0), Shown(1), Shown(2), Shown(3));
		else
			outline.Padding = new Thickness(Shown(0), Shown(1), Shown(2), Shown(3));
		// The small diagram shows which side is wider, not the size itself.
		double Shown(int index) => Math.Clamp(values[index], 0, corners ? 24 : 12);
	}

	/// <summary>Writes the boxes when they hold four numbers that differ from the committed value; otherwise shows that value again.</summary>
	public void Commit()
	{
		var before = BoxValueText.Parse(read(), corners);
		if (Typed() is { } values && (before == null || !values.SequenceEqual(before)))
			commit(BoxValueText.Format(values, corners));
		else
			Revert();
	}

	void OnPanelKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter) Commit();
		else if (e.Key == Key.Escape) Revert();
		else return;
		e.Handled = true;
	}
}
