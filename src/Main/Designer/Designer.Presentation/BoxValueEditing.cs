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
/// A Properties-pad row for a <c>Thickness</c> or <c>CornerRadius</c>: a number box per side or corner. A box also takes the text of
/// the whole value ("8" stays one side, "8,4" and "1,2,3,4" set all). The boxes are committed together, on Enter and when the focus
/// leaves them, since a commit replaces the row. A value that is not four numbers, such as a binding, or that differs between the
/// selected objects shows the row's own text editor instead.
/// </summary>
public sealed class BoxValueEditor : Grid
{
	readonly bool corners, wholeNumbers;
	readonly Func<string?> read;
	readonly Action<string> commit;
	readonly TextBox[] boxes;
	readonly UniformGrid line = new() { Rows = 1 };
	readonly FrameworkElement textEditor;

	/// <param name="read">The committed text; null when several selected objects differ.</param>
	/// <param name="commit">Writes a changed text.</param>
	/// <param name="wholeNumbers">Takes no fractions, as a Windows Forms <c>Padding</c>.</param>
	public BoxValueEditor(string propertyName, bool corners, FrameworkElement textEditor, Func<string?> read, Action<string> commit, bool wholeNumbers = false)
	{
		(this.corners, this.wholeNumbers, this.read, this.commit, this.textEditor) = (corners, wholeNumbers, read, commit, textEditor);
		boxes = (corners ? BoxValueText.Corners : BoxValueText.Sides).Select(name => new TextBox {
			ToolTip = propertyName + ": " + DesignerText.Menu(name), TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center
		}).ToArray();
		foreach (var box in boxes) {
			box.GotKeyboardFocus += (_, _) => box.SelectAll();
			line.Children.Add(box);
		}
		line.KeyDown += OnKeyDown;
		line.IsKeyboardFocusWithinChanged += (_, e) => { if (e.NewValue is false) Commit(); };
		Children.Add(line);
		Children.Add(textEditor);
		Revert();
	}

	/// <summary>One box per side (left, top, right, bottom) or corner (clockwise from the top left).</summary>
	public IReadOnlyList<TextBox> Boxes => boxes;
	/// <summary>Whether the value is shown in the boxes.</summary>
	public bool ShowsBoxes => line.Visibility == Visibility.Visible;

	void Revert()
	{
		var values = BoxValueText.Parse(read(), corners);
		for (var i = 0; i < boxes.Length; i++)
			boxes[i].Text = values?[i].ToString(CultureInfo.InvariantCulture) ?? "";
		line.Visibility = values != null ? Visibility.Visible : Visibility.Collapsed;
		textEditor.Visibility = values != null ? Visibility.Collapsed : Visibility.Visible;
	}

	double[]? Typed()
	{
		var whole = boxes.FirstOrDefault(box => box.Text.Trim().IndexOfAny(new[] { ',', ' ' }) > 0);
		var values = new double[boxes.Length];
		if (whole != null) {
			if (BoxValueText.Parse(whole.Text, corners) is not { } all) return null;
			values = all;
		} else {
			for (var i = 0; i < boxes.Length; i++)
				if (!BoxValueText.TryParseNumber(boxes[i].Text, corners, out values[i])) return null;
		}
		return wholeNumbers && values.Any(value => value != Math.Truncate(value)) ? null : values;
	}

	/// <summary>Writes the boxes when they hold a value that differs from the committed one; otherwise shows that value again.</summary>
	public void Commit()
	{
		var before = BoxValueText.Parse(read(), corners);
		if (before != null && Typed() is { } values && !values.SequenceEqual(before))
			commit(BoxValueText.Format(values, corners));
		else
			Revert();
	}

	void OnKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter) Commit();
		else if (e.Key == Key.Escape) Revert();
		else return;
		e.Handled = true;
	}
}
