// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
using System;
using System.Collections.Generic;
using System.Globalization;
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
	Padding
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

	/// <summary>What a box shows: nothing for no size.</summary>
	public static string Format(double length) => double.IsNaN(length) ? "" : length.ToString(CultureInfo.InvariantCulture);
}
