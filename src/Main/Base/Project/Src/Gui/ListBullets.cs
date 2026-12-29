#nullable enable
using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop;

/// <summary>The bullets of a list where the font of WPF's own ones is missing.</summary>
public static class ListBullets
{
	const string Bullet = "\u2022\u00a0\u00a0";

	static readonly Lazy<bool> hasSymbolFont = new(() =>
		new Typeface(new FontFamily("Wingdings"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var face) && face.Symbol);

	/// <summary>
	/// WPF takes discs, circles and squares from Wingdings, and OpenAvalon cannot format such a list without it, as on Linux.
	/// Writes bullets into the finished <paramref name="list"/> then; a list with numbers or with the font stays as it is.
	/// </summary>
	public static void WriteWhereFontIsMissing(List list)
	{
		if (!hasSymbolFont.Value)
			Write(list);
	}

	internal static void Write(List list)
	{
		if (list.MarkerStyle is not (TextMarkerStyle.Disc or TextMarkerStyle.Circle or TextMarkerStyle.Square or TextMarkerStyle.Box))
			return;
		list.MarkerStyle = TextMarkerStyle.None;
		foreach (var item in list.ListItems.ToArray()) {
			// Code has a font of its own, and other blocks have no line for the bullet.
			if (item.Blocks.FirstBlock is not Paragraph paragraph || paragraph.ReadLocalValue(TextElement.FontFamilyProperty) != DependencyProperty.UnsetValue) {
				paragraph = new Paragraph { Margin = new Thickness(0) };
				if (item.Blocks.FirstBlock is { } first)
					item.Blocks.InsertBefore(first, paragraph);
				else
					item.Blocks.Add(paragraph);
			}
			var bullet = new Run(Bullet);
			if (paragraph.Inlines.FirstInline is { } inline)
				paragraph.Inlines.InsertBefore(inline, bullet);
			else
				paragraph.Inlines.Add(bullet);
			var width = new FormattedText(Bullet, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
				new Typeface(paragraph.FontFamily, paragraph.FontStyle, paragraph.FontWeight, paragraph.FontStretch), paragraph.FontSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
			paragraph.TextIndent = -width;
		}
	}
}
