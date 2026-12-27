// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;

namespace ICSharpCode.SharpDevelop.Designer.Presentation;

/// <summary>What a property contributes to the layout editor of the Properties pad.</summary>
public enum LayoutPart
{
	/// <summary>A number of device-independent pixels, or none when the element finds its own size.</summary>
	Width,
	Height,
	/// <summary>One of the four values that the mark names.</summary>
	HorizontalAlignment,
	VerticalAlignment,
	/// <summary>Four numbers: left, top, right and bottom.</summary>
	Margin,
	Padding,
	/// <summary>Two numbers in one value: from the left and from the top.</summary>
	Location,
	/// <summary>Two numbers in one value: the width and the height.</summary>
	Size
}

/// <summary>
/// Put on a property descriptor, makes the Properties pad edit that property in the layout editor of its category, which stands
/// in place of the property's row; see <see cref="TextPartAttribute"/>, whose rules it follows. The pad compares no property
/// names, so a framework that calls the same thing otherwise says so here. A category gets the editor when two of its
/// properties have a mark.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class LayoutPartAttribute : Attribute
{
	/// <param name="choices">For an alignment: the values for the near side, the middle, the far side and both, in this order.</param>
	public LayoutPartAttribute(LayoutPart part, params string[] choices)
	{
		if ((part is LayoutPart.HorizontalAlignment or LayoutPart.VerticalAlignment) != (choices.Length == 4))
			throw new ArgumentException("An alignment has four choices, any other part none.", nameof(choices));
		(Part, Choices) = (part, choices);
	}

	public LayoutPart Part { get; }
	public IReadOnlyList<string> Choices { get; }

	/// <summary>The value takes no fractions, and its text names every number, as in Windows Forms.</summary>
	public bool WholeNumbers { get; init; }
}

/// <summary>Put on a property descriptor whose value is a length: its text is written as the user typed it, with the unit ("10cm", "12pt")
/// or as "Auto". Without it an editor writes the number of device-independent pixels. It also says what the property takes, so that
/// a <see cref="LengthBox"/> can tell a wrong text while it is typed.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class LengthTextAttribute : Attribute
{
	public double Minimum { get; init; } = double.NegativeInfinity;
	/// <summary>The minimum itself is refused, too.</summary>
	public bool AboveMinimum { get; init; }
	/// <summary><see cref="double.MaxValue"/> takes every number, but not "Infinity".</summary>
	public double Maximum { get; init; } = double.PositiveInfinity;
	public bool Auto { get; init; } = true;

	public LengthRules Rules => new() { Minimum = Minimum, AboveMinimum = AboveMinimum, Maximum = Maximum, Auto = Auto };
}

/// <summary>The values that hold several numbers: a margin or a padding with four, a location or a size with two.</summary>
public static class LayoutNumbers
{
	public static IReadOnlyList<string> Names(LayoutPart part) => part switch {
		LayoutPart.Margin or LayoutPart.Padding => BoxValueText.Sides,
		LayoutPart.Location => new[] { "X", "Y" },
		LayoutPart.Size => new[] { "Width", "Height" },
		_ => throw new ArgumentOutOfRangeException(nameof(part))
	};

	/// <summary>Reads the text of a value; null when it is not one.</summary>
	public static double[]? Parse(string? text, LayoutPart part)
	{
		if (part is LayoutPart.Margin or LayoutPart.Padding) return BoxValueText.Parse(text, corners: false);
		var texts = (text ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
		return texts.Length == 2 ? Read(texts, part, wholeNumbers: false) : null;
	}

	/// <summary>Reads what the user typed, one text for each number; null when one of them cannot be taken.</summary>
	public static double[]? Read(IReadOnlyList<string> texts, LayoutPart part, bool wholeNumbers)
	{
		var values = new double[texts.Count];
		for (var i = 0; i < values.Length; i++)
			if (!BoxValueText.TryParseNumber(texts[i], corners: part == LayoutPart.Size, out values[i]) || wholeNumbers && (values[i] != Math.Truncate(values[i]) || Math.Abs(values[i]) > int.MaxValue))
				return null;
		return values;
	}

	public static string Format(IReadOnlyList<double> values, bool wholeNumbers)
		=> wholeNumbers || values.Count != 4 ? string.Join(", ", values.Select(value => value.ToString(CultureInfo.InvariantCulture))) : BoxValueText.Format(values, corners: false);
}

/// <summary>The text of a width or height. No size of its own is <see cref="double.NaN"/>, as in WPF.</summary>
public static class LayoutLength
{
	/// <summary>Reads a length with any unit that XAML takes, or nothing or "Auto" for no size; null for other text.</summary>
	public static double? Parse(string? text)
	{
		text = (text ?? "").Trim();
		if (text.Length == 0 || text.Equals("Auto", StringComparison.OrdinalIgnoreCase) || text == "NaN") return double.NaN;
		try {
			return new LengthConverter().ConvertFromInvariantString(text) is double length && double.IsFinite(length) && length >= 0 ? length : null;
		} catch (Exception exception) when (exception is FormatException or ArgumentException or NotSupportedException) {
			return null;
		}
	}

	/// <summary>Whether the text is a number of centimeters, inches or points.</summary>
	public static bool HasPhysicalUnit(string? text)
		=> text?.Trim() is { } length && new[] { "cm", "in", "pt" }.Any(unit => length.EndsWith(unit, StringComparison.OrdinalIgnoreCase)) && Parse(length) != null;

	/// <summary>Whether a typed length is not written as the present one, though it may be as long: 24 in place of 18pt.</summary>
	public static bool ChangesUnit(string? typed, string? present)
		=> (HasPhysicalUnit(typed) || HasPhysicalUnit(present)) && !string.Equals(typed?.Trim(), present?.Trim(), StringComparison.OrdinalIgnoreCase);

	/// <summary>What a box shows: nothing for no size.</summary>
	public static string Format(double length) => double.IsNaN(length) ? "" : length.ToString(CultureInfo.InvariantCulture);
}
